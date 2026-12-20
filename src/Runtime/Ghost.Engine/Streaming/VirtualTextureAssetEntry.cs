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

    private TextureDesc _pendingDesc;
    private TextureContentHeader _pendingTexHeader;
    private VirtualTextureHeader _pendingVtHeader;
    private AssetPayload _pendingPayload;
    private ResourceTilingInfo _pendingTilingInfo;
    private UnsafeArray<VirtualTextureMipInfo> _pendingMipInfos;
    private UnsafeArray<VirtualTextureTileEntry> _pendingTileEntries;
    private UnsafeArray<byte> _pendingTailBuffer;
    private UnsafeArray<uint> _pendingPackedTailSlots;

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

    private void DisposePendingCpuResources()
    {
        _pendingMipInfos.Dispose();
        _pendingTileEntries.Dispose();
        _pendingTailBuffer.Dispose();
        _pendingPayload.Dispose();
    }

    private void DisposePendingGpuResources()
    {
        if (_pendingPackedTailSlots.IsCreated)
        {
            var vtManager = Manager.VirtualTextureStreamingManager;
            for (var i = 0; i < _pendingPackedTailSlots.Length; i++)
            {
                vtManager.TilePool.ReleaseSlot(_pendingPackedTailSlots[i], vtManager.CurrentFrame, immediateFree: false);
            }
        }
        _pendingPackedTailSlots.Dispose();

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
        DisposePendingCpuResources();
        ResourceDatabase.ReleaseResource(_actualHandle.AsResource());
        _payload.Dispose();
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            // Only CPU buffers are released here; GPU pending resources are cleaned up on the render thread.
            DisposePendingCpuResources();

            // Re-read the header on every load so reimports never parse the new payload with stale offsets.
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

            _pendingTexHeader = texHeader;
            _pendingVtHeader = vtHeader;
            _pendingDesc = desc;
            _pendingMipInfos = mipInfos;
            _pendingTileEntries = tileEntries;
            _pendingTailBuffer = tailBuffer;
            _pendingPayload = payload;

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
        var slices = Math.Max(1u, _pendingVtHeader.arraySize);
        var tailAndBorderMips = (_pendingDesc.MipLevels > _pendingVtHeader.standardMipCount ? _pendingDesc.MipLevels - _pendingVtHeader.standardMipCount : 0u) + 1u;
        var estimatedSlots = slices * Math.Max(1u, tailAndBorderMips);
        return Manager.VirtualTextureStreamingManager.EnsureFreeSlotsForTail(estimatedSlots);
    }

    public Result OnRecordUploadCommands(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        DisposePendingGpuResources();

        var reservedHandle = context.ResourceAllocator.CreateReservedTexture(in _pendingDesc, out _pendingTilingInfo, AssetName);
        if (reservedHandle.IsInvalid)
        {
            return Result.Failure("Failed to create GPU reserved virtual texture.");
        }

        if (!Manager.VirtualTextureStreamingManager.TryMapPackedMipTail(reservedHandle, in _pendingTilingInfo, _pendingVtHeader.standardMipCount, _pendingVtHeader.arraySize, out _pendingPackedTailSlots))
        {
            context.ResourceDatabase.ReleaseResource(reservedHandle.AsResource());
            return Result.Failure("Failed to allocate tile pool slots for packed virtual texture mip tail.");
        }

        if (_pendingVtHeader.tailMipCount > 0 && _pendingVtHeader.tailUncompressedSize > 0)
        {
            var pTail = _pendingTailBuffer.IsCreated ? (void*)_pendingTailBuffer.GetUnsafePtr() : _pendingPayload.Pointer + _pendingVtHeader.tailDataOffset;
            var err = ResourceUtility.UploadTextureMipRange(context.ResourceManager, context.ResourceDatabase, copyCommandBuffer, reservedHandle, _pendingVtHeader.standardMipCount, _pendingVtHeader.tailMipCount, pTail, _pendingVtHeader.tailUncompressedSize);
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
        // Unregister the previous registration before replacing the underlying GPU resource or freeing its payload.
        if (_vtId != VirtualTextureStreamingManager.INVALID_VT_ID)
        {
            Manager.VirtualTextureStreamingManager.UnregisterVirtualTexture(_vtId);
            _vtId = VirtualTextureStreamingManager.INVALID_VT_ID;
        }

        var actualHandle = context.ResourceDatabase.Replace(_actualHandle.AsResource(), _tempHandle.AsResource());
        Logger.DebugAssert(actualHandle.IsValid);

        commandBuffer.Barrier(BarrierDesc.Texture(actualHandle.AsTexture(), BarrierSync.None, BarrierSync.AllShading, BarrierAccess.Common, BarrierAccess.ShaderResource, BarrierLayout.Common, BarrierLayout.ShaderResource));

        _payload.Dispose();
        _payload = _pendingPayload;
        _pendingPayload = default;

        _actualHandle = actualHandle.AsTexture();
        _tempHandle = Handle<GPUTexture>.Invalid;

        _pendingTailBuffer.Dispose();

        _vtId = Manager.VirtualTextureStreamingManager.RegisterVirtualTexture(context.ResourceManager, _actualHandle, in _pendingTexHeader, in _pendingVtHeader, _payload.Pointer, _pendingMipInfos, _pendingTileEntries, _pendingPackedTailSlots, commandBuffer, AssetName);
        _pendingMipInfos = default;
        _pendingTileEntries = default;
        _pendingPackedTailSlots = default;
    }
}
