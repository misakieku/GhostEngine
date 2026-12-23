using Ghost.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;


namespace Ghost.Engine.Streaming;

public sealed unsafe partial class VirtualTextureStreamingManager
{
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

    internal void ProcessResolvedFeedbackRegion(uint vtId, uint vtGeneration, uint slice, byte* pRegionBase, uint rowPitch)
    {
        if (vtId >= (uint)_textures.Count || pRegionBase == null)
        {
            return;
        }

        var textures = _textures.AsSpan();
        ref var reg = ref textures[(int)vtId];
        if (!reg.isActive || reg.generation != vtGeneration || reg.standardMipCount == 0u || slice >= reg.arraySize)
        {
            return;
        }

        var thresholdByte = (byte)Math.Min(reg.standardMipCount, 255u);
        var thresholdVec = Vector128.Create(thresholdByte);
        var rowWidth = (int)reg.regionWidth;

        for (var ry = 0u; ry < reg.regionHeight; ry++)
        {
            var rowSpan = new ReadOnlySpan<byte>(pRegionBase + ry * rowPitch, rowWidth);
            if (!ContainsByteLessThan(rowSpan, thresholdByte, thresholdVec))
            {
                continue;
            }

            for (var rx = 0u; rx < reg.regionWidth; rx++)
            {
                var desiredMip = rowSpan[(int)rx];
                if (desiredMip >= reg.standardMipCount)
                {
                    continue;
                }

                RequestRegionAndCompanions(textures, ref reg, slice, rx, ry, desiredMip);
            }
        }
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

    private void ClearPendingFeedbackTextures(ICommandBuffer graphicsCmd)
    {
        if (!_samplerFeedbackSupported)
        {
            return;
        }

        lock (_groupLock)
        {
            if (_pendingFeedbackClearVtIds.Count == 0)
            {
                return;
            }

            var textures = _textures.AsSpan();
            for (var i = 0; i < _pendingFeedbackClearVtIds.Count; i++)
            {
                var vtId = _pendingFeedbackClearVtIds[i];
                if (vtId >= (uint)textures.Length)
                {
                    continue;
                }

                ref var reg = ref textures[(int)vtId];
                if (!reg.isActive || !reg.feedbackNeedsClear || !reg.feedbackTexture.IsValid)
                {
                    continue;
                }

                reg.feedbackNeedsClear = false;
                if (reg.groupAnchorVtId != INVALID_VT_ID)
                {
                    continue;
                }

                graphicsCmd.Barrier(BarrierDesc.Texture(reg.feedbackTexture, BarrierSync.None, BarrierSync.ClearUnorderedAccessView, BarrierAccess.NoAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess));
                graphicsCmd.ClearSamplerFeedback(reg.feedbackTexture);
                graphicsCmd.Barrier(BarrierDesc.Texture(reg.feedbackTexture, BarrierSync.ClearUnorderedAccessView, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess));
            }

            _pendingFeedbackClearVtIds.Clear();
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

    private struct ResolveWaveEntry
    {
        public uint vtId;
        public uint byteOffset;
        public uint rowPitch;
        public uint width;
        public uint height;
    }

    internal void RecordReadbackResolves(ICommandBuffer cmd, int frameIndex)
    {
        if (!_samplerFeedbackSupported || !_resolveScratchTextures.IsCreated || _readbackRingBuffers.Length == 0 || _textures.Count == 0)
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
        var currentReadbackOffset = 0u;
        var ringBaseIdx = readbackSlot * _maxResolvesPerFrame;
        var readbackBuf = _readbackRingBuffers[readbackSlot];

        Span<ResolveWaveEntry> waveEntries = stackalloc ResolveWaveEntry[RESOLVE_WAVE_SIZE];
        var waveCount = 0;
        var maxUsedScratchCount = 0;
        var readbackAcquired = false;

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

            if (!TryEnqueueAnchorForWave(textures, vtId, ringBaseIdx, waveEntries, ref waveCount, ref resolvedCount, ref currentReadbackOffset))
            {
                break;
            }

            if (waveCount == RESOLVE_WAVE_SIZE)
            {
                FlushResolveWave(cmd, readbackBuf, textures, waveEntries[..waveCount], ref maxUsedScratchCount, ref readbackAcquired);
                waveCount = 0;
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

            if (TryEnqueueAnchorForWave(textures, (uint)idx, ringBaseIdx, waveEntries, ref waveCount, ref resolvedCount, ref currentReadbackOffset))
            {
                swept++;
                if (waveCount == RESOLVE_WAVE_SIZE)
                {
                    FlushResolveWave(cmd, readbackBuf, textures, waveEntries[..waveCount], ref maxUsedScratchCount, ref readbackAcquired);
                    waveCount = 0;
                }
            }
        }

        if (waveCount > 0)
        {
            FlushResolveWave(cmd, readbackBuf, textures, waveEntries[..waveCount], ref maxUsedScratchCount, ref readbackAcquired);
        }

        _resolveCursor = (_resolveCursor + scanned) % Math.Max(1, totalTexCount);
        _readbackMetadataCounts[readbackSlot] = resolvedCount;

        if (!readbackAcquired)
        {
            return;
        }

        // Release all scratch textures used across waves back to Common and finalize readback buffer access.
        Span<BarrierDesc> endBarriers = stackalloc BarrierDesc[RESOLVE_WAVE_SIZE + 1];
        var endCount = 0;
        for (var i = 0; i < maxUsedScratchCount; i++)
        {
            endBarriers[endCount++] = BarrierDesc.Texture(_resolveScratchTextures[i], BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopySource, BarrierAccess.NoAccess, BarrierLayout.CopySource, BarrierLayout.Common);
        }
        endBarriers[endCount++] = BarrierDesc.Buffer(readbackBuf, BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopyDest, BarrierAccess.NoAccess);
        cmd.Barrier(endBarriers[..endCount]);
    }

    private bool TryEnqueueAnchorForWave(Span<RegisteredTexture> textures, uint vtId, int ringBaseIdx, Span<ResolveWaveEntry> waveEntries, ref int waveCount, ref int resolvedCount, ref uint currentReadbackOffset)
    {
        if (vtId >= (uint)textures.Length)
        {
            return false;
        }

        ref readonly var reg = ref textures[(int)vtId];
        if (!reg.isActive || reg.groupAnchorVtId != INVALID_VT_ID || !reg.feedbackTexture.IsValid || reg.feedbackNeedsClear || reg.arraySize != 1u)
        {
            return false;
        }

        var w = reg.regionWidth;
        var h = reg.regionHeight;
        if (w == 0u || h == 0u || w > RESOLVE_SCRATCH_SIZE || h > RESOLVE_SCRATCH_SIZE || resolvedCount >= _maxResolvesPerFrame)
        {
            return false;
        }

        // Avoid resolving the same anchor twice in one frame (e.g., touched queue + idle sweep overlap).
        for (var i = 0; i < resolvedCount; i++)
        {
            if (_readbackMetadataRing[ringBaseIdx + i].vtId == vtId)
            {
                return false;
            }
        }

        // D3D12 placed footprint requires 256-byte RowPitch and 512-byte buffer Offset alignment.
        var rowPitch = (w + 255u) & ~255u;
        var alignedCopyBytes = ((rowPitch * h) + 511u) & ~511u;
        if (currentReadbackOffset + alignedCopyBytes > FEEDBACK_STAGING_SIZE_BYTES)
        {
            return false;
        }

        waveEntries[waveCount++] = new ResolveWaveEntry
        {
            vtId = reg.vtId,
            byteOffset = currentReadbackOffset,
            rowPitch = rowPitch,
            width = w,
            height = h,
        };
        _readbackMetadataRing[ringBaseIdx + resolvedCount] = new ResolvedFeedbackSpan
        {
            vtId = reg.vtId,
            vtGeneration = reg.generation,
            byteOffset = currentReadbackOffset,
            rowPitch = rowPitch,
            width = w,
            height = h,
            slice = 0u,
        };
        currentReadbackOffset += alignedCopyBytes;
        resolvedCount++;
        return true;
    }

    private void FlushResolveWave(ICommandBuffer cmd, Handle<GPUBuffer> readbackBuf, Span<RegisteredTexture> textures, ReadOnlySpan<ResolveWaveEntry> waveEntries, ref int maxUsedScratchCount, ref bool readbackAcquired)
    {
        var count = waveEntries.Length;
        Span<BarrierDesc> barriers = stackalloc BarrierDesc[RESOLVE_WAVE_SIZE * 2 + 1];

        // Transition all wave feedback maps to ResolveSource and scratch textures to ResolveDest in one batch.
        var bCount = 0;
        for (var i = 0; i < count; i++)
        {
            var scratch = _resolveScratchTextures[i];
            if (i >= maxUsedScratchCount)
            {
                barriers[bCount++] = BarrierDesc.Texture(scratch, BarrierSync.None, BarrierSync.Resolve, BarrierAccess.NoAccess, BarrierAccess.ResolveDest, BarrierLayout.Common, BarrierLayout.ResolveDest);
            }
            else
            {
                barriers[bCount++] = BarrierDesc.Texture(scratch, BarrierSync.Copy, BarrierSync.Resolve, BarrierAccess.CopySource, BarrierAccess.ResolveDest, BarrierLayout.CopySource, BarrierLayout.ResolveDest);
            }

            barriers[bCount++] = BarrierDesc.Texture(textures[(int)waveEntries[i].vtId].feedbackTexture, BarrierSync.AllShading, BarrierSync.Resolve, BarrierAccess.UnorderedAccess, BarrierAccess.ResolveSource, BarrierLayout.UnorderedAccess, BarrierLayout.ResolveSource);
        }
        cmd.Barrier(barriers[..bCount]);

        if (count > maxUsedScratchCount)
        {
            maxUsedScratchCount = count;
        }

        // Decode all feedback maps in the wave concurrently into independent scratch textures at (0, 0).
        for (var i = 0; i < count; i++)
        {
            cmd.ResolveSamplerFeedback(_resolveScratchTextures[i], 0u, 0u, 0u, textures[(int)waveEntries[i].vtId].feedbackTexture, 0u);
        }

        // Transition scratch textures to CopySource, feedback maps to ClearUAV, and acquire readback buffer if needed.
        bCount = 0;
        for (var i = 0; i < count; i++)
        {
            barriers[bCount++] = BarrierDesc.Texture(_resolveScratchTextures[i], BarrierSync.Resolve, BarrierSync.Copy, BarrierAccess.ResolveDest, BarrierAccess.CopySource, BarrierLayout.ResolveDest, BarrierLayout.CopySource);
            barriers[bCount++] = BarrierDesc.Texture(textures[(int)waveEntries[i].vtId].feedbackTexture, BarrierSync.Resolve, BarrierSync.ClearUnorderedAccessView, BarrierAccess.ResolveSource, BarrierAccess.UnorderedAccess, BarrierLayout.ResolveSource, BarrierLayout.UnorderedAccess);
        }
        if (!readbackAcquired)
        {
            barriers[bCount++] = BarrierDesc.Buffer(readbackBuf, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest);
            readbackAcquired = true;
        }
        cmd.Barrier(barriers[..bCount]);

        // Clear all feedback maps back-to-back and pack each decoded scratch rect into the readback buffer.
        for (var i = 0; i < count; i++)
        {
            cmd.ClearSamplerFeedback(textures[(int)waveEntries[i].vtId].feedbackTexture);
        }
        for (var i = 0; i < count; i++)
        {
            ref readonly var e = ref waveEntries[i];
            cmd.CopyTextureToBuffer(readbackBuf, e.byteOffset, e.rowPitch, _resolveScratchTextures[i], new TextureRegion
            {
                X = 0,
                Y = 0,
                Z = 0,
                Width = e.width,
                Height = e.height,
                Depth = 1,
                Subresource = default,
            });
        }

        // Return all feedback maps in the wave to AllShading in one batch.
        bCount = 0;
        for (var i = 0; i < count; i++)
        {
            barriers[bCount++] = BarrierDesc.Texture(textures[(int)waveEntries[i].vtId].feedbackTexture, BarrierSync.ClearUnorderedAccessView, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess);
        }
        cmd.Barrier(barriers[..bCount]);
    }
}
