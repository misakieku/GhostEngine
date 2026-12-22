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
}
