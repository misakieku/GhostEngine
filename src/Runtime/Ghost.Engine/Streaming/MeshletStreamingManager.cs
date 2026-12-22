using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;
using System.Buffers;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

public sealed unsafe class MeshletStreamingManager : IDisposable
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
                    var rented = ArrayPool<byte>.Shared.Rent(task.compressedSize);
                    try
                    {
                        var compressedSpan = rented.AsSpan(0, task.compressedSize);
                        var readRes = pageReader.Read(in req, compressedSpan);
                        if (readRes.IsSuccess && ZstandardDecoder.TryDecompress(compressedSpan, dstSpan, out var decoded) && decoded == task.uncompressedSize)
                        {
                            task.bytesDecoded = decoded;
                            return;
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }

                    task.bytesDecoded = 0;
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
        var uploadRingBytes = (ulong)_uploadRingSlotCount * (ulong)_maxPagesPerFrame * (ulong)MeshletPageConstants.PAGE_SIZE;
        _uploadRingBuffer = resourceAllocator.CreateBuffer(new BufferDesc
        {
            Size = uploadRingBytes,
            Stride = 4,
            Usage = BufferUsage.Upload | BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        }, "Meshlet_UploadRing");

        _transcodeParentsPerSlot = Math.Max(64, _maxPagesPerFrame * 16);
        _transcodeWorkItemsPerSlot = Math.Max(64, _maxPagesPerFrame * 16);
        _transcodeJobsRingBuffer = CreateUploadSrvRingBuffer((ulong)_uploadRingSlotCount * (ulong)_maxPagesPerFrame * (ulong)sizeof(TranscodePageDesc), "MeshletTranscode_JobsRing");
        _transcodeParentsRingBuffer = CreateUploadSrvRingBuffer((ulong)_uploadRingSlotCount * (ulong)_transcodeParentsPerSlot * (ulong)sizeof(TranscodeParentEntry), "MeshletTranscode_ParentsRing");
        _transcodeWorkItemsRingBuffer = CreateUploadSrvRingBuffer((ulong)_uploadRingSlotCount * (ulong)_transcodeWorkItemsPerSlot * (ulong)sizeof(TranscodeWorkItem), "MeshletTranscode_WorkItemsRing");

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
                MoveSlotToLruTail(slot);
            }
        }
    }

    internal void SetTranscodeShaderForTesting(Handle<ComputeShader> transcodeShader)
    {
        _transcodeShader = transcodeShader;
    }

    internal void ReleaseTranscodeShaderAsset()
    {
        if (_transcodeShaderAssetId != Guid.Empty && _assetManager != null)
        {
            _assetManager.ReleaseAsset(_transcodeShaderAssetId);
            _transcodeShaderAssetId = Guid.Empty;
            _transcodeShaderEntry = null;
            _transcodeShader = Handle<ComputeShader>.Invalid;
        }
    }

    private bool EnsureTranscodeShader()
    {
        if (_transcodeShader.IsValid)
        {
            return true;
        }

        if (_assetManager == null)
        {
            return false;
        }

        if (_transcodeShaderEntry == null)
        {
            if (!_assetManager.TryResolveAsset(TRANSCODE_SHADER_PATH, out var entry))
            {
                return false;
            }

            _transcodeShaderAssetId = entry.AssetId;
            _transcodeShaderEntry = entry;
        }

        if (_transcodeShaderEntry.State == AssetState.Ready)
        {
            _transcodeShaderEntry.ReadAssetData(ref _transcodeShader);
            return _transcodeShader.IsValid;
        }

        return false;
    }

    internal uint RegisterMesh(MeshAssetEntry mesh, uint pageCount, ReadOnlySpan<byte> rootPage0Data, ResourceManager? resourceManager = null, ICommandBuffer? copyCommandBuffer = null, bool pinRootInPool = true)
    {
        lock (_registeredMeshes)
        {
            var baseOffset = _pageTable.AllocatePageRange(pageCount);

            if (pinRootInPool)
            {
                if (!_pagePool.TryAllocateSlot(out var rootSlot))
                {
                    Logger.Error("GPUPagePool exhausted during Root Page 0 allocation!");
                    rootSlot = 0;
                }

                RemoveSlotFromLru(rootSlot);
                _slotInfos[rootSlot] = new SlotInfo
                {
                    globalPageID = baseOffset,
                    lastUsedFrame = ulong.MaxValue,
                    lruPrev = INVALID_LRU_SLOT,
                    lruNext = INVALID_LRU_SLOT,
                    isPinned = true, // Permanently pinned!
                    inFlight = false,
                    inLru = false,
                };

                _pageTable.SetPageResidency(baseOffset, rootSlot);

                if (!rootPage0Data.IsEmpty)
                {
                    if (copyCommandBuffer != null && copyCommandBuffer.Type == CommandBufferType.Copy && resourceManager != null)
                    {
                        var dstOffset = rootSlot * (uint)MeshletPageConstants.PAGE_SIZE;
                        UploadBufferRange(resourceManager, _resourceDatabase, copyCommandBuffer, _pagePool.Buffer, rootPage0Data, dstOffset);
                    }
                    else
                    {
                        var copy = new UnsafeArray<byte>(rootPage0Data.Length, AllocationHandle.Persistent);
                        copy.CopyFrom(rootPage0Data);

                        _pendingRootUploads.Add(new PendingRootUpload
                        {
                            physicalSlot = rootSlot,
                            meshHandle = mesh.MeshHandle,
                            data = copy,
                        });
                    }
                }
            }
            else
            {
                // Root Page 0 stays compactly inside Mesh_Buffer without pinning a 128 KB GPUPagePool slot.
                _pageTable.SetPageResidency(baseOffset, MeshletPageConstants.ROOT_PAGE_IN_MESH_BUFFER);
            }

            for (var p = 1u; p < pageCount; p++)
            {
                _pageTable.SetPageResidency(baseOffset + p, GPUPageTable.PAGE_NOT_RESIDENT);
            }

            var registered = new RegisteredMesh
            {
                mesh = mesh,
                baseGlobalPageOffset = baseOffset,
                pageCount = pageCount,
                generation = _nextGeneration++,
            };

            // Keep _registeredMeshes sorted by baseGlobalPageOffset for binary search in TryResolvePageUnlocked.
            var insertIndex = _registeredMeshes.Count;
            while (insertIndex > 0 && _registeredMeshes[insertIndex - 1].baseGlobalPageOffset > baseOffset)
            {
                insertIndex--;
            }

            _registeredMeshes.Insert(insertIndex, registered);

            return baseOffset;
        }
    }

    internal void RebindMeshEntry(uint baseGlobalPageOffset, MeshAssetEntry liveMesh)
    {
        lock (_registeredMeshes)
        {
            for (var i = 0; i < _registeredMeshes.Count; i++)
            {
                if (_registeredMeshes[i].baseGlobalPageOffset == baseGlobalPageOffset)
                {
                    var entry = _registeredMeshes[i];
                    entry.mesh = liveMesh;
                    _registeredMeshes[i] = entry;
                    break;
                }
            }
        }
    }

    internal void NotifyRootUploadComplete(Handle<Mesh> meshHandle)
    {
        _needPoolCacheInvalidate = true;
        RecordUploadedMesh(meshHandle);
    }

    internal void UnregisterMesh(uint baseGlobalPageOffset)
    {
        lock (_registeredMeshes)
        {
            for (var i = 0; i < _registeredMeshes.Count; i++)
            {
                if (_registeredMeshes[i].baseGlobalPageOffset == baseGlobalPageOffset)
                {
                    var entry = _registeredMeshes[i];
                    for (var p = 0u; p < entry.pageCount; p++)
                    {
                        var globalPageID = baseGlobalPageOffset + p;
                        var slot = _pageTable.GetPhysicalSlot(globalPageID);
                        if (slot != GPUPageTable.PAGE_NOT_RESIDENT)
                        {
                            if (slot < (uint)_slotInfos.Length)
                            {
                                RemoveSlotFromLru(slot);
                                _slotInfos[slot].isPinned = false;
                                _slotInfos[slot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
                                _pagePool.FreeSlot(slot);
                            }
                            _pageTable.SetPageResidency(globalPageID, GPUPageTable.PAGE_NOT_RESIDENT);
                        }
                    }

                    // Mark any in-flight slots belonging to this mesh so FinalizeInFlightBatch frees them once CopyQueue finishes.
                    var hasInFlight = false;
                    for (var slot = 0u; slot < (uint)_slotInfos.Length; slot++)
                    {
                        if (_slotInfos[slot].inFlight &&
                            _slotInfos[slot].globalPageID >= baseGlobalPageOffset &&
                            _slotInfos[slot].globalPageID < baseGlobalPageOffset + entry.pageCount)
                        {
                            _slotInfos[slot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
                            hasInFlight = true;
                        }
                    }

                    // Drop any queued requests pointing at the unregistered page range.
                    for (var r = _pendingRequests.Count - 1; r >= 0; r--)
                    {
                        var reqPage = _pendingRequests[r].globalPageID;
                        if (reqPage >= baseGlobalPageOffset && reqPage < baseGlobalPageOffset + entry.pageCount)
                        {
                            RemovePendingRequest(reqPage);
                        }
                    }

                    _registeredMeshes.RemoveAt(i);
                    if (hasInFlight)
                    {
                        _pendingFreePageRanges.Add((baseGlobalPageOffset, entry.pageCount));
                    }
                    else
                    {
                        _pageTable.FreePageRange(baseGlobalPageOffset, entry.pageCount);
                    }
                    break;
                }
            }
        }
    }

    internal void EnqueueRequests(ReadOnlySpan<uint> requestedGlobalPageIDs)
    {
        if (requestedGlobalPageIDs.IsEmpty)
        {
            return;
        }

        lock (_registeredMeshes)
        {
            for (var i = 0; i < requestedGlobalPageIDs.Length; i++)
            {
                var pageID = requestedGlobalPageIDs[i];
                var currentSlot = _pageTable.GetPhysicalSlot(pageID);

                if (currentSlot != GPUPageTable.PAGE_NOT_RESIDENT)
                {
                    TouchSlot(currentSlot);
                    RemovePendingRequest(pageID);
                    continue;
                }

                if (_pendingRequestIndices.TryGetValue(pageID, out var existingIndex))
                {
                    ref var existing = ref _pendingRequests[existingIndex];
                    existing.lastRequestedFrame = _currentFrame;
                    continue;
                }

                var lodLevel = TryResolvePageUnlocked(pageID, out var mesh, out var localPageIndex)
                    ? mesh.GetPageLodLevel(localPageIndex)
                    : (byte)0;

                var index = _pendingRequests.Count;
                _pendingRequests.Add(new PendingRequest
                {
                    globalPageID = pageID,
                    lastRequestedFrame = _currentFrame,
                    arrivalSeq = ++_requestSequence,
                    lodLevel = lodLevel,
                });
                _pendingRequestIndices.Add(pageID, index);
            }
        }
    }

    private void EnsureRequestBitmaskCapacity()
    {
        var tableCapacity = _pageTable.Capacity;
        if (tableCapacity <= _bitmaskTableCapacity)
        {
            return;
        }

        _bitmaskTableCapacity = tableCapacity;
        _bitmaskBufferSize = (tableCapacity + 31u) / 32u * 4u;

        _zeroBitmaskBuffer.Dispose();
        _zeroBitmaskBuffer = new UnsafeArray<byte>((int)_bitmaskBufferSize, AllocationHandle.Persistent, AllocationOption.Clear);

        if (_streamingRequestsBitmaskGpuBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_streamingRequestsBitmaskGpuBuffer.AsResource());
        }

        var bitmaskDesc = new BufferDesc
        {
            Size = _bitmaskBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };

        _streamingRequestsBitmaskGpuBuffer = _resourceAllocator.CreateBuffer(in bitmaskDesc, "StreamingRequests_Bitmask_GPU");
        _streamingRequestsBitmaskInUav = false;
    }

    internal void Update(scoped in RenderContext context, ICommandBuffer commandBuffer)
    {
        _currentFrame++;
        _activeEvictionsThisFrame = 0u;

        if (_pagePoolMappingFence != null && _renderDevice != null && _pagePool.ConsumePendingMappingSync(out var mappingFenceVal))
        {
            _renderDevice.GraphicsQueue.Wait(_pagePoolMappingFence, mappingFenceVal);
        }

        EnsureRequestBitmaskCapacity();

        // Finalize previous CopyQueue page batch once its GPU copy has completed.
        if (_pendingCopySubmission.IsValid && context.FrameScheduler.IsComplete(_pendingCopySubmission))
        {
            FinalizeInFlightBatch();
            _pendingCopySubmission = default;
        }

        // Asynchronous, zero-stall readback of Frame N-Ring missing page requests and GPU residency touches.
        if (_currentFrame > (ulong)_streamingRequestsReadbackBuffers.Length && _streamingRequestsReadbackBuffers.Length > 0)
        {
            var readbackSlot = context.FrameIndex % _streamingRequestsReadbackBuffers.Length;
            var currentReadback = _streamingRequestsReadbackBuffers[readbackSlot];
            var pData = (uint*)context.ResourceDatabase.MapResource(currentReadback.AsResource(), 0, null);
            if (pData != null)
            {
                var reqCount = Math.Min(pData[0], _maxRequestsPerFrame);
                if (reqCount > 0)
                {
                    EnqueueRequests(new ReadOnlySpan<uint>(pData + 1, (int)reqCount));
                }
                context.ResourceDatabase.UnmapResource(currentReadback.AsResource(), 0, null);
            }

            if (_residencyTouchReadbackBuffers.IsCreated && readbackSlot < _residencyTouchReadbackBuffers.Length)
            {
                var touchReadback = _residencyTouchReadbackBuffers[readbackSlot];
                var pTouch = (uint*)context.ResourceDatabase.MapResource(touchReadback.AsResource(), 0, null);
                if (pTouch != null)
                {
                    ApplyResidencyTouches(new ReadOnlySpan<uint>(pTouch, (int)TouchBitmaskWordCount));
                    context.ResourceDatabase.UnmapResource(touchReadback.AsResource(), 0, null);
                }
            }
        }

        // Process fallback Root Page uploads on GraphicsQueue only when CopyQueue has no active batch on _pagePool.
        var hadRootUploads = _pendingRootUploads.Count > 0 && !_pendingCopySubmission.IsValid;
        if (hadRootUploads)
        {
            if (_pagePoolInShaderResource)
            {
                commandBuffer.Barrier(BarrierDesc.Buffer(
                    _pagePool.Buffer,
                    syncBefore: BarrierSync.AllShading,
                    syncAfter: BarrierSync.Copy,
                    accessBefore: BarrierAccess.ShaderResource,
                    accessAfter: BarrierAccess.CopyDest));
                _pagePoolInShaderResource = false;
            }

            for (var i = 0; i < _pendingRootUploads.Count; i++)
            {
                ref var rootUpload = ref _pendingRootUploads[i];
                var dstOffset = rootUpload.physicalSlot * MeshletPageConstants.PAGE_SIZE;
                UploadBufferRange(context.ResourceManager, context.ResourceDatabase, commandBuffer, _pagePool.Buffer, rootUpload.data.AsSpan(), dstOffset);
                RecordUploadedMesh(rootUpload.meshHandle);
                rootUpload.Dispose();
            }

            _pendingRootUploads.Clear();

            commandBuffer.Barrier(BarrierDesc.Buffer(
                _pagePool.Buffer,
                syncBefore: BarrierSync.Copy,
                syncAfter: BarrierSync.AllShading,
                accessBefore: BarrierAccess.CopyDest,
                accessAfter: BarrierAccess.ShaderResource));
            _pagePoolInShaderResource = true;
            _needPoolCacheInvalidate = false;
        }

        // Schedule next streaming page batch (GPU transcode for deduplicated disk pages, CopyQueue for raw/legacy pages).
        var evaluatedScheduling = !_pendingCopySubmission.IsValid;
        if (evaluatedScheduling && _pendingRequests.Count > 0)
        {
            SchedulePageUploadBatch(context, commandBuffer);
        }

        if (evaluatedScheduling)
        {
            UpdatePressureGuardState();
        }

        // Ensure GraphicsQueue caches see any newly completed CopyQueue writes before _pageTable points to them.
        if (_needPoolCacheInvalidate || !_pagePoolInShaderResource)
        {
            commandBuffer.Barrier(BarrierDesc.Buffer(
                _pagePool.Buffer,
                syncBefore: BarrierSync.None,
                syncAfter: BarrierSync.AllShading,
                accessBefore: BarrierAccess.NoAccess,
                accessAfter: BarrierAccess.ShaderResource));
            _pagePoolInShaderResource = true;
            _needPoolCacheInvalidate = false;
        }

        // Flush dirty residency entries (including immediate quarantine-safe evictions and newly completed CopyQueue pages).
        _pageTable.FlushUpdates(context.ResourceManager, context.ResourceDatabase, commandBuffer);

        // Reset GPU streaming request counter, dedup bitmask, and residency touch bitmask for the upcoming frame.
        ClearBufferRangeForUav(context.ResourceManager, context.ResourceDatabase, commandBuffer, _streamingRequestsGpuBuffer, stackalloc uint[] { 0 }, ref _streamingRequestsInUav);
        ClearBufferRangeForUav(context.ResourceManager, context.ResourceDatabase, commandBuffer, _streamingRequestsBitmaskGpuBuffer, _zeroBitmaskBuffer.AsSpan(), ref _streamingRequestsBitmaskInUav);
        ClearBufferRangeForUav(context.ResourceManager, context.ResourceDatabase, commandBuffer, _residencyTouchBitmaskGpuBuffer, _zeroTouchBitmaskBuffer.AsSpan(), ref _residencyTouchInUav);
    }

    private void FinalizeInFlightBatch()
    {
        for (var i = 0; i < _inFlightBatch.Count; i++)
        {
            ref readonly var item = ref _inFlightBatch[i];
            if (item.physicalSlot >= (uint)_slotInfos.Length)
            {
                continue;
            }

            ref var slot = ref _slotInfos[(int)item.physicalSlot];
            if (!slot.inFlight)
            {
                continue;
            }

            slot.inFlight = false;
            if (slot.globalPageID != item.globalPageID || !TryResolvePage(item.globalPageID, out _, out _, out var liveGeneration) || liveGeneration != item.generation)
            {
                // Mesh was unregistered or replaced while CopyQueue was uploading this slot.
                slot.globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
                _pagePool.FreeSlot(item.physicalSlot);
                continue;
            }

            slot.lastUsedFrame = _currentFrame;
            MoveSlotToLruTail(item.physicalSlot);
            _pageTable.SetPageResidency(item.globalPageID, item.physicalSlot);
            RecordUploadedMesh(item.meshHandle);
        }

        if (_pendingFreePageRanges.Count > 0)
        {
            lock (_registeredMeshes)
            {
                for (var i = 0; i < _pendingFreePageRanges.Count; i++)
                {
                    var range = _pendingFreePageRanges[i];
                    _pageTable.FreePageRange(range.baseOffset, range.pageCount);
                }
                _pendingFreePageRanges.Clear();
            }
        }

        _inFlightBatch.Clear();
        _needPoolCacheInvalidate = true;
    }

    private void SchedulePageUploadBatch(scoped in RenderContext context, ICommandBuffer graphicsCommandBuffer)
    {
        var selectedCount = SelectTopPendingRequests();
        if (selectedCount == 0)
        {
            return;
        }

        var currentUploadSlot = _uploadRingCursor % _uploadRingSlotCount;
        var ringBaseOffsetBytes = (ulong)currentUploadSlot * (ulong)_maxPagesPerFrame * (ulong)MeshletPageConstants.PAGE_SIZE;

        _deferredParentRequestsScratch.Clear();
        var taskCount = 0;
        var hasBatchMode = false;
        var batchIsDeduplicated = false;

        // Partition dedup vs. raw pages before CPU decoding so no decoded payload is discarded due to mixed queues.
        for (var i = 0; i < selectedCount; i++)
        {
            var pageID = _topCandidates[i].globalPageID;

            if (_pageTable.GetPhysicalSlot(pageID) != GPUPageTable.PAGE_NOT_RESIDENT)
            {
                RemovePendingRequest(pageID);
                continue;
            }

            if (!TryResolvePage(pageID, out var mesh, out var localPageIndex, out var generation))
            {
                RemovePendingRequest(pageID);
                continue;
            }

            if (!mesh.TryGetPageReadDesc(localPageIndex, out var pSrc, out var fileId, out var fileOffset, out var compressedSize, out var uncompressedSize, out var compressionMethod, out var isDeduplicated))
            {
                RemovePendingRequest(pageID);
                continue;
            }

            if (!hasBatchMode)
            {
                if (isDeduplicated && !EnsureTranscodeShader())
                {
                    continue;
                }

                hasBatchMode = true;
                batchIsDeduplicated = isDeduplicated;
            }
            else if (isDeduplicated != batchIsDeduplicated)
            {
                continue;
            }

            if (isDeduplicated)
            {
                // If parent dependencies are already cached, defer until all parents are resident before decompressing again.
                if (mesh.TryGetCachedPageParentIndices(localPageIndex, out var cachedParents))
                {
                    var baseGlobal = pageID - localPageIndex;
                    if (!CheckAndTouchParents(baseGlobal, cachedParents))
                    {
                        continue;
                    }
                }
            }

            _decodeTaskMeshes[taskCount] = mesh;
            _decodeTasks[taskCount] = new PageDecodeTask
            {
                globalPageID = pageID,
                physicalSlot = GPUPageTable.PAGE_NOT_RESIDENT,
                meshHandle = mesh.MeshHandle,
                generation = generation,
                localPageIndex = localPageIndex,
                uploadBufferOffsetBytes = ringBaseOffsetBytes + (ulong)taskCount * (ulong)MeshletPageConstants.PAGE_SIZE,
                pSrc = pSrc,
                fileId = fileId,
                fileOffset = fileOffset,
                compressedSize = compressedSize,
                uncompressedSize = uncompressedSize,
                compressionMethod = compressionMethod,
                bytesDecoded = 0,
                isDeduplicated = isDeduplicated,
            };
            taskCount++;
        }

        if (taskCount == 0)
        {
            if (_deferredParentRequestsScratch.Count > 0)
            {
                EnqueueRequests(_deferredParentRequestsScratch.AsSpan());
            }
            return;
        }

        var pTasks = (PageDecodeTask*)_decodeTasks.GetUnsafePtr();
        var pUploadRing = (byte*)_resourceDatabase.MapResource(_uploadRingBuffer.AsResource(), 0, null);
        if (pUploadRing == null)
        {
            return;
        }

        var decodeJob = new PageDecodeJob
        {
            tasks = pTasks,
            pUploadBase = pUploadRing,
            pageReader = _pageReader,
        };

        if (taskCount > 1 && _jobScheduler != null)
        {
            var decodeHandle = _jobScheduler.ScheduleParallelFor(ref decodeJob, taskCount, 1, JobPriority.High);
            _jobScheduler.Wait(decodeHandle);
        }
        else
        {
            JobExecutionContext execCtx = default;
            for (var i = 0; i < taskCount; i++)
            {
                decodeJob.Execute(i, in execCtx);
            }
        }

        _transcodeJobsScratch.Clear();
        _transcodeParentsScratch.Clear();
        _transcodeWorkItemsScratch.Clear();
        var hasCopyQueueTasks = false;
        var parentStack = stackalloc uint[DiskPageCodec.MAX_PARENT_PAGES];

        // First pass: resolve & touch all resident parents so LRU eviction cannot reclaim any parent needed by this batch.
        for (var i = 0; i < taskCount; i++)
        {
            ref var task = ref pTasks[i];
            if (task.bytesDecoded <= 0)
            {
                RemovePendingRequest(task.globalPageID);
                continue;
            }

            if (!task.isDeduplicated)
            {
                hasCopyQueueTasks = true;
                continue;
            }

            var mesh = _decodeTaskMeshes[i]!;
            var diskSpan = new ReadOnlySpan<byte>(pUploadRing + task.uploadBufferOffsetBytes, task.bytesDecoded);
            if (!DiskPageCodec.TryReadParentPageIndices(diskSpan, new Span<uint>(parentStack, DiskPageCodec.MAX_PARENT_PAGES), out var parentCount))
            {
                task.bytesDecoded = 0;
                RemovePendingRequest(task.globalPageID);
                continue;
            }

            var parentSpan = new ReadOnlySpan<uint>(parentStack, parentCount);
            mesh.CachePageParentIndices(task.localPageIndex, parentSpan);

            var baseGlobal = task.globalPageID - task.localPageIndex;
            if (!CheckAndTouchParents(baseGlobal, parentSpan))
            {
                // Defer child until parent pages are resident; keep pending request alive.
                task.bytesDecoded = 0;
            }
        }

        _resourceDatabase.UnmapResource(_uploadRingBuffer.AsResource(), 0, null);

        // Second pass: allocate physical pool slots and build GPU transcode jobs (for dedup pages).
        for (var i = 0; i < taskCount; i++)
        {
            ref var task = ref pTasks[i];
            if (task.bytesDecoded <= 0)
            {
                continue;
            }

            if (!task.isDeduplicated)
            {
                if (!TryAllocateOrEvictSlot(task.globalPageID, out var copySlot))
                {
                    task.bytesDecoded = 0;
                    continue;
                }

                RemovePendingRequest(task.globalPageID);
                task.physicalSlot = copySlot;
                RemoveSlotFromLru(copySlot);
                _slotInfos[copySlot] = new SlotInfo
                {
                    globalPageID = task.globalPageID,
                    lastUsedFrame = _currentFrame,
                    lruPrev = INVALID_LRU_SLOT,
                    lruNext = INVALID_LRU_SLOT,
                    isPinned = false,
                    inFlight = true,
                    inLru = false,
                };
                continue;
            }

            var mesh = _decodeTaskMeshes[i]!;
            if (!mesh.TryGetMeshRawBufferBindlessIndex(context.ResourceManager, _resourceDatabase, out var rawMeshSrv))
            {
                continue;
            }

            if (!TryAllocateOrEvictSlot(task.globalPageID, out var dstSlot))
            {
                task.bytesDecoded = 0;
                continue;
            }

            mesh.TryGetCachedPageParentIndices(task.localPageIndex, out var parents);
            var baseGlobal = task.globalPageID - task.localPageIndex;
            var parentTableOffset = (uint)_transcodeParentsScratch.Count;

            for (var p = 0; p < parents.Length; p++)
            {
                var parentLocal = parents[p];
                var parentSlot = _pageTable.GetPhysicalSlot(baseGlobal + parentLocal);
                _transcodeParentsScratch.Add(new TranscodeParentEntry
                {
                    physicalSlot = parentSlot,
                    meshletStartIndex = mesh.GetPageMeshletStart(parentLocal),
                });
            }

            var mlCount = mesh.GetPageMeshletCount(task.localPageIndex);
            var jobIndex = (uint)_transcodeJobsScratch.Count;

            _transcodeJobsScratch.Add(new TranscodePageDesc
            {
                diskPageByteOffset = (uint)task.uploadBufferOffsetBytes,
                dstPoolByteOffset = dstSlot * (uint)MeshletPageConstants.PAGE_SIZE,
                rootPageBufferOffset = mesh.RootPageBufferOffset,
                meshRawBufferSrv = rawMeshSrv,
                pageIndex = task.localPageIndex,
                meshletCount = mlCount,
                parentTableOffset = parentTableOffset,
                parentPageCount = (uint)parents.Length,
            });

            for (var ml = 0u; ml < mlCount; ml++)
            {
                _transcodeWorkItemsScratch.Add(new TranscodeWorkItem
                {
                    jobIndex = jobIndex,
                    localMeshletIndex = ml,
                });
            }

            RemovePendingRequest(task.globalPageID);
            task.physicalSlot = dstSlot;
            RemoveSlotFromLru(dstSlot);
            _slotInfos[dstSlot] = new SlotInfo
            {
                globalPageID = task.globalPageID,
                lastUsedFrame = _currentFrame,
                lruPrev = INVALID_LRU_SLOT,
                lruNext = INVALID_LRU_SLOT,
                isPinned = false,
                inFlight = false,
                inLru = false,
            };
            MoveSlotToLruTail(dstSlot);
        }

        if (_deferredParentRequestsScratch.Count > 0)
        {
            EnqueueRequests(_deferredParentRequestsScratch.AsSpan());
        }

        var dispatchedAny = false;
        if (_transcodeJobsScratch.Count > 0 && _transcodeWorkItemsScratch.Count > 0)
        {
            if (_transcodeParentsScratch.Count > _transcodeParentsPerSlot)
            {
                _transcodeParentsPerSlot = Math.Max(_transcodeParentsPerSlot * 2, _transcodeParentsScratch.Count);
                if (_transcodeParentsRingBuffer.IsValid)
                {
                    _resourceDatabase.ReleaseResource(_transcodeParentsRingBuffer.AsResource());
                }
                _transcodeParentsRingBuffer = CreateUploadSrvRingBuffer((ulong)_uploadRingSlotCount * (ulong)_transcodeParentsPerSlot * (ulong)sizeof(TranscodeParentEntry), "MeshletTranscode_ParentsRing");
            }

            if (_transcodeWorkItemsScratch.Count > _transcodeWorkItemsPerSlot)
            {
                _transcodeWorkItemsPerSlot = Math.Max(_transcodeWorkItemsPerSlot * 2, _transcodeWorkItemsScratch.Count);
                if (_transcodeWorkItemsRingBuffer.IsValid)
                {
                    _resourceDatabase.ReleaseResource(_transcodeWorkItemsRingBuffer.AsResource());
                }
                _transcodeWorkItemsRingBuffer = CreateUploadSrvRingBuffer((ulong)_uploadRingSlotCount * (ulong)_transcodeWorkItemsPerSlot * (ulong)sizeof(TranscodeWorkItem), "MeshletTranscode_WorkItemsRing");
            }

            var jobsBaseOffset = (ulong)currentUploadSlot * (ulong)_maxPagesPerFrame * (ulong)sizeof(TranscodePageDesc);
            var parentsBaseOffset = (ulong)currentUploadSlot * (ulong)_transcodeParentsPerSlot * (ulong)sizeof(TranscodeParentEntry);
            var workItemsBaseOffset = (ulong)currentUploadSlot * (ulong)_transcodeWorkItemsPerSlot * (ulong)sizeof(TranscodeWorkItem);

            var jobsBytes = (nuint)(_transcodeJobsScratch.Count * sizeof(TranscodePageDesc));
            var pJobs = (byte*)context.ResourceDatabase.MapResource(_transcodeJobsRingBuffer.AsResource(), 0, null) + jobsBaseOffset;
            MemoryUtility.MemCpy(pJobs, _transcodeJobsScratch.GetUnsafePtr(), jobsBytes);
            context.ResourceDatabase.UnmapResource(_transcodeJobsRingBuffer.AsResource(), 0, null);

            var pParents = (byte*)context.ResourceDatabase.MapResource(_transcodeParentsRingBuffer.AsResource(), 0, null) + parentsBaseOffset;
            if (_transcodeParentsScratch.Count > 0)
            {
                MemoryUtility.MemCpy(pParents, _transcodeParentsScratch.GetUnsafePtr(), (nuint)(_transcodeParentsScratch.Count * sizeof(TranscodeParentEntry)));
            }
            context.ResourceDatabase.UnmapResource(_transcodeParentsRingBuffer.AsResource(), 0, null);

            var workItemsBytes = (nuint)(_transcodeWorkItemsScratch.Count * sizeof(TranscodeWorkItem));
            var pWorkItems = (byte*)context.ResourceDatabase.MapResource(_transcodeWorkItemsRingBuffer.AsResource(), 0, null) + workItemsBaseOffset;
            MemoryUtility.MemCpy(pWorkItems, _transcodeWorkItemsScratch.GetUnsafePtr(), workItemsBytes);
            context.ResourceDatabase.UnmapResource(_transcodeWorkItemsRingBuffer.AsResource(), 0, null);

            if (_pagePoolInShaderResource)
            {
                graphicsCommandBuffer.Barrier(BarrierDesc.Buffer(
                    _pagePool.Buffer,
                    syncBefore: BarrierSync.AllShading,
                    syncAfter: BarrierSync.ComputeShading,
                    accessBefore: BarrierAccess.ShaderResource,
                    accessAfter: BarrierAccess.UnorderedAccess));
                _pagePoolInShaderResource = false;
            }

            var props = new MeshletPageTranscodeProperties
            {
                diskPagesBufferSrv = _resourceDatabase.GetBindlessIndex(_uploadRingBuffer.AsResource()),
                pagePoolBufferUav = _resourceDatabase.GetBindlessIndex(_pagePool.Buffer.AsResource(), BindlessAccess.UnorderedAccess),
                transcodeJobsBufferSrv = _resourceDatabase.GetBindlessIndex(_transcodeJobsRingBuffer.AsResource()),
                transcodeParentsBufferSrv = _resourceDatabase.GetBindlessIndex(_transcodeParentsRingBuffer.AsResource()),
                transcodeWorkItemsBufferSrv = _resourceDatabase.GetBindlessIndex(_transcodeWorkItemsRingBuffer.AsResource()),
                jobsBaseOffsetBytes = (uint)jobsBaseOffset,
                parentsBaseOffsetBytes = (uint)parentsBaseOffset,
                workItemsBaseOffsetBytes = (uint)workItemsBaseOffset,
                workItemCount = (uint)_transcodeWorkItemsScratch.Count,
            };

            context.DispatchCompute(graphicsCommandBuffer, _transcodeShader, 0, in props, new uint3((uint)_transcodeWorkItemsScratch.Count, 1u, 1u));

            graphicsCommandBuffer.Barrier(BarrierDesc.Buffer(
                _pagePool.Buffer,
                syncBefore: BarrierSync.ComputeShading,
                syncAfter: BarrierSync.AllShading,
                accessBefore: BarrierAccess.UnorderedAccess,
                accessAfter: BarrierAccess.ShaderResource));
            _pagePoolInShaderResource = true;
            _needPoolCacheInvalidate = false;

            for (var i = 0; i < taskCount; i++)
            {
                ref readonly var task = ref pTasks[i];
                if (task.isDeduplicated && task.physicalSlot != GPUPageTable.PAGE_NOT_RESIDENT)
                {
                    _pageTable.SetPageResidency(task.globalPageID, task.physicalSlot);
                    RecordUploadedMesh(task.meshHandle);
                }
            }

            dispatchedAny = true;
        }

        if (hasCopyQueueTasks && !dispatchedAny)
        {
            var copyCmd = context.FrameScheduler.GetPooledCommandBuffer(CommandBufferType.Copy);
            copyCmd.Begin(context.CopyCommandAllocator);
            var recordedCopies = 0;

            for (var i = 0; i < taskCount; i++)
            {
                ref readonly var task = ref pTasks[i];
                if (task.isDeduplicated || task.bytesDecoded <= 0 || task.physicalSlot == GPUPageTable.PAGE_NOT_RESIDENT)
                {
                    continue;
                }

                var dstOffset = task.physicalSlot * (ulong)MeshletPageConstants.PAGE_SIZE;
                copyCmd.CopyBuffer(_pagePool.Buffer, _uploadRingBuffer, dstOffset, task.uploadBufferOffsetBytes, (ulong)task.bytesDecoded);
                recordedCopies++;

                _inFlightBatch.Add(new InFlightPageUpload
                {
                    globalPageID = task.globalPageID,
                    physicalSlot = task.physicalSlot,
                    meshHandle = task.meshHandle,
                    generation = task.generation,
                });
            }

            if (copyCmd.End().IsSuccess && recordedCopies > 0)
            {
                _pendingCopySubmission = context.FrameScheduler.Submit(copyCmd);
                dispatchedAny = true;
            }
            else
            {
                _inFlightBatch.Clear();
            }
        }

        if (dispatchedAny)
        {
            _uploadRingCursor++;
        }
    }

    private bool CheckAndTouchParents(uint baseGlobalPageOffset, ReadOnlySpan<uint> parentLocalPages)
    {
        var allResident = true;
        for (var p = 0; p < parentLocalPages.Length; p++)
        {
            var parentGlobal = baseGlobalPageOffset + parentLocalPages[p];
            var parentSlot = _pageTable.GetPhysicalSlot(parentGlobal);
            if (parentSlot == GPUPageTable.PAGE_NOT_RESIDENT)
            {
                allResident = false;
                _deferredParentRequestsScratch.Add(parentGlobal);
            }
            else
            {
                TouchSlot(parentSlot);
            }
        }

        return allResident;
    }

    private void ReleaseFailedBatch(PageDecodeTask* pTasks, int taskCount)
    {
        for (var i = 0; i < taskCount; i++)
        {
            var slot = pTasks[i].physicalSlot;
            _slotInfos[slot].inFlight = false;
            _slotInfos[slot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
            _pagePool.FreeSlot(slot);
        }
    }

    internal void ApplyResidencyTouches(ReadOnlySpan<uint> touchedSlotBitmask)
    {
        for (var wordIdx = 0; wordIdx < touchedSlotBitmask.Length; wordIdx++)
        {
            var mask = touchedSlotBitmask[wordIdx];
            while (mask != 0u)
            {
                var bit = BitOperations.TrailingZeroCount(mask);
                var slot = ((uint)wordIdx << 5) + (uint)bit;
                if (slot < (uint)_slotInfos.Length)
                {
                    TouchSlot(slot);
                }
                mask &= mask - 1u;
            }
        }
    }

    internal void RecordReadbackCopy(ICommandBuffer cmd, int frameIndex)
    {
        if (_streamingRequestsReadbackBuffers.Length == 0)
        {
            return;
        }

        var readbackSlot = frameIndex % _streamingRequestsReadbackBuffers.Length;
        var copyBytes = (ulong)(4 + _maxRequestsPerFrame * 4);
        RecordBufferReadbackCopy(cmd, _streamingRequestsReadbackBuffers[readbackSlot], _streamingRequestsGpuBuffer, copyBytes, ref _streamingRequestsInUav);

        if (_residencyTouchReadbackBuffers.IsCreated && readbackSlot < _residencyTouchReadbackBuffers.Length)
        {
            RecordBufferReadbackCopy(cmd, _residencyTouchReadbackBuffers[readbackSlot], _residencyTouchBitmaskGpuBuffer, _touchBitmaskBufferSize, ref _residencyTouchInUav);
        }
    }

    private static void ClearBufferRangeForUav<T>(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUBuffer> buffer, ReadOnlySpan<T> zeroData, ref bool inUavFlag)
        where T : unmanaged
    {
        if (inUavFlag)
        {
            cmd.Barrier(BarrierDesc.Buffer(buffer, syncBefore: BarrierSync.AllShading, syncAfter: BarrierSync.Copy, accessBefore: BarrierAccess.UnorderedAccess, accessAfter: BarrierAccess.CopyDest));
        }

        UploadBufferRange(resourceManager, resourceDatabase, cmd, buffer, zeroData, 0);
        cmd.Barrier(BarrierDesc.Buffer(buffer, syncBefore: BarrierSync.Copy, syncAfter: BarrierSync.AllShading, accessBefore: BarrierAccess.CopyDest, accessAfter: BarrierAccess.UnorderedAccess));
        inUavFlag = true;
    }

    private static void RecordBufferReadbackCopy(ICommandBuffer cmd, Handle<GPUBuffer> targetReadback, Handle<GPUBuffer> srcGpuBuffer, ulong copyBytes, ref bool inUavFlag)
    {
        cmd.Barrier(BarrierDesc.Buffer(srcGpuBuffer, syncBefore: BarrierSync.AllShading, syncAfter: BarrierSync.Copy, accessBefore: BarrierAccess.UnorderedAccess, accessAfter: BarrierAccess.CopySource));
        cmd.CopyBuffer(targetReadback, srcGpuBuffer, 0, 0, copyBytes);
        cmd.Barrier(BarrierDesc.Buffer(srcGpuBuffer, syncBefore: BarrierSync.Copy, syncAfter: BarrierSync.AllShading, accessBefore: BarrierAccess.CopySource, accessAfter: BarrierAccess.UnorderedAccess));
        inUavFlag = true;
    }

    private static void UploadBufferRange<T>(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUBuffer> buffer, ReadOnlySpan<T> data, uint byteOffset)
        where T : unmanaged
    {
        if (data.IsEmpty)
        {
            return;
        }

        var sizeInBytes = (nuint)(data.Length * sizeof(T));
        var uploadDesc = new BufferDesc
        {
            Size = sizeInBytes,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        };

        var uploadHandle = resourceManager.CreateTransientUploadBuffer(uploadDesc, out var srcOffset);
        fixed (T* pData = data)
        {
            var mappedData = resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
            MemoryUtility.MemCpy((byte*)mappedData + srcOffset, pData, sizeInBytes);
            resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);
        }

        cmd.CopyBuffer(buffer, uploadHandle, byteOffset, srcOffset, sizeInBytes);
    }

    private void RecordUploadedMesh(Handle<Mesh> meshHandle)
    {
        if (!meshHandle.IsValid)
        {
            return;
        }

        for (var i = 0; i < _uploadedMeshesThisFrame.Count; i++)
        {
            if (_uploadedMeshesThisFrame[i] == meshHandle)
            {
                return;
            }
        }

        _uploadedMeshesThisFrame.Add(meshHandle);
    }

    internal void ConsumeUploadedMeshes(List<Handle<Mesh>> dst)
    {
        if (_uploadedMeshesThisFrame.Count == 0)
        {
            return;
        }

        var span = _uploadedMeshesThisFrame.AsSpan();
        for (var i = 0; i < span.Length; i++)
        {
            dst.Add(span[i]);
        }
        _uploadedMeshesThisFrame.Clear();
    }

    private void RemovePendingRequest(uint globalPageID)
    {
        if (!_pendingRequestIndices.TryGetValue(globalPageID, out var index))
        {
            return;
        }

        var lastIndex = _pendingRequests.Count - 1;
        if (index != lastIndex)
        {
            var moved = _pendingRequests[lastIndex];
            _pendingRequests[index] = moved;
            _pendingRequestIndices[moved.globalPageID] = index;
        }

        _pendingRequests.RemoveAt(lastIndex);
        _pendingRequestIndices.Remove(globalPageID);
    }

    private void UpdatePressureGuardState()
    {
        _lastFrameActiveEvictions = _activeEvictionsThisFrame;

        if (_activeEvictionsThisFrame > 0u)
        {
            _consecutivePressureFrames++;
            if (_consecutivePressureFrames >= PRESSURE_TRIGGER_CONSECUTIVE_FRAMES)
            {
                _isUnderPressure = true;
                _dynamicLodErrorBias = Math.Min(MAX_DYNAMIC_LOD_ERROR_BIAS, _dynamicLodErrorBias + DYNAMIC_LOD_BIAS_STEP_UP);
            }
        }
        else
        {
            _consecutivePressureFrames = 0u;
            if (_dynamicLodErrorBias > 0.0f)
            {
                _dynamicLodErrorBias = Math.Max(0.0f, _dynamicLodErrorBias - DYNAMIC_LOD_BIAS_STEP_DOWN);
            }

            if (_dynamicLodErrorBias <= 0.0f)
            {
                _isUnderPressure = false;
            }
        }
    }

    private int SelectTopPendingRequests()
    {
        var count = _pendingRequests.Count;
        if (count == 0)
        {
            return 0;
        }

        var skipLod0 = _isUnderPressure;
        var selectedCount = 0;
        var capacity = _topCandidates.Length;
        var heapBuilt = false;

        for (var i = 0; i < count; i++)
        {
            ref readonly var candidate = ref _pendingRequests[i];
            if (skipLod0 && candidate.lodLevel == 0)
            {
                continue;
            }

            if (selectedCount < capacity)
            {
                _topCandidates[selectedCount++] = candidate;
                continue;
            }

            if (!heapBuilt)
            {
                for (var h = (selectedCount >> 1) - 1; h >= 0; h--)
                {
                    SiftDownMinHeap(h, selectedCount);
                }
                heapBuilt = true;
            }

            if (HasHigherPriority(in candidate, in _topCandidates[0]))
            {
                _topCandidates[0] = candidate;
                SiftDownMinHeap(0, selectedCount);
            }
        }

        if (selectedCount == 0)
        {
            return 0;
        }

        // Order top candidates highest-priority-first using simple insertion sort over the bounded batch (<= 128 items)
        for (var i = 1; i < selectedCount; i++)
        {
            var key = _topCandidates[i];
            var j = i - 1;
            while (j >= 0 && HasHigherPriority(in key, in _topCandidates[j]))
            {
                _topCandidates[j + 1] = _topCandidates[j];
                j--;
            }
            _topCandidates[j + 1] = key;
        }

        return selectedCount;
    }

    private void SiftDownMinHeap(int root, int heapSize)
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
            if (right < heapSize && HasHigherPriority(in _topCandidates[smallest], in _topCandidates[right]))
            {
                smallest = right;
            }

            if (!HasHigherPriority(in _topCandidates[root], in _topCandidates[smallest]))
            {
                break;
            }

            (_topCandidates[root], _topCandidates[smallest]) = (_topCandidates[smallest], _topCandidates[root]);
            root = smallest;
        }
    }

    private static bool HasHigherPriority(in PendingRequest a, in PendingRequest b)
    {
        if (a.lastRequestedFrame != b.lastRequestedFrame)
        {
            return a.lastRequestedFrame > b.lastRequestedFrame;
        }

        if (a.lodLevel != b.lodLevel)
        {
            return a.lodLevel > b.lodLevel;
        }

        if (a.globalPageID != b.globalPageID)
        {
            return a.globalPageID < b.globalPageID;
        }

        return a.arrivalSeq < b.arrivalSeq;
    }

    private bool TryResolvePage(uint globalPageID, out MeshAssetEntry mesh, out uint localPageIndex, out uint generation)
    {
        lock (_registeredMeshes)
        {
            return TryResolvePageUnlocked(globalPageID, out mesh, out localPageIndex, out generation);
        }
    }

    private bool TryResolvePageUnlocked(uint globalPageID, out MeshAssetEntry mesh, out uint localPageIndex)
    {
        return TryResolvePageUnlocked(globalPageID, out mesh, out localPageIndex, out _);
    }

    private bool TryResolvePageUnlocked(uint globalPageID, out MeshAssetEntry mesh, out uint localPageIndex, out uint generation)
    {
        var span = CollectionsMarshal.AsSpan(_registeredMeshes);
        var lo = 0;
        var hi = span.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            ref readonly var entry = ref span[mid];
            if (globalPageID < entry.baseGlobalPageOffset)
            {
                hi = mid - 1;
            }
            else if (globalPageID >= entry.baseGlobalPageOffset + entry.pageCount)
            {
                lo = mid + 1;
            }
            else
            {
                mesh = entry.mesh;
                localPageIndex = globalPageID - entry.baseGlobalPageOffset;
                generation = entry.generation;
                return true;
            }
        }

        mesh = null!;
        localPageIndex = 0;
        generation = 0;
        return false;
    }

    private bool TryAllocateOrEvictSlot(uint newGlobalPageID, out uint physicalSlot)
    {
        if (_pagePool.TryAllocateSlot(out physicalSlot))
        {
            return true;
        }

        // Pool full: check the oldest unpinned, non-in-flight slot at the LRU head in O(1).
        var victimSlot = _lruHead;
        if (victimSlot == INVALID_LRU_SLOT || _slotInfos[(int)victimSlot].lastUsedFrame + _frameQuarantineDepth >= _currentFrame)
        {
            physicalSlot = uint.MaxValue;
            return false;
        }

        var victimLastUsed = _slotInfos[(int)victimSlot].lastUsedFrame;
        if (_currentFrame >= victimLastUsed && _currentFrame - victimLastUsed <= PRESSURE_ACTIVE_EVICTION_WINDOW_FRAMES)
        {
            _activeEvictionsThisFrame++;
        }

        RemoveSlotFromLru(victimSlot);
        var evictedPageID = _slotInfos[(int)victimSlot].globalPageID;
        if (evictedPageID != GPUPageTable.PAGE_NOT_RESIDENT)
        {
            _pageTable.SetPageResidency(evictedPageID, GPUPageTable.PAGE_NOT_RESIDENT);
        }

        _slotInfos[(int)victimSlot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
        physicalSlot = victimSlot;
        return true;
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
