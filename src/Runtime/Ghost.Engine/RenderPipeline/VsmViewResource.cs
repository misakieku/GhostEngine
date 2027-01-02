using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

public sealed class VsmViewResource : IViewResource<VsmViewResource, VsmViewResource.Desc>
{
    public const uint PAGE_SIZE = GhostRenderPipeline.VsmConstants.VSM_PAGE_SIZE;
    public const uint LEVEL0_DIM_PAGES_XY = GhostRenderPipeline.VsmConstants.VSM_LEVEL0_DIM_PAGES_XY;
    public const uint PAGES_PER_CLIPMAP = LEVEL0_DIM_PAGES_XY * LEVEL0_DIM_PAGES_XY;
    // Sum of mips 1..7: 64^2 + 32^2 + 16^2 + 8^2 + 4^2 + 2^2 + 1^2 = 5461
    public const uint FLAG_MIPS_PER_CLIPMAP = 5461u;
    public const uint PHYSICAL_POOL_WIDTH_PAGES = GhostRenderPipeline.VsmConstants.VSM_PHYSICAL_POOL_WIDTH_PAGES;
    public const uint PAGE_HZB_TILE_SIZE = 16u;
    public const uint PAGE_HZB_MIP_COUNT = 5u; // 16 -> 8 -> 4 -> 2 -> 1
    public const uint STATS_BUFFER_SIZE_BYTES = 48u;
    public const uint SLOT_COUNTERS_SIZE_BYTES = 80u;
    public const uint SLOT_COUNTERS_READBACK_BYTES = 16u;
    public const uint STATS_READBACK_SIZE_BYTES = STATS_BUFFER_SIZE_BYTES + SLOT_COUNTERS_READBACK_BYTES;
    public const int STATS_READBACK_SLOT_COUNT = 4;
    public const uint INDIRECT_ARGS_SIZE_BYTES = 12u;
    public const uint META_STRIDE_BYTES = 16u;
    public const uint DYNAMIC_BITMASK_MAX_INSTANCES = 131072u; // 16 KB bitmask
    public const uint DYNAMIC_BITMASK_WORDS = DYNAMIC_BITMASK_MAX_INSTANCES / 32u;

    public struct Desc
    {
        public uint maxPhysicalPages;
        public uint clipmapLevelCount;
        public bool enableSeparateStaticDynamic;
        public bool enableReceiverMask;
    }

    public struct ClipmapHistoryState
    {
        public int2 snappedPageCoord;
        public int2 cornerOffset;
        public bool isInitialized;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    public Handle<GPUTexture> PhysicalPagePool { get; private set; }
    public Handle<GPUTexture> PageHzbPool { get; private set; }
    public Handle<GPUBuffer> PageTableBuffer { get; private set; }
    public Handle<GPUBuffer> DynamicPageTableBuffer { get; private set; }
    public Handle<GPUBuffer> PageFlagsBuffer { get; private set; }
    public Handle<GPUBuffer> PageFlagMipsBuffer { get; private set; }
    public Handle<GPUBuffer> ReceiverMaskBuffer { get; private set; }
    public Handle<GPUBuffer> PhysicalPageMetaBuffer { get; private set; }
    public Handle<GPUBuffer> FreeSlotsBuffer { get; private set; }
    public Handle<GPUBuffer> EvictSlotsBuffer { get; private set; }
    public Handle<GPUBuffer> SlotCountersBuffer { get; private set; }
    public Handle<GPUBuffer> StatsBuffer { get; private set; }
    public Handle<GPUBuffer> PagesToClearBuffer { get; private set; }
    public Handle<GPUBuffer> ClearIndirectArgsBuffer { get; private set; }
    public Handle<GPUBuffer> DynamicCopyPairsBuffer { get; private set; }
    public Handle<GPUBuffer> DynamicCopyArgsBuffer { get; private set; }
    public Handle<GPUBuffer> HzbPagesBuffer { get; private set; }
    public Handle<GPUBuffer> HzbBuildArgsBuffer { get; private set; }
    public Handle<GPUTexture> ShadowHistory { get; private set; }
    public Handle<GPUTexture> ShadowHistoryDepth { get; private set; }
    public uint2 ShadowHistorySize { get; private set; }
    public TextureFormat ShadowHistoryFormat { get; private set; }
    public bool HasShadowHistory { get; set; }
    private readonly Handle<GPUBuffer>[] _statsReadbackSlots = new Handle<GPUBuffer>[STATS_READBACK_SLOT_COUNT];
    private readonly bool[] _statsReadbackPending = new bool[STATS_READBACK_SLOT_COUNT];
    private uint _statsReadbackCursor;

