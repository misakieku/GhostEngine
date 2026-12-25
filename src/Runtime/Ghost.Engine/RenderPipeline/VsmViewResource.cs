using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

public sealed class VsmViewResource : IViewResource<VsmViewResource, VsmViewResource.Desc>
{
    public const uint PAGE_SIZE = 128u;
    public const uint LEVEL0_DIM_PAGES_XY = 128u;
    public const uint PAGES_PER_CLIPMAP = LEVEL0_DIM_PAGES_XY * LEVEL0_DIM_PAGES_XY;
    public const uint PHYSICAL_POOL_WIDTH_PAGES = 64u;
    public const uint STATS_BUFFER_SIZE_BYTES = 16u;
    public const uint CLEAR_INDIRECT_ARGS_SIZE_BYTES = 12u;

    public struct Desc
    {
        public uint maxPhysicalPages;
        public uint clipmapLevelCount;
        public bool enableSeparateStaticDynamic;
        public bool enableReceiverMask;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    public Handle<GPUTexture> PhysicalPagePool { get; private set; }
    public Handle<GPUBuffer> PageTableBuffer { get; private set; }
    public Handle<GPUBuffer> PageFlagsBuffer { get; private set; }
    public Handle<GPUBuffer> StatsBuffer { get; private set; }
    public Handle<GPUBuffer> PagesToClearBuffer { get; private set; }
    public Handle<GPUBuffer> ClearIndirectArgsBuffer { get; private set; }

    public uint MaxPhysicalPages { get; private set; }
    public uint PoolWidthPages { get; private set; }
    public uint PoolHeightPages { get; private set; }
    public uint2 PoolResolution { get; private set; }
    public uint ClipmapLevelCount { get; private set; }
    public uint TotalVirtualPages { get; private set; }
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
        var alignedMaxPages = Math.Max(PHYSICAL_POOL_WIDTH_PAGES, (desc.maxPhysicalPages + PHYSICAL_POOL_WIDTH_PAGES - 1u) / PHYSICAL_POOL_WIDTH_PAGES * PHYSICAL_POOL_WIDTH_PAGES);
        if (PhysicalPagePool.IsValid &&
            MaxPhysicalPages == alignedMaxPages &&
            ClipmapLevelCount == desc.clipmapLevelCount &&
            SeparateStaticDynamicEnabled == desc.enableSeparateStaticDynamic &&
            ReceiverMaskEnabled == desc.enableReceiverMask)
        {
            return;
        }

        Reset();

        MaxPhysicalPages = alignedMaxPages;
        PoolWidthPages = PHYSICAL_POOL_WIDTH_PAGES;
        PoolHeightPages = alignedMaxPages / PHYSICAL_POOL_WIDTH_PAGES;
        PoolResolution = new uint2(PoolWidthPages * PAGE_SIZE, PoolHeightPages * PAGE_SIZE);
        ClipmapLevelCount = desc.clipmapLevelCount;
        TotalVirtualPages = ClipmapLevelCount * PAGES_PER_CLIPMAP;
        SeparateStaticDynamicEnabled = desc.enableSeparateStaticDynamic;
        ReceiverMaskEnabled = desc.enableReceiverMask;

        var poolDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = PoolResolution.x,
            Height = PoolResolution.y,
            Slice = 1,
            MipLevels = 1,
            Format = TextureFormat.R32_Typeless,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
            TypelessViewFormat = new TypelessFormatDesc
            {
                Srv = TextureFormat.R32_Float,
                Uav = TextureFormat.R32_UInt
            }
        };

        PhysicalPagePool = _allocator.CreateTexture(in poolDesc, "VSM_PhysicalPagePool");

        var virtualPagesDesc = new BufferDesc
        {
            Size = (ulong)TotalVirtualPages * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        PageTableBuffer = _allocator.CreateBuffer(in virtualPagesDesc, "VSM_PageTable");
        PageFlagsBuffer = _allocator.CreateBuffer(in virtualPagesDesc, "VSM_PageFlags");

        var statsDesc = new BufferDesc
        {
            Size = STATS_BUFFER_SIZE_BYTES,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        StatsBuffer = _allocator.CreateBuffer(in statsDesc, "VSM_StatsBuffer");

        var pagesToClearDesc = new BufferDesc
        {
            Size = (ulong)MaxPhysicalPages * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        PagesToClearBuffer = _allocator.CreateBuffer(in pagesToClearDesc, "VSM_PagesToClear");

        var clearIndirectDesc = new BufferDesc
        {
            Size = CLEAR_INDIRECT_ARGS_SIZE_BYTES,
            Stride = sizeof(uint),
            Usage = BufferUsage.IndirectArgument | BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        ClearIndirectArgsBuffer = _allocator.CreateBuffer(in clearIndirectDesc, "VSM_ClearIndirectArgs");
    }

    public void OnResize(uint2 newSize)
    {
        // VSM resources are sized by virtual/physical page configuration rather than viewport dimensions.
    }

    public void Reset()
    {
        if (PhysicalPagePool.IsValid)
        {
            _database.ReleaseResource(PhysicalPagePool.AsResource());
            PhysicalPagePool = Handle<GPUTexture>.Invalid;
        }

        if (PageTableBuffer.IsValid)
        {
            _database.ReleaseResource(PageTableBuffer.AsResource());
            PageTableBuffer = Handle<GPUBuffer>.Invalid;
        }

        if (PageFlagsBuffer.IsValid)
        {
            _database.ReleaseResource(PageFlagsBuffer.AsResource());
            PageFlagsBuffer = Handle<GPUBuffer>.Invalid;
        }

        if (StatsBuffer.IsValid)
        {
            _database.ReleaseResource(StatsBuffer.AsResource());
            StatsBuffer = Handle<GPUBuffer>.Invalid;
        }

        if (PagesToClearBuffer.IsValid)
        {
            _database.ReleaseResource(PagesToClearBuffer.AsResource());
            PagesToClearBuffer = Handle<GPUBuffer>.Invalid;
        }

        if (ClearIndirectArgsBuffer.IsValid)
        {
            _database.ReleaseResource(ClearIndirectArgsBuffer.AsResource());
            ClearIndirectArgsBuffer = Handle<GPUBuffer>.Invalid;
        }

        MaxPhysicalPages = 0u;
        PoolWidthPages = 0u;
        PoolHeightPages = 0u;
        PoolResolution = default;
        ClipmapLevelCount = 0u;
        TotalVirtualPages = 0u;
        SeparateStaticDynamicEnabled = false;
        ReceiverMaskEnabled = false;
    }

    public void Dispose()
    {
        Reset();
    }
}
