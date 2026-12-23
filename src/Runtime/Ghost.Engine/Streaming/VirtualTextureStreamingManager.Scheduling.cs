using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;


namespace Ghost.Engine.Streaming;

public sealed unsafe partial class VirtualTextureStreamingManager
{
    internal void Update(scoped in RenderContext context, ICommandBuffer preludeCmd)
    {
        _currentFrame++;
        FlushDeferredNullMappings();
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
                        ProcessResolvedFeedbackRegion(s.vtId, s.vtGeneration, s.slice, pReadback + s.byteOffset, s.rowPitch);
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
        ClearPendingFeedbackTextures(preludeCmd);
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
        var ringBaseOffsetBytes = currentUploadSlot * (ulong)_burstMaxTilesPerFrame * VirtualTextureConstants.TILE_SIZE_BYTES;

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
                    uploadBufferOffsetBytes = ringBaseOffsetBytes + (ulong)decodeCount * VirtualTextureConstants.TILE_SIZE_BYTES,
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
                uploadBufferOffsetBytes = ringBaseOffsetBytes + (ulong)decodeCount * VirtualTextureConstants.TILE_SIZE_BYTES,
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
        if (_tilePool.TryAllocateFreeSlot(newVtId, newFlatTileIndex, _currentFrame, isPinned: false, out physicalSlot, mip, _reservedTailSlots))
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

    private void FlushDeferredNullMappings()
    {
        if (_deferredNullMappings.Count == 0)
        {
            return;
        }

        var textures = _textures.AsSpan();
        var flushedAny = false;
        for (var i = _deferredNullMappings.Count - 1; i >= 0; i--)
        {
            var entry = _deferredNullMappings[i];
            if (entry.readyFrame > _currentFrame)
            {
                continue;
            }

            _deferredNullMappings.RemoveAtSwapBack(i);
            if (entry.vtId >= (uint)textures.Length)
            {
                continue;
            }

            ref var reg = ref textures[(int)entry.vtId];
            if (!reg.isActive || reg.generation != entry.vtGeneration || !reg.tileStates.IsCreated)
            {
                continue;
            }

            // Skip stale unmap if the tile was re-streamed while waiting out quarantine.
            if (reg.tileStates[(int)entry.flatTileIndex] == TILE_STATE_RESIDENT || IsTileInFlight(entry.vtId, entry.vtGeneration, entry.flatTileIndex))
            {
                continue;
            }

            QueueTileMapping(ref reg, entry.slice, entry.mip, entry.tileX, entry.tileY, 0u, isNullMapping: true);
            flushedAny = true;
        }

        if (flushedAny)
        {
            FlushTileMappings();
        }
    }

    private bool IsTileInFlight(uint vtId, uint vtGeneration, uint flatTileIndex)
    {
        for (var i = 0; i < _inFlightBatch.Count; i++)
        {
            ref readonly var item = ref _inFlightBatch[i];
            if (item.vtId == vtId && item.vtGeneration == vtGeneration && item.flatTileIndex == flatTileIndex)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryEvictUnusedTile(out uint physicalSlot)
    {
        if (!_tilePool.TrySelectEvictionCandidate(_currentFrame, out physicalSlot, out var evictedVtId, out var evictedFlatTileIndex))
        {
            return false;
        }

        EvictResidentTile(physicalSlot, evictedVtId, evictedFlatTileIndex, deferNullMapping: false);
        return true;
    }

    private bool TryQuarantineEvictFinestTile(byte maxMipExclusive, bool allowSameMipOldest = false)
    {
        if (!_tilePool.TrySelectPressureEvictionCandidate(maxMipExclusive, out var physicalSlot, out var evictedVtId, out var evictedFlatTileIndex, _currentFrame, allowSameMipOldest))
        {
            return false;
        }

        EvictResidentTile(physicalSlot, evictedVtId, evictedFlatTileIndex, deferNullMapping: true);
        _tilePool.ReleaseSlot(physicalSlot, _currentFrame, immediateFree: false);
        return true;
    }

    private void EvictResidentTile(uint physicalSlot, uint evictedVtId, uint evictedFlatTileIndex, bool deferNullMapping)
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
                if (deferNullMapping)
                {
                    _deferredNullMappings.Add(new DeferredNullMapping
                    {
                        vtId = evictedVtId,
                        vtGeneration = evictedReg.generation,
                        flatTileIndex = evictedFlatTileIndex,
                        slice = evSlice,
                        mip = evMip,
                        tileX = evTx,
                        tileY = evTy,
                        readyFrame = _currentFrame + _tilePool.FrameQuarantineDepth + 1u,
                    });
                }
                else
                {
                    QueueTileMapping(ref evictedReg, evSlice, evMip, evTx, evTy, 0u, isNullMapping: true);
                }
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
}
