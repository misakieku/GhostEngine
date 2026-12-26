using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

public sealed unsafe partial class MeshletStreamingManager : IDisposable
{
    private struct RegisteredMesh
    {
        public MeshAssetEntry mesh;
        public uint baseGlobalPageOffset;
        public uint pageCount;
        public uint generation;
    }

    private const uint INVALID_LRU_SLOT = uint.MaxValue;

    private struct SlotInfo
    {
        public uint globalPageID;
        public uint residentChildCount;
        public ulong lastUsedFrame;
        public uint lruPrev;
        public uint lruNext;
        public bool isPinned;
        public bool inFlight;
        public bool inLru;
    }

    private struct PendingRootUpload : IDisposable
    {
        public uint physicalSlot;
        public Handle<Mesh> meshHandle;
        public UnsafeArray<byte> data;

        public void Dispose()
        {
            data.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TranscodePageDesc
    {
        public uint diskPageByteOffset;
        public uint dstPoolByteOffset;
        public uint rootPageBufferOffset;
        public uint meshRawBufferSrv;
        public uint pageIndex;
        public uint meshletCount;
        public uint parentTableOffset;
        public uint parentPageCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TranscodeParentEntry
    {
        public uint physicalSlot;
        public uint meshletStartIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TranscodeWorkItem
    {
        public uint jobIndex;
        public uint localMeshletIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MeshletPageTranscodeProperties
    {
        public uint diskPagesBufferSrv;
        public uint pagePoolBufferUav;
        public uint transcodeJobsBufferSrv;
        public uint transcodeParentsBufferSrv;
        public uint transcodeWorkItemsBufferSrv;
        public uint jobsBaseOffsetBytes;
        public uint parentsBaseOffsetBytes;
        public uint workItemsBaseOffsetBytes;
        public uint workItemCount;
    }

    private struct PageDecodeTask
    {
        public uint globalPageID;
        public uint physicalSlot;
        public Handle<Mesh> meshHandle;
        public uint generation;
        public uint localPageIndex;
        public ulong uploadBufferOffsetBytes;
        public byte* pSrc;
        public int fileId;
        public long fileOffset;
        public int compressedSize;
        public int uncompressedSize;
        public PageCompressionMethod compressionMethod;
        public int bytesDecoded;
        public bool isDeduplicated;
    }

    private struct InFlightPageUpload
    {
        public uint globalPageID;
        public uint physicalSlot;
        public Handle<Mesh> meshHandle;
        public uint generation;
    }

    private struct PendingRequest
    {
        public uint globalPageID;
        public ulong lastRequestedFrame;
        public ulong arrivalSeq;
        public byte lodLevel;
        public byte priority;
    }

    private struct PageDecodeJob : IJobParallelFor
    {
        public PageDecodeTask* tasks;
        public byte* pUploadBase;
        public IAsyncPageReader? pageReader;

        public void Execute(int loopIndex, ref readonly JobExecutionContext ctx)
        {
            ref var task = ref tasks[loopIndex];
            var dstPtr = pUploadBase + task.uploadBufferOffsetBytes;
            var dstSpan = new Span<byte>(dstPtr, task.uncompressedSize);

            if (pageReader != null && task.fileId >= 0)
            {
                var req = new PageReadRequest(task.fileId, task.fileOffset, task.compressedSize);
                if (task.compressionMethod == PageCompressionMethod.None)
                {
                    var readRes = pageReader.Read(in req, dstSpan);
                    task.bytesDecoded = readRes.IsSuccess ? readRes.Value : 0;
                    return;
                }

                if (task.compressionMethod == PageCompressionMethod.Zstd)
                {
                    task.bytesDecoded = StreamingReadUtility.TryReadAndDecompressZstd(pageReader, in req, dstSpan, out var decoded) && decoded == task.uncompressedSize ? decoded : 0;
                    return;
                }

                task.bytesDecoded = 0;
                return;
            }

            var srcSpan = new ReadOnlySpan<byte>(task.pSrc, task.compressedSize);

            if (task.compressionMethod == PageCompressionMethod.None)
            {
                srcSpan.CopyTo(dstSpan);
                task.bytesDecoded = task.uncompressedSize;
                return;
            }

            if (task.compressionMethod == PageCompressionMethod.Zstd &&
                ZstandardDecoder.TryDecompress(srcSpan, dstSpan, out var bytesWritten) &&
                bytesWritten == task.uncompressedSize)
            {
                task.bytesDecoded = bytesWritten;
                return;
            }

            task.bytesDecoded = 0;
        }
    }

    internal const uint SHADOW_REQUEST_FLAG = 0x80000000u;
    internal const byte REQUEST_PRIORITY_CAMERA = 0;
    internal const byte REQUEST_PRIORITY_SHADOW = 1;
    internal const uint DEFAULT_PAGE_POOL_SLOTS = 2048; // 256 MB physical pool (2048 * 128KB)
    internal const uint DEFAULT_PAGE_TABLE_CAPACITY = 65536; // 65536 virtual pages
    internal const uint DEFAULT_MAX_REQUESTS_PER_FRAME = 16_384; // Max page requests reported by GPU
    internal const int DEFAULT_MAX_PAGES_PER_FRAME = 64; // 8 MB per frame upload budget
    internal const ulong PRESSURE_ACTIVE_EVICTION_WINDOW_FRAMES = 4ul;
    internal const uint PRESSURE_TRIGGER_CONSECUTIVE_FRAMES = 2u;
    internal const float MAX_DYNAMIC_LOD_ERROR_BIAS = 4.0f;
    private const float DYNAMIC_LOD_BIAS_STEP_UP = 0.25f;
    private const float DYNAMIC_LOD_BIAS_STEP_DOWN = 0.10f;
    private const string TRANSCODE_SHADER_PATH = "EngineResources/Shaders/MeshPipeline/MeshletPageTranscode";

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly IRenderDevice? _renderDevice;
    private readonly IFence? _pagePoolMappingFence;
    private readonly JobScheduler? _jobScheduler;
    private readonly AssetManager? _assetManager;
    private readonly GPUPagePool _pagePool;
    private readonly GPUPageTable _pageTable;
    private readonly Handle<GPUBuffer> _streamingRequestsGpuBuffer;
    private Handle<GPUBuffer> _streamingRequestsBitmaskGpuBuffer;
    private readonly Handle<GPUBuffer> _residencyTouchBitmaskGpuBuffer;
    private UnsafeArray<Handle<GPUBuffer>> _streamingRequestsReadbackBuffers;
    private UnsafeArray<Handle<GPUBuffer>> _residencyTouchReadbackBuffers;
    private UnsafeArray<byte> _zeroBitmaskBuffer;
    private UnsafeArray<byte> _zeroTouchBitmaskBuffer;
    private ulong _bitmaskBufferSize;
    private uint _bitmaskTableCapacity;
    private readonly ulong _touchBitmaskBufferSize;
    private readonly uint _maxRequestsPerFrame;
    private readonly int _maxPagesPerFrame;
    private readonly uint _uploadRingSlotCount;
    private readonly uint _frameQuarantineDepth;

    private readonly Handle<GPUBuffer> _uploadRingBuffer;
    private Handle<GPUBuffer> _transcodeJobsRingBuffer;
    private Handle<GPUBuffer> _transcodeParentsRingBuffer;
    private Handle<GPUBuffer> _transcodeWorkItemsRingBuffer;
    private int _transcodeParentsPerSlot;
    private int _transcodeWorkItemsPerSlot;
    private Handle<ComputeShader> _transcodeShader;
    private Guid _transcodeShaderAssetId;
    private IAssetEntry? _transcodeShaderEntry;
    private uint _uploadRingCursor;
    private SubmissionHandle _pendingCopySubmission;

    private readonly List<RegisteredMesh> _registeredMeshes = new();
    private readonly List<(uint baseOffset, uint pageCount)> _pendingFreePageRanges = new();
    private uint _nextGeneration = 1u;
    private UnsafeArray<SlotInfo> _slotInfos;
    private uint _lruHead = INVALID_LRU_SLOT;
    private uint _lruTail = INVALID_LRU_SLOT;
    private UnsafeList<PendingRequest> _pendingRequests;
    private UnsafeHashMap<uint, int> _pendingRequestIndices;
    private UnsafeArray<PendingRequest> _topCandidates;
    private UnsafeList<PendingRootUpload> _pendingRootUploads;

    private ulong _currentFrame;
    private ulong _requestSequence;
    private uint _activeEvictionsThisFrame;
    private uint _lastFrameActiveEvictions;
    private uint _consecutivePressureFrames;
    private float _dynamicLodErrorBias;
    private bool _isUnderPressure;
    private UnsafeArray<PageDecodeTask> _decodeTasks;
    private readonly MeshAssetEntry?[] _decodeTaskMeshes;
    private UnsafeList<InFlightPageUpload> _inFlightBatch;
    private UnsafeList<Handle<Mesh>> _uploadedMeshesThisFrame;
    private UnsafeList<Handle<Mesh>> _releasedOrReplacedMeshes;
    private readonly Lock _invalidatedMeshesLock = new();
    private UnsafeList<TranscodePageDesc> _transcodeJobsScratch;
    private UnsafeList<TranscodeParentEntry> _transcodeParentsScratch;
    private UnsafeList<TranscodeWorkItem> _transcodeWorkItemsScratch;
    private UnsafeList<uint> _deferredParentRequestsScratch;
    private bool _pagePoolInShaderResource;
    private bool _needPoolCacheInvalidate;
    private bool _streamingRequestsInUav;
    private bool _streamingRequestsBitmaskInUav;
    private bool _residencyTouchInUav;
    private bool _disposed;

    public GPUPagePool PagePool => _pagePool;
    public GPUPageTable PageTable => _pageTable;
    public uint PagePoolSrvIndex => _pagePool.BindlessIndex;
    public uint PageTableSrvIndex => _pageTable.BindlessIndex;
    public Handle<GPUBuffer> StreamingRequestsGpuBuffer => _streamingRequestsGpuBuffer;
    public Handle<GPUBuffer> StreamingRequestsBitmaskGpuBuffer => _streamingRequestsBitmaskGpuBuffer;
    public Handle<GPUBuffer> ResidencyTouchBitmaskGpuBuffer => _residencyTouchBitmaskGpuBuffer;
    public uint MaxStreamingRequestsPerFrame => _maxRequestsPerFrame;
    public uint PagePoolSlotCount => _pagePool.SlotCount;
    internal uint TouchBitmaskWordCount => (uint)(_touchBitmaskBufferSize >> 2);
    public int PendingRequestCount => _pendingRequests.Count;
    internal int InFlightBatchCount => _inFlightBatch.Count;
    public float DynamicLodErrorBias => _dynamicLodErrorBias;
    public bool IsUnderOversubscriptionPressure => _isUnderPressure;
    internal uint LastFrameActiveEvictions => _lastFrameActiveEvictions;

    private readonly IAsyncPageReader? _pageReader;

    internal MeshletStreamingManager(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint frameBufferCount, uint pagePoolSlots = DEFAULT_PAGE_POOL_SLOTS, uint pageTableCapacity = DEFAULT_PAGE_TABLE_CAPACITY, uint maxRequestsPerFrame = DEFAULT_MAX_REQUESTS_PER_FRAME, int maxPagesPerFrame = DEFAULT_MAX_PAGES_PER_FRAME, JobScheduler? jobScheduler = null, AssetManager? assetManager = null, IRenderDevice? renderDevice = null, IFence? pagePoolMappingFence = null, IAsyncPageReader? pageReader = null)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _renderDevice = renderDevice;
        _pagePoolMappingFence = pagePoolMappingFence;
        _jobScheduler = jobScheduler;
        _assetManager = assetManager;
        _pageReader = pageReader;
        _maxRequestsPerFrame = Math.Max(64u, maxRequestsPerFrame);
        _maxPagesPerFrame = Math.Max(1, maxPagesPerFrame);
        _uploadRingSlotCount = Math.Max(2u, frameBufferCount);
        _frameQuarantineDepth = Math.Max(1u, frameBufferCount);

        var useReservedPool = renderDevice != null && renderDevice.DeviceFeture.TiledResourcesTier >= TiledResourcesTier.Tier1;
        _pagePool = new GPUPagePool(resourceAllocator, resourceDatabase, pagePoolSlots, renderDevice?.CopyQueue, pagePoolMappingFence, useReservedPool);
        _pageTable = new GPUPageTable(resourceAllocator, resourceDatabase, pageTableCapacity);

        // Persistent Upload Ring for zero-copy parallel decode straight to HeapType.Upload (CopyBuffer + GPU transcode SRV).
        var uploadRingBytes = _uploadRingSlotCount * (ulong)_maxPagesPerFrame * MeshletPageConstants.PAGE_SIZE;
        _uploadRingBuffer = resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = uploadRingBytes,
            Stride = 4,
            Usage = BufferUsage.Upload | BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        }, "Meshlet_UploadRing");

        _transcodeParentsPerSlot = Math.Max(64, _maxPagesPerFrame * 16);
        _transcodeWorkItemsPerSlot = Math.Max(64, _maxPagesPerFrame * 16);
        _transcodeJobsRingBuffer = CreateUploadSrvRingBuffer(_uploadRingSlotCount * (ulong)_maxPagesPerFrame * (ulong)sizeof(TranscodePageDesc), "MeshletTranscode_JobsRing");
        _transcodeParentsRingBuffer = CreateUploadSrvRingBuffer(_uploadRingSlotCount * (ulong)_transcodeParentsPerSlot * (ulong)sizeof(TranscodeParentEntry), "MeshletTranscode_ParentsRing");
        _transcodeWorkItemsRingBuffer = CreateUploadSrvRingBuffer(_uploadRingSlotCount * (ulong)_transcodeWorkItemsPerSlot * (ulong)sizeof(TranscodeWorkItem), "MeshletTranscode_WorkItemsRing");

        // GPU feedback buffer written by culling shaders (offset 0: uint requestCount, followed by uint pageIDs[])
        var requestBufferSize = (ulong)(4 + _maxRequestsPerFrame * 4);
        var requestDesc = new BufferDesc
        {
            Size = requestBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };
        _streamingRequestsGpuBuffer = resourceAllocator.CreateBuffer(in requestDesc, "StreamingRequests_GPU");

        // GPU deduplication bitmask buffer (1 bit per global page ID, initialized to 0)
        _bitmaskTableCapacity = _pageTable.Capacity;
        _bitmaskBufferSize = (_bitmaskTableCapacity + 31u) / 32u * 4u;
        _zeroBitmaskBuffer = new UnsafeArray<byte>((int)_bitmaskBufferSize, AllocationHandle.Persistent, AllocationOption.Clear);

        var bitmaskDesc = new BufferDesc
        {
            Size = _bitmaskBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };

        _streamingRequestsBitmaskGpuBuffer = resourceAllocator.CreateBuffer(in bitmaskDesc, "StreamingRequests_Bitmask_GPU");

        // GPU residency touch bitmask buffer (1 bit per physical pool slot, cleared each frame)
        _touchBitmaskBufferSize = Math.Max(4ul, (_pagePool.SlotCount + 31u) / 32u * 4ul);
        _zeroTouchBitmaskBuffer = new UnsafeArray<byte>((int)_touchBitmaskBufferSize, AllocationHandle.Persistent, AllocationOption.Clear);

        var touchBitmaskDesc = new BufferDesc
        {
            Size = _touchBitmaskBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };
        _residencyTouchBitmaskGpuBuffer = resourceAllocator.CreateBuffer(in touchBitmaskDesc, "ResidencyTouch_Bitmask_GPU");

        // CPU readback ring buffers on HeapType.Readback (never transitioned by barriers)
        var readbackRingLength = Math.Max(2, frameBufferCount);
        _streamingRequestsReadbackBuffers = new UnsafeArray<Handle<GPUBuffer>>((int)readbackRingLength, AllocationHandle.Persistent);
        _residencyTouchReadbackBuffers = new UnsafeArray<Handle<GPUBuffer>>((int)readbackRingLength, AllocationHandle.Persistent);
        var readbackDesc = new BufferDesc
        {
            Size = requestBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Readback,
        };
        var touchReadbackDesc = new BufferDesc
        {
            Size = _touchBitmaskBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Readback,
        };

        for (var i = 0; i < readbackRingLength; i++)
        {
            _streamingRequestsReadbackBuffers[i] = resourceAllocator.CreateBuffer(in readbackDesc, $"StreamingRequests_Readback_{i}");
            _residencyTouchReadbackBuffers[i] = resourceAllocator.CreateBuffer(in touchReadbackDesc, $"ResidencyTouch_Readback_{i}");
        }

        _slotInfos = new UnsafeArray<SlotInfo>((int)_pagePool.SlotCount, AllocationHandle.Persistent);
        for (var i = 0; i < _slotInfos.Length; i++)
        {
            _slotInfos[i] = new SlotInfo
            {
                globalPageID = GPUPageTable.PAGE_NOT_RESIDENT,
                residentChildCount = 0u,
                lastUsedFrame = 0,
                lruPrev = INVALID_LRU_SLOT,
                lruNext = INVALID_LRU_SLOT,
                isPinned = false,
                inFlight = false,
                inLru = false,
            };
        }

        _pendingRequests = new UnsafeList<PendingRequest>((int)_maxRequestsPerFrame, AllocationHandle.Persistent);
        _pendingRequestIndices = new UnsafeHashMap<uint, int>((int)_maxRequestsPerFrame, AllocationHandle.Persistent);
        _topCandidates = new UnsafeArray<PendingRequest>(_maxPagesPerFrame, AllocationHandle.Persistent, AllocationOption.Clear);
        _pendingRootUploads = new UnsafeList<PendingRootUpload>(16, AllocationHandle.Persistent);

        _decodeTasks = new UnsafeArray<PageDecodeTask>(_maxPagesPerFrame, AllocationHandle.Persistent, AllocationOption.Clear);
        _decodeTaskMeshes = new MeshAssetEntry?[_maxPagesPerFrame];
        _inFlightBatch = new UnsafeList<InFlightPageUpload>(_maxPagesPerFrame, AllocationHandle.Persistent);
        _uploadedMeshesThisFrame = new UnsafeList<Handle<Mesh>>(16, AllocationHandle.Persistent);
        _releasedOrReplacedMeshes = new UnsafeList<Handle<Mesh>>(16, AllocationHandle.Persistent);
        _transcodeJobsScratch = new UnsafeList<TranscodePageDesc>(_maxPagesPerFrame, AllocationHandle.Persistent);
        _transcodeParentsScratch = new UnsafeList<TranscodeParentEntry>(_maxPagesPerFrame * 8, AllocationHandle.Persistent);
        _transcodeWorkItemsScratch = new UnsafeList<TranscodeWorkItem>(_maxPagesPerFrame * 16, AllocationHandle.Persistent);
        _deferredParentRequestsScratch = new UnsafeList<uint>(64, AllocationHandle.Persistent);
    }

    private Handle<GPUBuffer> CreateUploadSrvRingBuffer(ulong sizeBytes, string name)
    {
        return _resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = sizeBytes,
            Stride = 4,
            Usage = BufferUsage.Upload | BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        }, name);
    }

