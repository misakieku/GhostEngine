using Ghost.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Engine.Streaming;

/// <summary>
/// Manages the GPU residency table mapping global page IDs to physical 128KB pool slots.
/// If physicalSlot == 0xFFFFFFFF, the page is NOT resident in the GPU Page Pool.
/// </summary>
public sealed unsafe class GPUPageTable : IDisposable
{
    public const uint PAGE_NOT_RESIDENT = 0xFFFFFFFFu;
    public const uint MAX_CAPACITY = 16_777_216u; // 16M virtual pages (~2 TB virtual geometry)

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;

    private Handle<GPUBuffer> _tableBuffer;
    private uint _capacity;
    private uint _allocatedPages;
    private readonly List<(uint start, uint count)> _freeRanges = new();
    private UnsafeArray<uint> _cpuTable;
    private UnsafeArray<uint> _dirtyWords;
    private UnsafeList<(uint start, uint count)> _dirtySubRanges;
    private int _dirtyWordMin = int.MaxValue;
    private int _dirtyWordMax;
    private bool _hasDirtyRange;
    private bool _gpuResizePending;
    private bool _isInShaderResource;

    private const uint DIRTY_GAP_MERGE_THRESHOLD = 64u;

    public Handle<GPUBuffer> Buffer => _tableBuffer;
    public uint Capacity => _capacity;
    public uint AllocatedPages => _allocatedPages;
    public uint BindlessIndex => _resourceDatabase.GetBindlessIndex(_tableBuffer.AsResource());

    public GPUPageTable(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint initialCapacity = 65536)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _capacity = Math.Clamp(initialCapacity, 1024u, MAX_CAPACITY);

        _cpuTable = new UnsafeArray<uint>((int)_capacity, AllocationHandle.Persistent);
        for (var i = 0; i < (int)_capacity; i++)
        {
            _cpuTable[i] = PAGE_NOT_RESIDENT;
        }

        var dirtyWordCount = (int)((_capacity + 31u) >> 5);
        _dirtyWords = new UnsafeArray<uint>(dirtyWordCount, AllocationHandle.Persistent, AllocationOption.Clear);
        _dirtySubRanges = new UnsafeList<(uint start, uint count)>(16, AllocationHandle.Persistent);

