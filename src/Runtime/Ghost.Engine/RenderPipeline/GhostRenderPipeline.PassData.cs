using Ghost.Core;
using Ghost.Graphics.RenderGraphModule;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private struct GeometryVisibilityData
    {
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGBuffer> visibleMeshlets0;
        public Identifier<RGBuffer> visibleMeshlets1;
        public Identifier<RGBuffer> binOffsets0;
        public Identifier<RGBuffer> indirectArg0;
        public uint swArgsOffset;
    }

    private struct TransparentVisibilityData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGBuffer> counterBuffer;
        public uint depthPostpassBinOffset;
        public bool isValid;
    }

    private struct ClusterLightData
    {
        public Identifier<RGBuffer> clusterLightGrid;
        public Identifier<RGBuffer> clusterLightIndexList;
        public uint tilesX;
        public uint tilesY;
        public uint sliceCount;
    }

    private struct ClusterDecalData
    {
        public Identifier<RGBuffer> clusterDecalGrid;
        public Identifier<RGBuffer> clusterDecalIndexList;
        public uint tilesX;
        public uint tilesY;
        public uint sliceCount;
    }

    private struct TileClassificationData
    {
        public Identifier<RGBuffer> tileListBuffer;
        public Identifier<RGBuffer> tileOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGBuffer> tileShadingModelMaskBuffer;
    }

    private struct GBufferPassData
    {
        public GBufferResources gbuffer;
        public Identifier<RGBuffer> tileLightList;
    }

    private struct ShadowMapPassData
    {
        public Identifier<RGTexture> shadowAtlas;
        public Identifier<RGTexture> evsmShadowAtlas;
        public uint shadowViewsBufferSrv;
        public uint shadowIndicesBufferSrv;
        public Identifier<RGTexture> directionalShadowAtlas;
        public Identifier<RGTexture> directionalTransmittanceAtlas;
        public Identifier<RGTexture> directionalTransmittanceDepthAtlas;
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public uint coloredShadowCascadeCount;
        public float coloredShadowAtlasTexelSize;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
    }

    private struct VsmPassData
    {
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> receiverMask;
        public Identifier<RGBuffer> statsBuffer;
        public uint projectionDataBufferSrv;
        public uint clipmapCount;
        public uint maxPhysicalPages;
        public float firstLevelExtent;
        public float lodBias;
        public float dynamicLodBias;
        public float poolPressure;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
    }

    private struct RisPassData
    {
        public Identifier<RGTexture> resolvedDiffuse;
        public Identifier<RGTexture> resolvedSpecular;
    }

    private struct VolumetricFogPassData
    {
        public Identifier<RGTexture> integratedVolume;
        public uint volumeDepth;
        public float maxDistance;
        public float depthDistribution;
        public float2 uvScale;
        public float skyFogFactor;
        public float3 albedo;
        public float extinction;
        public float heightFalloff;
        public float baseHeight;
        public float multipleScatteringIntensity;
    }

    private struct ScreenSpaceAoData
    {
        public Identifier<RGTexture> ssaoTexture;
        public bool multiBounce;
        public float specularOcclusionStrength;
    }

    private struct SsrPassData
    {
        public Identifier<RGTexture> ssrTexture;
        public float roughnessFadeStart;
        public float maxRoughness;
    }

    private struct LitColorPyramidData
    {
        public Identifier<RGTexture> colorPyramid;
        public uint mipCount;
    }
}
