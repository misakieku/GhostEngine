using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.Collections.Concurrent;
using System.Buffers;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
public sealed unsafe class VirtualTextureStreamingManager : IDisposable
{
    internal const uint DEFAULT_TILE_POOL_SLOTS = 4096u; // 256 MB (4096 * 64 KB)
    internal const int DEFAULT_MAX_TILES_PER_FRAME = 32; // 2 MB/frame upload budget
    internal const int DEFAULT_MAX_RESOLVES_PER_FRAME = 64;
    internal const uint FEEDBACK_STAGING_SIZE_BYTES = 256u * 1024u;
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
                    var rented = ArrayPool<byte>.Shared.Rent(task.compressedSize);
                    try
                    {
                        var compressedSpan = rented.AsSpan(0, task.compressedSize);
                        var readRes = pageReader.Read(in req, compressedSpan);
                        if (readRes.IsSuccess && ZstandardDecoder.TryDecompress(compressedSpan, dstSpan, out var written) && written == VirtualTextureConstants.TILE_SIZE_BYTES)
                        {
                            task.succeeded = true;
                            return;
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }

                    task.succeeded = false;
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
        public uint byteCount;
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

    private readonly Handle<GPUBuffer> _resolveStagingBuffer;
    private UnsafeArray<Handle<GPUBuffer>> _readbackRingBuffers;
    private UnsafeArray<ResolvedFeedbackSpan> _readbackMetadataRing;
    private UnsafeArray<int> _readbackMetadataCounts;
    private bool _resolveStagingInitialized;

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

        return Unsafe.ReadUnaligned<VirtualTextureMipInfo>(reg.mappedBasePtr + reg.mipInfoOffset + (ulong)mip * (ulong)sizeof(VirtualTextureMipInfo));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VirtualTextureTileEntry GetTileEntry(in RegisteredTexture reg, uint flatTileIndex)
    {
        if (reg.tileEntries.IsCreated)
        {
            return reg.tileEntries[(int)flatTileIndex];
        }

        return Unsafe.ReadUnaligned<VirtualTextureTileEntry>(reg.mappedBasePtr + reg.tileDirectoryOffset + (ulong)flatTileIndex * (ulong)sizeof(VirtualTextureTileEntry));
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

        var uploadRingBytes = (ulong)_uploadRingSlotCount * (ulong)_burstMaxTilesPerFrame * (ulong)VirtualTextureConstants.TILE_SIZE_BYTES;
        _uploadRingBuffer = resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = uploadRingBytes,
            Stride = 4,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        }, "VT_UploadRing");