    public uint MaxPhysicalPages { get; private set; }
    public uint PoolWidthPages { get; private set; }
    public uint PoolHeightPages { get; private set; }
    public uint2 PoolResolution { get; private set; }
    public uint ClipmapLevelCount { get; private set; }
    public uint TotalVirtualPages { get; private set; }
    public uint TotalFlagMipEntries { get; private set; }
    public bool SeparateStaticDynamicEnabled { get; private set; }
    public bool ReceiverMaskEnabled { get; private set; }

    public bool NeedsFullReset { get; set; } = true;
    public uint CacheFrameIndex { get; set; }
    public float DynamicLodBias { get; set; }
    public int DynamicLodBiasCooldownFrames { get; set; }
    public int DynamicLodBiasLowPressureFrames { get; set; }
    public float LastPoolPressure { get; set; }
    public float3 LastLightDir { get; set; }
    public float LastFirstLevelExtent { get; set; }
    public ClipmapHistoryState[] ClipmapStates { get; private set; } = Array.Empty<ClipmapHistoryState>();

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
        TotalFlagMipEntries = ClipmapLevelCount * FLAG_MIPS_PER_CLIPMAP;
        SeparateStaticDynamicEnabled = desc.enableSeparateStaticDynamic;
        ReceiverMaskEnabled = desc.enableReceiverMask;
        ClipmapStates = new ClipmapHistoryState[ClipmapLevelCount];
        NeedsFullReset = true;
        CacheFrameIndex = 0u;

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

        var hzbDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = PoolWidthPages * PAGE_HZB_TILE_SIZE,
            Height = PoolHeightPages * PAGE_HZB_TILE_SIZE,
            Slice = 1,
            MipLevels = PAGE_HZB_MIP_COUNT,
            Format = TextureFormat.R32_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess
        };

        PageHzbPool = _allocator.CreateTexture(in hzbDesc, "VSM_PageHzbPool");

