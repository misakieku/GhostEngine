using Ghost.Core.Graphics;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct TransparentPrepassShaderProperties
    {
        public uint visibleMeshletsBufferIndex;
        public uint binOffsetsBufferIndex;
        public uint scalarExtinctionUav;
        public uint rgbExtinctionUav;
        public uint scalarOverflowMinUav;
        public uint rgbOverflowMinUav;
        public uint depthWarpLutSrv;
        public uint oitWidth;
        public uint oitHeight;
        public uint oitPhysicalSliceCount;
        public uint oitVirtualSliceCount;
        public float oitLinearizationFactor;
        public float oitFarPlane;
        public uint clusterDecalGridBufferIndex;
        public uint clusterDecalIndexBufferIndex;
        public uint clusterTilesX;
        public uint clusterSliceCount;
        public uint _pad0;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct TransparentForwardShaderProperties
    {
        public uint visibleMeshletsBufferIndex;
        public uint binOffsetsBufferIndex;
        public uint depthTextureIndex;
        public uint clusterLightGridBufferIndex;
        public uint clusterLightIndexBufferIndex;
        public uint clusterTilesX;
        public uint clusterSliceCount;
        public uint oitIntegralLutSrv;
        public uint oitDepthWarpLutSrv;
        public uint oitWidth;
        public uint oitHeight;
        public uint oitPhysicalSliceCount;
        public uint oitVirtualSliceCount;
        public float oitLinearizationFactor;
        public float oitFarPlane;
        public float oitSampleBias;
        public uint shadowAtlasSrv;
        public uint shadowViewsBufferSrv;
        public uint shadowIndicesBufferSrv;
        public uint skyboxTextureSrv;
        public uint iblLutTextureSrv;
        public uint persistentViewStateBufferSrv;
        public uint viewId;
        public uint skyboxMipCount;
        public float4 skyboxTintAndIntensity;
        public float2 skyboxRotationSinCos;
        public uint directionalShadowAtlasSrv;
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public uint enableContactShadows;
        public uint contactShadowSteps;
        public float contactShadowDistance;
        public float contactShadowNearThickness;
        public float contactShadowNearThicknessDistance;
        public float contactShadowRelativeThickness;
        public float contactShadowMaxThickness;
        public uint volumetricFogIntegratedSrv;
        public float2 volumetricFogUvScale;
        public float volumetricFogMaxDistance;
        public float volumetricFogDepthDistribution;
        public uint volumetricFogSliceCount;
        public float volumetricFogExtinction;
        public float volumetricFogHeightFalloff;
        public float volumetricFogBaseHeight;
        public float3 volumetricFogAlbedo;
        public uint ltcLutTextureSrv;
        public uint evsmShadowAtlasSrv;
        public uint litColorPyramidSrv;
        public uint litColorPyramidMipCount;
        public uint hzbTextureSrv;
        public uint hzbMipCount;
        public uint2 hzbBaseSize;
        public float2 hzbUvFactor;
        public uint ssrEnableTransparent;
        public uint ssrMaxSteps;
        public float ssrMaxDistance;
        public float ssrDepthThickness;
        public float ssrRoughnessFadeStart;
        public float ssrMaxRoughness;
        public float ssrEdgeFade;
        public uint _ssrTransPad0;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
        public uint clusterDecalGridBufferIndex;
        public uint clusterDecalIndexBufferIndex;
        public uint _pcssPad0;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct TransparentShadowShaderProperties
    {
        public uint visibleMeshletsBufferIndex;
        public uint binOffsetsBufferIndex;
        public uint shadowViewsBufferSrv;
        public uint directionalShadowAtlasSrv;
        public uint opaqueAtlasResolution;
        public uint transAtlasResolution;
        public uint directionalTransmittanceDepthUav;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct TransparentDepthPostpassShaderProperties
    {
        public uint visibleMeshletsBufferIndex;
        public uint binOffsetsBufferIndex;
        public uint bin;
        public uint _pad0;
    }
}
