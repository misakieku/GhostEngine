using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

[StructLayout(LayoutKind.Sequential, Size = 16)]
public struct VirtualTextureGpuRecord
{
    public uint minMipOffset;      // byte offset into vtMinMipBuffer (0xFFFFFFFFu = invalid)
    public uint feedbackUav;       // bindless UAV index (INVALID for companions)
    public uint packedRegionCount; // (regionHeight << 16) | regionWidth
    public uint flags;             // standardMipCount
}

/// <summary>
/// Coordinates Sampler Feedback Streaming Virtual Texturing (SVT) with zero-allocation tile decoding and D3D12 reserved resource mapping.
/// </summary>
public sealed unsafe partial class VirtualTextureStreamingManager : IDisposable
{
    internal const uint DEFAULT_TILE_POOL_SLOTS = 4096u; // 256 MB (4096 * 64 KB)
    internal const int DEFAULT_MAX_TILES_PER_FRAME = 32; // 2 MB/frame upload budget
    internal const int DEFAULT_MAX_RESOLVES_PER_FRAME = 64;
    internal const uint RESOLVE_SCRATCH_SIZE = 128u;
    internal const int RESOLVE_WAVE_SIZE = 16;
    internal const uint FEEDBACK_STAGING_SIZE_BYTES = 512u * 1024u;
    internal const uint INVALID_VT_ID = uint.MaxValue;
    internal const uint INVALID_MIN_MIP_OFFSET = uint.MaxValue;
    private const uint INITIAL_MIN_MIP_BUFFER_BYTES = 256u * 1024u; // 256 KB initial, grows on demand
    private const int INITIAL_TOUCHED_BITMASK_WORDS = 128; // 4,096 VTs (512 bytes)
    private const int IDLE_SWEEP_PER_FRAME = 4;
    private const int MAX_BURST_TILES_PER_FRAME = 128;

    private const byte TILE_STATE_NOT_RESIDENT = 0;
    private const byte TILE_STATE_QUEUED = 1;
    private const byte TILE_STATE_RESIDENT = 2;

    private struct TileRequest
    {
        public uint vtId;
        public uint vtGeneration;
        public uint flatTileIndex;
        public uint mip;
        public uint slice;
        public uint tileX;
        public uint tileY;
        public ulong lastRequestedFrame;
        public ulong arrivalSeq;
    }

    private struct MaterialGroupNode
    {
        public int groupIndex;
        public int nextNode;
    }

    private struct TileDecodeTask
    {
        public uint vtId;
        public uint vtGeneration;
        public uint flatTileIndex;
        public uint mip;
        public uint slice;
        public uint subresource;
        public uint tileX;
        public uint tileY;
        public uint physicalSlot;
        public ulong uploadBufferOffsetBytes;
        public byte* pSrc;
        public int fileId;
        public long fileOffset;
        public int compressedSize;
        public uint bytesPerBlock;
        public VirtualTextureCompressionMethod compressionMethod;
        public UniformBlockKey uniformKey;
        public bool registerUniform;
        public bool succeeded;
    }

    private struct TileDecodeJob : IJobParallelFor
    {
        public TileDecodeTask* tasks;
        public byte* pUploadBase;
        public IAsyncPageReader? pageReader;

