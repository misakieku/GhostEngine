using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

public sealed class VsmViewResource : IViewResource<VsmViewResource, VsmViewResource.Desc>
{
    public struct Desc
    {
        public uint maxPhysicalPages;
        public uint clipmapLevelCount;
        public bool enableSeparateStaticDynamic;
        public bool enableReceiverMask;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    public uint MaxPhysicalPages { get; private set; }
    public uint ClipmapLevelCount { get; private set; }
    public bool SeparateStaticDynamicEnabled { get; private set; }
    public bool ReceiverMaskEnabled { get; private set; }

    public static VsmViewResource Create(IResourceAllocator allocator, IResourceDatabase database)
    {
        return new VsmViewResource(allocator, database);
    }

    private VsmViewResource(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    public void EnsureResource(in Desc desc)
    {
        if (MaxPhysicalPages == desc.maxPhysicalPages &&
            ClipmapLevelCount == desc.clipmapLevelCount &&
            SeparateStaticDynamicEnabled == desc.enableSeparateStaticDynamic &&
            ReceiverMaskEnabled == desc.enableReceiverMask)
        {
            return;
        }

        Reset();

        MaxPhysicalPages = desc.maxPhysicalPages;
        ClipmapLevelCount = desc.clipmapLevelCount;
        SeparateStaticDynamicEnabled = desc.enableSeparateStaticDynamic;
        ReceiverMaskEnabled = desc.enableReceiverMask;

        // GPU physical pool, page table, flags, receiver masks, and page HZB are allocated in Milestone 1+.
        _ = _allocator;
        _ = _database;
    }

    public void OnResize(uint2 newSize)
    {
        // VSM resources are sized by virtual/physical page configuration rather than viewport dimensions.
    }

    public void Reset()
    {
        MaxPhysicalPages = 0u;
        ClipmapLevelCount = 0u;
        SeparateStaticDynamicEnabled = false;
        ReceiverMaskEnabled = false;
    }

    public void Dispose()
    {
        Reset();
    }
}
