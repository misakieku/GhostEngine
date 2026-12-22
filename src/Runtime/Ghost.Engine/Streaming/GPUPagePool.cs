using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Engine.Streaming;

/// <summary>
/// Manages the centralized GPU Page Pool buffer (divided into 128KB physical slots).
/// Uses a D3D12 Reserved Buffer backed by lazily committed 64 MB heaps when supported,
/// falling back to a single committed buffer otherwise.
/// </summary>
public sealed unsafe class GPUPagePool : IDisposable
{
    public const uint PAGES_PER_HEAP = 512u; // 64 MB per heap (512 * 128 KB = 1024 * 64 KB D3D12 tiles)
    private const uint D3D12_TILE_SIZE_BYTES = 65_536u;
    private const uint D3D12_TILES_PER_PAGE = MeshletPageConstants.PAGE_SIZE / D3D12_TILE_SIZE_BYTES; // 2

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly ICommandQueue? _copyQueue;
    private readonly IFence? _mappingFence;
    private readonly object _growLock = new();

    private Handle<GPUBuffer> _poolBuffer;
    private UnsafeArray<Handle<GPUResource>> _heaps;
    private readonly bool _isReserved;
    private readonly uint _slotCount;
    private readonly ulong _totalSizeBytes;
    private uint _activeSlotCount;
    private uint _allocatedHeapCount;
    private uint _allocatedCount;
    private ulong _mappingFenceValue;
    private ulong _pendingSyncFenceValue;
    private UnsafeList<uint> _freeSlots;
    private bool _disposed;

    public Handle<GPUBuffer> Buffer => _poolBuffer;
    public uint SlotCount => _slotCount;
    public uint ActiveSlotCount => _activeSlotCount;
    public uint AllocatedHeapCount => _allocatedHeapCount;
    public uint AllocatedCount => _allocatedCount;
    public bool IsReserved => _isReserved;
    public ulong TotalSizeBytes => _totalSizeBytes;
    public ulong CommittedSizeBytes => (ulong)_activeSlotCount * (ulong)MeshletPageConstants.PAGE_SIZE;
    public uint BindlessIndex => _resourceDatabase.GetBindlessIndex(_poolBuffer.AsResource());

    public GPUPagePool(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint slotCount, ICommandQueue? copyQueue = null, IFence? mappingFence = null, bool enableReservedBuffer = false)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _copyQueue = copyQueue;
        _mappingFence = mappingFence;
        _slotCount = Math.Max(slotCount, 1u);
        _totalSizeBytes = _slotCount * (ulong)MeshletPageConstants.PAGE_SIZE;

        var desc = new BufferDesc
        {
            Size = _totalSizeBytes,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        };

        _freeSlots = new UnsafeList<uint>((int)_slotCount, AllocationHandle.Persistent);

