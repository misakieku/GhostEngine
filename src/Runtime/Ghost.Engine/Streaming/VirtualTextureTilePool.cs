using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Streaming;

internal readonly struct UniformBlockKey : IEquatable<UniformBlockKey>
{
    public readonly UInt128 data;
    public readonly uint bytesPerBlock;

    public UniformBlockKey(UInt128 data, uint bytesPerBlock)
    {
        this.data = data;
        this.bytesPerBlock = bytesPerBlock;
    }

    public bool Equals(UniformBlockKey other) => bytesPerBlock == other.bytesPerBlock && data == other.data;
    public override bool Equals(object? obj) => obj is UniformBlockKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(data, bytesPerBlock);
}

internal struct VirtualTileSlotInfo
{
    public uint virtualTextureId;
    public uint flatTileIndex;
    public ulong lastUsedFrame;
    public uint refCount;
    public bool isPinned;
    public bool isUniform;
    public bool isResident;
    public byte mip;
    public UniformBlockKey uniformKey;
}

/// <summary>
/// Manages 64 KB physical tile heaps for Streaming Virtual Texturing, including LRU eviction and uniform-block deduplication.
/// </summary>
public sealed unsafe class VirtualTextureTilePool : IDisposable
{
    public const uint INVALID_SLOT = uint.MaxValue;
    public const uint SLOTS_PER_HEAP = 1024u; // 64 MB per heap

    private struct QuarantineSlot
    {
        public uint slot;
        public ulong readyFrame;
    }

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private UnsafeArray<Handle<GPUResource>> _heaps;
    private readonly uint _slotCount;
    private readonly uint _frameQuarantineDepth;

    private UnsafeArray<VirtualTileSlotInfo> _slotInfos;
    private UnsafeList<uint> _freeSlots;
    private UnsafeList<QuarantineSlot> _quarantineSlots;
    private UnsafeHashMap<UniformBlockKey, uint> _uniformSlotMap;
    private uint _activeSlotCount;
    private uint _allocatedHeapCount;
    private uint _allocatedCount;
    private bool _disposed;

    public uint SlotCount => _slotCount;
    public uint ActiveSlotCount => _activeSlotCount;
    public uint AllocatedHeapCount => _allocatedHeapCount;
    public uint AllocatedCount => _allocatedCount;
    public uint FreeCount => (uint)_freeSlots.Count;
    public uint QuarantinedCount => (uint)_quarantineSlots.Count;
    public uint FrameQuarantineDepth => _frameQuarantineDepth;
    public ulong TotalSizeBytes => (ulong)_activeSlotCount * VirtualTextureConstants.TILE_SIZE_BYTES;

    public VirtualTextureTilePool(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint slotCount, uint frameBufferCount = 2u)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _slotCount = Math.Max(slotCount, 4u);
        _frameQuarantineDepth = Math.Max(1u, frameBufferCount);

        var heapCount = (_slotCount + SLOTS_PER_HEAP - 1u) / SLOTS_PER_HEAP;
        _heaps = new UnsafeArray<Handle<GPUResource>>((int)heapCount, AllocationHandle.Persistent, AllocationOption.Clear);

        _slotInfos = new UnsafeArray<VirtualTileSlotInfo>((int)_slotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        for (var i = 0; i < (int)_slotCount; i++)
        {
            _slotInfos[i].virtualTextureId = INVALID_SLOT;
            _slotInfos[i].flatTileIndex = INVALID_SLOT;
        }

        _freeSlots = new UnsafeList<uint>((int)_slotCount, AllocationHandle.Persistent);
        _quarantineSlots = new UnsafeList<QuarantineSlot>(64, AllocationHandle.Persistent);
        _uniformSlotMap = new UnsafeHashMap<UniformBlockKey, uint>(64, AllocationHandle.Persistent);

        // Allocate only the first heap up front (up to 64 MB) and grow lazily as streaming demands more slots.
        var grown = TryGrowOneHeap();
        Logger.DebugAssert(grown, "Failed to allocate initial VirtualTextureTilePool heap.");
    }

    internal bool TryEnsureFreeSlots(uint requiredSlots)
    {
        while ((uint)_freeSlots.Count < requiredSlots)
        {
            if (!TryGrowOneHeap())
            {
                return false;
            }
        }

        return true;
    }