    private void MoveSlotToLruTail(uint slot)
    {
        ref var info = ref _slotInfos[(int)slot];
        if (info.isPinned || info.inFlight || info.residentChildCount != 0u)
        {
            return;
        }

        if (info.inLru)
        {
            if (_lruTail == slot)
            {
                return;
            }

            RemoveSlotFromLru(slot);
        }

        info.lruPrev = _lruTail;
        info.lruNext = INVALID_LRU_SLOT;
        info.inLru = true;

        if (_lruTail != INVALID_LRU_SLOT)
        {
            _slotInfos[(int)_lruTail].lruNext = slot;
        }
        else
        {
            _lruHead = slot;
        }

        _lruTail = slot;
    }

    private void RemoveSlotFromLru(uint slot)
    {
        ref var info = ref _slotInfos[(int)slot];
        if (!info.inLru)
        {
            return;
        }

        var prev = info.lruPrev;
        var next = info.lruNext;

        if (prev != INVALID_LRU_SLOT)
        {
            _slotInfos[(int)prev].lruNext = next;
        }
        else
        {
            _lruHead = next;
        }

        if (next != INVALID_LRU_SLOT)
        {
            _slotInfos[(int)next].lruPrev = prev;
        }
        else
        {
            _lruTail = prev;
        }

        info.lruPrev = INVALID_LRU_SLOT;
        info.lruNext = INVALID_LRU_SLOT;
        info.inLru = false;
    }