        if (enableReservedBuffer && _copyQueue != null)
        {
            _isReserved = true;
            _poolBuffer = _resourceAllocator.CreateReservedBuffer(in desc, "GPU_Page_Pool");
            Logger.DebugAssert(_poolBuffer.IsValid, "Failed to create reserved GPUPagePool buffer.");

            var heapCount = (_slotCount + PAGES_PER_HEAP - 1u) / PAGES_PER_HEAP;
            _heaps = new UnsafeArray<Handle<GPUResource>>((int)heapCount, AllocationHandle.Persistent, AllocationOption.Clear);

            // Commit only the first heap chunk up front (up to 64 MB) and grow lazily as streaming demands more slots.
            var grown = TryGrowOneHeapLocked();
            Logger.DebugAssert(grown, "Failed to allocate initial GPUPagePool heap.");
        }
        else
        {
            _isReserved = false;
            _poolBuffer = _resourceAllocator.CreateBuffer(in desc, "GPU_Page_Pool");
            Logger.DebugAssert(_poolBuffer.IsValid, "Failed to create GPUPagePool buffer.");

            _activeSlotCount = _slotCount;
            for (var i = (int)_slotCount - 1; i >= 0; i--)
            {
                _freeSlots.Add((uint)i);
            }
        }
    }

    internal bool ConsumePendingMappingSync(out ulong fenceValue)
    {
        lock (_growLock)
        {
            if (_pendingSyncFenceValue == 0ul)
            {
                fenceValue = 0ul;
                return false;
            }

            fenceValue = _pendingSyncFenceValue;
            _pendingSyncFenceValue = 0ul;
            return true;
        }
    }

    private bool TryGrowOneHeapLocked()
    {
        if (!_isReserved || _allocatedHeapCount >= (uint)_heaps.Length || _copyQueue == null)
        {
            return false;
        }

        var heapIndex = _allocatedHeapCount;
        var baseSlot = heapIndex * PAGES_PER_HEAP;
        var pagesInHeap = Math.Min(PAGES_PER_HEAP, _slotCount - baseSlot);
        var allocDesc = new AllocationDesc
        {
            Size = (ulong)pagesInHeap * (ulong)MeshletPageConstants.PAGE_SIZE,
            Alignment = D3D12_TILE_SIZE_BYTES,
            HeapType = HeapType.Default,
            HeapFlags = HeapFlags.AllowOnlyBuffers,
        };

        var heap = _resourceAllocator.Allocate(in allocDesc, $"GPU_Page_Pool_Heap_{heapIndex}");
        if (!heap.IsValid)
        {
            Logger.Warning($"Failed to grow GPUPagePool with heap {heapIndex} ({pagesInHeap} pages).");
            return false;
        }

        Span<TileMappingUpdate> update = stackalloc TileMappingUpdate[1];
        update[0] = new TileMappingUpdate
        {
            Subresource = 0u,
            TileX = baseSlot * D3D12_TILES_PER_PAGE,
            TileY = 0u,
            TileCount = pagesInHeap * D3D12_TILES_PER_PAGE,
            Heap = heap,
            HeapTileOffset = 0u,
        };
        _copyQueue.UpdateTileMappings(_poolBuffer, update);

        if (_mappingFence != null)
        {
            _mappingFenceValue++;
            _copyQueue.Signal(_mappingFence, _mappingFenceValue);
            _pendingSyncFenceValue = _mappingFenceValue;
        }

        _heaps[(int)heapIndex] = heap;
        _allocatedHeapCount++;
        _activeSlotCount += pagesInHeap;

        for (var i = (int)pagesInHeap - 1; i >= 0; i--)
        {
            _freeSlots.Add(baseSlot + (uint)i);
        }

        return true;
    }

    public bool TryAllocateSlot(out uint physicalSlot)
    {
        lock (_growLock)
        {
            if (_freeSlots.Count == 0 && (!TryGrowOneHeapLocked() || _freeSlots.Count == 0))
            {
                physicalSlot = uint.MaxValue;
                return false;
            }

            physicalSlot = _freeSlots[_freeSlots.Count - 1];
            _freeSlots.RemoveAt(_freeSlots.Count - 1);
            _allocatedCount++;
            return true;
        }
    }

    public void FreeSlot(uint physicalSlot)
    {
        lock (_growLock)
        {
            if (physicalSlot < _activeSlotCount)
            {
                _freeSlots.Add(physicalSlot);
                if (_allocatedCount > 0)
                {
                    _allocatedCount--;
                }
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

        if (_freeSlots.IsCreated)
        {
            _freeSlots.Dispose();
        }

        if (_poolBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_poolBuffer.AsResource());
            _poolBuffer = Handle<GPUBuffer>.Invalid;
        }

        if (_heaps.IsCreated)
        {
            for (var i = 0; i < _heaps.Length; i++)
            {
                if (_heaps[i].IsValid)
                {
                    _resourceDatabase.ReleaseResource(_heaps[i]);
                    _heaps[i] = Handle<GPUResource>.Invalid;
                }
            }
            _heaps.Dispose();
        }
    }
}