        public void Execute(int loopIndex, ref readonly JobExecutionContext ctx)
        {
            ref var task = ref tasks[loopIndex];
            var dstPtr = pUploadBase + task.uploadBufferOffsetBytes;
            var dstSpan = new Span<byte>(dstPtr, VirtualTextureConstants.TILE_SIZE_BYTES);

            if (pageReader != null && task.fileId >= 0)
            {
                var req = new PageReadRequest(task.fileId, task.fileOffset, task.compressionMethod == VirtualTextureCompressionMethod.None ? VirtualTextureConstants.TILE_SIZE_BYTES : task.compressedSize);
                if (task.compressionMethod == VirtualTextureCompressionMethod.None)
                {
                    var readRes = pageReader.Read(in req, dstSpan);
                    task.succeeded = readRes.IsSuccess && readRes.Value == VirtualTextureConstants.TILE_SIZE_BYTES;
                    return;
                }

                if (task.compressionMethod == VirtualTextureCompressionMethod.Zstd)
                {
                    task.succeeded = StreamingReadUtility.TryReadAndDecompressZstd(pageReader, in req, dstSpan, out var written) && written == VirtualTextureConstants.TILE_SIZE_BYTES;
                    return;
                }
            }

            if (task.compressionMethod == VirtualTextureCompressionMethod.None)
            {
                new ReadOnlySpan<byte>(task.pSrc, VirtualTextureConstants.TILE_SIZE_BYTES).CopyTo(dstSpan);
                task.succeeded = true;
                return;
            }

            if (task.compressionMethod == VirtualTextureCompressionMethod.Zstd)
            {
                var srcSpan = new ReadOnlySpan<byte>(task.pSrc, task.compressedSize);
                if (ZstandardDecoder.TryDecompress(srcSpan, dstSpan, out var written) && written == VirtualTextureConstants.TILE_SIZE_BYTES)
                {
                    task.succeeded = true;
                    return;
                }

                task.succeeded = false;
                return;
            }

            if (task.compressionMethod == VirtualTextureCompressionMethod.UniformBlock)
            {
                var blockValue = task.uniformKey.data;
                if (task.bytesPerBlock == 16u)
                {
                    var pDst = (UInt128*)dstPtr;
                    const int count = VirtualTextureConstants.TILE_SIZE_BYTES / 16;
                    for (var i = 0; i < count; i++)
                    {
                        pDst[i] = blockValue;
                    }
                    task.succeeded = true;
                    return;
                }

                if (task.bytesPerBlock == 8u)
                {
                    var block64 = (ulong)blockValue;
                    var pDst = (ulong*)dstPtr;
                    const int count = VirtualTextureConstants.TILE_SIZE_BYTES / 8;
                    for (var i = 0; i < count; i++)
                    {
                        pDst[i] = block64;
                    }
                    task.succeeded = true;
                    return;
                }
            }

            task.succeeded = false;
        }
    }

    private struct InFlightTileUpload
    {
        public uint vtId;
        public uint vtGeneration;
        public uint flatTileIndex;
        public uint mip;
        public uint slice;
        public uint tileX;
        public uint tileY;
        public uint physicalSlot;
        public bool registerUniform;
        public UniformBlockKey uniformKey;
    }

    private struct PendingTileMapping : IComparable<PendingTileMapping>
    {
        public uint vtId;
        public TileMappingUpdate update;

        public readonly int CompareTo(PendingTileMapping other)
        {
            // Unmap evicted tiles before mapping newly allocated slots.
            var nullCmp = other.update.IsNullMapping.CompareTo(update.IsNullMapping);
            return nullCmp != 0 ? nullCmp : vtId.CompareTo(other.vtId);
        }
    }

    private struct ResolvedFeedbackSpan
    {
        public uint vtId;
        public uint vtGeneration;
        public uint byteOffset;
        public uint rowPitch;
        public uint width;
        public uint height;
        public uint slice;
    }

    private struct MaterialGroupSpan
    {
        public int offset;
        public int count;
    }

    internal struct RegisteredTexture : IDisposable
    {
        public uint vtId;
        public uint generation;
        public Handle<GPUTexture> reservedTexture;
        public Handle<GPUTexture> feedbackTexture;
        public uint srvIndex;
        public uint minMipOffset;
        public uint minMipAlignedSize;
        public uint feedbackUavIndex;
        public uint groupAnchorVtId;
        public UnsafeList<uint> groupCompanions;

        public uint width;
        public uint height;
        public uint mipLevels;
        public uint arraySize;
        public uint standardMipCount;
        public uint regionWidth;
        public uint regionHeight;
        public uint tileWidthTexels;
        public uint tileHeightTexels;
        public uint bytesPerBlock;
        public uint totalTileCount;
        public ulong mipInfoOffset;
        public ulong tileDirectoryOffset;
        public int backingFileId;
        public long backingFileOffset;
        public byte* mappedBasePtr;
        public UnsafeArray<VirtualTextureMipInfo> mipInfos;
        public UnsafeArray<VirtualTextureTileEntry> tileEntries;

