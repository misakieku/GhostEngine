using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Utilities;

namespace Ghost.Graphics.RenderGraphModule;

/// <summary>
/// Allocates shader property constant buffers from fence-synchronized per-frame-slot upload chunks
/// at 256-byte aligned offsets for root CBV binding.
/// </summary>
internal sealed unsafe class RenderGraphPropertyAllocator : IDisposable
{
    public const uint DEFAULT_SLOT_BUFFER_SIZE = 256 * 1024;
    public const uint ALIGNMENT = 256;

    private struct UploadChunk
    {
        public Handle<GPUBuffer> buffer;
        public byte* pMappedBase;
        public uint offset;
        public uint capacity;
    }

    private sealed class FrameSlotPool
    {
        public readonly List<UploadChunk> chunks = new(1);
        public int activeChunkIndex;
        public ulong lastFrameNumber = ulong.MaxValue;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;
    private readonly List<FrameSlotPool> _slots = new(4);

    private FrameSlotPool? _currentSlot;
    private bool _disposed;

    public RenderGraphPropertyAllocator(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    /// <summary>
    /// Selects the active frame slot and resets its chunk offsets once that slot's GPU work has retired.
    /// </summary>
    public void BeginFrame(int frameSlot, int frameSlotCount, ulong? frameNumber = null)
    {
        if (_disposed)
        {
            return;
        }

        var slotIndex = Math.Max(0, frameSlot);
        var requiredCount = Math.Max(slotIndex + 1, Math.Max(1, frameSlotCount));
        while (_slots.Count < requiredCount)
        {
            _slots.Add(new FrameSlotPool());
        }

        var slot = _slots[slotIndex];
        _currentSlot = slot;

        if (frameNumber.HasValue && slot.lastFrameNumber == frameNumber.Value)
        {
            return;
        }

        slot.lastFrameNumber = frameNumber ?? ulong.MaxValue;
        slot.activeChunkIndex = 0;
        for (var i = 0; i < slot.chunks.Count; i++)
        {
            var chunk = slot.chunks[i];
            chunk.offset = 0;
            slot.chunks[i] = chunk;
        }
    }

    /// <summary>
    /// Copies property data into the active frame slot's upload chunk and returns its buffer and 256-byte aligned offset.
    /// </summary>
    public uint Allocate<TProperty>(scoped in TProperty property, out Handle<GPUBuffer> buffer) where TProperty : unmanaged
    {
        if (_disposed)
        {
            buffer = Handle<GPUBuffer>.Invalid;
            return uint.MaxValue;
        }

        if (_currentSlot == null)
        {
            BeginFrame(0, 1, null);
        }

        var slot = _currentSlot!;
        var size = (uint)sizeof(TProperty);
        var alignedSize = (size + (ALIGNMENT - 1u)) & ~(ALIGNMENT - 1u);

        if (slot.chunks.Count == 0)
        {
            var initialChunk = CreateChunk(Math.Max(DEFAULT_SLOT_BUFFER_SIZE, alignedSize), _slots.IndexOf(slot), 0);
            if (!initialChunk.buffer.IsValid)
            {
                buffer = Handle<GPUBuffer>.Invalid;
                return uint.MaxValue;
            }

            slot.chunks.Add(initialChunk);
            slot.activeChunkIndex = 0;
        }

        while (slot.chunks[slot.activeChunkIndex].offset + alignedSize > slot.chunks[slot.activeChunkIndex].capacity)
        {
            slot.activeChunkIndex++;
            if (slot.activeChunkIndex == slot.chunks.Count)
            {
                var overflowChunk = CreateChunk(Math.Max(DEFAULT_SLOT_BUFFER_SIZE, alignedSize), _slots.IndexOf(slot), slot.activeChunkIndex);
                if (!overflowChunk.buffer.IsValid)
                {
                    slot.activeChunkIndex--;
                    buffer = Handle<GPUBuffer>.Invalid;
                    return uint.MaxValue;
                }

                slot.chunks.Add(overflowChunk);
                break;
            }
        }

        var activeIdx = slot.activeChunkIndex;
        var chunk = slot.chunks[activeIdx];
        var currentOffset = chunk.offset;
        chunk.offset = currentOffset + alignedSize;
        slot.chunks[activeIdx] = chunk;

        fixed (TProperty* pProp = &property)
        {
            MemoryUtility.MemCpy(chunk.pMappedBase + currentOffset, pProp, size);
        }

        buffer = chunk.buffer;
        return currentOffset;
    }

    private UploadChunk CreateChunk(uint capacity, int slotIndex, int chunkIndex)
    {
        var desc = new BufferDesc
        {
            Size = capacity,
            Stride = ALIGNMENT,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        };

        var buffer = _allocator.CreateBuffer(in desc, $"RenderGraph_Properties_S{slotIndex}_C{chunkIndex}");
        if (!buffer.IsValid)
        {
            return default;
        }

        var pMapped = (byte*)_database.MapResource(buffer.AsResource(), 0, null);
        if (pMapped == null)
        {
            _database.ReleaseResource(buffer.AsResource());
            return default;
        }

        return new UploadChunk
        {
            buffer = buffer,
            pMappedBase = pMapped,
            offset = 0,
            capacity = capacity,
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _currentSlot = null;

        for (var s = 0; s < _slots.Count; s++)
        {
            var slot = _slots[s];
            for (var c = 0; c < slot.chunks.Count; c++)
            {
                var chunk = slot.chunks[c];
                if (chunk.buffer.IsValid)
                {
                    if (chunk.pMappedBase != null)
                    {
                        _database.UnmapResource(chunk.buffer.AsResource(), 0, null);
                    }

                    _database.ReleaseResource(chunk.buffer.AsResource());
                }
            }

            slot.chunks.Clear();
        }

        _slots.Clear();
    }
}
