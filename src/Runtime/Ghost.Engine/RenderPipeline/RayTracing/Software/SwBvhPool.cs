using Ghost.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Engine.RenderPipeline;

internal struct SwPoolAllocation
{
    public uint offset;
    public uint count;
    public readonly bool IsValid => count > 0u;
}

/// <summary>
/// Contiguous growable GPU buffer pool with first-fit free-list sub-allocation.
/// Keeps all SW BLAS nodes or leaves inside a single bindless structured buffer.
/// </summary>
internal sealed class SwGpuSubPool : IDisposable
{
    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;
    private readonly string _name;
    private readonly uint _elementStride;
    private UnsafeList<SwPoolAllocation> _freeBlocks;

    private Handle<GPUBuffer> _buffer;
    private uint _capacityElements;
    private bool _disposed;

    public Handle<GPUBuffer> Buffer => _buffer;
    public uint CapacityElements => _capacityElements;

    public SwGpuSubPool(IResourceAllocator allocator, IResourceDatabase database, string name, uint elementStride, uint initialCapacity)
    {
        _allocator = allocator;
        _database = database;
        _name = name;
        _elementStride = elementStride;
        _capacityElements = Math.Max(initialCapacity, 64u);

        _freeBlocks = new UnsafeList<SwPoolAllocation>(32, AllocationHandle.Persistent);
        _buffer = CreateGpuBuffer(_capacityElements);
        _freeBlocks.Add(new SwPoolAllocation { offset = 0u, count = _capacityElements });
    }

    public SwPoolAllocation Allocate(uint elementCount, ICommandBuffer cmd)
    {
        if (elementCount == 0u)
        {
            return default;
        }

        var alloc = TryAllocateFromFreeList(elementCount);
        if (alloc.IsValid)
        {
            return alloc;
        }

        Grow(_capacityElements + Math.Max(_capacityElements, elementCount), cmd);
        return TryAllocateFromFreeList(elementCount);
    }

    public void Free(SwPoolAllocation alloc)
    {
        if (!alloc.IsValid)
        {
            return;
        }

        var insertIndex = 0;
        while (insertIndex < _freeBlocks.Count && _freeBlocks[insertIndex].offset < alloc.offset)
        {
            insertIndex++;
        }

        _freeBlocks.Insert(insertIndex, alloc);

        if (insertIndex + 1 < _freeBlocks.Count)
        {
            var next = _freeBlocks[insertIndex + 1];
            if (alloc.offset + alloc.count == next.offset)
            {
                _freeBlocks[insertIndex] = new SwPoolAllocation { offset = alloc.offset, count = alloc.count + next.count };
                _freeBlocks.RemoveAt(insertIndex + 1);
            }
        }

        if (insertIndex > 0)
        {
            var prev = _freeBlocks[insertIndex - 1];
            var cur = _freeBlocks[insertIndex];
            if (prev.offset + prev.count == cur.offset)
            {
                _freeBlocks[insertIndex - 1] = new SwPoolAllocation { offset = prev.offset, count = prev.count + cur.count };
                _freeBlocks.RemoveAt(insertIndex);
            }
        }
    }

    private SwPoolAllocation TryAllocateFromFreeList(uint elementCount)
    {
        for (var i = 0; i < _freeBlocks.Count; i++)
        {
            var block = _freeBlocks[i];
            if (block.count < elementCount)
            {
                continue;
            }

            var result = new SwPoolAllocation { offset = block.offset, count = elementCount };
            if (block.count == elementCount)
            {
                _freeBlocks.RemoveAt(i);
            }
            else
            {
                _freeBlocks[i] = new SwPoolAllocation { offset = block.offset + elementCount, count = block.count - elementCount };
            }

            return result;
        }

        return default;
    }

    private void Grow(uint newCapacity, ICommandBuffer cmd)
    {
        var oldBuffer = _buffer;
        var oldCapacity = _capacityElements;
        var newBuffer = CreateGpuBuffer(newCapacity);

        cmd.Barrier(
            BarrierDesc.Buffer(oldBuffer, BarrierSync.All, BarrierSync.Copy, BarrierAccess.Common, BarrierAccess.CopySource, force: true),
            BarrierDesc.Buffer(newBuffer, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest, force: true));

        cmd.CopyBuffer(newBuffer, oldBuffer, 0ul, 0ul, (ulong)oldCapacity * _elementStride);

        cmd.Barrier(BarrierDesc.Buffer(newBuffer, BarrierSync.Copy, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.UnorderedAccess, force: true));

        _database.ReleaseResource(oldBuffer.AsResource());

        var addedCount = newCapacity - oldCapacity;
        if (_freeBlocks.Count > 0 && _freeBlocks[_freeBlocks.Count - 1].offset + _freeBlocks[_freeBlocks.Count - 1].count == oldCapacity)
        {
            var lastIdx = _freeBlocks.Count - 1;
            var last = _freeBlocks[lastIdx];
            _freeBlocks[lastIdx] = new SwPoolAllocation { offset = last.offset, count = last.count + addedCount };
        }
        else
        {
            _freeBlocks.Add(new SwPoolAllocation { offset = oldCapacity, count = addedCount });
        }

        _buffer = newBuffer;
        _capacityElements = newCapacity;
    }

    private Handle<GPUBuffer> CreateGpuBuffer(uint capacityElements)
    {
        var desc = new BufferDesc
        {
            Size = (ulong)capacityElements * _elementStride,
            Stride = _elementStride,
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        return _allocator.CreateBuffer(in desc, _name);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_buffer.IsValid)
        {
            _database.ReleaseResource(_buffer.AsResource());
        }

        _freeBlocks.Dispose();
        _disposed = true;
    }
}