    private bool TryGrowOneHeap()
    {
        if (_allocatedHeapCount >= (uint)_heaps.Length)
        {
            return false;
        }

        var heapIndex = _allocatedHeapCount;
        var baseSlot = heapIndex * SLOTS_PER_HEAP;
        var tilesInHeap = Math.Min(SLOTS_PER_HEAP, _slotCount - baseSlot);
        var allocDesc = new AllocationDesc
        {
            Size = (ulong)tilesInHeap * VirtualTextureConstants.TILE_SIZE_BYTES,
            Alignment = (ulong)VirtualTextureConstants.TILE_SIZE_BYTES,
            HeapType = HeapType.Default,
            HeapFlags = HeapFlags.AllowOnlyTextures,
        };

        var heap = _resourceAllocator.Allocate(in allocDesc, $"VT_TilePool_Heap_{heapIndex}");
        if (!heap.IsValid)
        {
            Logger.Warning($"Failed to grow VirtualTextureTilePool with heap {heapIndex} ({tilesInHeap} tiles).");
            return false;
        }

        _heaps[(int)heapIndex] = heap;
        _allocatedHeapCount++;
        _activeSlotCount += tilesInHeap;

        for (var i = (int)tilesInHeap - 1; i >= 0; i--)
        {
            _freeSlots.Add(baseSlot + (uint)i);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ResolveHeapLocation(uint physicalSlot, out Handle<GPUResource> heap, out uint heapTileOffset)
    {
        Logger.DebugAssert(physicalSlot < _activeSlotCount);
        var heapIdx = physicalSlot / SLOTS_PER_HEAP;
        heap = _heaps[heapIdx];
        heapTileOffset = physicalSlot % SLOTS_PER_HEAP;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref VirtualTileSlotInfo GetSlotInfo(uint physicalSlot) => ref _slotInfos[(int)physicalSlot];

    internal void AdvanceFrame(ulong currentFrame)
    {
        for (var i = _quarantineSlots.Count - 1; i >= 0; i--)
        {
            if (_quarantineSlots[i].readyFrame <= currentFrame)
            {
                var slot = _quarantineSlots[i].slot;
                _quarantineSlots.RemoveAtSwapBack(i);
                _freeSlots.Add(slot);
            }
        }
    }

    internal bool TryAllocateFreeSlot(uint virtualTextureId, uint flatTileIndex, ulong currentFrame, bool isPinned, out uint physicalSlot, byte mip = 0)
    {
        if (_freeSlots.Count == 0 && !TryGrowOneHeap())
        {
            physicalSlot = INVALID_SLOT;
            return false;
        }

        physicalSlot = _freeSlots[_freeSlots.Count - 1];
        _freeSlots.RemoveAt(_freeSlots.Count - 1);
        _allocatedCount++;

        _slotInfos[(int)physicalSlot] = new VirtualTileSlotInfo
        {
            virtualTextureId = virtualTextureId,
            flatTileIndex = flatTileIndex,
            lastUsedFrame = currentFrame,
            refCount = 1u,
            isPinned = isPinned,
            isUniform = false,
            isResident = false,
            mip = mip,
            uniformKey = default,
        };

        return true;
    }

    internal bool TryAcquireExistingUniformSlot(UniformBlockKey key, ulong currentFrame, out uint physicalSlot)
    {
        if (_uniformSlotMap.TryGetValue(key, out physicalSlot))
        {
            ref var info = ref _slotInfos[(int)physicalSlot];
            info.refCount++;
            info.lastUsedFrame = currentFrame;
            return true;
        }

        physicalSlot = INVALID_SLOT;
        return false;
    }

    internal void RegisterUniformSlot(uint physicalSlot, UniformBlockKey key, ulong currentFrame)
    {
        ref var info = ref _slotInfos[(int)physicalSlot];
        info.virtualTextureId = INVALID_SLOT;
        info.flatTileIndex = INVALID_SLOT;
        info.lastUsedFrame = currentFrame;
        info.refCount = 1u;
        info.isPinned = false;
        info.isUniform = true;
        info.uniformKey = key;
        _uniformSlotMap[key] = physicalSlot;
    }

    /// <summary>
    /// Selects the least-recently-used unpinned slot that is safe to evict (idle beyond the frame quarantine window, or returns false if none).
    /// </summary>
    internal bool TrySelectEvictionCandidate(ulong currentFrame, out uint victimSlot, out uint evictedVtId, out uint evictedTileIndex)
    {
        var oldestFrame = ulong.MaxValue;
        victimSlot = INVALID_SLOT;

        for (var i = 0u; i < _activeSlotCount; i++)
        {
            ref readonly var info = ref _slotInfos[(int)i];
            if (info.isPinned || info.isUniform || !info.isResident)
            {
                continue;
            }

            if (info.virtualTextureId == INVALID_SLOT)
            {
                continue;
            }

            if (info.lastUsedFrame + _frameQuarantineDepth >= currentFrame)
            {
                continue;
            }

            if (info.lastUsedFrame < oldestFrame)
            {
                oldestFrame = info.lastUsedFrame;
                victimSlot = i;
            }
        }

        if (victimSlot == INVALID_SLOT)
        {
            evictedVtId = INVALID_SLOT;
            evictedTileIndex = INVALID_SLOT;
            return false;
        }

        ref readonly var victim = ref _slotInfos[(int)victimSlot];
        evictedVtId = victim.virtualTextureId;
        evictedTileIndex = victim.flatTileIndex;
        return true;
    }

    /// <summary>
    /// Selects the finest-mip (tie-broken by oldest frame) unpinned resident tile strictly finer than <paramref name="maxMipExclusive"/>.
    /// Callers must quarantine the returned slot via <see cref="ReleaseSlot"/> with <c>immediateFree: false</c> because it may still be referenced by in-flight GPU work.
    /// </summary>
    internal bool TrySelectPressureEvictionCandidate(byte maxMipExclusive, out uint victimSlot, out uint evictedVtId, out uint evictedTileIndex, ulong currentFrame = 0, bool allowSameMipOldest = false)
    {
        var bestMip = byte.MaxValue;
        var oldestFrame = ulong.MaxValue;
        victimSlot = INVALID_SLOT;

        for (var i = 0u; i < _activeSlotCount; i++)
        {
            ref readonly var info = ref _slotInfos[(int)i];
            if (info.isPinned || info.isUniform || !info.isResident)
            {
                continue;
            }

            if (info.virtualTextureId == INVALID_SLOT)
            {
                continue;
            }

            if (info.mip >= maxMipExclusive)
            {
                if (!allowSameMipOldest || info.mip != maxMipExclusive || info.lastUsedFrame >= currentFrame)
                {
                    continue;
                }
            }

            if (info.mip < bestMip || (info.mip == bestMip && info.lastUsedFrame < oldestFrame))
            {
                bestMip = info.mip;
                oldestFrame = info.lastUsedFrame;
                victimSlot = i;
            }
        }

        if (victimSlot == INVALID_SLOT)
        {
            evictedVtId = INVALID_SLOT;
            evictedTileIndex = INVALID_SLOT;
            return false;
        }

        ref readonly var victim = ref _slotInfos[(int)victimSlot];
        evictedVtId = victim.virtualTextureId;
        evictedTileIndex = victim.flatTileIndex;
        return true;
    }

    /// <summary>
    /// Reassigns an already-idle evicted slot directly to a new virtual tile.
    /// </summary>
    internal void ReassignEvictedSlot(uint physicalSlot, uint newVtId, uint newTileIndex, ulong currentFrame, byte mip = 0)
    {
        ref var info = ref _slotInfos[(int)physicalSlot];
        if (info.isUniform)
        {
            _uniformSlotMap.Remove(info.uniformKey);
        }

        info = new VirtualTileSlotInfo
        {
            virtualTextureId = newVtId,
            flatTileIndex = newTileIndex,
            lastUsedFrame = currentFrame,
            refCount = 1u,
            isPinned = false,
            isUniform = false,
            isResident = false,
            mip = mip,
            uniformKey = default,
        };
    }

    internal void ReleaseSlot(uint physicalSlot, ulong currentFrame, bool immediateFree = false)
    {
        if (physicalSlot >= _slotCount)
        {
            return;
        }

        ref var info = ref _slotInfos[(int)physicalSlot];
        if (info.isUniform && info.refCount > 1u)
        {
            info.refCount--;
            return;
        }

        if (info.isUniform)
        {
            _uniformSlotMap.Remove(info.uniformKey);
        }

        info = new VirtualTileSlotInfo
        {
            virtualTextureId = INVALID_SLOT,
            flatTileIndex = INVALID_SLOT,
        };

        if (_allocatedCount > 0)
        {
            _allocatedCount--;
        }

        if (immediateFree)
        {
            _freeSlots.Add(physicalSlot);
        }
        else
        {
            _quarantineSlots.Add(new QuarantineSlot
            {
                slot = physicalSlot,
                readyFrame = currentFrame + _frameQuarantineDepth + 1u,
            });
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        _uniformSlotMap.Clear();

        _slotInfos.Dispose();
        _freeSlots.Dispose();
        _quarantineSlots.Dispose();
        _uniformSlotMap.Dispose();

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
        }
        _heaps.Dispose();
    }
}