    private void TouchSlot(uint slot)
    {
        if (slot < (uint)_slotInfos.Length)
        {
            ref var info = ref _slotInfos[(int)slot];
            if (!info.isPinned && !info.inFlight && info.globalPageID != GPUPageTable.PAGE_NOT_RESIDENT)
            {
                info.lastUsedFrame = _currentFrame;
                if (info.residentChildCount == 0u)
                {
                    MoveSlotToLruTail(slot);
                }
            }
        }
    }

    internal uint GetSlotResidentChildCount(uint slot)
    {
        return slot < (uint)_slotInfos.Length ? _slotInfos[(int)slot].residentChildCount : 0u;
    }

    internal void RetainParentReferences(uint baseGlobalPageOffset, ReadOnlySpan<uint> parentLocalPages)
    {
        for (var p = 0; p < parentLocalPages.Length; p++)
        {
            var parentSlot = _pageTable.GetPhysicalSlot(baseGlobalPageOffset + parentLocalPages[p]);
            if (parentSlot >= (uint)_slotInfos.Length)
            {
                continue;
            }

            ref var parentInfo = ref _slotInfos[(int)parentSlot];
            if (parentInfo.isPinned || parentInfo.globalPageID == GPUPageTable.PAGE_NOT_RESIDENT)
            {
                continue;
            }

            if (parentInfo.residentChildCount == 0u)
            {
                RemoveSlotFromLru(parentSlot);
            }

            parentInfo.residentChildCount++;
        }
    }