        public UnsafeArray<uint> packedTailSlots;
        public UnsafeArray<uint> residentSlots;
        public UnsafeArray<byte> tileStates;
        public UnsafeArray<byte> minMipCpuData;
        public bool minMipDirty;
        public bool feedbackNeedsClear;
        public bool isActive;

        public void Dispose()
        {
            groupCompanions.Dispose();
            mipInfos.Dispose();
            tileEntries.Dispose();
            packedTailSlots.Dispose();
            residentSlots.Dispose();
            tileStates.Dispose();
            minMipCpuData.Dispose();
        }
    }

    private readonly ICommandQueue _copyQueue;
    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly JobScheduler? _jobScheduler;
    private readonly IAsyncPageReader? _pageReader;
    private readonly bool _samplerFeedbackSupported;
    private readonly VirtualTextureTilePool _tilePool;

    private readonly int _maxTilesPerFrame;
    private readonly int _burstMaxTilesPerFrame;
    private readonly int _maxResolvesPerFrame;
    private readonly uint _uploadRingSlotCount;
    private readonly Handle<GPUBuffer> _uploadRingBuffer;
    private uint _uploadRingCursor;

    private struct DeferredNullMapping
    {
        public uint vtId;
        public uint vtGeneration;
        public uint flatTileIndex;
        public uint slice;
        public uint mip;
        public uint tileX;
        public uint tileY;
        public ulong readyFrame;
    }

    private UnsafeArray<Handle<GPUTexture>> _resolveScratchTextures;
    private UnsafeArray<Handle<GPUBuffer>> _readbackRingBuffers;
    private UnsafeArray<ResolvedFeedbackSpan> _readbackMetadataRing;
    private UnsafeArray<int> _readbackMetadataCounts;

    private Handle<GPUBuffer> _vtTableBuffer;
    private UnsafeArray<VirtualTextureGpuRecord> _vtTableCpu;
    private uint _vtTableCount;
    private uint _gpuVtTableCount;
    private uint _vtTableDirtyMin = uint.MaxValue;
    private uint _vtTableDirtyMax;
    private bool _vtTableDirty;
    private bool _vtTableInitialized;

    private Handle<GPUBuffer> _vtIndirectionBuffer;
    private UnsafeArray<uint> _vtIndirectionCpu;
    private uint _vtIndirectionCount;
    private uint _gpuVtIndirectionCount;
    private uint _vtIndirectionDirtyMin = uint.MaxValue;
    private uint _vtIndirectionDirtyMax;
    private bool _vtIndirectionDirty;
    private bool _vtIndirectionInitialized;

    private Handle<GPUBuffer> _minMipBuffer;
    private uint _minMipCapacityBytes;
    private uint _minMipAllocatedBytes;
    private readonly List<(uint offset, uint size)> _minMipFreeRanges = new();
    private bool _minMipGpuResizePending;
    private bool _minMipInitialized;

    private Handle<GPUBuffer> _touchedBitmaskGpuBuffer;
    private UnsafeArray<Handle<GPUBuffer>> _touchedReadbackRingBuffers;
    private UnsafeArray<byte> _zeroTouchedBitmaskBuffer;
    private int _touchedBitmaskWordCount;
    private bool _touchedBitmaskInUav;
    private UnsafeList<uint> _touchedAnchorQueue;
    private UnsafeArray<byte> _touchedAnchorQueuedMarks;

    private UnsafeList<RegisteredTexture> _textures;
    private UnsafeQueue<uint> _freeTextureIds;
    private UnsafeHashMap<uint, uint> _srvToVtId;
    private readonly Lock _groupLock = new();
    private UnsafeList<uint> _materialGroupSrvs;
    private UnsafeList<MaterialGroupSpan> _materialGroupSpans;
    private UnsafeList<MaterialGroupNode> _materialGroupNodes;
    private UnsafeHashMap<uint, int> _srvToGroupHead;
    private UnsafeHashMap<UniformBlockKey, uint> _batchUniformSlots;