        var virtualPagesDesc = new BufferDesc
        {
            Size = (ulong)TotalVirtualPages * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        PageTableBuffer = _allocator.CreateBuffer(in virtualPagesDesc, "VSM_PageTable");
        PageFlagsBuffer = _allocator.CreateBuffer(in virtualPagesDesc, "VSM_PageFlags");
        if (SeparateStaticDynamicEnabled)
        {
            DynamicPageTableBuffer = _allocator.CreateBuffer(in virtualPagesDesc, "VSM_DynamicPageTable");
        }
        if (ReceiverMaskEnabled)
        {
            ReceiverMaskBuffer = _allocator.CreateBuffer(in virtualPagesDesc, "VSM_ReceiverMask");
        }

        var flagMipsDesc = new BufferDesc
        {
            Size = (ulong)TotalFlagMipEntries * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        PageFlagMipsBuffer = _allocator.CreateBuffer(in flagMipsDesc, "VSM_PageFlagMips");

        var metaDesc = new BufferDesc
        {
            Size = (ulong)MaxPhysicalPages * META_STRIDE_BYTES,
            Stride = META_STRIDE_BYTES,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        PhysicalPageMetaBuffer = _allocator.CreateBuffer(in metaDesc, "VSM_PhysicalPageMeta");

        var physListDesc = new BufferDesc
        {
            Size = (ulong)MaxPhysicalPages * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        FreeSlotsBuffer = _allocator.CreateBuffer(in physListDesc, "VSM_FreeSlots");
        EvictSlotsBuffer = _allocator.CreateBuffer(in physListDesc, "VSM_EvictSlots");
        PagesToClearBuffer = _allocator.CreateBuffer(in physListDesc, "VSM_PagesToClear");
        HzbPagesBuffer = _allocator.CreateBuffer(in physListDesc, "VSM_HzbPages");

        if (SeparateStaticDynamicEnabled)
        {
            var copyPairsDesc = new BufferDesc
            {
                Size = (ulong)MaxPhysicalPages * sizeof(uint) * 2ul,
                Stride = sizeof(uint) * 2u,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
                HeapType = HeapType.Default
            };

            DynamicCopyPairsBuffer = _allocator.CreateBuffer(in copyPairsDesc, "VSM_DynamicCopyPairs");
        }

        var slotCountersDesc = new BufferDesc
        {
            Size = SLOT_COUNTERS_SIZE_BYTES,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        SlotCountersBuffer = _allocator.CreateBuffer(in slotCountersDesc, "VSM_SlotCounters");

        var statsDesc = new BufferDesc
        {
            Size = STATS_BUFFER_SIZE_BYTES,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        StatsBuffer = _allocator.CreateBuffer(in statsDesc, "VSM_StatsBuffer");

        var indirectDesc = new BufferDesc
        {
            Size = INDIRECT_ARGS_SIZE_BYTES,
            Stride = sizeof(uint),
            Usage = BufferUsage.IndirectArgument | BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        ClearIndirectArgsBuffer = _allocator.CreateBuffer(in indirectDesc, "VSM_ClearIndirectArgs");
        HzbBuildArgsBuffer = _allocator.CreateBuffer(in indirectDesc, "VSM_HzbBuildArgs");
        if (SeparateStaticDynamicEnabled)
        {
            DynamicCopyArgsBuffer = _allocator.CreateBuffer(in indirectDesc, "VSM_DynamicCopyArgs");
        }

        var readbackDesc = new BufferDesc
        {
            Size = STATS_READBACK_SIZE_BYTES,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw,
            HeapType = HeapType.Readback
        };
        for (var i = 0; i < STATS_READBACK_SLOT_COUNT; i++)
        {
            _statsReadbackSlots[i] = _allocator.CreateBuffer(in readbackDesc, $"VSM_StatsReadback_{i}");
            _statsReadbackPending[i] = false;
        }
        _statsReadbackCursor = 0u;
        DynamicLodBias = 0.0f;
        DynamicLodBiasCooldownFrames = 0;
        DynamicLodBiasLowPressureFrames = 0;
        LastPoolPressure = 0.0f;
    }

    public unsafe Handle<GPUBuffer> ConsumeCompletedAndAcquireReadbackSlot(out bool hasCompleted, out uint overflowCount, out float poolPressure)
    {
        hasCompleted = false;
        overflowCount = 0u;
        poolPressure = 0.0f;

        var slot = (int)(_statsReadbackCursor % STATS_READBACK_SLOT_COUNT);
        _statsReadbackCursor++;

        var buffer = _statsReadbackSlots[slot];
        if (!buffer.IsValid)
        {
            return Handle<GPUBuffer>.Invalid;
        }

        if (_statsReadbackPending[slot] && MaxPhysicalPages > 0u)
        {
            var pData = (uint*)_database.MapResource(buffer.AsResource(), 0, null);
            if (pData != null)
            {
                // StatsBuffer layout (12 uints): offset 1 = VSM_STAT_OVERFLOW_COUNT; SlotCounters appended at uint 12..15.
                overflowCount = pData[1];
                var freeCount = Math.Min(pData[12], MaxPhysicalPages);
                var evictCount = Math.Min(pData[13], MaxPhysicalPages - freeCount);
                var freeCursor = Math.Min(pData[14], freeCount);
                var evictCursor = Math.Min(pData[15], evictCount);
                var usedSlots = (MaxPhysicalPages - freeCount - evictCount) + freeCursor + evictCursor;
                poolPressure = usedSlots / (float)MaxPhysicalPages;
                LastPoolPressure = poolPressure;
                _database.UnmapResource(buffer.AsResource(), 0, null);
                hasCompleted = true;
            }
        }

        _statsReadbackPending[slot] = true;
        return buffer;
    }

    public void EnsureShadowHistory(uint2 renderSize, TextureFormat format)
    {
        if (renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        if (ShadowHistory.IsValid && ShadowHistoryDepth.IsValid && math.all(ShadowHistorySize == renderSize) && ShadowHistoryFormat == format)
        {
            return;
        }

        ShadowHistory = ReleaseTexture(ShadowHistory);
        ShadowHistoryDepth = ReleaseTexture(ShadowHistoryDepth);
        ShadowHistorySize = renderSize;
        ShadowHistoryFormat = format;
        HasShadowHistory = false;

        var shadowDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = renderSize.x,
            Height = renderSize.y,
            Slice = 1,
            MipLevels = 1,
            Format = format,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess
        };
        ShadowHistory = _allocator.CreateTexture(in shadowDesc, "VSM_ShadowHistory");

        var depthDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = renderSize.x,
            Height = renderSize.y,
            Slice = 1,
            MipLevels = 1,
            Format = TextureFormat.R32_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess
        };
        ShadowHistoryDepth = _allocator.CreateTexture(in depthDesc, "VSM_ShadowHistoryDepth");
    }

    public void OnResize(uint2 newSize)
    {
        // VSM page pools are sized by virtual/physical configuration; only screen-space shadow history invalidates on resize.
        HasShadowHistory = false;
    }

    private Handle<GPUTexture> ReleaseTexture(Handle<GPUTexture> handle)
    {
        if (handle.IsValid)
        {
            _database.ReleaseResource(handle.AsResource());
        }

        return Handle<GPUTexture>.Invalid;
    }

    private Handle<GPUBuffer> ReleaseBuffer(Handle<GPUBuffer> handle)
    {
        if (handle.IsValid)
        {
            _database.ReleaseResource(handle.AsResource());
        }

        return Handle<GPUBuffer>.Invalid;
    }

    public void Reset()
    {
        PhysicalPagePool = ReleaseTexture(PhysicalPagePool);
        PageHzbPool = ReleaseTexture(PageHzbPool);
        ShadowHistory = ReleaseTexture(ShadowHistory);
        ShadowHistoryDepth = ReleaseTexture(ShadowHistoryDepth);
        ShadowHistorySize = default;
        ShadowHistoryFormat = default;
        HasShadowHistory = false;

        PageTableBuffer = ReleaseBuffer(PageTableBuffer);
        DynamicPageTableBuffer = ReleaseBuffer(DynamicPageTableBuffer);
        PageFlagsBuffer = ReleaseBuffer(PageFlagsBuffer);
        PageFlagMipsBuffer = ReleaseBuffer(PageFlagMipsBuffer);
        ReceiverMaskBuffer = ReleaseBuffer(ReceiverMaskBuffer);
        PhysicalPageMetaBuffer = ReleaseBuffer(PhysicalPageMetaBuffer);
        FreeSlotsBuffer = ReleaseBuffer(FreeSlotsBuffer);
        EvictSlotsBuffer = ReleaseBuffer(EvictSlotsBuffer);
        SlotCountersBuffer = ReleaseBuffer(SlotCountersBuffer);
        StatsBuffer = ReleaseBuffer(StatsBuffer);
        PagesToClearBuffer = ReleaseBuffer(PagesToClearBuffer);
        ClearIndirectArgsBuffer = ReleaseBuffer(ClearIndirectArgsBuffer);
        DynamicCopyPairsBuffer = ReleaseBuffer(DynamicCopyPairsBuffer);
        DynamicCopyArgsBuffer = ReleaseBuffer(DynamicCopyArgsBuffer);
        HzbPagesBuffer = ReleaseBuffer(HzbPagesBuffer);
        HzbBuildArgsBuffer = ReleaseBuffer(HzbBuildArgsBuffer);
        for (var i = 0; i < STATS_READBACK_SLOT_COUNT; i++)
        {
            _statsReadbackSlots[i] = ReleaseBuffer(_statsReadbackSlots[i]);
            _statsReadbackPending[i] = false;
        }
        _statsReadbackCursor = 0u;
        DynamicLodBias = 0.0f;
        DynamicLodBiasCooldownFrames = 0;
        DynamicLodBiasLowPressureFrames = 0;
        LastPoolPressure = 0.0f;

        MaxPhysicalPages = 0u;
        PoolWidthPages = 0u;
        PoolHeightPages = 0u;
        PoolResolution = default;
        ClipmapLevelCount = 0u;
        TotalVirtualPages = 0u;
        TotalFlagMipEntries = 0u;
        SeparateStaticDynamicEnabled = false;
        ReceiverMaskEnabled = false;
        NeedsFullReset = true;
        CacheFrameIndex = 0u;
        ClipmapStates = Array.Empty<ClipmapHistoryState>();
    }

    public void Dispose()
    {
        Reset();
    }
}
