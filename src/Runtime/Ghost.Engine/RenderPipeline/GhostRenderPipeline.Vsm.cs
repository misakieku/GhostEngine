using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Volumes;
using Ghost.Graphics.RenderGraphModule;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/VsmConstants.hlsl")]
    private struct VsmConstants
    {
        public const uint VSM_PAGE_SIZE = 128u;
        public const uint VSM_LOG2_PAGE_SIZE = 7u;
        public const uint VSM_LEVEL0_DIM_PAGES_XY = 128u;
        public const uint VSM_VIRTUAL_MAX_RESOLUTION_XY = 16384u;
        public const uint VSM_MAX_MIP_LEVELS = 8u;
        public const uint VSM_PAGE_TABLE_SIZE_PER_VSM = 21845u;
        public const uint VSM_PHYSICAL_POOL_WIDTH_PAGES = 64u;
        public const uint VSM_DEFAULT_MAX_PHYSICAL_PAGES = 4096u;

        public const uint VSM_FLAG_ALLOCATED = 0x01u;
        public const uint VSM_FLAG_STATIC_UNCACHED = 0x02u;
        public const uint VSM_FLAG_DYNAMIC_UNCACHED = 0x04u;
        public const uint VSM_FLAG_DETAIL_GEOMETRY = 0x08u;
        public const uint VSM_FLAG_NEEDS_STATIC_COPY = 0x10u;
        public const uint VSM_FLAG_DIRTY = 0x20u;
        public const uint VSM_FLAG_IS_SINGLE_PAGE = 0x40u;

        public const uint VSM_REQ_ALLOCATE_STATIC = 0x01u;
        public const uint VSM_REQ_ALLOCATE_DYNAMIC = 0x02u;
        public const uint VSM_REQ_INVALIDATE_STATIC = 0x04u;
        public const uint VSM_REQ_INVALIDATE_DYNAMIC = 0x08u;
        public const uint VSM_REQ_WPO_FORCE_DYNAMIC = 0x10u;
    }

    private void AddVsmPasses(RenderGraph renderGraph, VsmViewResource vsmResource, GhostRenderPayload ghostPayload, in ShadowSettings shadowSettings, Identifier<RGTexture> depthTexture)
    {
        _ = ghostPayload;
        _ = shadowSettings;
        _ = depthTexture;

        var vsmData = new VsmPassData
        {
            physicalPagePool = Identifier<RGTexture>.Invalid,
            pageTable = Identifier<RGBuffer>.Invalid,
            pageFlags = Identifier<RGBuffer>.Invalid,
            projectionDataBuffer = Identifier<RGBuffer>.Invalid,
            clipmapCount = vsmResource.ClipmapLevelCount,
            maxPhysicalPages = vsmResource.MaxPhysicalPages
        };

        renderGraph.Blackboard.Add(ref vsmData);
    }

    private Identifier<RGTexture> RecordVsmDebugView(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize)
    {
        ref readonly var vsmData = ref renderGraph.Blackboard.TryGet<VsmPassData>(out var hasVsm);
        if (!hasVsm || !vsmData.physicalPagePool.IsValid)
        {
            return target;
        }

        _ = depthTexture;
        _ = screenSize;

        // VsmDebugVisualize.gcomp pass is added in Milestone 1 once VSM physical pages are allocated.
        return target;
    }
}