    internal void ReleaseParentReferences(uint childGlobalPageID)
    {
        if (!TryResolvePage(childGlobalPageID, out var mesh, out var localPageIndex, out _))
        {
            return;
        }

        if (!mesh.TryGetCachedPageParentIndices(localPageIndex, out var parents) || parents.IsEmpty)
        {
            return;
        }

        var baseGlobalPageOffset = childGlobalPageID - localPageIndex;
        for (var p = 0; p < parents.Length; p++)
        {
            var parentSlot = _pageTable.GetPhysicalSlot(baseGlobalPageOffset + parents[p]);
            if (parentSlot >= (uint)_slotInfos.Length)
            {
                continue;
            }

            ref var parentInfo = ref _slotInfos[(int)parentSlot];
            if (parentInfo.isPinned || parentInfo.residentChildCount == 0u)
            {
                continue;
            }

            parentInfo.residentChildCount--;
            if (parentInfo.residentChildCount == 0u && !parentInfo.inFlight && parentInfo.globalPageID != GPUPageTable.PAGE_NOT_RESIDENT)
            {
                parentInfo.lastUsedFrame = _currentFrame;
                MoveSlotToLruTail(parentSlot);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        ReleaseTranscodeShaderAsset();

        for (var i = 0; i < _pendingRootUploads.Count; i++)
        {
            _pendingRootUploads[i].Dispose();
        }

        if (_uploadRingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_uploadRingBuffer.AsResource());
        }

        if (_transcodeJobsRingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_transcodeJobsRingBuffer.AsResource());
        }

        if (_transcodeParentsRingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_transcodeParentsRingBuffer.AsResource());
        }

        if (_transcodeWorkItemsRingBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_transcodeWorkItemsRingBuffer.AsResource());
        }

        if (_streamingRequestsGpuBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_streamingRequestsGpuBuffer.AsResource());
        }

        if (_streamingRequestsBitmaskGpuBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_streamingRequestsBitmaskGpuBuffer.AsResource());
        }

        if (_residencyTouchBitmaskGpuBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_residencyTouchBitmaskGpuBuffer.AsResource());
        }

        if (_streamingRequestsReadbackBuffers.IsCreated)
        {
            for (var i = 0; i < _streamingRequestsReadbackBuffers.Length; i++)
            {
                if (_streamingRequestsReadbackBuffers[i].IsValid)
                {
                    _resourceDatabase.ReleaseResource(_streamingRequestsReadbackBuffers[i].AsResource());
                }
            }
        }

        if (_residencyTouchReadbackBuffers.IsCreated)
        {
            for (var i = 0; i < _residencyTouchReadbackBuffers.Length; i++)
            {
                if (_residencyTouchReadbackBuffers[i].IsValid)
                {
                    _resourceDatabase.ReleaseResource(_residencyTouchReadbackBuffers[i].AsResource());
                }
            }
        }

        _registeredMeshes.Clear();

        _pagePool.Dispose();
        _pageTable.Dispose();
        _pagePoolMappingFence?.Dispose();

        _slotInfos.Dispose();
        _pendingRequests.Dispose();
        _pendingRequestIndices.Dispose();
        _topCandidates.Dispose();
        _pendingRootUploads.Dispose();
        _decodeTasks.Dispose();
        _inFlightBatch.Dispose();
        _uploadedMeshesThisFrame.Dispose();
        _releasedOrReplacedMeshes.Dispose();
        _transcodeJobsScratch.Dispose();
        _transcodeParentsScratch.Dispose();
        _transcodeWorkItemsScratch.Dispose();
        _deferredParentRequestsScratch.Dispose();
        _zeroBitmaskBuffer.Dispose();
        _zeroTouchBitmaskBuffer.Dispose();
        _streamingRequestsReadbackBuffers.Dispose();
        _residencyTouchReadbackBuffers.Dispose();
    }
}
