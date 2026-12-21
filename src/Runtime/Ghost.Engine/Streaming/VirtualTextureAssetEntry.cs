using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

internal unsafe class VirtualTextureAssetEntry : AssetEntry, ILoadableAssetEntry, IUploadableAssetEntry
{
    private Handle<GPUTexture> _actualHandle;
    private Handle<GPUTexture> _tempHandle;

    private AssetPayload _payload;
    private uint _vtId = VirtualTextureStreamingManager.INVALID_VT_ID;

    private TextureDesc _desc;
    private TextureContentHeader _texHeader;
    private VirtualTextureHeader _vtHeader;
    private ResourceTilingInfo _tilingInfo;
    private UnsafeArray<VirtualTextureMipInfo> _mipInfos;
    private UnsafeArray<VirtualTextureTileEntry> _tileEntries;
    private UnsafeArray<byte> _tailBuffer;
    private UnsafeArray<uint> _packedTailSlots;

    internal uint VirtualTextureId => _vtId;

    public VirtualTextureAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName, ReadOnlySpan<byte> header)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.VirtualTexture, dependencies, assetName)
    {
        if (TryParseHeaders(header, out _, out var vtHeader, out _))
        {
            var emptySrvDesc = EmptySrvDesc.FromTextureHeader(vtHeader.dxgiFormat, ReadTexDimension(header), ReadMipLevels(header), vtHeader.arraySize, useReservedRange: true);
            _actualHandle = resourceDatabase.CreateEmpty(emptySrvDesc, assetName).AsTexture();
            return;
        }

        _actualHandle = resourceDatabase.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: true), assetName).AsTexture();
    }

    private static TextureDimension ReadTexDimension(ReadOnlySpan<byte> header)
    {
        return MemoryMarshal.Read<TextureContentHeader>(header).dimension;
    }

    private static uint ReadMipLevels(ReadOnlySpan<byte> header)
    {
        return MemoryMarshal.Read<TextureContentHeader>(header).mipLevels;
    }

    private static bool TryParseHeaders(ReadOnlySpan<byte> header, out TextureContentHeader texHeader, out VirtualTextureHeader vtHeader, out TextureDesc desc)
    {
        if (header.Length >= sizeof(TextureContentHeader) + sizeof(VirtualTextureHeader))
        {
            texHeader = MemoryMarshal.Read<TextureContentHeader>(header);
            vtHeader = MemoryMarshal.Read<VirtualTextureHeader>(header[sizeof(TextureContentHeader)..]);
            if (texHeader.magic == TextureContentHeader.MAGIC && texHeader.version == TextureContentHeader.TILED_VERSION)
            {
                desc = new TextureDesc
                {
                    Width = texHeader.width,
                    Height = texHeader.height,
                    MipLevels = texHeader.mipLevels,
                    Slice = texHeader.dimension == TextureDimension.TextureCube ? 6u : Math.Max(1u, vtHeader.arraySize),
                    Format = RHIUtility.FromDxgiFormat(vtHeader.dxgiFormat),
                    Dimension = texHeader.dimension,
                    Usage = TextureUsage.ShaderResource,
                };
                return true;
            }
        }

        texHeader = default;
        vtHeader = default;
        desc = default;
        return false;
    }

    private void DisposeCpuMetadata()
    {
        _mipInfos.Dispose();
        _tileEntries.Dispose();
        _tailBuffer.Dispose();
        _payload.Dispose();
    }

    private void DisposePendingGpuResources()
    {
        if (_packedTailSlots.IsCreated)
        {
            var vtManager = Manager.VirtualTextureStreamingManager;
            for (var i = 0; i < _packedTailSlots.Length; i++)
            {
                vtManager.TilePool.ReleaseSlot(_packedTailSlots[i], vtManager.CurrentFrame, immediateFree: false);
            }
        }
        _packedTailSlots.Dispose();

        if (_tempHandle.IsValid)
        {
            ResourceDatabase.ReleaseResource(_tempHandle.AsResource());
            _tempHandle = Handle<GPUTexture>.Invalid;
        }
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

        DisposePendingGpuResources();
        DisposeCpuMetadata();
        if (_actualHandle.IsValid)
        {
            ResourceDatabase.ReleaseResource(_actualHandle.AsResource());
            _actualHandle = Handle<GPUTexture>.Invalid;
        }
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            DisposeCpuMetadata();

            var header = Manager.ContentProvider.GetAssetHeader(AssetId);
            if (!TryParseHeaders(header, out var texHeader, out var vtHeader, out var desc))
            {
                payload.Dispose();
                return Result.Failure($"Virtual texture '{AssetName}' is missing a valid tiled header.");
            }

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

            UnsafeArray<byte> tailBuffer = default;
            if (vtHeader.tailUncompressedSize > 0)
            {
                if (vtHeader.tailCompressionMethod == VirtualTextureCompressionMethod.Zstd)
                {
                    tailBuffer = new UnsafeArray<byte>((int)vtHeader.tailUncompressedSize, AllocationHandle.Persistent);
                    var srcTail = payload.Slice((long)vtHeader.tailDataOffset, (int)vtHeader.tailCompressedSize);
                    if (!ZstandardDecoder.TryDecompress(srcTail, tailBuffer.AsSpan(), out var written) || written != (int)vtHeader.tailUncompressedSize)
                    {
                        tailBuffer.Dispose();
                        mipInfos.Dispose();
                        tileEntries.Dispose();
                        payload.Dispose();
                        return Result.Failure("Failed to decompress tiled virtual texture mip tail.");
                    }
                }
                else if (vtHeader.tailCompressionMethod != VirtualTextureCompressionMethod.None)
                {
                    mipInfos.Dispose();
                    tileEntries.Dispose();
                    payload.Dispose();
                    return Result.Failure($"Unsupported tail compression method {vtHeader.tailCompressionMethod}.");
                }
            }

            _texHeader = texHeader;
            _vtHeader = vtHeader;
            _desc = desc;
            _mipInfos = mipInfos;
            _tileEntries = tileEntries;
            _tailBuffer = tailBuffer;
            _payload = payload;

            return Result.Success();
        }
        catch (Exception)
        {
            payload.Dispose();
            throw;
        }
    }

    public bool CanRecordUploadCommands(scoped in RenderContext context)
    {
        var slices = Math.Max(1u, _vtHeader.arraySize);
        var tailAndBorderMips = (_desc.MipLevels > _vtHeader.standardMipCount ? _desc.MipLevels - _vtHeader.standardMipCount : 0u) + 1u;
        var estimatedSlots = slices * Math.Max(1u, tailAndBorderMips);
        return Manager.VirtualTextureStreamingManager.EnsureFreeSlotsForTail(estimatedSlots);
    }

    public Result OnRecordUploadCommands(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        DisposePendingGpuResources();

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
                DisposePendingGpuResources();
                return Result.Failure($"Failed to upload virtual texture mip tail: {err}");
            }
        }

        _tempHandle = reservedHandle;
        return Result.Success();
    }

    public void OnUploadComplete(scoped in RenderContext context, ICommandBuffer commandBuffer)
    {
        ApplyUploadedVirtualTexture(this, in context, commandBuffer, isReplace: false);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (VirtualTextureAssetEntry)stagingEntry;
        Logger.DebugAssert(commandBuffer != null);
        if (!staging._tempHandle.IsValid)
        {
            return Result.Failure($"Staging virtual texture '{AssetName}' has no uploaded texture handle.");
        }

        ApplyUploadedVirtualTexture(staging, in context, commandBuffer!, isReplace: true);
        return Result.Success();
    }

    private void ApplyUploadedVirtualTexture(VirtualTextureAssetEntry src, scoped in RenderContext context, ICommandBuffer commandBuffer, bool isReplace)
    {
        // Unregister the previous registration before replacing the underlying GPU resource or freeing its payload.
        if (_vtId != VirtualTextureStreamingManager.INVALID_VT_ID)
        {
            Manager.VirtualTextureStreamingManager.UnregisterVirtualTexture(_vtId);
            _vtId = VirtualTextureStreamingManager.INVALID_VT_ID;
        }

        var actualHandle = context.ResourceDatabase.Replace(_actualHandle.AsResource(), src._tempHandle.AsResource());
        Logger.DebugAssert(actualHandle.IsValid);

        commandBuffer.Barrier(BarrierDesc.Texture(actualHandle.AsTexture(), BarrierSync.None, BarrierSync.AllShading, BarrierAccess.Common, BarrierAccess.ShaderResource, BarrierLayout.Common, BarrierLayout.ShaderResource));

        _actualHandle = actualHandle.AsTexture();
        src._tempHandle = Handle<GPUTexture>.Invalid;

        if (isReplace)
        {
            _payload.Dispose();
            _payload = src._payload;
            src._payload = default;

            _texHeader = src._texHeader;
            _vtHeader = src._vtHeader;
            _desc = src._desc;
            _tilingInfo = src._tilingInfo;

            _mipInfos = src._mipInfos;
            src._mipInfos = default;

            _tileEntries = src._tileEntries;
            src._tileEntries = default;

            _packedTailSlots = src._packedTailSlots;
            src._packedTailSlots = default;
        }

        src._tailBuffer.Dispose();
        src._tailBuffer = default;

        _vtId = Manager.VirtualTextureStreamingManager.RegisterVirtualTexture(context.ResourceManager, _actualHandle, in _texHeader, in _vtHeader, _payload.Pointer, _mipInfos, _tileEntries, _packedTailSlots, commandBuffer, AssetName);
        _mipInfos = default;
        _tileEntries = default;
        _packedTailSlots = default;
    }
}