        _tableBuffer = CreateTableBuffer(_capacity);
    }

    private Handle<GPUBuffer> CreateTableBuffer(uint capacity)
    {
        var desc = new BufferDesc
        {
            Size = (ulong)capacity * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };

        var buffer = _resourceAllocator.CreateBuffer(in desc, "GPU_Page_Table");
        Logger.DebugAssert(buffer.IsValid, "Failed to create GPUPageTable buffer.");
        return buffer;
    }

    private void EnsureCapacity(uint requiredCapacity)
    {
        if (requiredCapacity <= _capacity)
        {
            return;
        }

        if (requiredCapacity > MAX_CAPACITY)
        {
            Logger.Error($"GPUPageTable capacity request ({requiredCapacity}) exceeds maximum ({MAX_CAPACITY}).");
            return;
        }

        var newCapacity = _capacity;
        while (newCapacity < requiredCapacity && newCapacity < MAX_CAPACITY)
        {
            newCapacity = newCapacity <= MAX_CAPACITY / 2u ? newCapacity * 2u : MAX_CAPACITY;
        }

        var newCpuTable = new UnsafeArray<uint>((int)newCapacity, AllocationHandle.Persistent);
        _cpuTable.AsSpan().CopyTo(newCpuTable.AsSpan());
        for (var i = (int)_capacity; i < (int)newCapacity; i++)
        {
            newCpuTable[i] = PAGE_NOT_RESIDENT;
        }
        _cpuTable.Dispose();
        _cpuTable = newCpuTable;

        var newDirtyWordCount = (int)((newCapacity + 31u) >> 5);
        var newDirtyWords = new UnsafeArray<uint>(newDirtyWordCount, AllocationHandle.Persistent, AllocationOption.Clear);
        _dirtyWords.AsSpan().CopyTo(newDirtyWords.AsSpan());
        _dirtyWords.Dispose();
        _dirtyWords = newDirtyWords;

        _capacity = newCapacity;
        _gpuResizePending = true;
        _hasDirtyRange = true;
    }

    /// <summary>
    /// Allocates a contiguous range of global page IDs for a registered mesh asset.
    /// Reuses previously freed ranges (first-fit) before bumping the high-water mark.
    /// </summary>
    public uint AllocatePageRange(uint pageCount)
    {
        if (pageCount == 0u)
        {
            return _allocatedPages;
        }

        for (var i = 0; i < _freeRanges.Count; i++)
        {
            var range = _freeRanges[i];
            if (range.count < pageCount)
            {
                continue;
            }

            var start = range.start;
            if (range.count == pageCount)
            {
                _freeRanges.RemoveAt(i);
            }
            else
            {
                _freeRanges[i] = (range.start + pageCount, range.count - pageCount);
            }

            return start;
        }

        var startOffset = _allocatedPages;
        var newAllocated = _allocatedPages + pageCount;
        EnsureCapacity(newAllocated);
        _allocatedPages = newAllocated;
        Logger.DebugAssert(_allocatedPages <= _capacity, "Page table capacity exceeded.");
        return startOffset;
    }

    /// <summary>
    /// Returns a contiguous range of global page IDs to the free list after resetting residency to <see cref="PAGE_NOT_RESIDENT"/>.
    /// Adjacent ranges are coalesced, and trailing freed space shrinks the bump high-water mark.
    /// </summary>
    public void FreePageRange(uint baseOffset, uint pageCount)
    {
        if (pageCount == 0u || baseOffset >= _capacity)
        {
            return;
        }

        var clampedCount = Math.Min(pageCount, _capacity - baseOffset);
        for (var p = 0u; p < clampedCount; p++)
        {
            SetPageResidency(baseOffset + p, PAGE_NOT_RESIDENT);
        }

        var insertIndex = 0;
        while (insertIndex < _freeRanges.Count && _freeRanges[insertIndex].start < baseOffset)
        {
            insertIndex++;
        }

        var newStart = baseOffset;
        var newCount = clampedCount;

        if (insertIndex > 0)
        {
            var prev = _freeRanges[insertIndex - 1];
            if (prev.start + prev.count == newStart)
            {
                newStart = prev.start;
                newCount += prev.count;
                _freeRanges.RemoveAt(--insertIndex);
            }
        }

        if (insertIndex < _freeRanges.Count)
        {
            var next = _freeRanges[insertIndex];
            if (newStart + newCount == next.start)
            {
                newCount += next.count;
                _freeRanges.RemoveAt(insertIndex);
            }
        }

        if (newStart + newCount == _allocatedPages)
        {
            _allocatedPages = newStart;
        }
        else
        {
            _freeRanges.Insert(insertIndex, (newStart, newCount));
        }
    }

    /// <summary>
    /// Sets residency for a specific global page.
    /// </summary>
    public void SetPageResidency(uint globalPageId, uint physicalSlot)
    {
        if (globalPageId < _capacity && _cpuTable[(int)globalPageId] != physicalSlot)
        {
            _cpuTable[(int)globalPageId] = physicalSlot;
            var wordIdx = (int)(globalPageId >> 5);
            _dirtyWords[wordIdx] |= 1u << (int)(globalPageId & 31u);
            if (!_hasDirtyRange)
            {
                _dirtyWordMin = wordIdx;
                _dirtyWordMax = wordIdx;
                _hasDirtyRange = true;
            }
            else
            {
                if (wordIdx < _dirtyWordMin)
                {
                    _dirtyWordMin = wordIdx;
                }
                if (wordIdx > _dirtyWordMax)
                {
                    _dirtyWordMax = wordIdx;
                }
            }
        }
    }

    public bool IsPageResident(uint globalPageId)
    {
        return globalPageId < _capacity && _cpuTable[(int)globalPageId] != PAGE_NOT_RESIDENT;
    }

    public uint GetPhysicalSlot(uint globalPageId)
    {
        return globalPageId < _capacity ? _cpuTable[(int)globalPageId] : PAGE_NOT_RESIDENT;
    }

    /// <summary>
    /// Flushes dirty page table entries to the GPU via staging/upload buffer or copy queue.
    /// </summary>
    public void FlushUpdates(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd)
    {
        if (!_hasDirtyRange && !_gpuResizePending)
        {
            return;
        }

        if (_gpuResizePending)
        {
            var newBuffer = CreateTableBuffer(_capacity);
            if (_tableBuffer.IsValid)
            {
                resourceDatabase.ReleaseResource(_tableBuffer.AsResource());
            }

            _tableBuffer = newBuffer;
            _gpuResizePending = false;
            _isInShaderResource = false;
        }

        if (!_isInShaderResource)
        {
            var byteCount = (ulong)_capacity * sizeof(uint);
            var desc = new BufferDesc
            {
                Size = byteCount,
                Stride = sizeof(uint),
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload,
            };

            var staging = resourceManager.CreateTransientUploadBuffer(desc, out var srcOffset);
            var pDst = (uint*)((byte*)resourceDatabase.MapResource(staging.AsResource(), 0, null) + srcOffset);
            System.Buffer.MemoryCopy(_cpuTable.GetUnsafePtr(), pDst, byteCount, byteCount);
            resourceDatabase.UnmapResource(staging.AsResource(), 0, null);

            cmd.CopyBuffer(_tableBuffer, staging, 0, srcOffset, byteCount);
            cmd.Barrier(BarrierDesc.Buffer(_tableBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
            _isInShaderResource = true;
            ClearDirtyWords();
            return;
        }

        // Coalesce dirty bitmask words into contiguous sub-ranges, merging small gaps to limit CopyBuffer calls.
        _dirtySubRanges.Clear();
        var totalEntries = 0u;
        var hasOpenRange = false;
        var rangeStart = 0u;
        var rangeEnd = 0u;

        var wordMax = Math.Min(_dirtyWordMax, _dirtyWords.Length - 1);
        for (var w = Math.Max(0, _dirtyWordMin); w <= wordMax; w++)
        {
            var mask = _dirtyWords[w];
            if (mask == 0u)
            {
                continue;
            }

            _dirtyWords[w] = 0u;
            var wordBase = (uint)w << 5;
            while (mask != 0u)
            {
                var bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
                var idx = wordBase + (uint)bit;
                mask &= mask - 1u;
                if (idx >= _capacity)
                {
                    break;
                }

                if (!hasOpenRange)
                {
                    rangeStart = idx;
                    rangeEnd = idx;
                    hasOpenRange = true;
                }
                else if (idx <= rangeEnd + 1u + DIRTY_GAP_MERGE_THRESHOLD)
                {
                    rangeEnd = idx;
                }
                else
                {
                    var count = rangeEnd - rangeStart + 1u;
                    _dirtySubRanges.Add((rangeStart, count));
                    totalEntries += count;
                    rangeStart = idx;
                    rangeEnd = idx;
                }
            }
        }

        if (hasOpenRange)
        {
            var count = rangeEnd - rangeStart + 1u;
            _dirtySubRanges.Add((rangeStart, count));
            totalEntries += count;
        }

        _hasDirtyRange = false;
        _dirtyWordMin = int.MaxValue;
        _dirtyWordMax = 0;

        if (totalEntries == 0u)
        {
            return;
        }

        var totalBytes = (ulong)totalEntries * sizeof(uint);
        var stagingDesc = new BufferDesc
        {
            Size = totalBytes,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        };

        var stagingBuf = resourceManager.CreateTransientUploadBuffer(stagingDesc, out var stagingBaseOffset);
        var pStaging = (uint*)((byte*)resourceDatabase.MapResource(stagingBuf.AsResource(), 0, null) + stagingBaseOffset);
        var pCpuBase = (uint*)_cpuTable.GetUnsafePtr();
        var cursorEntries = 0u;

        for (var i = 0; i < _dirtySubRanges.Count; i++)
        {
            var (start, count) = _dirtySubRanges[i];
            var rangeBytes = (ulong)count * sizeof(uint);
            System.Buffer.MemoryCopy(pCpuBase + start, pStaging + cursorEntries, rangeBytes, rangeBytes);
            cursorEntries += count;
        }
        resourceDatabase.UnmapResource(stagingBuf.AsResource(), 0, null);

        cmd.Barrier(BarrierDesc.Buffer(_tableBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));

        cursorEntries = 0u;
        for (var i = 0; i < _dirtySubRanges.Count; i++)
        {
            var (start, count) = _dirtySubRanges[i];
            cmd.CopyBuffer(_tableBuffer, stagingBuf, (ulong)start * sizeof(uint), stagingBaseOffset + (ulong)cursorEntries * sizeof(uint), (ulong)count * sizeof(uint));
            cursorEntries += count;
        }

        cmd.Barrier(BarrierDesc.Buffer(_tableBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
    }

    private void ClearDirtyWords()
    {
        if (_hasDirtyRange)
        {
            var wordMax = Math.Min(_dirtyWordMax, _dirtyWords.Length - 1);
            for (var w = Math.Max(0, _dirtyWordMin); w <= wordMax; w++)
            {
                _dirtyWords[w] = 0u;
            }
        }

        _hasDirtyRange = false;
        _dirtyWordMin = int.MaxValue;
        _dirtyWordMax = 0;
    }

    public void Dispose()
    {
        _cpuTable.Dispose();
        _dirtyWords.Dispose();
        _dirtySubRanges.Dispose();

        if (_tableBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_tableBuffer.AsResource());
            _tableBuffer = Handle<GPUBuffer>.Invalid;
        }
    }
}