        _resolveStagingBuffer = resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = FEEDBACK_STAGING_SIZE_BYTES,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        }, "VT_FeedbackResolveStaging");

        _readbackRingBuffers = new UnsafeArray<Handle<GPUBuffer>>((int)_uploadRingSlotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        _readbackMetadataRing = new UnsafeArray<ResolvedFeedbackSpan>((int)_uploadRingSlotCount * _maxResolvesPerFrame, AllocationHandle.Persistent, AllocationOption.Clear);
        _readbackMetadataCounts = new UnsafeArray<int>((int)_uploadRingSlotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        for (var i = 0; i < (int)_uploadRingSlotCount; i++)
        {
            _readbackRingBuffers[i] = resourceAllocator.CreateBuffer(new BufferDesc
            {
                Size = FEEDBACK_STAGING_SIZE_BYTES,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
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
        _pendingMappings = new UnsafeList<PendingTileMapping>(_burstMaxTilesPerFrame * 2, AllocationHandle.Persistent);
        _flushMappingScratch = new UnsafeList<TileMappingUpdate>(_burstMaxTilesPerFrame * 2, AllocationHandle.Persistent);
    }

    private Handle<GPUBuffer> CreateVtTableBuffer(int entryCount)
    {
        return _resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = (ulong)entryCount * (ulong)sizeof(VirtualTextureGpuRecord),
            Stride = (uint)sizeof(VirtualTextureGpuRecord),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        }, "VT_MetadataTable");
    }

    private Handle<GPUBuffer> CreateVtIndirectionBuffer(int entryCount)
    {
        return _resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = (ulong)entryCount * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        }, "VT_SrvIndirection");
    }

    private Handle<GPUBuffer> CreateMinMipBuffer(uint sizeBytes)
    {
        return _resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = sizeBytes,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        }, "VT_MinMipBuffer");
    }

    private Handle<GPUBuffer> CreateTouchedBitmaskBuffer(ulong sizeBytes)
    {
        return _resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = sizeBytes,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        }, "VT_TouchedBitmask_GPU");
    }

    private uint AllocateMinMipSlice(uint byteCount, out uint alignedSize)
    {
        alignedSize = Math.Max(4u, (byteCount + 3u) & ~3u);
        for (var i = 0; i < _minMipFreeRanges.Count; i++)
        {
            var range = _minMipFreeRanges[i];
            if (range.size < alignedSize)
            {
                continue;
            }

            var offset = range.offset;
            if (range.size == alignedSize)
            {
                _minMipFreeRanges.RemoveAt(i);
            }
            else
            {
                _minMipFreeRanges[i] = (range.offset + alignedSize, range.size - alignedSize);
            }
            return offset;
        }

        var start = _minMipAllocatedBytes;
        var required = start + alignedSize;
        if (required > _minMipCapacityBytes)
        {
            var newCap = _minMipCapacityBytes;
            while (newCap < required)
            {
                newCap *= 2u;
            }
            _minMipCapacityBytes = newCap;
            _minMipGpuResizePending = true;
        }

        _minMipAllocatedBytes = required;
        return start;
    }

    private void FreeMinMipSlice(uint offset, uint alignedSize)
    {
        if (offset == INVALID_MIN_MIP_OFFSET || alignedSize == 0u)
        {
            return;
        }

        var insertIdx = 0;
        while (insertIdx < _minMipFreeRanges.Count && _minMipFreeRanges[insertIdx].offset < offset)
        {
            insertIdx++;
        }

        var newOffset = offset;
        var newSize = alignedSize;
        if (insertIdx > 0 && _minMipFreeRanges[insertIdx - 1].offset + _minMipFreeRanges[insertIdx - 1].size == newOffset)
        {
            newOffset = _minMipFreeRanges[insertIdx - 1].offset;
            newSize += _minMipFreeRanges[insertIdx - 1].size;
            _minMipFreeRanges.RemoveAt(--insertIdx);
        }

        if (insertIdx < _minMipFreeRanges.Count && newOffset + newSize == _minMipFreeRanges[insertIdx].offset)
        {
            newSize += _minMipFreeRanges[insertIdx].size;
            _minMipFreeRanges.RemoveAt(insertIdx);
        }

        if (newOffset + newSize == _minMipAllocatedBytes)
        {
            _minMipAllocatedBytes = newOffset;
        }
        else
        {
            _minMipFreeRanges.Insert(insertIdx, (newOffset, newSize));
        }
    }

    internal bool TryMapPackedMipTail(Handle<GPUTexture> reservedTexture, in ResourceTilingInfo tilingInfo, uint vtStandardMipCount, uint arraySize, out UnsafeArray<uint> allocatedSlots)
    {
        // TODO: If scaling past ~8K-16K VTs or shrinking the pool below 512 MB, pack small mip tails into per-format 2D fallback atlases (sampled when minMip >= standardMipCount) to avoid 64 KB per-texture alignment waste without null-tile flashes.
        var slices = Math.Max(1u, arraySize);
        var extraDriverStandardMips = tilingInfo.StandardMipCount > vtStandardMipCount ? tilingInfo.StandardMipCount - vtStandardMipCount : 0u;
        var totalSubresourcesPerSlice = tilingInfo.StandardMipCount + tilingInfo.PackedMipCount;

        var totalTilesNeeded = tilingInfo.PackedTileCount * slices;
        for (var m = 0u; m < extraDriverStandardMips; m++)
        {
            var mip = vtStandardMipCount + m;
            var tiling = tilingInfo.SubresourceTilings[mip];
            totalTilesNeeded += tiling.WidthInTiles * tiling.HeightInTiles * slices;
        }

        if (totalTilesNeeded == 0)
        {
            allocatedSlots = default;
            return true;
        }

        allocatedSlots = new UnsafeArray<uint>((int)totalTilesNeeded, AllocationHandle.Persistent, AllocationOption.Clear);
        var updates = new UnsafeArray<TileMappingUpdate>((int)totalTilesNeeded, AllocationHandle.Persistent, AllocationOption.Clear);
        var allocated = 0u;

        try
        {
            for (var s = 0u; s < slices; s++)
            {
                // Map any borderline rectangular mips that the driver kept standard but TextureBaker put in the tail.
                for (var m = 0u; m < extraDriverStandardMips; m++)
                {
                    var mip = vtStandardMipCount + m;
                    var subresource = s * totalSubresourcesPerSlice + mip;
                    var tiling = tilingInfo.SubresourceTilings[subresource];
                    var count = tiling.WidthInTiles * tiling.HeightInTiles;
                    for (var t = 0u; t < count; t++)
                    {
                        if (!TryAllocPinned(ref allocatedSlots, ref updates, ref allocated, subresource, t % tiling.WidthInTiles, t / tiling.WidthInTiles))
                        {
                            allocatedSlots.Dispose();
                            allocatedSlots = default;
                            return false;
                        }
                    }
                }

                if (tilingInfo.PackedTileCount > 0)
                {
                    var packedSubresource = s * totalSubresourcesPerSlice + tilingInfo.StandardMipCount;
                    for (var p = 0u; p < tilingInfo.PackedTileCount; p++)
                    {
                        if (!TryAllocPinned(ref allocatedSlots, ref updates, ref allocated, packedSubresource, p, 0u))
                        {
                            allocatedSlots.Dispose();
                            allocatedSlots = default;
                            return false;
                        }
                    }
                }
            }

            FlushTileMappings();
            _copyQueue.UpdateTileMappings(reservedTexture, updates.AsSpan());
            if (_reservedTailSlots > 0u)
            {
                _reservedTailSlots = _reservedTailSlots > allocated ? _reservedTailSlots - allocated : 0u;
                if (_reservedTailSlots == 0u)
                {
                    _reservedTailExpireFrame = 0ul;
                }
            }
            return true;
        }
        finally
        {
            updates.Dispose();
        }

        bool TryAllocPinned(ref UnsafeArray<uint> slots, ref UnsafeArray<TileMappingUpdate> mappingUpdates, ref uint idx, uint subres, uint tx, uint ty)
        {
            if (!_tilePool.TryAllocateFreeSlot(VirtualTextureTilePool.INVALID_SLOT, VirtualTextureTilePool.INVALID_SLOT, _currentFrame, isPinned: true, out var slot))
            {
                if (!TryEvictOneTileToFreeSlot() || !_tilePool.TryAllocateFreeSlot(VirtualTextureTilePool.INVALID_SLOT, VirtualTextureTilePool.INVALID_SLOT, _currentFrame, isPinned: true, out slot))
                {
                    for (var k = 0u; k < idx; k++)
                    {
                        _tilePool.ReleaseSlot(slots[(int)k], _currentFrame, immediateFree: true);
                    }
                    return false;
                }
            }

            slots[(int)idx] = slot;
            _tilePool.ResolveHeapLocation(slot, out var heap, out var heapTileOffset);
            mappingUpdates[(int)idx] = new TileMappingUpdate
            {
                Subresource = subres,
                TileX = tx,
                TileY = ty,
                TileCount = 1u,
                Heap = heap,
                HeapTileOffset = heapTileOffset,
            };
            idx++;
            return true;
        }
    }

    internal uint RegisterVirtualTexture(ResourceManager resourceManager, Handle<GPUTexture> reservedTexture, in TextureContentHeader texHeader, in VirtualTextureHeader vtHeader, byte* mappedBasePtr, UnsafeArray<VirtualTextureMipInfo> mipInfos, UnsafeArray<VirtualTextureTileEntry> tileEntries, UnsafeArray<uint> packedTailSlots, ICommandBuffer graphicsCmd, string assetName, int backingFileId = PageReadRequest.INVALID_FILE_ID, long backingFileOffset = 0)
    {
        uint vtId;
        if (_freeTextureIds.TryDequeue(out vtId))
        {
        }
        else
        {
            vtId = (uint)_textures.Count;
            _textures.Add(default);
        }

        var regionW = vtHeader.standardMipCount > 0 ? (mipInfos.IsCreated ? mipInfos[0].tilesX : Unsafe.ReadUnaligned<VirtualTextureMipInfo>(mappedBasePtr + vtHeader.mipInfoOffset).tilesX) : 1u;
        var regionH = vtHeader.standardMipCount > 0 ? (mipInfos.IsCreated ? mipInfos[0].tilesY : Unsafe.ReadUnaligned<VirtualTextureMipInfo>(mappedBasePtr + vtHeader.mipInfoOffset).tilesY) : 1u;
        var arraySize = Math.Max(1u, vtHeader.arraySize);

        var minMipCpuData = new UnsafeArray<byte>((int)(regionW * regionH * arraySize), AllocationHandle.Persistent);
        minMipCpuData.AsSpan().Fill((byte)vtHeader.standardMipCount);

        var feedbackTex = Handle<GPUTexture>.Invalid;
        var feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX;
        if (_samplerFeedbackSupported)
        {
            feedbackTex = _resourceAllocator.CreateSamplerFeedbackTexture(reservedTexture, vtHeader.tileWidthInTexels, vtHeader.tileHeightInTexels, $"{assetName}_Feedback");
            if (feedbackTex.IsValid)
            {
                feedbackUav = _resourceDatabase.GetBindlessIndex(feedbackTex.AsResource(), BindlessAccess.UnorderedAccess);
            }
        }

        var srvIndex = _resourceDatabase.GetBindlessIndex(reservedTexture.AsResource());

        lock (_groupLock)
        {
            var minMipOffset = AllocateMinMipSlice((uint)minMipCpuData.Length, out var minMipAlignedSize);
            EnsureTouchedBitmaskCapacity(vtId);

            var vtGeneration = _nextGeneration++;
            _textures.AsSpan()[(int)vtId] = new RegisteredTexture
            {
                vtId = vtId,
                generation = vtGeneration,
                reservedTexture = reservedTexture,
                feedbackTexture = feedbackTex,
                srvIndex = srvIndex,
                minMipOffset = minMipOffset,
                minMipAlignedSize = minMipAlignedSize,
                feedbackUavIndex = feedbackUav,
                groupAnchorVtId = INVALID_VT_ID,
                groupCompanions = new UnsafeList<uint>(4, AllocationHandle.Persistent),
                width = texHeader.width,
                height = texHeader.height,
                mipLevels = texHeader.mipLevels,
                arraySize = arraySize,
                standardMipCount = vtHeader.standardMipCount,
                regionWidth = regionW,
                regionHeight = regionH,
                tileWidthTexels = vtHeader.tileWidthInTexels,
                tileHeightTexels = vtHeader.tileHeightInTexels,
                bytesPerBlock = vtHeader.bytesPerBlock,
                totalTileCount = vtHeader.totalTileCount,
                mipInfoOffset = vtHeader.mipInfoOffset,
                tileDirectoryOffset = vtHeader.tileDirectoryOffset,
                backingFileId = backingFileId,
                backingFileOffset = backingFileOffset,
                mappedBasePtr = mappedBasePtr,
                mipInfos = mipInfos,
                tileEntries = tileEntries,
                packedTailSlots = packedTailSlots,
                residentSlots = default,
                tileStates = default,
                minMipCpuData = minMipCpuData,
                minMipDirty = false,
                isActive = true,
            };

            MarkMinMipDirty(ref _textures.AsSpan()[(int)vtId]);

            _srvToVtId[srvIndex] = vtId;

            EnsureTableCapacity(vtId);
            _vtTableCpu[(int)vtId] = new VirtualTextureGpuRecord
            {
                minMipOffset = minMipOffset,
                feedbackUav = feedbackUav,
                packedRegionCount = (regionH << 16) | (regionW & 0xFFFFu),
                flags = vtHeader.standardMipCount,
            };
            if (vtId + 1u > _vtTableCount)
            {
                _vtTableCount = vtId + 1u;
            }
            MarkVtTableDirty(vtId);

            EnsureIndirectionCapacity(srvIndex);
            _vtIndirectionCpu[(int)srvIndex] = vtId;
            if (srvIndex + 1u > _vtIndirectionCount)
            {
                _vtIndirectionCount = srvIndex + 1u;
            }
            MarkVtIndirectionDirty(srvIndex);

            ResolvePendingMaterialGroupsForSrvLocked(srvIndex);
        }

        return vtId;
    }

    internal bool EnsureFreeSlotsForTail(uint requiredSlots)
    {
        if (_tilePool.FreeCount < requiredSlots)
        {
            _tilePool.TryEnsureFreeSlots(requiredSlots);
        }

        if (_tilePool.FreeCount >= requiredSlots)
        {
            return true;
        }

        var evictedAny = false;
        while (_tilePool.FreeCount < requiredSlots)
        {
            if (!TryEvictOneTileToFreeSlot())
            {
                break;
            }
            evictedAny = true;
        }

        if (evictedAny)
        {
            FlushTileMappings();
        }

        if (_tilePool.FreeCount < requiredSlots)
        {
            _tilePool.TryEnsureFreeSlots(requiredSlots);
        }

        if (_tilePool.FreeCount >= requiredSlots)
        {
            return true;
        }

        // Reserve tail slots across quarantine drain so per-frame tile streaming cannot immediately steal them back.
        _reservedTailSlots = Math.Max(_reservedTailSlots, requiredSlots);
        _reservedTailExpireFrame = _currentFrame + _tilePool.FrameQuarantineDepth + 4ul;

        var availableOrPending = _tilePool.FreeCount + _tilePool.QuarantinedCount;
        if (availableOrPending < requiredSlots)
        {
            var toEvict = requiredSlots - availableOrPending;
            var evictedPressure = false;
            for (var i = 0u; i < toEvict; i++)
            {
                if (!TryQuarantineEvictFinestTile(byte.MaxValue))
                {
                    break;
                }
                evictedPressure = true;
            }

            if (evictedPressure)
            {
                FlushTileMappings();
            }
        }

        return false;
    }

    internal void RegisterFeedbackGroupBySrv(ReadOnlySpan<uint> textureSrvs)
    {
        if (textureSrvs.Length < 2)
        {
            return;
        }

        Span<uint> unique = textureSrvs.Length <= 32 ? stackalloc uint[textureSrvs.Length] : new uint[textureSrvs.Length];
        var count = 0;
        for (var i = 0; i < textureSrvs.Length; i++)
        {
            var srv = textureSrvs[i];
            if (srv == 0u || srv == RHIUtility.INVALID_BINDLESS_INDEX)
            {
                continue;
            }

            var seen = false;
            for (var j = 0; j < count; j++)
            {
                if (unique[j] == srv)
                {
                    seen = true;
                    break;
                }
            }

            if (!seen)
            {
                unique[count++] = srv;
            }
        }

        if (count < 2)
        {
            return;
        }

        lock (_groupLock)
        {
            var spanOffset = _materialGroupSrvs.Count;
            for (var i = 0; i < count; i++)
            {
                _materialGroupSrvs.Add(unique[i]);
            }

            var groupIndex = _materialGroupSpans.Count;
            var groupSpan = new MaterialGroupSpan { offset = spanOffset, count = count };
            _materialGroupSpans.Add(groupSpan);
            for (var i = 0; i < count; i++)
            {
                var srv = unique[i];
                var prevHead = _srvToGroupHead.TryGetValue(srv, out var existing) ? existing : -1;
                var nodeIdx = _materialGroupNodes.Count;
                _materialGroupNodes.Add(new MaterialGroupNode { groupIndex = groupIndex, nextNode = prevHead });
                _srvToGroupHead[srv] = nodeIdx;
            }

            ResolveGroupLinksLocked(_materialGroupSrvs.AsSpan().Slice(groupSpan.offset, groupSpan.count));
        }
    }

    private void ResolvePendingMaterialGroupsForSrvLocked(uint srvIndex)
    {
        if (!_srvToGroupHead.TryGetValue(srvIndex, out var nodeIdx))
        {
            return;
        }

        var spans = _materialGroupSpans.AsSpan();
        var srvs = _materialGroupSrvs.AsSpan();
        var nodes = _materialGroupNodes.AsSpan();
        while (nodeIdx >= 0)
        {
            var node = nodes[nodeIdx];
            nodeIdx = node.nextNode;

            var group = spans[node.groupIndex];
            if (group.count < 2)
            {
                continue;
            }

            ResolveGroupLinksLocked(srvs.Slice(group.offset, group.count));
        }
    }

    private void UnregisterMaterialGroupsForSrvLocked(uint srvIndex)
    {
        if (srvIndex == 0u || srvIndex == RHIUtility.INVALID_BINDLESS_INDEX)
        {
            return;
        }

        var spans = _materialGroupSpans.AsSpan();
        var srvs = _materialGroupSrvs.AsSpan();
        for (var g = 0; g < spans.Length; g++)
        {
            ref var group = ref spans[g];
            if (group.count <= 0)
            {
                continue;
            }

            var alive = 0;
            for (var i = 0; i < group.count; i++)
            {
                ref var entrySrv = ref srvs[group.offset + i];
                if (entrySrv == srvIndex)
                {
                    entrySrv = 0u;
                }
                else if (entrySrv != 0u && entrySrv != RHIUtility.INVALID_BINDLESS_INDEX)
                {
                    alive++;
                }
            }

            if (alive < 2)
            {
                group.count = 0;
            }
        }

        if (_materialGroupSpans.Count > 1024)
        {
            var hasAnyAlive = false;
            for (var g = 0; g < spans.Length; g++)
            {
                if (spans[g].count >= 2)
                {
                    hasAnyAlive = true;
                    break;
                }
            }

            if (!hasAnyAlive)
            {
                _materialGroupSpans.Clear();
                _materialGroupSrvs.Clear();
                _materialGroupNodes.Clear();
                _srvToGroupHead.Clear();
            }
        }
    }

    private void ResolveGroupLinksLocked(ReadOnlySpan<uint> srvs)
    {
        var textures = _textures.AsSpan();

        for (var i = 0; i < srvs.Length; i++)
        {
            if (!_srvToVtId.TryGetValue(srvs[i], out var anchorVtId) || anchorVtId >= (uint)textures.Length || !textures[(int)anchorVtId].isActive)
            {
                continue;
            }

            if (textures[(int)anchorVtId].groupAnchorVtId != INVALID_VT_ID)
            {
                anchorVtId = textures[(int)anchorVtId].groupAnchorVtId;
                if (anchorVtId >= (uint)textures.Length || !textures[(int)anchorVtId].isActive)
                {
                    continue;
                }
            }

            for (var j = i + 1; j < srvs.Length; j++)
            {
                if (!_srvToVtId.TryGetValue(srvs[j], out var compVtId) || compVtId == anchorVtId || compVtId >= (uint)textures.Length)
                {
                    continue;
                }

                ref readonly var comp = ref textures[(int)compVtId];
                if (!comp.isActive || comp.groupAnchorVtId != INVALID_VT_ID || comp.groupCompanions.Count > 0)
                {
                    continue;
                }

                SetFeedbackGroupAnchor(compVtId, anchorVtId);
            }
        }
    }

    internal void SetFeedbackGroupAnchor(uint companionVtId, uint anchorVtId)
    {
        if (companionVtId == anchorVtId || companionVtId >= (uint)_textures.Count || anchorVtId >= (uint)_textures.Count)
        {
            return;
        }

        var textures = _textures.AsSpan();
        ref var companion = ref textures[(int)companionVtId];
        ref var anchor = ref textures[(int)anchorVtId];
        if (!companion.isActive || !anchor.isActive)
        {
            return;
        }

        if (companion.width != anchor.width || companion.height != anchor.height || companion.tileWidthTexels != anchor.tileWidthTexels || companion.tileHeightTexels != anchor.tileHeightTexels || companion.arraySize != anchor.arraySize)
        {
            return;
        }

        if (companion.groupAnchorVtId != INVALID_VT_ID && companion.groupAnchorVtId != anchorVtId && companion.groupAnchorVtId < (uint)textures.Length)
        {
            RemoveFromList(ref textures[(int)companion.groupAnchorVtId].groupCompanions, companionVtId);
        }

        companion.groupAnchorVtId = anchorVtId;
        if (!ContainsValue(ref anchor.groupCompanions, companionVtId))
        {
            anchor.groupCompanions.Add(companionVtId);
        }

        // Suppress redundant UAV feedback writes for the companion while keeping its own MinMip clamp.
        if (companionVtId < (uint)_vtTableCpu.Length)
        {
            _vtTableCpu[(int)companionVtId].feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX;
            MarkVtTableDirty(companionVtId);
        }
    }

    private static bool ContainsValue(ref UnsafeList<uint> list, uint value)
    {
        var span = list.AsSpan();
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == value)
            {
                return true;
            }
        }
        return false;
    }

    private static void RemoveFromList(ref UnsafeList<uint> list, uint value)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] == value)
            {
                list.RemoveAtSwapBack(i);
            }
        }
    }

    internal void UnregisterVirtualTexture(uint vtId)
    {
        lock (_groupLock)
        {
            if (vtId >= (uint)_textures.Count)
            {
                return;
            }

            var textures = _textures.AsSpan();
            ref var reg = ref textures[(int)vtId];
            if (!reg.isActive)
            {
                return;
            }

            reg.isActive = false;

            if (reg.groupAnchorVtId != INVALID_VT_ID && reg.groupAnchorVtId < (uint)textures.Length)
            {
                RemoveFromList(ref textures[(int)reg.groupAnchorVtId].groupCompanions, vtId);
            }

            for (var i = 0; i < reg.groupCompanions.Count; i++)
            {
                var compId = reg.groupCompanions[i];
                if (compId < (uint)textures.Length)
                {
                    ref var comp = ref textures[(int)compId];
                    if (comp.isActive)
                    {
                        comp.groupAnchorVtId = INVALID_VT_ID;
                        if (compId < (uint)_vtTableCpu.Length)
                        {
                            _vtTableCpu[(int)compId].feedbackUav = comp.feedbackUavIndex;
                            MarkVtTableDirty(compId);
                        }
                    }
                }
            }

            for (var i = 0; i < reg.residentSlots.Length; i++)
            {
                var slot = reg.residentSlots[i];
                if (slot != VirtualTextureTilePool.INVALID_SLOT)
                {
                    _tilePool.ReleaseSlot(slot, _currentFrame, immediateFree: false);
                    reg.residentSlots[i] = VirtualTextureTilePool.INVALID_SLOT;
                }
            }

            for (var i = 0; i < reg.packedTailSlots.Length; i++)
            {
                _tilePool.ReleaseSlot(reg.packedTailSlots[i], _currentFrame, immediateFree: false);
            }

            _srvToVtId.Remove(reg.srvIndex);
            UnregisterMaterialGroupsForSrvLocked(reg.srvIndex);
            if (vtId < (uint)_vtTableCpu.Length)
            {
                _vtTableCpu[(int)vtId] = new VirtualTextureGpuRecord { minMipOffset = INVALID_MIN_MIP_OFFSET, feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX };
                MarkVtTableDirty(vtId);
            }
            if (reg.srvIndex < (uint)_vtIndirectionCpu.Length)
            {
                _vtIndirectionCpu[(int)reg.srvIndex] = INVALID_VT_ID;
                MarkVtIndirectionDirty(reg.srvIndex);
            }

            FreeMinMipSlice(reg.minMipOffset, reg.minMipAlignedSize);

            for (var i = _tileRequests.Count - 1; i >= 0; i--)
            {
                var req = _tileRequests[i];
                if (req.vtId == vtId && req.vtGeneration == reg.generation)
                {
                    RemoveTileRequestAt(i);
                }
            }

            while (_vtTableCount > 0 && _vtTableCpu[(int)(_vtTableCount - 1u)].minMipOffset == INVALID_MIN_MIP_OFFSET)
            {
                _vtTableCount--;
            }

            while (_vtIndirectionCount > 0 && _vtIndirectionCpu[(int)(_vtIndirectionCount - 1u)] == INVALID_VT_ID)
            {
                _vtIndirectionCount--;
            }

            if (reg.feedbackTexture.IsValid)
            {
                _resourceDatabase.ReleaseResource(reg.feedbackTexture.AsResource());
            }

            reg.Dispose();
            reg = default;
            _freeTextureIds.Enqueue(vtId);
        }
    }

    internal void ProcessResolvedFeedback(uint vtId, ReadOnlySpan<byte> minMipFeedback)
    {
        if (vtId >= (uint)_textures.Count)
        {
            return;
        }

        ProcessResolvedFeedback(vtId, _textures.AsSpan()[(int)vtId].generation, minMipFeedback);
    }

    internal void ProcessResolvedFeedback(uint vtId, uint vtGeneration, ReadOnlySpan<byte> minMipFeedback)
    {
        if (vtId >= (uint)_textures.Count)
        {
            return;
        }

        var textures = _textures.AsSpan();
        ref var reg = ref textures[(int)vtId];
        if (!reg.isActive || reg.generation != vtGeneration || reg.standardMipCount == 0u)
        {
            return;
        }

        var regionsPerSlice = reg.regionWidth * reg.regionHeight;
        var expectedBytes = regionsPerSlice * reg.arraySize;
        if ((uint)minMipFeedback.Length < expectedBytes)
        {
            return;
        }

        var thresholdByte = (byte)Math.Min(reg.standardMipCount, 255u);
        var thresholdVec = Vector128.Create(thresholdByte);

        for (var slice = 0u; slice < reg.arraySize; slice++)
        {
            var sliceOffset = slice * regionsPerSlice;
            var sliceSpan = minMipFeedback.Slice((int)sliceOffset, (int)regionsPerSlice);
            ProcessSliceFeedbackInternal(textures, ref reg, slice, sliceSpan, thresholdByte, thresholdVec);
        }
    }

    internal void ProcessResolvedFeedbackSlice(uint vtId, uint vtGeneration, uint slice, ReadOnlySpan<byte> sliceFeedback)
    {
        if (vtId >= (uint)_textures.Count)
        {
            return;
        }

        var textures = _textures.AsSpan();
        ref var reg = ref textures[(int)vtId];
        if (!reg.isActive || reg.generation != vtGeneration || reg.standardMipCount == 0u || slice >= reg.arraySize)
        {
            return;
        }

        var regionsPerSlice = reg.regionWidth * reg.regionHeight;
        if ((uint)sliceFeedback.Length < regionsPerSlice)
        {
            return;
        }

        var thresholdByte = (byte)Math.Min(reg.standardMipCount, 255u);
        var thresholdVec = Vector128.Create(thresholdByte);
        ProcessSliceFeedbackInternal(textures, ref reg, slice, sliceFeedback[..(int)regionsPerSlice], thresholdByte, thresholdVec);
    }

    private void ProcessSliceFeedbackInternal(Span<RegisteredTexture> textures, ref RegisteredTexture reg, uint slice, ReadOnlySpan<byte> sliceSpan, byte thresholdByte, Vector128<byte> thresholdVec)
    {
        if (!ContainsByteLessThan(sliceSpan, thresholdByte, thresholdVec))
        {
            return;
        }

        for (var ry = 0u; ry < reg.regionHeight; ry++)
        {
            var rowOffset = (int)(ry * reg.regionWidth);
            for (var rx = 0u; rx < reg.regionWidth; rx++)
            {
                var desiredMip = sliceSpan[rowOffset + (int)rx];
                if (desiredMip >= reg.standardMipCount)
                {
                    continue;
                }

                RequestRegionAndCompanions(textures, ref reg, slice, rx, ry, desiredMip);
            }
        }
    }

    private static bool ContainsByteLessThan(ReadOnlySpan<byte> data, byte threshold, Vector128<byte> thresholdVec)
    {
        var i = 0;
        var len = data.Length;
        if (Vector128.IsHardwareAccelerated && len >= Vector128<byte>.Count)
        {
            ref var baseRef = ref MemoryMarshal.GetReference(data);
            var end = len - Vector128<byte>.Count;
            for (; i <= end; i += Vector128<byte>.Count)
            {
                var v = Vector128.LoadUnsafe(ref baseRef, (nuint)i);
                if (Vector128.LessThanAny(v, thresholdVec))
                {
                    return true;
                }
            }
        }

        for (; i < len; i++)
        {
            if (data[i] < threshold)
            {
                return true;
            }
        }

        return false;
    }

    private void RequestRegionAndCompanions(Span<RegisteredTexture> textures, ref RegisteredTexture reg, uint slice, uint rx, uint ry, uint desiredMip)
    {
        RequestRegionMips(ref reg, slice, rx, ry, desiredMip);

        for (var i = 0; i < reg.groupCompanions.Count; i++)
        {
            var compId = reg.groupCompanions[i];
            if (compId >= (uint)textures.Length)
            {
                continue;
            }

            ref var comp = ref textures[(int)compId];
            if (!comp.isActive || comp.standardMipCount == 0u || slice >= comp.arraySize || desiredMip >= comp.standardMipCount)
            {
                continue;
            }

            var compRx = comp.regionWidth > 0u ? Math.Min(comp.regionWidth - 1u, (uint)(((ulong)rx * comp.regionWidth) / Math.Max(1u, reg.regionWidth))) : 0u;
            var compRy = comp.regionHeight > 0u ? Math.Min(comp.regionHeight - 1u, (uint)(((ulong)ry * comp.regionHeight) / Math.Max(1u, reg.regionHeight))) : 0u;
            RequestRegionMips(ref comp, slice, compRx, compRy, desiredMip);
        }
    }

    private void RequestRegionMips(ref RegisteredTexture reg, uint slice, uint rx, uint ry, uint desiredMip)
    {
        EnsureTileStateArrays(ref reg);
        if (!reg.tileStates.IsCreated)
        {
            return;
        }

        for (var m = desiredMip; m < reg.standardMipCount; m++)
        {
            var mipInfo = GetMipInfo(in reg, m);
            var tx = Math.Min(rx >> (int)m, mipInfo.tilesX - 1u);
            var ty = Math.Min(ry >> (int)m, mipInfo.tilesY - 1u);
            var flatTileIndex = mipInfo.firstTileIndex + slice * (mipInfo.tilesX * mipInfo.tilesY) + ty * mipInfo.tilesX + tx;

            var state = reg.tileStates[(int)flatTileIndex];
            if (state == TILE_STATE_RESIDENT)
            {
                var slot = reg.residentSlots[(int)flatTileIndex];
                if (slot < _tilePool.SlotCount)
                {
                    _tilePool.TouchSlot(slot, _currentFrame);
                }
                continue;
            }

            var key = ((ulong)reg.vtId << 32) | flatTileIndex;
            if (state == TILE_STATE_QUEUED)
            {
                if (_queuedRequestIndices.TryGetValue(key, out var existingIdx))
                {
                    _tileRequests.AsSpan()[existingIdx].lastRequestedFrame = _currentFrame;
                }
                continue;
            }

            if (state == TILE_STATE_NOT_RESIDENT)
            {
                var index = _tileRequests.Count;
                reg.tileStates[(int)flatTileIndex] = TILE_STATE_QUEUED;
                _tileRequests.Add(new TileRequest
                {
                    vtId = reg.vtId,
                    vtGeneration = reg.generation,
                    flatTileIndex = flatTileIndex,
                    mip = m,
                    slice = slice,
                    tileX = tx,
                    tileY = ty,
                    lastRequestedFrame = _currentFrame,
                    arrivalSeq = ++_requestSequence,
                });
                _queuedRequestIndices[key] = index;
            }
        }
    }

    internal void Update(scoped in RenderContext context, ICommandBuffer preludeCmd)
    {
        _currentFrame++;
        _tilePool.AdvanceFrame(_currentFrame);

        if (_reservedTailSlots > 0u && _currentFrame > _reservedTailExpireFrame)
        {
            _reservedTailSlots = 0u;
            _reservedTailExpireFrame = 0ul;
        }

        if (_pendingCopySubmission.IsValid && context.FrameScheduler.IsComplete(_pendingCopySubmission))
        {
            FinalizeInFlightBatch();
            _pendingCopySubmission = default;
        }

        // Read back resolved feedback and touched VT bitmask from Frame N - RingDepth without stalling.
        if (_currentFrame > _uploadRingSlotCount && _readbackRingBuffers.Length > 0)
        {
            var readbackSlot = context.FrameIndex % _readbackRingBuffers.Length;
            if (_touchedReadbackRingBuffers.IsCreated && readbackSlot < _touchedReadbackRingBuffers.Length)
            {
                var touchedReadback = _touchedReadbackRingBuffers[readbackSlot];
                var pTouched = (uint*)context.ResourceDatabase.MapResource(touchedReadback.AsResource(), 0, null);
                if (pTouched != null)
                {
                    ApplyTouchedBitmask(new ReadOnlySpan<uint>(pTouched, _touchedBitmaskWordCount));
                    context.ResourceDatabase.UnmapResource(touchedReadback.AsResource(), 0, null);
                }
            }

            var metaCount = _readbackMetadataCounts[readbackSlot];
            if (metaCount > 0)
            {
                var readbackBuf = _readbackRingBuffers[readbackSlot];
                var pReadback = (byte*)context.ResourceDatabase.MapResource(readbackBuf.AsResource(), 0, null);
                if (pReadback != null)
                {
                    var ringBaseIdx = readbackSlot * _maxResolvesPerFrame;
                    for (var i = 0; i < metaCount; i++)
                    {
                        var s = _readbackMetadataRing[ringBaseIdx + i];
                        ProcessResolvedFeedbackSlice(s.vtId, s.vtGeneration, s.slice, new ReadOnlySpan<byte>(pReadback + s.byteOffset, (int)s.byteCount));
                    }
                    context.ResourceDatabase.UnmapResource(readbackBuf.AsResource(), 0, null);
                }
                _readbackMetadataCounts[readbackSlot] = 0;
            }
        }

        // Schedule new streaming tile batch if CopyQueue has no active VT batch in flight.
        if (!_pendingCopySubmission.IsValid && _tileRequests.Count > 0)
        {
            ScheduleTileUploadBatch(context);
        }

        // Flush any dirty MinMip slices, metadata tables, and clear VT_TouchedBitmask for the upcoming frame.
        FlushDirtyMinMipBuffer(context.ResourceManager, preludeCmd);
        FlushVtMetadataTable(context.ResourceManager, preludeCmd);
        FlushVtIndirectionTable(context.ResourceManager, preludeCmd);
        ClearTouchedBitmaskForFrame(context.ResourceManager, preludeCmd);
    }

    private void FinalizeInFlightBatch()
    {
        var textures = _textures.AsSpan();
        for (var i = 0; i < _inFlightBatch.Count; i++)
        {
            ref readonly var item = ref _inFlightBatch[i];
            if (item.vtId >= (uint)textures.Length)
            {
                _tilePool.ReleaseSlot(item.physicalSlot, _currentFrame, immediateFree: false);
                continue;
            }

            ref var reg = ref textures[(int)item.vtId];
            if (!reg.isActive || reg.generation != item.vtGeneration)
            {
                _tilePool.ReleaseSlot(item.physicalSlot, _currentFrame, immediateFree: false);
                continue;
            }

            if (item.registerUniform)
            {
                _tilePool.RegisterUniformSlot(item.physicalSlot, item.uniformKey, _currentFrame);
            }
            else if (item.uniformKey.bytesPerBlock != 0u)
            {
                ref var slotInfo = ref _tilePool.GetSlotInfo(item.physicalSlot);
                slotInfo.refCount++;
                slotInfo.lastUsedFrame = _currentFrame;
            }
            else
            {
                _tilePool.MarkSlotResident(item.physicalSlot, _currentFrame);
            }

            EnsureTileStateArrays(ref reg);
            reg.residentSlots[(int)item.flatTileIndex] = item.physicalSlot;
            reg.tileStates[(int)item.flatTileIndex] = TILE_STATE_RESIDENT;
            UpdateMinMipRegionForTile(ref reg, item.slice, item.mip, item.tileX, item.tileY);
            MarkMinMipDirty(ref reg);
        }

        _inFlightBatch.Clear();
    }

    private void ScheduleTileUploadBatch(scoped in RenderContext context)
    {
        var selectedCount = SelectTopTileRequests();
        if (selectedCount == 0)
        {
            return;
        }

        var textures = _textures.AsSpan();
        var decodeCount = 0;
        var blockedByPool = false;
        var blockedMip = 0u;
        var currentUploadSlot = _uploadRingCursor % _uploadRingSlotCount;
        var ringBaseOffsetBytes = (ulong)currentUploadSlot * (ulong)_burstMaxTilesPerFrame * (ulong)VirtualTextureConstants.TILE_SIZE_BYTES;

        _pendingMappings.Clear();
        _batchUniformSlots.Clear();

        for (var i = 0; i < selectedCount && decodeCount < _burstMaxTilesPerFrame; i++)
        {
            var req = _topTileCandidates[i];
            var reqKey = ((ulong)req.vtId << 32) | req.flatTileIndex;
            RemoveTileRequestByKey(reqKey);

            if (req.vtId >= (uint)textures.Length)
            {
                continue;
            }

            ref var reg = ref textures[(int)req.vtId];
            if (!reg.isActive || reg.generation != req.vtGeneration || !reg.tileStates.IsCreated || reg.tileStates[(int)req.flatTileIndex] != TILE_STATE_QUEUED)
            {
                continue;
            }

            var tileEntry = GetTileEntry(in reg, req.flatTileIndex);

            if (tileEntry.compressionMethod == VirtualTextureCompressionMethod.UniformBlock)
            {
                var uniformKey = ReadUniformBlockKey(in tileEntry, reg.bytesPerBlock);
                if (_tilePool.TryAcquireExistingUniformSlot(uniformKey, _currentFrame, out var existingSlot))
                {
                    // Zero-upload instant map to the already-resident shared 64 KB uniform tile.
                    QueueTileMapping(ref reg, req.slice, req.mip, req.tileX, req.tileY, existingSlot, isNullMapping: false);
                    reg.residentSlots[(int)req.flatTileIndex] = existingSlot;
                    reg.tileStates[(int)req.flatTileIndex] = TILE_STATE_RESIDENT;
                    UpdateMinMipRegionForTile(ref reg, req.slice, req.mip, req.tileX, req.tileY);
                    MarkMinMipDirty(ref reg);
                    continue;
                }

                if (_batchUniformSlots.TryGetValue(uniformKey, out var pendingUniformSlot))
                {
                    QueueTileMapping(ref reg, req.slice, req.mip, req.tileX, req.tileY, pendingUniformSlot, isNullMapping: false);
                    _inFlightBatch.Add(new InFlightTileUpload
                    {
                        vtId = req.vtId,
                        vtGeneration = req.vtGeneration,
                        flatTileIndex = req.flatTileIndex,
                        mip = req.mip,
                        slice = req.slice,
                        tileX = req.tileX,
                        tileY = req.tileY,
                        physicalSlot = pendingUniformSlot,
                        registerUniform = false,
                        uniformKey = uniformKey,
                    });
                    continue;
                }

                if (!TryAllocateOrEvictTileSlot(req.vtId, req.flatTileIndex, (byte)req.mip, out var newUniformSlot))
                {
                    reg.tileStates[(int)req.flatTileIndex] = TILE_STATE_NOT_RESIDENT;
                    blockedByPool = true;
                    blockedMip = req.mip;
                    break;
                }

                _batchUniformSlots[uniformKey] = newUniformSlot;
                QueueTileMapping(ref reg, req.slice, req.mip, req.tileX, req.tileY, newUniformSlot, isNullMapping: false);
                _decodeTasks[decodeCount] = new TileDecodeTask
                {
                    vtId = req.vtId,
                    vtGeneration = req.vtGeneration,
                    flatTileIndex = req.flatTileIndex,
                    mip = req.mip,
                    slice = req.slice,
                    subresource = req.slice * reg.mipLevels + req.mip,
                    tileX = req.tileX,
                    tileY = req.tileY,
                    physicalSlot = newUniformSlot,
                    uploadBufferOffsetBytes = ringBaseOffsetBytes + (ulong)decodeCount * (ulong)VirtualTextureConstants.TILE_SIZE_BYTES,
                    bytesPerBlock = reg.bytesPerBlock,
                    compressionMethod = VirtualTextureCompressionMethod.UniformBlock,
                    uniformKey = uniformKey,
                    registerUniform = true,
                };
                decodeCount++;
                continue;
            }

            if (reg.mappedBasePtr == null && (reg.backingFileId < 0 || _pageReader == null))
            {
                reg.tileStates[(int)req.flatTileIndex] = TILE_STATE_NOT_RESIDENT;
                continue;
            }

            if (!TryAllocateOrEvictTileSlot(req.vtId, req.flatTileIndex, (byte)req.mip, out var physicalSlot))
            {
                reg.tileStates[(int)req.flatTileIndex] = TILE_STATE_NOT_RESIDENT;
                blockedByPool = true;
                blockedMip = req.mip;
                break;
            }

            QueueTileMapping(ref reg, req.slice, req.mip, req.tileX, req.tileY, physicalSlot, isNullMapping: false);
            _decodeTasks[decodeCount] = new TileDecodeTask
            {
                vtId = req.vtId,
                vtGeneration = req.vtGeneration,
                flatTileIndex = req.flatTileIndex,
                mip = req.mip,
                slice = req.slice,
                subresource = req.slice * reg.mipLevels + req.mip,
                tileX = req.tileX,
                tileY = req.tileY,
                physicalSlot = physicalSlot,
                uploadBufferOffsetBytes = ringBaseOffsetBytes + (ulong)decodeCount * (ulong)VirtualTextureConstants.TILE_SIZE_BYTES,
                pSrc = reg.mappedBasePtr != null ? reg.mappedBasePtr + tileEntry.dataOffset : null,
                fileId = reg.backingFileId,
                fileOffset = reg.backingFileOffset + (long)tileEntry.dataOffset,
                compressedSize = (int)tileEntry.compressedSize,
                bytesPerBlock = reg.bytesPerBlock,
                compressionMethod = tileEntry.compressionMethod,
                registerUniform = false,
            };
            decodeCount++;
        }

        if (blockedByPool)
        {
            _consecutivePoolBlockedFrames++;
            if (_consecutivePoolBlockedFrames >= _tilePool.FrameQuarantineDepth && _reservedTailSlots == 0u && _tilePool.QuarantinedCount < (uint)_maxTilesPerFrame)
            {
                TryQuarantineEvictFinestTile((byte)blockedMip, allowSameMipOldest: blockedMip == 0u);
            }
        }
        else
        {
            _consecutivePoolBlockedFrames = 0u;
        }

        // Apply all pending tile mappings (evictions + new mappings) on CopyQueue before CopyTiles runs.
        FlushTileMappings();

        if (decodeCount == 0)
        {
            return;
        }

        var pUploadRing = (byte*)_resourceDatabase.MapResource(_uploadRingBuffer.AsResource(), 0, null);
        if (pUploadRing == null)
        {
            return;
        }

        var pTasks = (TileDecodeTask*)_decodeTasks.GetUnsafePtr();
        var decodeJob = new TileDecodeJob { tasks = pTasks, pUploadBase = pUploadRing, pageReader = _pageReader };
        if (decodeCount > 1 && _jobScheduler != null)
        {
            var handle = _jobScheduler.ScheduleParallelFor(ref decodeJob, decodeCount, 1, JobPriority.High);
            _jobScheduler.Wait(handle);
        }
        else
        {
            JobExecutionContext execCtx = default;
            for (var i = 0; i < decodeCount; i++)
            {
                decodeJob.Execute(i, in execCtx);
            }
        }

        _resourceDatabase.UnmapResource(_uploadRingBuffer.AsResource(), 0, null);

        var copyCmd = context.FrameScheduler.GetPooledCommandBuffer(CommandBufferType.Copy);
        copyCmd.Begin(context.CopyCommandAllocator);
        var recordedCopies = 0;

        for (var i = 0; i < decodeCount; i++)
        {
            ref readonly var task = ref pTasks[i];
            if (task.vtId >= (uint)textures.Length || !task.succeeded || !textures[(int)task.vtId].isActive || textures[(int)task.vtId].generation != task.vtGeneration)
            {
                if (task.vtId < (uint)textures.Length && textures[(int)task.vtId].isActive && textures[(int)task.vtId].generation == task.vtGeneration && textures[(int)task.vtId].tileStates.IsCreated && task.flatTileIndex < (uint)textures[(int)task.vtId].tileStates.Length)
                {
                    textures[(int)task.vtId].tileStates[(int)task.flatTileIndex] = TILE_STATE_NOT_RESIDENT;
                }
                _tilePool.ReleaseSlot(task.physicalSlot, _currentFrame, immediateFree: false);
                continue;
            }

            copyCmd.CopyTiles(textures[(int)task.vtId].reservedTexture, task.subresource, task.tileX, task.tileY, 1u, 1u, _uploadRingBuffer, task.uploadBufferOffsetBytes);
            recordedCopies++;

            _inFlightBatch.Add(new InFlightTileUpload
            {
                vtId = task.vtId,
                vtGeneration = task.vtGeneration,
                flatTileIndex = task.flatTileIndex,
                mip = task.mip,
                slice = task.slice,
                tileX = task.tileX,
                tileY = task.tileY,
                physicalSlot = task.physicalSlot,
                registerUniform = task.registerUniform,
                uniformKey = task.uniformKey,
            });
        }

        if (copyCmd.End().IsFailure || recordedCopies == 0)
        {
            return;
        }

        _pendingCopySubmission = context.FrameScheduler.Submit(copyCmd);
        _uploadRingCursor++;
    }

    private void RemoveTileRequestByKey(ulong key)
    {
        if (!_queuedRequestIndices.TryGetValue(key, out var index))
        {
            return;
        }

        RemoveTileRequestAt(index);
    }

    private void RemoveTileRequestAt(int index)
    {
        var reqSpan = _tileRequests.AsSpan();
        var removedKey = ((ulong)reqSpan[index].vtId << 32) | reqSpan[index].flatTileIndex;
        var lastIndex = _tileRequests.Count - 1;
        if (index != lastIndex)
        {
            var moved = reqSpan[lastIndex];
            reqSpan[index] = moved;
            var movedKey = ((ulong)moved.vtId << 32) | moved.flatTileIndex;
            _queuedRequestIndices[movedKey] = index;
        }

        _tileRequests.RemoveAt(lastIndex);
        _queuedRequestIndices.Remove(removedKey);
    }

    private int SelectTopTileRequests()
    {
        var count = _tileRequests.Count;
        if (count == 0)
        {
            return 0;
        }

        // Adaptive burst budget when backlog is large so fast camera turns converge quickly without bursting tiny queues.
        var budget = count >= Math.Max(16, _maxTilesPerFrame * 4) ? _burstMaxTilesPerFrame : _maxTilesPerFrame;
        var selectedCount = Math.Min(count, budget);
        var requests = _tileRequests.AsSpan();
        for (var i = 0; i < selectedCount; i++)
        {
            _topTileCandidates[i] = requests[i];
        }

        if (count > selectedCount)
        {
            for (var i = (selectedCount >> 1) - 1; i >= 0; i--)
            {
                SiftDownTileMinHeap(i, selectedCount);
            }

            for (var i = selectedCount; i < count; i++)
            {
                ref readonly var candidate = ref requests[i];
                if (HasHigherTilePriority(in candidate, in _topTileCandidates[0]))
                {
                    _topTileCandidates[0] = candidate;
                    SiftDownTileMinHeap(0, selectedCount);
                }
            }
        }

        // Order top candidates highest-priority-first using insertion sort over the bounded batch (<= 128 items).
        for (var i = 1; i < selectedCount; i++)
        {
            var key = _topTileCandidates[i];
            var j = i - 1;
            while (j >= 0 && HasHigherTilePriority(in key, in _topTileCandidates[j]))
            {
                _topTileCandidates[j + 1] = _topTileCandidates[j];
                j--;
            }
            _topTileCandidates[j + 1] = key;
        }

        return selectedCount;
    }

    private void SiftDownTileMinHeap(int root, int heapSize)
    {
        while (true)
        {
            var left = (root << 1) + 1;
            if (left >= heapSize)
            {
                break;
            }

            var smallest = left;
            var right = left + 1;
            if (right < heapSize && HasHigherTilePriority(in _topTileCandidates[smallest], in _topTileCandidates[right]))
            {
                smallest = right;
            }

            if (!HasHigherTilePriority(in _topTileCandidates[root], in _topTileCandidates[smallest]))
            {
                break;
            }

            (_topTileCandidates[root], _topTileCandidates[smallest]) = (_topTileCandidates[smallest], _topTileCandidates[root]);
            root = smallest;
        }
    }

    private static bool HasHigherTilePriority(in TileRequest a, in TileRequest b)
    {
        if (a.lastRequestedFrame != b.lastRequestedFrame)
        {
            return a.lastRequestedFrame > b.lastRequestedFrame;
        }

        if (a.mip != b.mip)
        {
            return a.mip > b.mip;
        }

        if (a.vtId != b.vtId)
        {
            return a.vtId < b.vtId;
        }

        if (a.flatTileIndex != b.flatTileIndex)
        {
            return a.flatTileIndex < b.flatTileIndex;
        }

        return a.arrivalSeq < b.arrivalSeq;
    }

    private bool TryAllocateOrEvictTileSlot(uint newVtId, uint newFlatTileIndex, byte mip, out uint physicalSlot)
    {
        if (_tilePool.FreeCount > _reservedTailSlots && _tilePool.TryAllocateFreeSlot(newVtId, newFlatTileIndex, _currentFrame, isPinned: false, out physicalSlot, mip))
        {
            return true;
        }

        if (!TryEvictUnusedTile(out physicalSlot))
        {
            return false;
        }

        _tilePool.ReassignEvictedSlot(physicalSlot, newVtId, newFlatTileIndex, _currentFrame, mip);
        return true;
    }

    private bool TryEvictOneTileToFreeSlot()
    {
        if (!TryEvictUnusedTile(out var physicalSlot))
        {
            return false;
        }

        _tilePool.ReleaseSlot(physicalSlot, _currentFrame, immediateFree: true);
        return true;
    }

    private bool TryEvictUnusedTile(out uint physicalSlot)
    {
        if (!_tilePool.TrySelectEvictionCandidate(_currentFrame, out physicalSlot, out var evictedVtId, out var evictedFlatTileIndex))
        {
            return false;
        }

        EvictResidentTile(physicalSlot, evictedVtId, evictedFlatTileIndex);
        return true;
    }

    private bool TryQuarantineEvictFinestTile(byte maxMipExclusive, bool allowSameMipOldest = false)
    {
        if (!_tilePool.TrySelectPressureEvictionCandidate(maxMipExclusive, out var physicalSlot, out var evictedVtId, out var evictedFlatTileIndex, _currentFrame, allowSameMipOldest))
        {
            return false;
        }

        EvictResidentTile(physicalSlot, evictedVtId, evictedFlatTileIndex);
        _tilePool.ReleaseSlot(physicalSlot, _currentFrame, immediateFree: false);
        return true;
    }

    private void EvictResidentTile(uint physicalSlot, uint evictedVtId, uint evictedFlatTileIndex)
    {
        var textures = _textures.AsSpan();
        if (evictedVtId < (uint)textures.Length)
        {
            ref var evictedReg = ref textures[(int)evictedVtId];
            if (evictedReg.isActive && evictedReg.residentSlots.IsCreated)
            {
                FindTileLocation(in evictedReg, evictedFlatTileIndex, out var evSlice, out var evMip, out var evTx, out var evTy);
                evictedReg.residentSlots[(int)evictedFlatTileIndex] = VirtualTextureTilePool.INVALID_SLOT;
                evictedReg.tileStates[(int)evictedFlatTileIndex] = TILE_STATE_NOT_RESIDENT;
                UpdateMinMipRegionForTile(ref evictedReg, evSlice, evMip, evTx, evTy);
                MarkMinMipDirty(ref evictedReg);
                QueueTileMapping(ref evictedReg, evSlice, evMip, evTx, evTy, 0u, isNullMapping: true);
            }
        }
    }

    private static void FindTileLocation(in RegisteredTexture reg, uint flatTileIndex, out uint slice, out uint mip, out uint tileX, out uint tileY)
    {
        for (var m = (int)reg.standardMipCount - 1; m >= 0; m--)
        {
            var info = GetMipInfo(in reg, (uint)m);
            if (flatTileIndex >= info.firstTileIndex)
            {
                var rel = flatTileIndex - info.firstTileIndex;
                var perSlice = info.tilesX * info.tilesY;
                slice = rel / perSlice;
                var inSlice = rel % perSlice;
                tileY = inSlice / info.tilesX;
                tileX = inSlice % info.tilesX;
                mip = (uint)m;
                return;
            }
        }

        slice = 0;
        mip = 0;
        tileX = 0;
        tileY = 0;
    }

    private static void UpdateMinMipRegionForTile(ref RegisteredTexture reg, uint slice, uint mip, uint tileX, uint tileY)
    {
        var scale = 1u << (int)mip;
        var rxStart = tileX * scale;
        var ryStart = tileY * scale;
        var rxEnd = Math.Min(reg.regionWidth, rxStart + scale);
        var ryEnd = Math.Min(reg.regionHeight, ryStart + scale);
        var sliceOffset = slice * reg.regionWidth * reg.regionHeight;

        for (var ry = ryStart; ry < ryEnd; ry++)
        {
            for (var rx = rxStart; rx < rxEnd; rx++)
            {
                var contiguousMip = (byte)reg.standardMipCount;
                for (var m = (int)reg.standardMipCount - 1; m >= 0; m--)
                {
                    var info = GetMipInfo(in reg, (uint)m);
                    var mx = Math.Min(rx >> m, info.tilesX - 1u);
                    var my = Math.Min(ry >> m, info.tilesY - 1u);
                    var idx = info.firstTileIndex + slice * (info.tilesX * info.tilesY) + my * info.tilesX + mx;
                    if (reg.tileStates.IsCreated && reg.tileStates[(int)idx] == TILE_STATE_RESIDENT)
                    {
                        contiguousMip = (byte)m;
                    }
                    else
                    {
                        break;
                    }
                }

                reg.minMipCpuData[(int)(sliceOffset + ry * reg.regionWidth + rx)] = contiguousMip;
            }
        }
    }

    private void MarkMinMipDirty(ref RegisteredTexture reg)
    {
        if (!reg.minMipDirty)
        {
            reg.minMipDirty = true;
            _dirtyMinMipVtIds.Add(reg.vtId);
        }
    }

    private void FlushDirtyMinMipBuffer(ResourceManager resourceManager, ICommandBuffer graphicsCmd)
    {
        if (_minMipGpuResizePending)
        {
            var newBuffer = CreateMinMipBuffer(_minMipCapacityBytes);
            if (_minMipBuffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(_minMipBuffer.AsResource());
            }

            _minMipBuffer = newBuffer;
            _minMipGpuResizePending = false;
            _minMipInitialized = false;

            // Re-mark all active VTs dirty so their slices populate the resized buffer.
            var allTextures = _textures.AsSpan();
            for (var i = 0; i < allTextures.Length; i++)
            {
                if (allTextures[i].isActive)
                {
                    MarkMinMipDirty(ref allTextures[i]);
                }
            }
        }

        if (_dirtyMinMipVtIds.Count == 0)
        {
            return;
        }

        var textures = _textures.AsSpan();
        var totalBytes = 0ul;
        for (var i = 0; i < _dirtyMinMipVtIds.Count; i++)
        {
            var vtId = _dirtyMinMipVtIds[i];
            if (vtId < (uint)textures.Length && textures[(int)vtId].isActive && textures[(int)vtId].minMipDirty)
            {
                totalBytes += (ulong)textures[(int)vtId].minMipCpuData.Length;
            }
        }

        if (totalBytes == 0ul)
        {
            _dirtyMinMipVtIds.Clear();
            return;
        }

        var uploadHandle = resourceManager.CreateTransientUploadBuffer(new BufferDesc { Size = totalBytes, Usage = BufferUsage.Upload, HeapType = HeapType.Upload }, out var srcBaseOffset);
        if (uploadHandle.IsInvalid)
        {
            return;
        }

        var pMapped = (byte*)_resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
        var writeCursor = 0ul;
        for (var i = 0; i < _dirtyMinMipVtIds.Count; i++)
        {
            var vtId = _dirtyMinMipVtIds[i];
            if (vtId >= (uint)textures.Length)
            {
                continue;
            }

            ref var reg = ref textures[(int)vtId];
            if (!reg.isActive || !reg.minMipDirty)
            {
                continue;
            }

            var len = (nuint)reg.minMipCpuData.Length;
            MemoryUtility.MemCpy(pMapped + srcBaseOffset + writeCursor, reg.minMipCpuData.GetUnsafePtr(), len);
            writeCursor += len;
        }
        _resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);

        if (_minMipInitialized)
        {
            graphicsCmd.Barrier(BarrierDesc.Buffer(_minMipBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
        }

        writeCursor = 0ul;
        for (var i = 0; i < _dirtyMinMipVtIds.Count; i++)
        {
            var vtId = _dirtyMinMipVtIds[i];
            if (vtId >= (uint)textures.Length)
            {
                continue;
            }

            ref var reg = ref textures[(int)vtId];
            if (!reg.isActive || !reg.minMipDirty)
            {
                continue;
            }

            reg.minMipDirty = false;
            var len = (ulong)reg.minMipCpuData.Length;
            graphicsCmd.CopyBuffer(_minMipBuffer, uploadHandle, reg.minMipOffset, srcBaseOffset + writeCursor, len);
            writeCursor += len;
        }

        graphicsCmd.Barrier(BarrierDesc.Buffer(_minMipBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        _minMipInitialized = true;
        _dirtyMinMipVtIds.Clear();
    }

    private void MarkVtTableDirty(uint vtId)
    {
        if (!_vtTableDirty)
        {
            _vtTableDirtyMin = vtId;
            _vtTableDirtyMax = vtId;
            _vtTableDirty = true;
        }
        else
        {
            if (vtId < _vtTableDirtyMin) _vtTableDirtyMin = vtId;
            if (vtId > _vtTableDirtyMax) _vtTableDirtyMax = vtId;
        }
    }

    private void MarkVtIndirectionDirty(uint srvIndex)
    {
        if (!_vtIndirectionDirty)
        {
            _vtIndirectionDirtyMin = srvIndex;
            _vtIndirectionDirtyMax = srvIndex;
            _vtIndirectionDirty = true;
        }
        else
        {
            if (srvIndex < _vtIndirectionDirtyMin) _vtIndirectionDirtyMin = srvIndex;
            if (srvIndex > _vtIndirectionDirtyMax) _vtIndirectionDirtyMax = srvIndex;
        }
    }

    private void FlushVtMetadataTable(ResourceManager resourceManager, ICommandBuffer graphicsCmd)
    {
        lock (_groupLock)
        {
            if (!_vtTableDirty || _vtTableCount == 0)
            {
                return;
            }

            var first = _vtTableInitialized ? Math.Min(_vtTableDirtyMin, _vtTableCount - 1u) : 0u;
            var last = _vtTableInitialized ? Math.Min(_vtTableDirtyMax, _vtTableCount - 1u) : _vtTableCount - 1u;
            if (last < first)
            {
                _vtTableDirty = false;
                return;
            }

            var count = last - first + 1u;
            var byteCount = (nuint)(count * (uint)sizeof(VirtualTextureGpuRecord));
            var dstByteOffset = (ulong)first * (ulong)sizeof(VirtualTextureGpuRecord);
            var uploadHandle = resourceManager.CreateTransientUploadBuffer(new BufferDesc { Size = byteCount, Usage = BufferUsage.Upload, HeapType = HeapType.Upload }, out var srcOffset);
            if (uploadHandle.IsInvalid)
            {
                return;
            }

            var pMapped = _resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
            MemoryUtility.MemCpy((byte*)pMapped + srcOffset, (byte*)_vtTableCpu.GetUnsafePtr() + dstByteOffset, byteCount);
            _resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);

            if (_vtTableInitialized)
            {
                graphicsCmd.Barrier(BarrierDesc.Buffer(_vtTableBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
            }
            graphicsCmd.CopyBuffer(_vtTableBuffer, uploadHandle, dstByteOffset, srcOffset, byteCount);
            graphicsCmd.Barrier(BarrierDesc.Buffer(_vtTableBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));

            _gpuVtTableCount = _vtTableCount;
            _vtTableInitialized = true;
            _vtTableDirty = false;
            _vtTableDirtyMin = uint.MaxValue;
            _vtTableDirtyMax = 0u;
        }
    }

    private void FlushVtIndirectionTable(ResourceManager resourceManager, ICommandBuffer graphicsCmd)
    {
        lock (_groupLock)
        {
            if (!_vtIndirectionDirty || _vtIndirectionCount == 0)
            {
                return;
            }

            var first = _vtIndirectionInitialized ? Math.Min(_vtIndirectionDirtyMin, _vtIndirectionCount - 1u) : 0u;
            var last = _vtIndirectionInitialized ? Math.Min(_vtIndirectionDirtyMax, _vtIndirectionCount - 1u) : _vtIndirectionCount - 1u;
            if (last < first)
            {
                _vtIndirectionDirty = false;
                return;
            }

            var count = last - first + 1u;
            var byteCount = (nuint)(count * sizeof(uint));
            var dstByteOffset = (ulong)first * sizeof(uint);
            var uploadHandle = resourceManager.CreateTransientUploadBuffer(new BufferDesc { Size = byteCount, Usage = BufferUsage.Upload, HeapType = HeapType.Upload }, out var srcOffset);
            if (uploadHandle.IsInvalid)
            {
                return;
            }

            var pMapped = _resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
            MemoryUtility.MemCpy((byte*)pMapped + srcOffset, (byte*)_vtIndirectionCpu.GetUnsafePtr() + dstByteOffset, byteCount);
            _resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);

            if (_vtIndirectionInitialized)
            {
                graphicsCmd.Barrier(BarrierDesc.Buffer(_vtIndirectionBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
            }
            graphicsCmd.CopyBuffer(_vtIndirectionBuffer, uploadHandle, dstByteOffset, srcOffset, byteCount);
            graphicsCmd.Barrier(BarrierDesc.Buffer(_vtIndirectionBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));

            _gpuVtIndirectionCount = _vtIndirectionCount;
            _vtIndirectionInitialized = true;
            _vtIndirectionDirty = false;
            _vtIndirectionDirtyMin = uint.MaxValue;
            _vtIndirectionDirtyMax = 0u;
        }
    }

    private void ClearTouchedBitmaskForFrame(ResourceManager resourceManager, ICommandBuffer graphicsCmd)
    {
        if (!_touchedBitmaskGpuBuffer.IsValid || _zeroTouchedBitmaskBuffer.Length == 0)
        {
            return;
        }

        if (_touchedBitmaskInUav)
        {
            graphicsCmd.Barrier(BarrierDesc.Buffer(_touchedBitmaskGpuBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.UnorderedAccess, BarrierAccess.CopyDest));
        }

        var sizeBytes = (nuint)_zeroTouchedBitmaskBuffer.Length;
        var uploadHandle = resourceManager.CreateTransientUploadBuffer(new BufferDesc { Size = sizeBytes, Usage = BufferUsage.Upload, HeapType = HeapType.Upload }, out var srcOffset);
        if (uploadHandle.IsValid)
        {
            var pDst = _resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
            MemoryUtility.MemCpy((byte*)pDst + srcOffset, _zeroTouchedBitmaskBuffer.GetUnsafePtr(), sizeBytes);
            _resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);
            graphicsCmd.CopyBuffer(_touchedBitmaskGpuBuffer, uploadHandle, 0ul, srcOffset, sizeBytes);
        }

        graphicsCmd.Barrier(BarrierDesc.Buffer(_touchedBitmaskGpuBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.UnorderedAccess));
        _touchedBitmaskInUav = true;
    }

    internal void ApplyTouchedBitmask(ReadOnlySpan<uint> touchedBitmask)
    {
        var textures = _textures.AsSpan();
        for (var wordIdx = 0; wordIdx < touchedBitmask.Length; wordIdx++)
        {
            var mask = touchedBitmask[wordIdx];
            while (mask != 0u)
            {
                var bit = BitOperations.TrailingZeroCount(mask);
                var vtId = ((uint)wordIdx << 5) + (uint)bit;
                mask &= mask - 1u;

                if (vtId >= (uint)textures.Length)
                {
                    continue;
                }

                ref readonly var reg = ref textures[(int)vtId];
                if (!reg.isActive || reg.groupAnchorVtId != INVALID_VT_ID || !reg.feedbackTexture.IsValid)
                {
                    continue;
                }

                if (vtId < (uint)_touchedAnchorQueuedMarks.Length && _touchedAnchorQueuedMarks[(int)vtId] == 0)
                {
                    _touchedAnchorQueuedMarks[(int)vtId] = 1;
                    _touchedAnchorQueue.Add(vtId);
                }
            }
        }
    }

    private void EnsureTouchedBitmaskCapacity(uint vtId)
    {
        var requiredWords = (int)((vtId >> 5) + 1u);
        if (requiredWords <= _touchedBitmaskWordCount)
        {
            return;
        }

        var newWords = _touchedBitmaskWordCount;
        while (newWords < requiredWords)
        {
            newWords *= 2;
        }

        var newBytes = (ulong)newWords * sizeof(uint);
        _touchedBitmaskWordCount = newWords;

        _zeroTouchedBitmaskBuffer.Dispose();
        _zeroTouchedBitmaskBuffer = new UnsafeArray<byte>((int)newBytes, AllocationHandle.Persistent, AllocationOption.Clear);

        var newMarks = new UnsafeArray<byte>(newWords * 32, AllocationHandle.Persistent, AllocationOption.Clear);
        _touchedAnchorQueuedMarks.AsSpan().CopyTo(newMarks.AsSpan());
        _touchedAnchorQueuedMarks.Dispose();
        _touchedAnchorQueuedMarks = newMarks;

        if (_touchedBitmaskGpuBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_touchedBitmaskGpuBuffer.AsResource());
        }
        _touchedBitmaskGpuBuffer = CreateTouchedBitmaskBuffer(newBytes);
        _touchedBitmaskInUav = false;

        for (var i = 0; i < _touchedReadbackRingBuffers.Length; i++)
        {
            if (_touchedReadbackRingBuffers[i].IsValid)
            {
                _resourceDatabase.ReleaseResource(_touchedReadbackRingBuffers[i].AsResource());
            }
            _touchedReadbackRingBuffers[i] = _resourceAllocator.CreateBuffer(new BufferDesc
            {
                Size = newBytes,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Readback,
            }, $"VT_TouchedReadback_{i}");
        }
    }

    private void QueueTileMapping(ref RegisteredTexture reg, uint slice, uint mip, uint tileX, uint tileY, uint physicalSlot, bool isNullMapping)
    {
        var subresource = slice * reg.mipLevels + mip;
        TileMappingUpdate update;
        if (isNullMapping)
        {
            update = new TileMappingUpdate { Subresource = subresource, TileX = tileX, TileY = tileY, TileCount = 1u, IsNullMapping = true };
        }
        else
        {
            _tilePool.ResolveHeapLocation(physicalSlot, out var heap, out var heapTileOffset);
            update = new TileMappingUpdate { Subresource = subresource, TileX = tileX, TileY = tileY, TileCount = 1u, Heap = heap, HeapTileOffset = heapTileOffset };
        }

        _pendingMappings.Add(new PendingTileMapping { vtId = reg.vtId, update = update });
    }

    private void FlushTileMappings()
    {
        if (_pendingMappings.Count == 0)
        {
            _batchUniformSlots.Clear();
            return;
        }

        _pendingMappings.AsSpan().Sort();
        var textures = _textures.AsSpan();
        var mappings = _pendingMappings.AsSpan();
        var idx = 0;

        while (idx < mappings.Length)
        {
            var vtId = mappings[idx].vtId;
            var end = idx + 1;
            while (end < mappings.Length && mappings[end].vtId == vtId)
            {
                end++;
            }

            if (vtId < (uint)textures.Length && textures[(int)vtId].isActive)
            {
                _flushMappingScratch.Clear();
                for (var k = idx; k < end; k++)
                {
                    _flushMappingScratch.Add(mappings[k].update);
                }
                _copyQueue.UpdateTileMappings(textures[(int)vtId].reservedTexture, _flushMappingScratch.AsSpan());
            }

            idx = end;
        }

        _pendingMappings.Clear();
        _flushMappingScratch.Clear();
        _batchUniformSlots.Clear();
    }

    internal void RecordReadbackResolves(ICommandBuffer cmd, int frameIndex)
    {
        if (!_samplerFeedbackSupported || _readbackRingBuffers.Length == 0 || _textures.Count == 0)
        {
            return;
        }

        var readbackSlot = frameIndex % _readbackRingBuffers.Length;
        _readbackMetadataCounts[readbackSlot] = 0;

        // Snapshot VT_TouchedBitmask for Frame N - RingDepth selective resolves.
        if (_touchedBitmaskGpuBuffer.IsValid && _touchedReadbackRingBuffers.IsCreated && readbackSlot < _touchedReadbackRingBuffers.Length)
        {
            cmd.Barrier(BarrierDesc.Buffer(_touchedBitmaskGpuBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.UnorderedAccess, BarrierAccess.CopySource));
            cmd.CopyBuffer(_touchedReadbackRingBuffers[readbackSlot], _touchedBitmaskGpuBuffer, 0ul, 0ul, (ulong)_touchedBitmaskWordCount * sizeof(uint));
            cmd.Barrier(BarrierDesc.Buffer(_touchedBitmaskGpuBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopySource, BarrierAccess.UnorderedAccess));
            _touchedBitmaskInUav = true;
        }

        var textures = _textures.AsSpan();
        var totalTexCount = textures.Length;
        var resolvedCount = 0;
        var currentStagingOffset = 0u;
        var ringBaseIdx = readbackSlot * _maxResolvesPerFrame;

        // Resolve GPU-touched anchor textures first (skipping off-screen textures).
        while (_touchedAnchorQueue.Count > 0 && resolvedCount < _maxResolvesPerFrame)
        {
            var lastIdx = _touchedAnchorQueue.Count - 1;
            var vtId = _touchedAnchorQueue[lastIdx];
            _touchedAnchorQueue.RemoveAt(lastIdx);
            if (vtId < (uint)_touchedAnchorQueuedMarks.Length)
            {
                _touchedAnchorQueuedMarks[(int)vtId] = 0;
            }

            if (!TryResolveAnchorTexture(cmd, textures, vtId, ringBaseIdx, ref resolvedCount, ref currentStagingOffset))
            {
                break;
            }
        }

        // Low-rate fallback sweep when budget remains so idle/first-frame textures never starve.
        var sweepBudget = Math.Min(IDLE_SWEEP_PER_FRAME, _maxResolvesPerFrame - resolvedCount);
        var swept = 0;
        var scanned = 0;
        while (scanned < totalTexCount && swept < sweepBudget && resolvedCount < _maxResolvesPerFrame)
        {
            var idx = (_resolveCursor + scanned) % totalTexCount;
            scanned++;

            if (TryResolveAnchorTexture(cmd, textures, (uint)idx, ringBaseIdx, ref resolvedCount, ref currentStagingOffset))
            {
                swept++;
            }
        }

        _resolveCursor = (_resolveCursor + scanned) % Math.Max(1, totalTexCount);
        _readbackMetadataCounts[readbackSlot] = resolvedCount;

        if (resolvedCount == 0)
        {
            return;
        }

        cmd.Barrier(BarrierDesc.Buffer(_resolveStagingBuffer, BarrierSync.Resolve, BarrierSync.Copy, BarrierAccess.ResolveDest, BarrierAccess.CopySource));
        cmd.CopyBuffer(_readbackRingBuffers[readbackSlot], _resolveStagingBuffer, 0ul, 0ul, currentStagingOffset);
    }

    private bool TryResolveAnchorTexture(ICommandBuffer cmd, Span<RegisteredTexture> textures, uint vtId, int ringBaseIdx, ref int resolvedCount, ref uint currentStagingOffset)
    {
        if (vtId >= (uint)textures.Length)
        {
            return false;
        }

        ref readonly var reg = ref textures[(int)vtId];
        if (!reg.isActive || reg.groupAnchorVtId != INVALID_VT_ID || !reg.feedbackTexture.IsValid)
        {
            return false;
        }

        var sliceBytes = reg.regionWidth * reg.regionHeight;
        var alignedSliceBytes = (sliceBytes + 255u) & ~255u;
        var totalAlignedBytes = alignedSliceBytes * reg.arraySize;
        if (currentStagingOffset + totalAlignedBytes > FEEDBACK_STAGING_SIZE_BYTES || resolvedCount + (int)reg.arraySize > _maxResolvesPerFrame)
        {
            return false;
        }

        if (resolvedCount == 0)
        {
            var beforeSync = _resolveStagingInitialized ? BarrierSync.Copy : BarrierSync.None;
            var beforeAccess = _resolveStagingInitialized ? BarrierAccess.CopySource : BarrierAccess.NoAccess;
            cmd.Barrier(BarrierDesc.Buffer(_resolveStagingBuffer, beforeSync, BarrierSync.Resolve, beforeAccess, BarrierAccess.ResolveDest));
            _resolveStagingInitialized = true;
        }

        cmd.Barrier(BarrierDesc.Texture(reg.feedbackTexture, BarrierSync.AllShading, BarrierSync.Resolve, BarrierAccess.UnorderedAccess, BarrierAccess.ResolveSource, BarrierLayout.UnorderedAccess, BarrierLayout.ResolveSource));
        for (var slice = 0u; slice < reg.arraySize; slice++)
        {
            cmd.ResolveSamplerFeedback(_resolveStagingBuffer, currentStagingOffset, reg.feedbackTexture, slice);
            _readbackMetadataRing[ringBaseIdx + resolvedCount] = new ResolvedFeedbackSpan
            {
                vtId = reg.vtId,
                vtGeneration = reg.generation,
                byteOffset = currentStagingOffset,
                byteCount = sliceBytes,
                slice = slice,
            };
            currentStagingOffset += alignedSliceBytes;
            resolvedCount++;
        }
        cmd.Barrier(BarrierDesc.Texture(reg.feedbackTexture, BarrierSync.Resolve, BarrierSync.AllShading, BarrierAccess.ResolveSource, BarrierAccess.UnorderedAccess, BarrierLayout.ResolveSource, BarrierLayout.UnorderedAccess));
        return true;
    }

    private void EnsureTableCapacity(uint vtId)
    {
        if (vtId < (uint)_vtTableCpu.Length)
        {
            return;
        }

        var newCap = _vtTableCpu.Length;
        while (vtId >= (uint)newCap)
        {
            newCap *= 2;
        }

        var grown = new UnsafeArray<VirtualTextureGpuRecord>(newCap, AllocationHandle.Persistent, AllocationOption.Clear);
        _vtTableCpu.AsSpan().CopyTo(grown.AsSpan());
        for (var i = _vtTableCpu.Length; i < newCap; i++)
        {
            grown[i] = new VirtualTextureGpuRecord { minMipOffset = INVALID_MIN_MIP_OFFSET, feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX };
        }
        _vtTableCpu.Dispose();
        _vtTableCpu = grown;

        if (_vtTableBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_vtTableBuffer.AsResource());
        }
        _vtTableBuffer = CreateVtTableBuffer(newCap);
        _gpuVtTableCount = 0u;
        _vtTableInitialized = false;
        _vtTableDirty = true;
    }

    private void EnsureIndirectionCapacity(uint srvIndex)
    {
        if (srvIndex < (uint)_vtIndirectionCpu.Length)
        {
            return;
        }

        var newCap = _vtIndirectionCpu.Length;
        while (srvIndex >= (uint)newCap)
        {
            newCap *= 2;
        }

        var grown = new UnsafeArray<uint>(newCap, AllocationHandle.Persistent);
        grown.AsSpan().Fill(INVALID_VT_ID);
        _vtIndirectionCpu.AsSpan().CopyTo(grown.AsSpan());
        _vtIndirectionCpu.Dispose();
        _vtIndirectionCpu = grown;

        if (_vtIndirectionBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_vtIndirectionBuffer.AsResource());
        }
        _vtIndirectionBuffer = CreateVtIndirectionBuffer(newCap);
        _gpuVtIndirectionCount = 0u;
        _vtIndirectionInitialized = false;
        _vtIndirectionDirty = true;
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

        if (_uploadRingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_uploadRingBuffer.AsResource());
        }
        if (_resolveStagingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_resolveStagingBuffer.AsResource());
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
        _pendingMappings.Dispose();
        _flushMappingScratch.Dispose();

        _tilePool.Dispose();
    }
}