    private UnsafeList<TileRequest> _tileRequests;
    private UnsafeHashMap<ulong, int> _queuedRequestIndices;
    private UnsafeArray<TileRequest> _topTileCandidates;
    private UnsafeArray<TileDecodeTask> _decodeTasks;
    private UnsafeList<InFlightTileUpload> _inFlightBatch;
    private UnsafeList<uint> _dirtyMinMipVtIds;
    private UnsafeList<uint> _pendingFeedbackClearVtIds;
    private UnsafeList<DeferredNullMapping> _deferredNullMappings;
    private UnsafeList<PendingTileMapping> _pendingMappings;
    private UnsafeList<TileMappingUpdate> _flushMappingScratch;

    private SubmissionHandle _pendingCopySubmission;
    private ulong _currentFrame;
    private ulong _requestSequence;
    private uint _reservedTailSlots;
    private ulong _reservedTailExpireFrame;
    private uint _consecutivePoolBlockedFrames;
    private uint _nextGeneration = 1u;
    private int _resolveCursor;
    private bool _disposed;

    public VirtualTextureTilePool TilePool => _tilePool;
    public uint TableBufferSrvIndex => _vtTableBuffer.IsValid ? _resourceDatabase.GetBindlessIndex(_vtTableBuffer.AsResource()) : RHIUtility.INVALID_BINDLESS_INDEX;
    public uint TableEntryCount => _gpuVtTableCount;
    public uint IndirectionBufferSrvIndex => _vtIndirectionBuffer.IsValid ? _resourceDatabase.GetBindlessIndex(_vtIndirectionBuffer.AsResource()) : RHIUtility.INVALID_BINDLESS_INDEX;
    public uint IndirectionEntryCount => _gpuVtIndirectionCount;
    public uint MinMipBufferSrvIndex => _minMipBuffer.IsValid ? _resourceDatabase.GetBindlessIndex(_minMipBuffer.AsResource()) : RHIUtility.INVALID_BINDLESS_INDEX;
    public uint TouchedBitmaskUavIndex => _touchedBitmaskGpuBuffer.IsValid ? _resourceDatabase.GetBindlessIndex(_touchedBitmaskGpuBuffer.AsResource(), BindlessAccess.UnorderedAccess) : RHIUtility.INVALID_BINDLESS_INDEX;
    public uint TouchedBitmaskWordCount => (uint)_touchedBitmaskWordCount;
    internal int PendingRequestCount => _tileRequests.Count;
    internal int InFlightBatchCount => _inFlightBatch.Count;
    public ulong CurrentFrame => _currentFrame;
    internal int ActiveMinMipBufferBytes => (int)_minMipCapacityBytes;
    internal int TouchedAnchorQueueCount => _touchedAnchorQueue.Count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VirtualTextureMipInfo GetMipInfo(in RegisteredTexture reg, uint mip)
    {
        if (reg.mipInfos.IsCreated)
        {
            return reg.mipInfos[(int)mip];
        }

        return Unsafe.ReadUnaligned<VirtualTextureMipInfo>(reg.mappedBasePtr + reg.mipInfoOffset + mip * (ulong)sizeof(VirtualTextureMipInfo));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VirtualTextureTileEntry GetTileEntry(in RegisteredTexture reg, uint flatTileIndex)
    {
        if (reg.tileEntries.IsCreated)
        {
            return reg.tileEntries[(int)flatTileIndex];
        }

        return Unsafe.ReadUnaligned<VirtualTextureTileEntry>(reg.mappedBasePtr + reg.tileDirectoryOffset + flatTileIndex * (ulong)sizeof(VirtualTextureTileEntry));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureTileStateArrays(ref RegisteredTexture reg)
    {
        if (reg.residentSlots.IsCreated || reg.totalTileCount == 0u)
        {
            return;
        }

        var residentSlots = new UnsafeArray<uint>((int)reg.totalTileCount, AllocationHandle.Persistent);
        residentSlots.AsSpan().Fill(VirtualTextureTilePool.INVALID_SLOT);
        var tileStates = new UnsafeArray<byte>((int)reg.totalTileCount, AllocationHandle.Persistent, AllocationOption.Clear);
        reg.residentSlots = residentSlots;
        reg.tileStates = tileStates;
    }

    internal bool TryGetResidentSlot(uint vtId, uint flatTileIndex, out uint physicalSlot)
    {
        if (vtId < (uint)_textures.Count)
        {
            ref var reg = ref _textures.AsSpan()[(int)vtId];
            if (reg.isActive && reg.residentSlots.IsCreated && flatTileIndex < (uint)reg.residentSlots.Length)
            {
                physicalSlot = reg.residentSlots[(int)flatTileIndex];
                return physicalSlot != VirtualTextureTilePool.INVALID_SLOT;
            }
        }

        physicalSlot = VirtualTextureTilePool.INVALID_SLOT;
        return false;
    }

    internal byte GetMinMipValue(uint vtId, uint slice, uint regionX, uint regionY)
    {
        if (vtId < (uint)_textures.Count)
        {
            ref var reg = ref _textures.AsSpan()[(int)vtId];
            if (reg.isActive && slice < reg.arraySize && regionX < reg.regionWidth && regionY < reg.regionHeight)
            {
                return reg.minMipCpuData[(int)(slice * reg.regionWidth * reg.regionHeight + regionY * reg.regionWidth + regionX)];
            }
        }

        return byte.MaxValue;
    }

    internal uint GetFeedbackUavForSrv(uint srvIndex)
    {
        if (srvIndex >= (uint)_vtIndirectionCpu.Length)
        {
            return RHIUtility.INVALID_BINDLESS_INDEX;
        }

        var vtId = _vtIndirectionCpu[(int)srvIndex];
        return vtId != INVALID_VT_ID && vtId < (uint)_vtTableCpu.Length ? _vtTableCpu[(int)vtId].feedbackUav : RHIUtility.INVALID_BINDLESS_INDEX;
    }

    internal VirtualTextureStreamingManager(IRenderDevice renderDevice, IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint frameBufferCount, uint tilePoolSlots = DEFAULT_TILE_POOL_SLOTS, int maxTilesPerFrame = DEFAULT_MAX_TILES_PER_FRAME, int maxResolvesPerFrame = DEFAULT_MAX_RESOLVES_PER_FRAME, JobScheduler? jobScheduler = null, IAsyncPageReader? pageReader = null)
    {
        _copyQueue = renderDevice.CopyQueue;
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _jobScheduler = jobScheduler;
        _pageReader = pageReader;
        _samplerFeedbackSupported = renderDevice.DeviceFeture.SupportedFeatures.HasFlag(FeatureSupport.SamplerFeedback);

        _maxTilesPerFrame = Math.Max(1, maxTilesPerFrame);
        _burstMaxTilesPerFrame = Math.Max(_maxTilesPerFrame, Math.Min(_maxTilesPerFrame * 2, MAX_BURST_TILES_PER_FRAME));
        _maxResolvesPerFrame = Math.Max(1, maxResolvesPerFrame);
        _uploadRingSlotCount = Math.Max(2u, frameBufferCount);

        _tilePool = new VirtualTextureTilePool(resourceAllocator, resourceDatabase, tilePoolSlots, _uploadRingSlotCount);

        var uploadRingBytes = _uploadRingSlotCount * (ulong)_burstMaxTilesPerFrame * VirtualTextureConstants.TILE_SIZE_BYTES;
        _uploadRingBuffer = resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = uploadRingBytes,
            Stride = 4,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        }, "VT_UploadRing");

        if (_samplerFeedbackSupported)
        {
            _resolveScratchTextures = new UnsafeArray<Handle<GPUTexture>>(RESOLVE_WAVE_SIZE, AllocationHandle.Persistent, AllocationOption.Clear);
            for (var i = 0; i < RESOLVE_WAVE_SIZE; i++)
            {
                _resolveScratchTextures[i] = resourceAllocator.CreateTexture(new TextureDesc
                {
                    Width = RESOLVE_SCRATCH_SIZE,
                    Height = RESOLVE_SCRATCH_SIZE,
                    MipLevels = 1,
                    Slice = 1,
                    Format = TextureFormat.R8_UInt,
                    Dimension = TextureDimension.Texture2D,
                    Usage = TextureUsage.None,
                }, $"VT_FeedbackResolveScratch_{i}");
            }
        }

        _readbackRingBuffers = new UnsafeArray<Handle<GPUBuffer>>((int)_uploadRingSlotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        _readbackMetadataRing = new UnsafeArray<ResolvedFeedbackSpan>((int)_uploadRingSlotCount * _maxResolvesPerFrame, AllocationHandle.Persistent, AllocationOption.Clear);
        _readbackMetadataCounts = new UnsafeArray<int>((int)_uploadRingSlotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        for (var i = 0; i < (int)_uploadRingSlotCount; i++)
        {
            _readbackRingBuffers[i] = resourceAllocator.CreateBuffer(new BufferDesc
            {
                Size = FEEDBACK_STAGING_SIZE_BYTES,
                Stride = 4,
                Usage = BufferUsage.Raw,
                HeapType = HeapType.Readback,
            }, $"VT_FeedbackReadback_{i}");
        }

        _vtTableCpu = new UnsafeArray<VirtualTextureGpuRecord>(256, AllocationHandle.Persistent, AllocationOption.Clear);
        _vtTableBuffer = CreateVtTableBuffer(_vtTableCpu.Length);

        _vtIndirectionCpu = new UnsafeArray<uint>(1024, AllocationHandle.Persistent);
        _vtIndirectionCpu.AsSpan().Fill(INVALID_VT_ID);
        _vtIndirectionBuffer = CreateVtIndirectionBuffer(_vtIndirectionCpu.Length);

        _minMipCapacityBytes = INITIAL_MIN_MIP_BUFFER_BYTES;
        _minMipBuffer = CreateMinMipBuffer(_minMipCapacityBytes);

        _touchedBitmaskWordCount = INITIAL_TOUCHED_BITMASK_WORDS;
        var touchedBytes = (ulong)_touchedBitmaskWordCount * sizeof(uint);
        _zeroTouchedBitmaskBuffer = new UnsafeArray<byte>((int)touchedBytes, AllocationHandle.Persistent, AllocationOption.Clear);
        _touchedBitmaskGpuBuffer = CreateTouchedBitmaskBuffer(touchedBytes);
        _touchedReadbackRingBuffers = new UnsafeArray<Handle<GPUBuffer>>((int)_uploadRingSlotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        for (var i = 0; i < (int)_uploadRingSlotCount; i++)
        {
            _touchedReadbackRingBuffers[i] = resourceAllocator.CreateBuffer(new BufferDesc
            {
                Size = touchedBytes,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Readback,
            }, $"VT_TouchedReadback_{i}");
        }
        _touchedAnchorQueue = new UnsafeList<uint>(256, AllocationHandle.Persistent);
        _touchedAnchorQueuedMarks = new UnsafeArray<byte>(_touchedBitmaskWordCount * 32, AllocationHandle.Persistent, AllocationOption.Clear);

        _textures = new UnsafeList<RegisteredTexture>(64, AllocationHandle.Persistent);
        _freeTextureIds = new UnsafeQueue<uint>(32, AllocationHandle.Persistent);
        _srvToVtId = new UnsafeHashMap<uint, uint>(64, AllocationHandle.Persistent);
        _materialGroupSrvs = new UnsafeList<uint>(128, AllocationHandle.Persistent);
        _materialGroupSpans = new UnsafeList<MaterialGroupSpan>(32, AllocationHandle.Persistent);
        _materialGroupNodes = new UnsafeList<MaterialGroupNode>(128, AllocationHandle.Persistent);
        _srvToGroupHead = new UnsafeHashMap<uint, int>(128, AllocationHandle.Persistent);
        _batchUniformSlots = new UnsafeHashMap<UniformBlockKey, uint>(32, AllocationHandle.Persistent);

        _tileRequests = new UnsafeList<TileRequest>(_burstMaxTilesPerFrame * 8, AllocationHandle.Persistent);
        _queuedRequestIndices = new UnsafeHashMap<ulong, int>(_burstMaxTilesPerFrame * 8, AllocationHandle.Persistent);
        _topTileCandidates = new UnsafeArray<TileRequest>(_burstMaxTilesPerFrame, AllocationHandle.Persistent, AllocationOption.Clear);
        _decodeTasks = new UnsafeArray<TileDecodeTask>(_burstMaxTilesPerFrame, AllocationHandle.Persistent, AllocationOption.Clear);
        _inFlightBatch = new UnsafeList<InFlightTileUpload>(_burstMaxTilesPerFrame, AllocationHandle.Persistent);
        _dirtyMinMipVtIds = new UnsafeList<uint>(64, AllocationHandle.Persistent);
        _pendingFeedbackClearVtIds = new UnsafeList<uint>(64, AllocationHandle.Persistent);
        _deferredNullMappings = new UnsafeList<DeferredNullMapping>(64, AllocationHandle.Persistent);
        _pendingMappings = new UnsafeList<PendingTileMapping>(_burstMaxTilesPerFrame * 2, AllocationHandle.Persistent);
        _flushMappingScratch = new UnsafeList<TileMappingUpdate>(_burstMaxTilesPerFrame * 2, AllocationHandle.Persistent);
    }

    private static UniformBlockKey ReadUniformBlockKey(in VirtualTextureTileEntry entry, uint bytesPerBlock)
    {
        fixed (byte* pBlock = entry.uniformBlock)
        {
            var data = bytesPerBlock == 16u ? *(UInt128*)pBlock : (UInt128)(*(ulong*)pBlock);
            return new UniformBlockKey(data, bytesPerBlock);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        for (var i = 0; i < _textures.Count; i++)
        {
            if (_textures.AsSpan()[i].isActive)
            {
                UnregisterVirtualTexture((uint)i);
            }
        }

        if (_resolveScratchTextures.IsCreated)
        {
            for (var i = 0; i < _resolveScratchTextures.Length; i++)
            {
                if (_resolveScratchTextures[i].IsValid)
                {
                    _resourceDatabase.ReleaseResource(_resolveScratchTextures[i].AsResource());
                }
            }
        }
        if (_uploadRingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_uploadRingBuffer.AsResource());
        }
        if (_vtTableBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_vtTableBuffer.AsResource());
        }
        if (_vtIndirectionBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_vtIndirectionBuffer.AsResource());
        }
        if (_minMipBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_minMipBuffer.AsResource());
        }
        if (_touchedBitmaskGpuBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_touchedBitmaskGpuBuffer.AsResource());
        }

