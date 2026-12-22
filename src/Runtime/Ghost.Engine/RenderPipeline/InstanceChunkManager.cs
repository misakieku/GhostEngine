using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe class InstanceChunkManager : IDisposable
{
    public const uint CHUNK_INSTANCE_CAPACITY = 64u;
    public const float DEFAULT_CELL_SIZE = 32.0f;
    public const float LARGE_CELL_SIZE = 256.0f;
    public const float LARGE_INSTANCE_RADIUS_THRESHOLD = DEFAULT_CELL_SIZE * 0.5f;
    public const float HUGE_INSTANCE_RADIUS_THRESHOLD = LARGE_CELL_SIZE * 0.5f;
    private const uint DIRTY_GAP_MERGE_THRESHOLD = 4u;

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct InstanceChunkData
    {
        public float3 boundsMin;
        public uint instanceStart;
        public float3 boundsMax;
        public uint instanceCount;
        public uint renderingLayerMask;
        public uint shadowCastingFlags;
        public uint pad0;
        public uint pad1;
    }

    private readonly struct ChunkCellKey : IEquatable<ChunkCellKey>
    {
        public readonly int x;
        public readonly int y;
        public readonly int z;
        public readonly int tier;

        public ChunkCellKey(int x, int y, int z, int tier)
        {
            this.x = x;
            this.y = y;
            this.z = z;
            this.tier = tier;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(ChunkCellKey other) => x == other.x && y == other.y && z == other.z && tier == other.tier;

        public override bool Equals(object? obj) => obj is ChunkCellKey other && Equals(other);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode() => HashCode.Combine(x, y, z, tier);
    }

    private struct ChunkMeta
    {
        public ChunkCellKey cellKey;
        public int prevOpen;
        public int nextOpen;
        public byte isInOpenList;
        public byte needsRefit;
        public byte isDataDirty;
        public byte isIndicesDirty;
    }

    private struct InstanceRecord
    {
        public uint chunkIndex;
        public uint localSlot;
        public float3 worldMin;
        public float3 worldMax;
        public uint renderingLayerMask;
        public uint shadowCastingFlags;
        public ChunkCellKey cellKey;
    }

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;

    private Handle<GPUBuffer> _chunksBuffer;
    private Handle<GPUBuffer> _chunkInstanceIndicesBuffer;
    private uint _gpuChunkCapacity;

    private UnsafeList<InstanceChunkData> _chunks;
    private UnsafeList<uint> _chunkInstanceIndices;
    private UnsafeList<ChunkMeta> _chunkMeta;
    private UnsafeHashMap<ChunkCellKey, int> _cellOpenHead;
    private UnsafeList<InstanceRecord> _instanceRecords;
    private UnsafeList<uint> _dirtyChunks;
    private UnsafeList<uint> _scratchSortChunks;

    private uint _liveInstanceCount;
    private bool _disposed;

    public Handle<GPUBuffer> ChunksBuffer => _chunksBuffer;
    public Handle<GPUBuffer> ChunkInstanceIndicesBuffer => _chunkInstanceIndicesBuffer;
    public uint ChunkCount => (uint)_chunks.Count;
    public uint LiveInstanceCount => _liveInstanceCount;
    public bool HasDirtyChunks => _dirtyChunks.Count > 0;
    public uint ChunksBufferSrvIndex => _resourceDatabase.GetBindlessIndex(_chunksBuffer.AsResource());
    public uint ChunkInstanceIndicesBufferSrvIndex => _resourceDatabase.GetBindlessIndex(_chunkInstanceIndicesBuffer.AsResource());

    public InstanceChunkManager(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint initialInstanceCapacity)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;

        var initialChunkCapacity = Math.Max(4u, (initialInstanceCapacity + CHUNK_INSTANCE_CAPACITY - 1u) / CHUNK_INSTANCE_CAPACITY);
        _gpuChunkCapacity = initialChunkCapacity;

        _chunksBuffer = CreateChunksBuffer(initialChunkCapacity, "InstanceChunksBuffer");
        _chunkInstanceIndicesBuffer = CreateChunkIndicesBuffer(initialChunkCapacity, "ChunkInstanceIndicesBuffer");

        _chunks = new UnsafeList<InstanceChunkData>((int)initialChunkCapacity, AllocationHandle.Persistent);
        _chunkInstanceIndices = new UnsafeList<uint>((int)(initialChunkCapacity * CHUNK_INSTANCE_CAPACITY), AllocationHandle.Persistent);
        _chunkMeta = new UnsafeList<ChunkMeta>((int)initialChunkCapacity, AllocationHandle.Persistent);
        _cellOpenHead = new UnsafeHashMap<ChunkCellKey, int>((int)Math.Max(16u, initialChunkCapacity), AllocationHandle.Persistent);
        _instanceRecords = new UnsafeList<InstanceRecord>((int)Math.Max(64u, initialInstanceCapacity), AllocationHandle.Persistent);
        _dirtyChunks = new UnsafeList<uint>(16, AllocationHandle.Persistent);
        _scratchSortChunks = new UnsafeList<uint>(16, AllocationHandle.Persistent);
    }

    ~InstanceChunkManager()
    {
        Dispose();
    }

    public void UpsertInstance(uint sparseId, in float4x4 localToWorld, in float3 localBoundsMin, in float3 localBoundsMax, uint renderingLayerMask, uint shadowCastingMode)
    {
        ComputeWorldAABB(in localToWorld, in localBoundsMin, in localBoundsMax, out var worldMin, out var worldMax);
        var shadowFlags = ComputeShadowCastingFlags((ShadowCastingMode)shadowCastingMode);
        var cellKey = ComputeCellKey(in worldMin, in worldMax);

        EnsureInstanceRecordCapacity((int)sparseId + 1);
        ref var rec = ref _instanceRecords[(int)sparseId];

        if (rec.chunkIndex != uint.MaxValue)
        {
            if (rec.cellKey.Equals(cellKey))
            {
                ref var chunk = ref _chunks[(int)rec.chunkIndex];
                ref var meta = ref _chunkMeta[(int)rec.chunkIndex];

                var touchedBoundary = TouchesBoundary(in rec.worldMin, in rec.worldMax, in chunk.boundsMin, in chunk.boundsMax);
                var flagsChanged = rec.renderingLayerMask != renderingLayerMask || rec.shadowCastingFlags != shadowFlags;

                rec.worldMin = worldMin;
                rec.worldMax = worldMax;
                rec.renderingLayerMask = renderingLayerMask;
                rec.shadowCastingFlags = shadowFlags;

                var boundsExpanded = ExpandBounds(ref chunk.boundsMin, ref chunk.boundsMax, in worldMin, in worldMax);
                if (touchedBoundary || flagsChanged)
                {
                    meta.needsRefit = 1;
                }
                else
                {
                    chunk.renderingLayerMask |= renderingLayerMask;
                    chunk.shadowCastingFlags |= shadowFlags;
                }

                if (boundsExpanded || touchedBoundary || flagsChanged)
                {
                    MarkChunkDirty(rec.chunkIndex, indicesDirty: false);
                }
                return;
            }

            RemoveInstance(sparseId);
        }

        var targetChunk = GetOrCreateOpenChunk(cellKey);
        ref var dstChunk = ref _chunks[(int)targetChunk];
        var localSlot = dstChunk.instanceCount;
        dstChunk.instanceCount = localSlot + 1u;

        _chunkInstanceIndices[(int)(dstChunk.instanceStart + localSlot)] = sparseId;

        if (localSlot == 0u)
        {
            dstChunk.boundsMin = worldMin;
            dstChunk.boundsMax = worldMax;
            dstChunk.renderingLayerMask = renderingLayerMask;
            dstChunk.shadowCastingFlags = shadowFlags;
        }
        else
        {
            ExpandBounds(ref dstChunk.boundsMin, ref dstChunk.boundsMax, in worldMin, in worldMax);
            dstChunk.renderingLayerMask |= renderingLayerMask;
            dstChunk.shadowCastingFlags |= shadowFlags;
        }

        if (dstChunk.instanceCount == CHUNK_INSTANCE_CAPACITY)
        {
            RemoveChunkFromOpenList((int)targetChunk);
        }

        ref var newRec = ref _instanceRecords[(int)sparseId];
        newRec.chunkIndex = targetChunk;
        newRec.localSlot = localSlot;
        newRec.worldMin = worldMin;
        newRec.worldMax = worldMax;
        newRec.renderingLayerMask = renderingLayerMask;
        newRec.shadowCastingFlags = shadowFlags;
        newRec.cellKey = cellKey;

        _liveInstanceCount++;
        MarkChunkDirty(targetChunk, indicesDirty: true);
    }

    public bool RemoveInstance(uint sparseId)
    {
        if (sparseId >= (uint)_instanceRecords.Count)
        {
            return false;
        }

        ref var rec = ref _instanceRecords[(int)sparseId];
        var chunkIdx = rec.chunkIndex;
        if (chunkIdx == uint.MaxValue)
        {
            return false;
        }

        var localSlot = rec.localSlot;
        var oldMin = rec.worldMin;
        var oldMax = rec.worldMax;
        rec.chunkIndex = uint.MaxValue;
        rec.localSlot = uint.MaxValue;
        _liveInstanceCount--;

        ref var chunk = ref _chunks[(int)chunkIdx];
        var wasFull = chunk.instanceCount == CHUNK_INSTANCE_CAPACITY;
        var lastSlot = chunk.instanceCount - 1u;
        chunk.instanceCount = lastSlot;

        if (lastSlot == 0u)
        {
            RemoveEmptyChunkSwapBack((int)chunkIdx);
            return true;
        }

        if (localSlot != lastSlot)
        {
            var movedSparseId = _chunkInstanceIndices[(int)(chunk.instanceStart + lastSlot)];
            _chunkInstanceIndices[(int)(chunk.instanceStart + localSlot)] = movedSparseId;
            _instanceRecords[(int)movedSparseId].localSlot = localSlot;
        }

        if (wasFull)
        {
            AddChunkToOpenList((int)chunkIdx);
        }

        ref var meta = ref _chunkMeta[(int)chunkIdx];
        if (TouchesBoundary(in oldMin, in oldMax, in chunk.boundsMin, in chunk.boundsMax))
        {
            meta.needsRefit = 1;
        }
        // Conservative mask refit so stale layer/shadow bits do not persist forever.
        meta.needsRefit = 1;
        MarkChunkDirty(chunkIdx, indicesDirty: true);
        return true;
    }

    public bool FlushDirtyChunks(ICommandBuffer cmd, Func<BufferDesc, string, Handle<GPUBuffer>> createUploadBuffer)
    {
        if (_dirtyChunks.Count == 0 && _chunks.Count <= (int)_gpuChunkCapacity)
        {
            return false;
        }

        var chunkCount = (uint)_chunks.Count;
        var needsResize = chunkCount > _gpuChunkCapacity;

        if (needsResize)
        {
            var newCapacity = Math.Max(_gpuChunkCapacity * 2u, chunkCount);
            var newChunksBuf = CreateChunksBuffer(newCapacity, "InstanceChunksBuffer_Resized");
            var newIndicesBuf = CreateChunkIndicesBuffer(newCapacity, "ChunkInstanceIndicesBuffer_Resized");

            _resourceDatabase.ReleaseResource(_chunksBuffer.AsResource());
            _resourceDatabase.ReleaseResource(_chunkInstanceIndicesBuffer.AsResource());

            _chunksBuffer = newChunksBuf;
            _chunkInstanceIndicesBuffer = newIndicesBuf;
            _gpuChunkCapacity = newCapacity;

            // Refit every dirty chunk before uploading the full dense arrays.
            for (var i = 0; i < _dirtyChunks.Count; i++)
            {
                var idx = _dirtyChunks[i];
                if (idx < chunkCount)
                {
                    RefitAndClearDirtyFlags((int)idx);
                }
            }
            _dirtyChunks.Clear();

            if (chunkCount > 0u)
            {
                var dataBytes = chunkCount * (ulong)sizeof(InstanceChunkData);
                var idxBytes = chunkCount * CHUNK_INSTANCE_CAPACITY * sizeof(uint);

                var dataUploadDesc = new BufferDesc { Size = dataBytes, Stride = (uint)sizeof(InstanceChunkData), Usage = BufferUsage.None, HeapType = HeapType.Upload };
                var idxUploadDesc = new BufferDesc { Size = idxBytes, Stride = sizeof(uint), Usage = BufferUsage.None, HeapType = HeapType.Upload };

                var dataUpload = createUploadBuffer(dataUploadDesc, "InstanceChunksUpload");
                var idxUpload = createUploadBuffer(idxUploadDesc, "ChunkInstanceIndicesUpload");

                var pDstData = _resourceDatabase.MapResource(dataUpload.AsResource(), 0, null);
                Buffer.MemoryCopy(_chunks.GetUnsafePtr(), pDstData, (long)dataBytes, (long)dataBytes);
                _resourceDatabase.UnmapResource(dataUpload.AsResource(), 0, null);

                var pDstIdx = _resourceDatabase.MapResource(idxUpload.AsResource(), 0, null);
                Buffer.MemoryCopy(_chunkInstanceIndices.GetUnsafePtr(), pDstIdx, (long)idxBytes, (long)idxBytes);
                _resourceDatabase.UnmapResource(idxUpload.AsResource(), 0, null);

                cmd.CopyBuffer(_chunksBuffer, dataUpload, 0, 0, dataBytes);
                cmd.CopyBuffer(_chunkInstanceIndicesBuffer, idxUpload, 0, 0, idxBytes);

                cmd.Barrier(
                    BarrierDesc.Buffer(_chunksBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource),
                    BarrierDesc.Buffer(_chunkInstanceIndicesBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
                return true;
            }

            return false;
        }

        if (_dirtyChunks.Count == 0)
        {
            return false;
        }

        _scratchSortChunks.Clear();
        for (var i = 0; i < _dirtyChunks.Count; i++)
        {
            var idx = _dirtyChunks[i];
            if (idx < chunkCount)
            {
                _scratchSortChunks.Add(idx);
            }
        }
        _dirtyChunks.Clear();

        if (_scratchSortChunks.Count == 0)
        {
            return false;
        }

        _scratchSortChunks.AsSpan().Sort();

        var totalDataChunks = 0u;
        var totalIndexChunks = 0u;
        for (var i = 0; i < _scratchSortChunks.Count; i++)
        {
            var idx = (int)_scratchSortChunks[i];
            if (_chunkMeta[idx].needsRefit != 0)
            {
                RefitChunk(idx);
            }
            totalDataChunks++;
            if (_chunkMeta[idx].isIndicesDirty != 0)
            {
                totalIndexChunks++;
            }
        }

        var chunkStrideBytes = (ulong)sizeof(InstanceChunkData);
        var idxBucketBytes = CHUNK_INSTANCE_CAPACITY * sizeof(uint);

        var uploadDataDesc = new BufferDesc { Size = totalDataChunks * chunkStrideBytes, Stride = (uint)chunkStrideBytes, Usage = BufferUsage.None, HeapType = HeapType.Upload };
        var uploadDataBuf = createUploadBuffer(uploadDataDesc, "InstanceChunksDirtyUpload");
        var pDataUpload = (byte*)_resourceDatabase.MapResource(uploadDataBuf.AsResource(), 0, null);

        Handle<GPUBuffer> uploadIdxBuf = default;
        byte* pIdxUpload = null;
        if (totalIndexChunks > 0u)
        {
            var uploadIdxDesc = new BufferDesc { Size = totalIndexChunks * idxBucketBytes, Stride = sizeof(uint), Usage = BufferUsage.None, HeapType = HeapType.Upload };
            uploadIdxBuf = createUploadBuffer(uploadIdxDesc, "ChunkIndicesDirtyUpload");
            pIdxUpload = (byte*)_resourceDatabase.MapResource(uploadIdxBuf.AsResource(), 0, null);
        }

        var dataUploadCursor = 0ul;
        var idxUploadCursor = 0ul;

        var runStart = 0;
        while (runStart < _scratchSortChunks.Count)
        {
            var firstChunk = _scratchSortChunks[runStart];
            var lastChunk = firstChunk;
            var runEnd = runStart + 1;

            while (runEnd < _scratchSortChunks.Count && _scratchSortChunks[runEnd] <= lastChunk + DIRTY_GAP_MERGE_THRESHOLD)
            {
                lastChunk = _scratchSortChunks[runEnd];
                runEnd++;
            }

            // Copy exact dirty chunks when gaps exist; coalesce contiguous runs to minimize copy commands.
            var writeIdx = runStart;
            while (writeIdx < runEnd)
            {
                var cStart = _scratchSortChunks[writeIdx];
                var cEnd = cStart;
                var next = writeIdx + 1;
                while (next < runEnd && _scratchSortChunks[next] == cEnd + 1u)
                {
                    cEnd = _scratchSortChunks[next];
                    next++;
                }

                var spanCount = cEnd - cStart + 1u;
                var copyBytes = spanCount * chunkStrideBytes;
                Buffer.MemoryCopy((InstanceChunkData*)_chunks.GetUnsafePtr() + cStart, pDataUpload + dataUploadCursor, (long)copyBytes, (long)copyBytes);
                cmd.CopyBuffer(_chunksBuffer, uploadDataBuf, cStart * chunkStrideBytes, dataUploadCursor, copyBytes);
                dataUploadCursor += copyBytes;

                writeIdx = next;
            }

            runStart = runEnd;
        }

        if (totalIndexChunks > 0u)
        {
            var i = 0;
            while (i < _scratchSortChunks.Count)
            {
                var cIdx = _scratchSortChunks[i];
                if (_chunkMeta[(int)cIdx].isIndicesDirty == 0)
                {
                    i++;
                    continue;
                }

                var cStart = cIdx;
                var cEnd = cIdx;
                var next = i + 1;
                while (next < _scratchSortChunks.Count && _scratchSortChunks[next] == cEnd + 1u && _chunkMeta[(int)_scratchSortChunks[next]].isIndicesDirty != 0)
                {
                    cEnd = _scratchSortChunks[next];
                    next++;
                }

                var spanCount = cEnd - cStart + 1u;
                var copyBytes = spanCount * idxBucketBytes;
                Buffer.MemoryCopy((uint*)_chunkInstanceIndices.GetUnsafePtr() + cStart * CHUNK_INSTANCE_CAPACITY, pIdxUpload + idxUploadCursor, (long)copyBytes, (long)copyBytes);
                cmd.CopyBuffer(_chunkInstanceIndicesBuffer, uploadIdxBuf, cStart * idxBucketBytes, idxUploadCursor, copyBytes);
                idxUploadCursor += copyBytes;

                i = next;
            }
        }

        for (var i = 0; i < _scratchSortChunks.Count; i++)
        {
            ref var meta = ref _chunkMeta[(int)_scratchSortChunks[i]];
            meta.isDataDirty = 0;
            meta.isIndicesDirty = 0;
        }

        _resourceDatabase.UnmapResource(uploadDataBuf.AsResource(), 0, null);
        if (totalIndexChunks > 0u)
        {
            _resourceDatabase.UnmapResource(uploadIdxBuf.AsResource(), 0, null);
            cmd.Barrier(
                BarrierDesc.Buffer(_chunksBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource),
                BarrierDesc.Buffer(_chunkInstanceIndicesBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        }
        else
        {
            cmd.Barrier(BarrierDesc.Buffer(_chunksBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        }

        return true;
    }

    internal ref readonly InstanceChunkData GetChunk(uint chunkIndex) => ref _chunks[(int)chunkIndex];

    internal ReadOnlySpan<uint> GetChunkInstanceIndices(uint chunkIndex)
    {
        ref readonly var chunk = ref _chunks[(int)chunkIndex];
        return _chunkInstanceIndices.AsSpan().Slice((int)chunk.instanceStart, (int)chunk.instanceCount);
    }

    private uint GetOrCreateOpenChunk(ChunkCellKey cellKey)
    {
        if (_cellOpenHead.TryGetValue(cellKey, out var openChunkIdx))
        {
            return (uint)openChunkIdx;
        }

        var newChunkIdx = (uint)_chunks.Count;
        var startOffset = newChunkIdx * CHUNK_INSTANCE_CAPACITY;
        _chunks.Add(new InstanceChunkData { instanceStart = startOffset });
        _chunkMeta.Add(new ChunkMeta { cellKey = cellKey, prevOpen = -1, nextOpen = -1 });

        var requiredIndices = (int)(startOffset + CHUNK_INSTANCE_CAPACITY);
        if (requiredIndices > _chunkInstanceIndices.Capacity)
        {
            _chunkInstanceIndices.Resize(Math.Max(requiredIndices, _chunkInstanceIndices.Capacity * 2));
        }
        _chunkInstanceIndices.UnsafeSetCount(requiredIndices);

        AddChunkToOpenList((int)newChunkIdx);
        return newChunkIdx;
    }

    private void RemoveEmptyChunkSwapBack(int emptyIdx)
    {
        RemoveChunkFromOpenList(emptyIdx);

        var lastIdx = _chunks.Count - 1;
        if (emptyIdx != lastIdx)
        {
            var lastWasOpen = _chunkMeta[lastIdx].isInOpenList != 0;
            if (lastWasOpen)
            {
                RemoveChunkFromOpenList(lastIdx);
            }

            var movedChunk = _chunks[lastIdx];
            var movedMeta = _chunkMeta[lastIdx];
            var dstStart = (uint)emptyIdx * CHUNK_INSTANCE_CAPACITY;
            movedChunk.instanceStart = dstStart;

            var srcStart = (uint)lastIdx * CHUNK_INSTANCE_CAPACITY;
            for (var i = 0u; i < movedChunk.instanceCount; i++)
            {
                var movedSparseId = _chunkInstanceIndices[(int)(srcStart + i)];
                _chunkInstanceIndices[(int)(dstStart + i)] = movedSparseId;
                _instanceRecords[(int)movedSparseId].chunkIndex = (uint)emptyIdx;
            }

            movedMeta.prevOpen = -1;
            movedMeta.nextOpen = -1;
            movedMeta.isInOpenList = 0;

            _chunks[emptyIdx] = movedChunk;
            _chunkMeta[emptyIdx] = movedMeta;

            if (lastWasOpen)
            {
                AddChunkToOpenList(emptyIdx);
            }

            MarkChunkDirty((uint)emptyIdx, indicesDirty: true);
        }

        _chunks.UnsafeSetCount(lastIdx);
        _chunkMeta.UnsafeSetCount(lastIdx);
        _chunkInstanceIndices.UnsafeSetCount(lastIdx * (int)CHUNK_INSTANCE_CAPACITY);
    }

    private void AddChunkToOpenList(int chunkIdx)
    {
        ref var meta = ref _chunkMeta[chunkIdx];
        if (meta.isInOpenList != 0)
        {
            return;
        }

        var key = meta.cellKey;
        if (_cellOpenHead.TryGetValue(key, out var head))
        {
            _chunkMeta[head].prevOpen = chunkIdx;
            meta.nextOpen = head;
        }
        else
        {
            meta.nextOpen = -1;
        }

        meta.prevOpen = -1;
        meta.isInOpenList = 1;
        _cellOpenHead[key] = chunkIdx;
    }

    private void RemoveChunkFromOpenList(int chunkIdx)
    {
        ref var meta = ref _chunkMeta[chunkIdx];
        if (meta.isInOpenList == 0)
        {
            return;
        }

        var prev = meta.prevOpen;
        var next = meta.nextOpen;

        if (prev != -1)
        {
            _chunkMeta[prev].nextOpen = next;
        }
        else
        {
            if (next != -1)
            {
                _cellOpenHead[meta.cellKey] = next;
            }
            else
            {
                _cellOpenHead.Remove(meta.cellKey);
            }
        }

        if (next != -1)
        {
            _chunkMeta[next].prevOpen = prev;
        }

        meta.prevOpen = -1;
        meta.nextOpen = -1;
        meta.isInOpenList = 0;
    }

    private void RefitAndClearDirtyFlags(int chunkIdx)
    {
        ref var meta = ref _chunkMeta[chunkIdx];
        if (meta.needsRefit != 0)
        {
            RefitChunk(chunkIdx);
        }
        meta.isDataDirty = 0;
        meta.isIndicesDirty = 0;
    }

    private void RefitChunk(int chunkIdx)
    {
        ref var chunk = ref _chunks[chunkIdx];
        ref var meta = ref _chunkMeta[chunkIdx];
        meta.needsRefit = 0;

        if (chunk.instanceCount == 0u)
        {
            return;
        }

        var firstSparseId = _chunkInstanceIndices[(int)chunk.instanceStart];
        ref readonly var firstRec = ref _instanceRecords[(int)firstSparseId];
        var minPt = firstRec.worldMin;
        var maxPt = firstRec.worldMax;
        var layerMask = firstRec.renderingLayerMask;
        var shadowFlags = firstRec.shadowCastingFlags;

        for (var i = 1u; i < chunk.instanceCount; i++)
        {
            var sparseId = _chunkInstanceIndices[(int)(chunk.instanceStart + i)];
            ref readonly var rec = ref _instanceRecords[(int)sparseId];
            minPt = math.min(minPt, rec.worldMin);
            maxPt = math.max(maxPt, rec.worldMax);
            layerMask |= rec.renderingLayerMask;
            shadowFlags |= rec.shadowCastingFlags;
        }

        chunk.boundsMin = minPt;
        chunk.boundsMax = maxPt;
        chunk.renderingLayerMask = layerMask;
        chunk.shadowCastingFlags = shadowFlags;
    }

    private void MarkChunkDirty(uint chunkIndex, bool indicesDirty)
    {
        ref var meta = ref _chunkMeta[(int)chunkIndex];
        if (indicesDirty)
        {
            meta.isIndicesDirty = 1;
        }

        if (meta.isDataDirty == 0)
        {
            meta.isDataDirty = 1;
            _dirtyChunks.Add(chunkIndex);
        }
    }

    private void EnsureInstanceRecordCapacity(int requiredCount)
    {
        if (requiredCount > _instanceRecords.Capacity)
        {
            _instanceRecords.Resize(Math.Max(requiredCount, _instanceRecords.Capacity * 2));
        }

        if (requiredCount > _instanceRecords.Count)
        {
            var oldCount = _instanceRecords.Count;
            _instanceRecords.UnsafeSetCount(requiredCount);
            for (var i = oldCount; i < requiredCount; i++)
            {
                _instanceRecords[i] = new InstanceRecord { chunkIndex = uint.MaxValue, localSlot = uint.MaxValue };
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeWorldAABB(in float4x4 ltw, in float3 localMin, in float3 localMax, out float3 worldMin, out float3 worldMax)
    {
        var center = (localMin + localMax) * 0.5f;
        var extents = (localMax - localMin) * 0.5f;
        var worldCenter = ltw.c0.xyz * center.x + ltw.c1.xyz * center.y + ltw.c2.xyz * center.z + ltw.c3.xyz;
        var worldExtents = math.abs(ltw.c0.xyz) * extents.x + math.abs(ltw.c1.xyz) * extents.y + math.abs(ltw.c2.xyz) * extents.z;
        worldMin = worldCenter - worldExtents;
        worldMax = worldCenter + worldExtents;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ChunkCellKey ComputeCellKey(in float3 worldMin, in float3 worldMax)
    {
        var extents = (worldMax - worldMin) * 0.5f;
        var radius = math.length(extents);
        if (radius > HUGE_INSTANCE_RADIUS_THRESHOLD)
        {
            return new ChunkCellKey(0, 0, 0, 2);
        }

        var center = (worldMin + worldMax) * 0.5f;
        if (radius > LARGE_INSTANCE_RADIUS_THRESHOLD)
        {
            const float invLarge = 1.0f / LARGE_CELL_SIZE;
            return new ChunkCellKey((int)MathF.Floor(center.x * invLarge), (int)MathF.Floor(center.y * invLarge), (int)MathF.Floor(center.z * invLarge), 1);
        }

        const float invDefault = 1.0f / DEFAULT_CELL_SIZE;
        return new ChunkCellKey((int)MathF.Floor(center.x * invDefault), (int)MathF.Floor(center.y * invDefault), (int)MathF.Floor(center.z * invDefault), 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ComputeShadowCastingFlags(ShadowCastingMode mode)
    {
        var mainBit = mode != ShadowCastingMode.ShadowsOnly ? 1u : 0u;
        var shadowBit = mode != ShadowCastingMode.Off ? 2u : 0u;
        return mainBit | shadowBit;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ExpandBounds(ref float3 boundsMin, ref float3 boundsMax, in float3 addMin, in float3 addMax)
    {
        var newMin = math.min(boundsMin, addMin);
        var newMax = math.max(boundsMax, addMax);
        var changed = !newMin.Equals(boundsMin) || !newMax.Equals(boundsMax);
        boundsMin = newMin;
        boundsMax = newMax;
        return changed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TouchesBoundary(in float3 instMin, in float3 instMax, in float3 chunkMin, in float3 chunkMax)
    {
        return instMin.x <= chunkMin.x || instMin.y <= chunkMin.y || instMin.z <= chunkMin.z
            || instMax.x >= chunkMax.x || instMax.y >= chunkMax.y || instMax.z >= chunkMax.z;
    }

    private Handle<GPUBuffer> CreateChunksBuffer(uint chunkCapacity, string debugName)
    {
        var desc = new BufferDesc
        {
            Size = chunkCapacity * (ulong)sizeof(InstanceChunkData),
            Stride = (uint)sizeof(InstanceChunkData),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        };
        var buffer = _resourceAllocator.CreateBuffer(in desc, debugName);
        Logger.DebugAssert(buffer.IsValid, "Failed to create instance chunks buffer.");
        return buffer;
    }

    private Handle<GPUBuffer> CreateChunkIndicesBuffer(uint chunkCapacity, string debugName)
    {
        var desc = new BufferDesc
        {
            Size = chunkCapacity * CHUNK_INSTANCE_CAPACITY * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        };
        var buffer = _resourceAllocator.CreateBuffer(in desc, debugName);
        Logger.DebugAssert(buffer.IsValid, "Failed to create chunk instance indices buffer.");
        return buffer;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _resourceDatabase.ReleaseResource(_chunksBuffer.AsResource());
        _resourceDatabase.ReleaseResource(_chunkInstanceIndicesBuffer.AsResource());

        _chunks.Dispose();
        _chunkInstanceIndices.Dispose();
        _chunkMeta.Dispose();
        _cellOpenHead.Dispose();
        _instanceRecords.Dispose();
        _dirtyChunks.Dispose();
        _scratchSortChunks.Dispose();

        _disposed = true;
        GC.SuppressFinalize(this);
    }
}
