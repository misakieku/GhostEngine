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
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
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
}
