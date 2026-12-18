using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Core.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

// How can we handle virtual texture streaming?
internal unsafe class TextureAssetEntry : AssetEntry, ILoadableAssetEntry, IUploadableAssetEntry
{
    private Handle<GPUTexture> _actualHandle;
    private Handle<GPUTexture> _tempHandle;

    private TextureDesc _desc;
    private AssetPayload _payload;
    private uint _dataOffset;

    private bool _isVirtualTexture;
    private TextureContentHeader _texHeader;
    private VirtualTextureHeader _vtHeader;
    private ResourceTilingInfo _tilingInfo;
    private UnsafeArray<VirtualTextureMipInfo> _mipInfos;
    private UnsafeArray<VirtualTextureTileEntry> _tileEntries;
    private UnsafeArray<byte> _tailBuffer;
    private UnsafeArray<uint> _packedTailSlots;
    private uint _vtId = VirtualTextureStreamingManager.INVALID_VT_ID;

    internal bool IsVirtualTexture => _isVirtualTexture;
    internal uint VirtualTextureId => _vtId;

    public TextureAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Texture, dependencies, assetName)
    {
        _actualHandle = resourceDatabase.CreateEmpty(true, assetName).AsTexture();
    }

    private static TextureFormat GetTextureFormat(uint bpc, uint colorComponents)
    {
        return colorComponents switch
        {
            1 => bpc switch
            {
                8 => TextureFormat.R8_UNorm,
                16 => TextureFormat.R16_UNorm,
                32 => TextureFormat.R32_UInt,
                _ => TextureFormat.Unknown,
            },
            2 => bpc switch
            {
                8 => TextureFormat.R8G8_UNorm,
                16 => TextureFormat.R16G16_UNorm,
                32 => TextureFormat.R32G32_Float,
                _ => TextureFormat.Unknown,
            },
            3 or 4 => bpc switch
            {
                8 => TextureFormat.R8G8B8A8_UNorm,
                16 => TextureFormat.R16G16B16A16_Float,
                32 => TextureFormat.R32G32B32A32_Float,
                _ => TextureFormat.Unknown,
            },
            _ => TextureFormat.Unknown,
        };
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        Logger.DebugAssert(dst.Length == sizeof(Handle<GPUTexture>));
        Logger.DebugAssert(_actualHandle.IsValid);

        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _actualHandle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<GPUTexture>));
        Logger.DebugAssert(_actualHandle.IsValid);

        dst = Unsafe.BitCast<Handle<GPUTexture>, T>(_actualHandle);
    }

    protected override void OnReleaseResource()
    {
        if (_vtId != VirtualTextureStreamingManager.INVALID_VT_ID)
        {
            Manager.VirtualTextureStreamingManager.UnregisterVirtualTexture(_vtId);
            _vtId = VirtualTextureStreamingManager.INVALID_VT_ID;
        }

        if (_packedTailSlots.IsCreated)
        {
            var vtManager = Manager.VirtualTextureStreamingManager;
            for (var i = 0; i < _packedTailSlots.Length; i++)
            {
                vtManager.TilePool.ReleaseSlot(_packedTailSlots[i], vtManager.CurrentFrame, immediateFree: false);
            }
        }
        _packedTailSlots.Dispose();
        _mipInfos.Dispose();
        _tileEntries.Dispose();
        _tailBuffer.Dispose();

        ResourceDatabase.ReleaseResource(_actualHandle.AsResource());
        if (_tempHandle.IsValid)
        {
            ResourceDatabase.ReleaseResource(_tempHandle.AsResource());
        }
        _payload.Dispose();
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            if (payload.Size < sizeof(TextureContentHeader))
            {
                payload.Dispose();
                return Result.Failure("Texture payload is too small to contain a header.");
            }

            var header = payload.Read<TextureContentHeader>(0);

            if (header.magic != TextureContentHeader.MAGIC)
            {
                payload.Dispose();
                return Result.Failure($"Unexpected texture header {header.magic}.");
            }

            if (header.version == TextureContentHeader.TILED_VERSION)
            {
                return LoadTiledVirtualTexture(ref payload, in header);
            }

            if (header.version != TextureContentHeader.VERSION)
            {
                payload.Dispose();
                return Result.Failure($"Unsupported header version {header.version}.");
            }

            _isVirtualTexture = false;

            var ddsSliceLength = (int)Math.Min(0x7fffffffL, payload.Size - sizeof(TextureContentHeader));
            var ddsSpan = payload.Slice(sizeof(TextureContentHeader), ddsSliceLength);
            if (DDSUtility.TryParseDdsHeader(ddsSpan, out var ddsHeader, out var dxt10, out var dataOffset))
            {
                _desc = TextureDesc.FromDDSHeader(ddsHeader, dxt10);
                _desc.Usage = TextureUsage.ShaderResource;
                _dataOffset = dataOffset;
            }
            else
            {
                _dataOffset = 0;
                _desc = new TextureDesc
                {
                    Width = header.width,
                    Height = header.height,
                    MipLevels = header.mipLevels,
                    Slice = header.dimension == TextureDimension.TextureCube ? 6u : 1u,
                    Format = GetTextureFormat(header.bpc, header.colorComponents),
                    Dimension = header.dimension,
                    Usage = TextureUsage.ShaderResource,
                };
            }

            _payload = payload;

            return Result.Success();
        }
        catch (Exception)
        {
            payload.Dispose();
            throw;
        }
    }

    private Result LoadTiledVirtualTexture(ref AssetPayload payload, in TextureContentHeader header)
    {
        var minHeaderBytes = sizeof(TextureContentHeader) + sizeof(VirtualTextureHeader);
        if (payload.Size < minHeaderBytes)
        {
            payload.Dispose();
            return Result.Failure("Tiled virtual texture payload is too small to contain VirtualTextureHeader.");
        }

        var vtHeader = payload.Read<VirtualTextureHeader>(sizeof(TextureContentHeader));
        var mipInfoBytes = (ulong)vtHeader.standardMipCount * (ulong)sizeof(VirtualTextureMipInfo);
        var tileDirBytes = (ulong)vtHeader.totalTileCount * (ulong)sizeof(VirtualTextureTileEntry);

        if ((long)(vtHeader.mipInfoOffset + mipInfoBytes) > payload.Size || (long)(vtHeader.tileDirectoryOffset + tileDirBytes) > payload.Size || (long)(vtHeader.tailDataOffset + vtHeader.tailCompressedSize) > payload.Size)
        {
            payload.Dispose();
            return Result.Failure("Tiled virtual texture header offsets exceed payload size.");
        }

        var mipInfos = vtHeader.standardMipCount > 0 ? new UnsafeArray<VirtualTextureMipInfo>((int)vtHeader.standardMipCount, AllocationHandle.Persistent) : default;
        if (mipInfos.IsCreated)
        {
            new ReadOnlySpan<byte>(payload.Pointer + vtHeader.mipInfoOffset, (int)mipInfoBytes).CopyTo(MemoryMarshal.AsBytes(mipInfos.AsSpan()));
        }

        var tileEntries = vtHeader.totalTileCount > 0 ? new UnsafeArray<VirtualTextureTileEntry>((int)vtHeader.totalTileCount, AllocationHandle.Persistent) : default;
        if (tileEntries.IsCreated)
        {
            new ReadOnlySpan<byte>(payload.Pointer + vtHeader.tileDirectoryOffset, (int)tileDirBytes).CopyTo(MemoryMarshal.AsBytes(tileEntries.AsSpan()));
        }

        if (vtHeader.tailUncompressedSize > 0)
        {
            if (vtHeader.tailCompressionMethod == VirtualTextureCompressionMethod.Zstd)
            {
                _tailBuffer = new UnsafeArray<byte>((int)vtHeader.tailUncompressedSize, AllocationHandle.Persistent);
                var srcTail = payload.Slice((long)vtHeader.tailDataOffset, (int)vtHeader.tailCompressedSize);
                if (!ZstandardDecoder.TryDecompress(srcTail, _tailBuffer.AsSpan(), out var written) || written != (int)vtHeader.tailUncompressedSize)
                {
                    _tailBuffer.Dispose();
                    payload.Dispose();
                    return Result.Failure("Failed to decompress tiled virtual texture mip tail.");
                }
            }
            else if (vtHeader.tailCompressionMethod != VirtualTextureCompressionMethod.None)
            {
                payload.Dispose();
                return Result.Failure($"Unsupported tail compression method {vtHeader.tailCompressionMethod}.");
            }
        }

        _isVirtualTexture = true;
        _texHeader = header;
        _vtHeader = vtHeader;
        _mipInfos = mipInfos;
        _tileEntries = tileEntries;
        _desc = new TextureDesc
        {
            Width = header.width,
            Height = header.height,
            MipLevels = header.mipLevels,
            Slice = header.dimension == TextureDimension.TextureCube ? 6u : Math.Max(1u, vtHeader.arraySize),
            Format = RHIUtility.FromDxgiFormat(vtHeader.dxgiFormat),
            Dimension = header.dimension,
            Usage = TextureUsage.ShaderResource,
        };
        _payload = payload;

        return Result.Success();
    }

    public bool CanRecordUploadCommands(scoped in RenderContext context)
    {
        if (!_isVirtualTexture)
        {
            return true;
        }

        var slices = Math.Max(1u, _vtHeader.arraySize);
        var tailAndBorderMips = (_desc.MipLevels > _vtHeader.standardMipCount ? _desc.MipLevels - _vtHeader.standardMipCount : 0u) + 1u;
        var estimatedSlots = slices * Math.Max(1u, tailAndBorderMips);
        return Manager.VirtualTextureStreamingManager.EnsureFreeSlotsForTail(estimatedSlots);
    }

    public Result OnRecordUploadCommands(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        if (_isVirtualTexture)
        {
            return RecordVirtualTextureUploadCommands(in context, copyCommandBuffer);
        }

        var dataSize = _payload.Size - _dataOffset - sizeof(TextureContentHeader);
        var pData = _payload.Pointer + sizeof(TextureContentHeader) + _dataOffset;

        var newHandle = ResourceUtility.CreateTexture(
            context.ResourceManager,
            context.ResourceDatabase,
            context.ResourceAllocator,
            copyCommandBuffer,
            pData,
            (nuint)dataSize,
            in _desc,
            AssetName);

        if (newHandle.IsInvalid)
        {
            return Result.Failure("Failed to create GPU texture.");
        }

        _tempHandle = newHandle;

        return Result.Success();
    }

    private Result RecordVirtualTextureUploadCommands(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        var reservedHandle = context.ResourceAllocator.CreateReservedTexture(in _desc, out _tilingInfo, AssetName);
        if (reservedHandle.IsInvalid)
        {
            return Result.Failure("Failed to create GPU reserved virtual texture.");
        }

        if (!Manager.VirtualTextureStreamingManager.TryMapPackedMipTail(reservedHandle, in _tilingInfo, _vtHeader.standardMipCount, _vtHeader.arraySize, out _packedTailSlots))
        {
            context.ResourceDatabase.ReleaseResource(reservedHandle.AsResource());
            return Result.Failure("Failed to allocate tile pool slots for packed virtual texture mip tail.");
        }

        if (_vtHeader.tailMipCount > 0 && _vtHeader.tailUncompressedSize > 0)
        {
            var pTail = _tailBuffer.IsCreated ? (void*)_tailBuffer.GetUnsafePtr() : _payload.Pointer + _vtHeader.tailDataOffset;
            var err = ResourceUtility.UploadTextureMipRange(context.ResourceManager, context.ResourceDatabase, copyCommandBuffer, reservedHandle, _vtHeader.standardMipCount, _vtHeader.tailMipCount, pTail, _vtHeader.tailUncompressedSize);
            if (err.IsFailure)
            {
                _tempHandle = reservedHandle;
                return Result.Failure($"Failed to upload virtual texture mip tail: {err}");
            }
        }

        _tempHandle = reservedHandle;
        return Result.Success();
    }

    public void OnUploadComplete(scoped in RenderContext context, ICommandBuffer commandBuffer)
    {
        if (_isVirtualTexture)
        {
            var actualHandle = context.ResourceDatabase.Replace(_actualHandle.AsResource(), _tempHandle.AsResource());
            Logger.DebugAssert(actualHandle.IsValid);

            commandBuffer.Barrier(BarrierDesc.Texture(actualHandle.AsTexture(), BarrierSync.None, BarrierSync.AllShading, BarrierAccess.Common, BarrierAccess.ShaderResource, BarrierLayout.Common, BarrierLayout.ShaderResource));

            _actualHandle = actualHandle.AsTexture();
            _tempHandle = Handle<GPUTexture>.Invalid;

            _tailBuffer.Dispose();

            _vtId = Manager.VirtualTextureStreamingManager.RegisterVirtualTexture(context.ResourceManager, _actualHandle, in _texHeader, in _vtHeader, _payload.Pointer, _mipInfos, _tileEntries, _packedTailSlots, commandBuffer, AssetName);
            _mipInfos = default;
            _tileEntries = default;
            _packedTailSlots = default;
            return;
        }

        try
        {
            var actualHandle = context.ResourceDatabase.Replace(_actualHandle.AsResource(), _tempHandle.AsResource());
            Logger.DebugAssert(actualHandle.IsValid);

            commandBuffer.Barrier(BarrierDesc.Texture(actualHandle.AsTexture(), BarrierSync.None, BarrierSync.AllShading, BarrierAccess.Common, BarrierAccess.ShaderResource, BarrierLayout.Common, BarrierLayout.ShaderResource));

            _actualHandle = actualHandle.AsTexture();
            _tempHandle = Handle<GPUTexture>.Invalid;
        }
        finally
        {
            _payload.Dispose();
        }
    }
}
