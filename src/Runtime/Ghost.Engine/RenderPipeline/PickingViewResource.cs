#if GHOST_EDITOR
using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal sealed unsafe class PickingViewResource : IViewResource<PickingViewResource, PickingViewResource.Desc>
{
    public struct Desc
    {
        public int frameBufferCount;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    private Handle<GPUBuffer>[] _readbackSlots = Array.Empty<Handle<GPUBuffer>>();
    private bool[] _pendingSlots = Array.Empty<bool>();

    public static PickingViewResource Create(IResourceAllocator allocator, IResourceDatabase database)
    {
        return new PickingViewResource(allocator, database);
    }

    private PickingViewResource(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    public void EnsureResource(in Desc desc)
    {
        var count = Math.Max(1, desc.frameBufferCount);
        if (_readbackSlots.Length == count)
        {
            return;
        }

        Reset();

        _readbackSlots = new Handle<GPUBuffer>[count];
        _pendingSlots = new bool[count];

        var readbackDesc = new BufferDesc
        {
            Size = (ulong)sizeof(PickingGpuResult),
            Stride = (uint)sizeof(PickingGpuResult),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Readback
        };

        for (var i = 0; i < count; i++)
        {
            _readbackSlots[i] = _allocator.CreateBuffer(in readbackDesc, $"PickingReadback_{i}");
        }
    }

    public Handle<GPUBuffer> MarkAndGetReadbackSlot(int frameIndex)
    {
        if (_readbackSlots.Length == 0)
        {
            return Handle<GPUBuffer>.Invalid;
        }

        var slot = frameIndex % _readbackSlots.Length;
        _pendingSlots[slot] = true;
        return _readbackSlots[slot];
    }

    public bool TryReadCompletedSlot(int frameIndex, out PickingGpuResult result)
    {
        result = default;
        if (_readbackSlots.Length == 0)
        {
            return false;
        }

        var slot = frameIndex % _readbackSlots.Length;
        if (!_pendingSlots[slot])
        {
            return false;
        }

        _pendingSlots[slot] = false;
        var buffer = _readbackSlots[slot];
        if (!buffer.IsValid)
        {
            return false;
        }

        var pData = (PickingGpuResult*)_database.MapResource(buffer.AsResource(), 0, null);
        if (pData != null)
        {
            result = *pData;
            _database.UnmapResource(buffer.AsResource(), 0, null);
            return result.requestToken != 0u;
        }

        return false;
    }

    public void OnResize(uint2 newSize)
    {
    }

    public void Reset()
    {
        for (var i = 0; i < _readbackSlots.Length; i++)
        {
            if (_readbackSlots[i].IsValid)
            {
                _database.ReleaseResource(_readbackSlots[i].AsResource());
                _readbackSlots[i] = Handle<GPUBuffer>.Invalid;
            }
        }

        _readbackSlots = Array.Empty<Handle<GPUBuffer>>();
        _pendingSlots = Array.Empty<bool>();
    }

    public void Dispose()
    {
        Reset();
    }
}
#endif
