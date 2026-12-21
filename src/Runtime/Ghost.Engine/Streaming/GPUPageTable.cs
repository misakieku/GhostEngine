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

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;

    private Handle<GPUBuffer> _tableBuffer;
    private readonly uint _capacity;
    private uint _allocatedPages;
    private readonly List<(uint start, uint count)> _freeRanges = new();
    private UnsafeArray<uint> _cpuTable;
    private uint _dirtyMin = uint.MaxValue;
    private uint _dirtyMax;
    private bool _hasDirtyRange;
    private bool _isInShaderResource;

    public Handle<GPUBuffer> Buffer => _tableBuffer;
    public uint Capacity => _capacity;
    public uint AllocatedPages => _allocatedPages;
    public uint BindlessIndex => _resourceDatabase.GetBindlessIndex(_tableBuffer.AsResource());

    public GPUPageTable(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint initialCapacity = 65536)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _capacity = Math.Max(initialCapacity, 1024u);

        _cpuTable = new UnsafeArray<uint>((int)_capacity, AllocationHandle.Persistent);
        for (var i = 0; i < (int)_capacity; i++)
        {
            _cpuTable[i] = PAGE_NOT_RESIDENT;
        }

        var desc = new BufferDesc
        {
            Size = (ulong)_capacity * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };

        _tableBuffer = _resourceAllocator.CreateBuffer(in desc, "GPU_Page_Table");
        Logger.DebugAssert(_tableBuffer.IsValid, "Failed to create GPUPageTable buffer.");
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
        _allocatedPages += pageCount;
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
            if (!_hasDirtyRange)
            {
                _dirtyMin = globalPageId;
                _dirtyMax = globalPageId;
                _hasDirtyRange = true;
            }
            else
            {
                if (globalPageId < _dirtyMin)
                {
                    _dirtyMin = globalPageId;
                }
                if (globalPageId > _dirtyMax)
                {
                    _dirtyMax = globalPageId;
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
        if (!_hasDirtyRange)
        {
            return;
        }

        var firstIndex = _isInShaderResource ? _dirtyMin : 0u;
        var lastIndex = _isInShaderResource ? _dirtyMax : _capacity - 1u;
        if (lastIndex < firstIndex)
        {
            _hasDirtyRange = false;
            return;
        }

        var count = lastIndex - firstIndex + 1u;
        var byteCount = (ulong)count * sizeof(uint);
        var dstByteOffset = (ulong)firstIndex * sizeof(uint);

        var desc = new BufferDesc
        {
            Size = byteCount,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        };

        var staging = resourceManager.CreateTransientUploadBuffer(desc, out var srcOffset);
        var pDst = (uint*)((byte*)resourceDatabase.MapResource(staging.AsResource(), 0, null) + srcOffset);
        var pSrc = (uint*)_cpuTable.GetUnsafePtr() + firstIndex;
        System.Buffer.MemoryCopy(pSrc, pDst, byteCount, byteCount);
        resourceDatabase.UnmapResource(staging.AsResource(), 0, null);

        if (_isInShaderResource)
        {
            cmd.Barrier(BarrierDesc.Buffer(_tableBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
        }

        cmd.CopyBuffer(_tableBuffer, staging, dstByteOffset, srcOffset, byteCount);
        cmd.Barrier(BarrierDesc.Buffer(_tableBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        _isInShaderResource = true;
        _hasDirtyRange = false;
    }

    public void Dispose()
    {
        _cpuTable.Dispose();

        if (_tableBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_tableBuffer.AsResource());
            _tableBuffer = Handle<GPUBuffer>.Invalid;
        }
    }
}
