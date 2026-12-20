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

    private readonly TextureDesc _desc;
    private readonly TextureContentHeader _texHeader;
    private readonly VirtualTextureHeader _vtHeader;
    private readonly bool _hasValidHeader;

    private AssetPayload _payload;
    private ResourceTilingInfo _tilingInfo;
    private UnsafeArray<VirtualTextureMipInfo> _mipInfos;
    private UnsafeArray<VirtualTextureTileEntry> _tileEntries;
    private UnsafeArray<byte> _tailBuffer;
    private UnsafeArray<uint> _packedTailSlots;
    private uint _vtId = VirtualTextureStreamingManager.INVALID_VT_ID;

    internal uint VirtualTextureId => _vtId;

    public VirtualTextureAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName, ReadOnlySpan<byte> header)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.VirtualTexture, dependencies, assetName)
    {
        if (header.Length >= sizeof(TextureContentHeader) + sizeof(VirtualTextureHeader))
        {
            var texHeader = MemoryMarshal.Read<TextureContentHeader>(header);
            var vtHeader = MemoryMarshal.Read<VirtualTextureHeader>(header[sizeof(TextureContentHeader)..]);
            if (texHeader.magic == TextureContentHeader.MAGIC && texHeader.version == TextureContentHeader.TILED_VERSION)
            {
                _texHeader = texHeader;
                _vtHeader = vtHeader;
                _hasValidHeader = true;
                _desc = new TextureDesc
                {
                    Width = texHeader.width,
                    Height = texHeader.height,
                    MipLevels = texHeader.mipLevels,
                    Slice = texHeader.dimension == TextureDimension.TextureCube ? 6u : Math.Max(1u, vtHeader.arraySize),
                    Format = RHIUtility.FromDxgiFormat(vtHeader.dxgiFormat),
                    Dimension = texHeader.dimension,
                    Usage = TextureUsage.ShaderResource,
                };

                var emptySrvDesc = EmptySrvDesc.FromTextureHeader(vtHeader.dxgiFormat, texHeader.dimension, texHeader.mipLevels, vtHeader.arraySize, useReservedRange: true);
                _actualHandle = resourceDatabase.CreateEmpty(emptySrvDesc, assetName).AsTexture();
                return;
            }
        }

        _actualHandle = resourceDatabase.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: true), assetName).AsTexture();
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
            if (!_hasValidHeader)
            {
                payload.Dispose();
                return Result.Failure($"Virtual texture '{AssetName}' is missing a valid header.");
            }

            var mipInfoBytes = (ulong)_vtHeader.standardMipCount * (ulong)sizeof(VirtualTextureMipInfo);
            var tileDirBytes = (ulong)_vtHeader.totalTileCount * (ulong)sizeof(VirtualTextureTileEntry);

            if ((long)(_vtHeader.mipInfoOffset + mipInfoBytes) > payload.Size || (long)(_vtHeader.tileDirectoryOffset + tileDirBytes) > payload.Size || (long)(_vtHeader.tailDataOffset + _vtHeader.tailCompressedSize) > payload.Size)
            {
                payload.Dispose();
                return Result.Failure("Tiled virtual texture header offsets exceed payload size.");
            }

            var mipInfos = _vtHeader.standardMipCount > 0 ? new UnsafeArray<VirtualTextureMipInfo>((int)_vtHeader.standardMipCount, AllocationHandle.Persistent) : default;
            if (mipInfos.IsCreated)
            {
                new ReadOnlySpan<byte>(payload.Pointer + _vtHeader.mipInfoOffset, (int)mipInfoBytes).CopyTo(MemoryMarshal.AsBytes(mipInfos.AsSpan()));
            }

            var tileEntries = _vtHeader.totalTileCount > 0 ? new UnsafeArray<VirtualTextureTileEntry>((int)_vtHeader.totalTileCount, AllocationHandle.Persistent) : default;
            if (tileEntries.IsCreated)
            {
                new ReadOnlySpan<byte>(payload.Pointer + _vtHeader.tileDirectoryOffset, (int)tileDirBytes).CopyTo(MemoryMarshal.AsBytes(tileEntries.AsSpan()));
            }

            if (_vtHeader.tailUncompressedSize > 0)
            {
                if (_vtHeader.tailCompressionMethod == VirtualTextureCompressionMethod.Zstd)
                {
                    _tailBuffer = new UnsafeArray<byte>((int)_vtHeader.tailUncompressedSize, AllocationHandle.Persistent);
                    var srcTail = payload.Slice((long)_vtHeader.tailDataOffset, (int)_vtHeader.tailCompressedSize);
                    if (!ZstandardDecoder.TryDecompress(srcTail, _tailBuffer.AsSpan(), out var written) || written != (int)_vtHeader.tailUncompressedSize)
                    {
                        _tailBuffer.Dispose();
                        mipInfos.Dispose();
                        tileEntries.Dispose();
                        payload.Dispose();
                        return Result.Failure("Failed to decompress tiled virtual texture mip tail.");
                    }
                }
                else if (_vtHeader.tailCompressionMethod != VirtualTextureCompressionMethod.None)
                {
                    mipInfos.Dispose();
                    tileEntries.Dispose();
                    payload.Dispose();
                    return Result.Failure($"Unsupported tail compression method {_vtHeader.tailCompressionMethod}.");
                }
            }

            _mipInfos = mipInfos;
            _tileEntries = tileEntries;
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
    }
}
