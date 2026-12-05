using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Graphics.Services;

public partial class ResourceManager
{
    private UnsafeHashMap<ResourceDesc, UnsafeStack<Handle<GPUResource>>> _resourcePool = new(128, AllocationHandle.Persistent);
    private UnsafeQueue<ResourceReturnEntry> _deferredPoolReturns;

    public Handle<GPUResource> CreatePooledResource(scoped in ResourceDesc desc, string? name = null)
    {
        ref var stack = ref _resourcePool.GetValueRefOrAddDefault(desc, out var exists);
        if (!exists)
        {
            stack = new UnsafeStack<Handle<GPUResource>>(4, AllocationHandle.Persistent);
        }

        if (stack.TryPop(out var handle))
        {
            Logger.DebugAssert(handle.IsValid, $"Resource handle for {desc} is invalid.");
            Logger.DebugAssert(_resourceDatabase.GetResourceDescription(handle).Value == desc);

            if (!string.IsNullOrEmpty(name))
            {
                _resourceDatabase.SetResourceName(handle, name);
            }

            return handle;
        }

        return desc.Type switch
        {
            ResourceType.Texture => _resourceAllocator.CreateTexture(in desc.TextureDescriptor, name).AsResource(),
            ResourceType.Buffer => _resourceAllocator.CreateBuffer(in desc.BufferDescriptor, name).AsResource(),
            _ => throw new NotSupportedException($"Resource type {desc.Type} is not supported."),
        };
    }

    public Handle<GPUBuffer> CreatePooledBuffer(scoped in BufferDesc desc, string? name = null)
    {
        var resourceDesc = ResourceDesc.Buffer(desc);
        var handle = CreatePooledResource(resourceDesc, name);
        return handle.AsBuffer();
    }

    public Handle<GPUTexture> CreatePooledTexture(scoped in TextureDesc desc, string? name = null)
    {
        var resourceDesc = ResourceDesc.Texture(desc);
        var handle = CreatePooledResource(resourceDesc, name);
        return handle.AsTexture();
    }

    public void ReleasePooledResource(Handle<GPUResource> handle)
    {
        var (desc, error) = _resourceDatabase.GetResourceDescription(handle);
        if (error.IsFailure)
        {
            return;
        }

        ref var stack = ref _resourcePool.GetValueRefOrAddDefault(desc, out var exists);
        if (!exists)
        {
            stack = new UnsafeStack<Handle<GPUResource>>(4, AllocationHandle.Persistent);
        }

        stack.Push(handle);
    }
    /// <summary>
    /// Returns a pooled-resource handle to the pool once the GPU has retired the frame being recorded now
    /// (same fence rule as deferred releases). Use this instead of <see cref="ReleasePooledResource"/> when the
    /// handle's resource is still referenced by submitted work, e.g. the displaced handle of a queued swap.
    /// Allocation-free: the entry is plain data pumped by <c>EndFramePool</c>.
    /// </summary>
    public void ReleasePooledResourceDeferred(Handle<GPUResource> handle)
    {
        _deferredPoolReturns.Enqueue(new ResourceReturnEntry(handle, _submittedFrame));
    }

    private void DisposePersistentPool()
    {
        while (_deferredPoolReturns.TryDequeue(out var entry))
        {
            _resourceDatabase.ReleaseResourceImmediately(entry.handle);
        }

        foreach (var kvp in _resourcePool)
        {
            ref var stack = ref kvp.Value;
            foreach (var handle in stack)
            {
                _resourceDatabase.ReleaseResourceImmediately(handle);
            }

            stack.Dispose();
        }

        _resourcePool.Dispose();
    }
}
