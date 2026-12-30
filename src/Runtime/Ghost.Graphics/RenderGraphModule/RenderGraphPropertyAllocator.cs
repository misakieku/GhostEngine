using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Utilities;

namespace Ghost.Graphics.RenderGraphModule;

/// <summary>
/// Allocates shader property constant buffers from fence-synchronized per-frame-slot upload/default buffer pairs
/// at 256-byte aligned offsets for GPU-resident root CBV binding.
/// </summary>
/// <remarks>
/// Staging into a <see cref="HeapType.Default"/> buffer keeps CBV reads in GPU VRAM and prevents GPU drivers
/// from performing CPU-side constant-buffer specialization against upload-heap contents, which can otherwise retain
/// stale bindless descriptor indices across RenderGraph heap reallocations on indirect mesh-shader draws.
/// </remarks>
internal sealed unsafe class RenderGraphPropertyAllocator : IDisposable
{
    public const uint DEFAULT_SLOT_BUFFER_SIZE = 256 * 1024;
    public const uint ALIGNMENT = 256;

    private struct UploadChunk
    {
        public Handle<GPUBuffer> uploadBuffer;
        public Handle<GPUBuffer> gpuBuffer;
        public byte* pMappedBase;
        public uint offset;
        public uint uploadedOffset;
        public uint capacity;
        public bool initialized;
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
            chunk.uploadedOffset = 0;
            slot.chunks[i] = chunk;
        }
    }

    public bool HasPendingUploads
    {
        get
        {
            if (_disposed || _currentSlot == null)
            {
                return false;
            }

            var chunks = _currentSlot.chunks;
            for (var i = 0; i < chunks.Count; i++)
            {
                if (chunks[i].offset > chunks[i].uploadedOffset)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public void RecordUploads(ICommandBuffer cmd)
    {
        if (_disposed || _currentSlot == null)
        {
            return;
        }

        var chunks = _currentSlot.chunks;
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            if (chunk.offset <= chunk.uploadedOffset)
            {
                continue;
            }

            var copyBytes = chunk.offset - chunk.uploadedOffset;
            if (chunk.initialized)
            {
                cmd.Barrier(BarrierDesc.Buffer(chunk.gpuBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ConstantBuffer, BarrierAccess.CopyDest));
            }

            cmd.CopyBuffer(chunk.gpuBuffer, chunk.uploadBuffer, chunk.uploadedOffset, chunk.uploadedOffset, copyBytes);
            cmd.Barrier(BarrierDesc.Buffer(chunk.gpuBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ConstantBuffer));

            chunk.uploadedOffset = chunk.offset;
            chunk.initialized = true;
            chunks[i] = chunk;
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
            if (!initialChunk.gpuBuffer.IsValid)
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
                if (!overflowChunk.gpuBuffer.IsValid)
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

        buffer = chunk.gpuBuffer;
        return currentOffset;
    }

    private UploadChunk CreateChunk(uint capacity, int slotIndex, int chunkIndex)
    {
        var uploadDesc = new BufferDesc
        {
            Size = capacity,
            Stride = ALIGNMENT,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        };

        var uploadBuffer = _allocator.CreateBuffer(in uploadDesc, $"RenderGraph_PropertiesUpload_S{slotIndex}_C{chunkIndex}");
        if (!uploadBuffer.IsValid)
        {
            return default;
        }

        var gpuDesc = new BufferDesc
        {
            Size = capacity,
            Stride = ALIGNMENT,
            Usage = BufferUsage.None,
            HeapType = HeapType.Default,
        };

        var gpuBuffer = _allocator.CreateBuffer(in gpuDesc, $"RenderGraph_Properties_S{slotIndex}_C{chunkIndex}");
        if (!gpuBuffer.IsValid)
        {
            _database.ReleaseResource(uploadBuffer.AsResource());
            return default;
        }

        var pMapped = (byte*)_database.MapResource(uploadBuffer.AsResource(), 0, null);
        if (pMapped == null)
        {
            _database.ReleaseResource(uploadBuffer.AsResource());
            _database.ReleaseResource(gpuBuffer.AsResource());
            return default;
        }

        return new UploadChunk
        {
            uploadBuffer = uploadBuffer,
            gpuBuffer = gpuBuffer,
            pMappedBase = pMapped,
            offset = 0,
            uploadedOffset = 0,
            capacity = capacity,
            initialized = false,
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
                if (chunk.uploadBuffer.IsValid)
                {
                    if (chunk.pMappedBase != null)
                    {
                        _database.UnmapResource(chunk.uploadBuffer.AsResource(), 0, null);
                    }

                    _database.ReleaseResource(chunk.uploadBuffer.AsResource());
                }

                if (chunk.gpuBuffer.IsValid)
                {
                    _database.ReleaseResource(chunk.gpuBuffer.AsResource());
                }
            }

            slot.chunks.Clear();
        }

        _slots.Clear();
    }
}
