using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Engine.Streaming;

public sealed unsafe partial class MeshletStreamingManager
{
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
                var rawRequest = requestedGlobalPageIDs[i];
                var priority = (rawRequest & SHADOW_REQUEST_FLAG) != 0u ? REQUEST_PRIORITY_SHADOW : REQUEST_PRIORITY_CAMERA;
                var pageID = rawRequest & ~SHADOW_REQUEST_FLAG;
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
                    if (priority < existing.priority)
                    {
                        existing.priority = priority;
                    }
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
                    priority = priority,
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
        var ringBaseOffsetBytes = currentUploadSlot * (ulong)_maxPagesPerFrame * MeshletPageConstants.PAGE_SIZE;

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
                uploadBufferOffsetBytes = ringBaseOffsetBytes + (ulong)taskCount * MeshletPageConstants.PAGE_SIZE,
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
                dstPoolByteOffset = dstSlot * MeshletPageConstants.PAGE_SIZE,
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
                residentChildCount = 0u,
                lastUsedFrame = _currentFrame,
                lruPrev = INVALID_LRU_SLOT,
                lruNext = INVALID_LRU_SLOT,
                isPinned = false,
                inFlight = false,
                inLru = false,
            };
            RetainParentReferences(baseGlobal, parents);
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
                _transcodeParentsRingBuffer = CreateUploadSrvRingBuffer(_uploadRingSlotCount * (ulong)_transcodeParentsPerSlot * (ulong)sizeof(TranscodeParentEntry), "MeshletTranscode_ParentsRing");
            }

            if (_transcodeWorkItemsScratch.Count > _transcodeWorkItemsPerSlot)
            {
                _transcodeWorkItemsPerSlot = Math.Max(_transcodeWorkItemsPerSlot * 2, _transcodeWorkItemsScratch.Count);
                if (_transcodeWorkItemsRingBuffer.IsValid)
                {
                    _resourceDatabase.ReleaseResource(_transcodeWorkItemsRingBuffer.AsResource());
                }
                _transcodeWorkItemsRingBuffer = CreateUploadSrvRingBuffer(_uploadRingSlotCount * (ulong)_transcodeWorkItemsPerSlot * (ulong)sizeof(TranscodeWorkItem), "MeshletTranscode_WorkItemsRing");
            }

            var jobsBaseOffset = currentUploadSlot * (ulong)_maxPagesPerFrame * (ulong)sizeof(TranscodePageDesc);
            var parentsBaseOffset = currentUploadSlot * (ulong)_transcodeParentsPerSlot * (ulong)sizeof(TranscodeParentEntry);
            var workItemsBaseOffset = currentUploadSlot * (ulong)_transcodeWorkItemsPerSlot * (ulong)sizeof(TranscodeWorkItem);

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
            if (_isUnderPressure && candidate.priority != REQUEST_PRIORITY_CAMERA)
            {
                continue;
            }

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
        if (a.priority != b.priority)
        {
            return a.priority < b.priority;
        }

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
            ReleaseParentReferences(evictedPageID);
            _pageTable.SetPageResidency(evictedPageID, GPUPageTable.PAGE_NOT_RESIDENT);
        }

        _slotInfos[(int)victimSlot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
        _slotInfos[(int)victimSlot].residentChildCount = 0u;
        physicalSlot = victimSlot;
        return true;
    }
}