        if (_readbackRingBuffers.IsCreated)
        {
            for (var i = 0; i < _readbackRingBuffers.Length; i++)
            {
                if (_readbackRingBuffers[i].IsValid)
                {
                    _resourceDatabase.ReleaseResource(_readbackRingBuffers[i].AsResource());
                }
            }
        }
        if (_touchedReadbackRingBuffers.IsCreated)
        {
            for (var i = 0; i < _touchedReadbackRingBuffers.Length; i++)
            {
                if (_touchedReadbackRingBuffers[i].IsValid)
                {
                    _resourceDatabase.ReleaseResource(_touchedReadbackRingBuffers[i].AsResource());
                }
            }
        }

        _resolveScratchTextures.Dispose();
        _readbackRingBuffers.Dispose();
        _touchedReadbackRingBuffers.Dispose();
        _zeroTouchedBitmaskBuffer.Dispose();
        _touchedAnchorQueue.Dispose();
        _touchedAnchorQueuedMarks.Dispose();
        _readbackMetadataRing.Dispose();
        _readbackMetadataCounts.Dispose();
        _vtTableCpu.Dispose();
        _vtIndirectionCpu.Dispose();
        _textures.Dispose();
        _freeTextureIds.Dispose();
        _srvToVtId.Dispose();
        _materialGroupSrvs.Dispose();
        _materialGroupSpans.Dispose();
        _materialGroupNodes.Dispose();
        _srvToGroupHead.Dispose();
        _batchUniformSlots.Dispose();
        _tileRequests.Dispose();
        _queuedRequestIndices.Dispose();
        _topTileCandidates.Dispose();
        _decodeTasks.Dispose();
        _inFlightBatch.Dispose();
        _dirtyMinMipVtIds.Dispose();
        _pendingFeedbackClearVtIds.Dispose();
        _deferredNullMappings.Dispose();
        _pendingMappings.Dispose();
        _flushMappingScratch.Dispose();

        _tilePool.Dispose();
    }
}
