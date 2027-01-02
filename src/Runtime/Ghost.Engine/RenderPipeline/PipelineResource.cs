using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;

namespace Ghost.Engine.RenderPipeline;

internal partial class MeshPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/MeshPipeline/MeshletCullGraph")]
    public IAssetEntry cullWorkGraphEntry = null!;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/ShadowCullGraph")]
    public IAssetEntry shadowCullWorkGraphEntry = null!;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/ShadowCullGraph#Directional")]
    public IAssetEntry directionalShadowCullWorkGraphEntry = null!;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/OccludedMeshletCull")]
    public Handle<ComputeShader> occludedMeshletCullShader;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/BuildHZB")]
    public Handle<ComputeShader> buildHZBShader;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/PrepareMeshletIndirectArgs")]
    public Handle<ComputeShader> prepareIndirectArgsShader;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/PrepareShadowIndirectArgs")]
    public Handle<ComputeShader> prepareShadowIndirectArgsShader;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/ScatterMeshlets")]
    public Handle<ComputeShader> scatterMeshletsShader;

    [ResolveAsset("EngineResources/Shaders/MeshPipeline/RasterizeSw")]
    public Handle<ComputeShader> rasterizeSwShader;

    [ResolveAsset("EngineResources/Shaders/Blit")]
    public Handle<Shader> blitShader;

    [ResolveAsset("EngineResources/Shaders/Utilities/ClearBuffer")]
    public Handle<ComputeShader> clearBufferShader;

    [ResolveAsset("EngineResources/Shaders/Utilities/DebugVisualize")]
    public Handle<ComputeShader> debugVisualizeShader;

    public IWorkGraphProgram? cullWorkGraphProgram;
    public IWorkGraphProgram? shadowCullWorkGraphProgram;
    public IWorkGraphProgram? directionalShadowCullWorkGraphProgram;

    public void EnsureWorkGraphProgram(RenderEngine renderEngine, AssetManager? assetManager = null, KeywordMask128 keywords = default)
    {
        if (assetManager != null)
        {
            if (cullWorkGraphEntry is WorkGraphAssetEntry wg && !wg.Bytecode.IsEmpty)
            {
                cullWorkGraphProgram = assetManager.ShaderVariants.ResolveWorkGraphProgram(cullWorkGraphEntry, keywords);
            }

            if (shadowCullWorkGraphEntry is WorkGraphAssetEntry shadowWg && !shadowWg.Bytecode.IsEmpty)
            {
                shadowCullWorkGraphProgram = assetManager.ShaderVariants.ResolveWorkGraphProgram(shadowCullWorkGraphEntry, keywords);
            }

            if (directionalShadowCullWorkGraphEntry is WorkGraphAssetEntry dirShadowWg && !dirShadowWg.Bytecode.IsEmpty)
            {
                directionalShadowCullWorkGraphProgram = assetManager.ShaderVariants.ResolveWorkGraphProgram(directionalShadowCullWorkGraphEntry, keywords);
            }

            return;
        }

        if (cullWorkGraphProgram == null && cullWorkGraphEntry is WorkGraphAssetEntry wgEntry && !wgEntry.Bytecode.IsEmpty)
        {
            cullWorkGraphProgram = renderEngine.GraphicsEngine.CreateWorkGraphProgram(wgEntry.Bytecode, "MeshletCullGraph");
        }

        if (shadowCullWorkGraphProgram == null && shadowCullWorkGraphEntry is WorkGraphAssetEntry shadowWgEntry && !shadowWgEntry.Bytecode.IsEmpty)
        {
            shadowCullWorkGraphProgram = renderEngine.GraphicsEngine.CreateWorkGraphProgram(shadowWgEntry.Bytecode, "ShadowCullGraph");
        }

        if (directionalShadowCullWorkGraphProgram == null && directionalShadowCullWorkGraphEntry is WorkGraphAssetEntry dirShadowWgEntry && !dirShadowWgEntry.Bytecode.IsEmpty)
        {
            directionalShadowCullWorkGraphProgram = renderEngine.GraphicsEngine.CreateWorkGraphProgram(dirShadowWgEntry.Bytecode, "ShadowCullGraph_Directional");
        }
    }

    partial void OnDisposing()
    {
        cullWorkGraphProgram?.Dispose();
        cullWorkGraphProgram = null;
        shadowCullWorkGraphProgram?.Dispose();
        shadowCullWorkGraphProgram = null;
        directionalShadowCullWorkGraphProgram?.Dispose();
        directionalShadowCullWorkGraphProgram = null;
    }
}

internal partial class MaterialPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/TileMaterialClassification")]
    public Handle<ComputeShader> tileMaterialClassificationShader;

    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/ClearClassificationCounters")]
    public Handle<ComputeShader> clearClassificationCountersShader;

    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/PrepareDeferredTexturingIndirectArgs")]
    public Handle<ComputeShader> prepareDeferredTexturingIndirectArgsShader;

    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/ScatterVariantTiles")]
    public Handle<ComputeShader> scatterVariantTilesShader;

    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/ExportVisibilityDepth")]
    public Handle<ComputeShader> exportVisibilityDepthShader;

    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/ClearVisibilityBuffer")]
    public Handle<ComputeShader> clearVisibilityBufferShader;
}

internal partial class LightingPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/Lighting/TileLightCulling")]
    public Handle<ComputeShader> tileLightCullingShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ClusterLightCulling")]
    public Handle<ComputeShader> clusterLightCullingShader;

    [ResolveAsset("EngineResources/Shaders/Decals/ClusterDecalCulling")]
    public Handle<ComputeShader> clusterDecalCullingShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ClearShadowAtlas")]
    public Handle<ComputeShader> clearShadowAtlasShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ClearShadowAtlasRects")]
    public Handle<ComputeShader> clearShadowAtlasRectsShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ClearShadowOccluders")]
    public Handle<ComputeShader> clearShadowOccludersShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/GenerateShadowOccluders")]
    public Handle<ComputeShader> generateShadowOccludersShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/GenerateTransparentShadowOccluders")]
    public Handle<ComputeShader> generateTransparentShadowOccludersShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/BuildShadowOccluderHZB")]
    public Handle<ComputeShader> buildShadowOccluderHZBShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RasterizeShadowSw")]
    public Handle<ComputeShader> rasterizeShadowSwShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/EVSMBlur")]
    public Handle<ComputeShader> evsmBlurShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ConvolveSkyIrradianceSH")]
    public Handle<ComputeShader> convolveSkyIrradianceShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/HDRISky")]
    public Handle<Shader> hdriSkyShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisLightSampling")]
    public Handle<ComputeShader> risLightSamplingShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisScreenContactShadow")]
    public Handle<ComputeShader> risScreenContactShadowShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/PrepareRisRayTraceIndirectArgs")]
    public Handle<ComputeShader> prepareRisRayTraceIndirectArgsShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisRayTrace")]
    public Handle<ComputeShader> risRayTraceShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisBuildVisibleLightHash")]
    public Handle<ComputeShader> risBuildVisibleLightHashShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisFilterVisibleLightHash")]
    public Handle<ComputeShader> risFilterVisibleLightHashShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisDenoiserTemporal")]
    public Handle<ComputeShader> risDenoiserTemporalShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/RisDenoiserSpatial")]
    public Handle<ComputeShader> risDenoiserSpatialShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VolumetricFogLightInjection")]
    public Handle<ComputeShader> volumetricFogLightInjectionShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VolumetricFogIntegrate")]
    public Handle<ComputeShader> volumetricFogIntegrateShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VolumetricFogFilter")]
    public Handle<ComputeShader> volumetricFogFilterShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VolumetricFogComposite")]
    public Handle<ComputeShader> volumetricFogCompositeShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VolumetricFogMultipleScattering")]
    public Handle<ComputeShader> volumetricFogMultipleScatteringShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ScreenSpaceDirectionalShadow")]
    public Handle<ComputeShader> screenSpaceDirectionalShadowShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmShadowFilter")]
    public Handle<ComputeShader> vsmShadowFilterShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VisibilityBitmaskGTAO")]
    public Handle<ComputeShader> visibilityBitmaskGtaoShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ScreenSpaceAODenoise")]
    public Handle<ComputeShader> screenSpaceAoDenoiseShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ScreenSpaceAOPrefilterDepth")]
    public Handle<ComputeShader> screenSpaceAoPrefilterDepthShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/SsrTrace")]
    public Handle<ComputeShader> ssrTraceShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/SsrTemporalSpatial")]
    public Handle<ComputeShader> ssrTemporalSpatialShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/ScreenSpaceCopyColor")]
    public Handle<ComputeShader> screenSpaceCopyColorShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/BuildColorPyramid")]
    public Handle<ComputeShader> buildColorPyramidShader;

    [ResolveAsset("EngineResources/Textures/PBR")]
    public Handle<GPUTexture> iblLutTexture;

    [ResolveAsset("EngineResources/Textures/LTC")]
    public Handle<GPUTexture> ltcLutTexture;

    [ResolveAsset("EngineResources/Textures/STBN")]
    public Handle<GPUTexture> stbnTexture;

    public bool IsConvolveSkyIrradianceShaderReady => _entry_convolveSkyIrradianceShader?.State == AssetState.Ready;
}

internal partial class VsmPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/MeshPipeline/VsmCullGraph")]
    public IAssetEntry vsmCullWorkGraphEntry = null!;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmMarkPages")]
    public Handle<ComputeShader> vsmMarkPagesShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmScrollInvalidate")]
    public Handle<ComputeShader> vsmScrollInvalidateShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmInvalidateInstances")]
    public Handle<ComputeShader> vsmInvalidateInstancesShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmProcessCache")]
    public Handle<ComputeShader> vsmProcessCacheShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmCollectFreeSlots")]
    public Handle<ComputeShader> vsmCollectFreeSlotsShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmBuildPageFlagMips")]
    public Handle<ComputeShader> vsmBuildPageFlagMipsShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmCopyStaticToDynamic")]
    public Handle<ComputeShader> vsmCopyStaticToDynamicShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmBuildPageHzb")]
    public Handle<ComputeShader> vsmBuildPageHzbShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmAllocatePages")]
    public Handle<ComputeShader> vsmAllocatePagesShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmPrepareClearArgs")]
    public Handle<ComputeShader> vsmPrepareClearArgsShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmClearPages")]
    public Handle<ComputeShader> vsmClearPagesShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmRasterizeSw")]
    public Handle<ComputeShader> vsmRasterizeSwShader;

    [ResolveAsset("EngineResources/Shaders/Lighting/VsmDebugVisualize")]
    public Handle<ComputeShader> vsmDebugVisualizeShader;

    public IWorkGraphProgram? vsmCullWorkGraphProgram;

    public void EnsureWorkGraphProgram(RenderEngine renderEngine, AssetManager? assetManager = null, KeywordMask128 keywords = default)
    {
        if (assetManager != null)
        {
            if (vsmCullWorkGraphEntry is WorkGraphAssetEntry wg && !wg.Bytecode.IsEmpty)
            {
                vsmCullWorkGraphProgram = assetManager.ShaderVariants.ResolveWorkGraphProgram(vsmCullWorkGraphEntry, keywords);
            }
            return;
        }

        if (vsmCullWorkGraphProgram == null && vsmCullWorkGraphEntry is WorkGraphAssetEntry wgEntry && !wgEntry.Bytecode.IsEmpty)
        {
            vsmCullWorkGraphProgram = renderEngine.GraphicsEngine.CreateWorkGraphProgram(wgEntry.Bytecode, "VsmCullGraph");
        }
    }

    partial void OnDisposing()
    {
        vsmCullWorkGraphProgram?.Dispose();
        vsmCullWorkGraphProgram = null;
    }
}


internal partial class PostProcessPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/PostProcess/PrepareExposure")]
    public Handle<ComputeShader> prepareExposureShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/BuildLuminanceHistogram")]
    public Handle<ComputeShader> buildLuminanceHistogramShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/AutoExposureAdapt")]
    public Handle<ComputeShader> autoExposureAdaptShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/TaaResolve")]
    public Handle<ComputeShader> taaResolveShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/ContrastAdaptiveSharpen")]
    public Handle<ComputeShader> casShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/DepthOfFieldCoC")]
    public Handle<ComputeShader> dofCocShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/DepthOfFieldPrefilter")]
    public Handle<ComputeShader> dofPrefilterShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/DepthOfFieldGather")]
    public Handle<ComputeShader> dofGatherShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/DepthOfFieldCombine")]
    public Handle<ComputeShader> dofCombineShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/MotionBlurTileMax")]
    public Handle<ComputeShader> motionBlurTileMaxShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/MotionBlurNeighborMax")]
    public Handle<ComputeShader> motionBlurNeighborMaxShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/MotionBlurGather")]
    public Handle<ComputeShader> motionBlurGatherShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/BloomPrefilter")]
    public Handle<ComputeShader> bloomPrefilterShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/BloomDownsample")]
    public Handle<ComputeShader> bloomDownsampleShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/BloomUpsample")]
    public Handle<ComputeShader> bloomUpsampleShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/LensFlareScreenSpace")]
    public Handle<ComputeShader> lensFlareScreenSpaceShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/ColorGradingLut3D")]
    public Handle<ComputeShader> colorGradingLut3DShader;

    [ResolveAsset("EngineResources/Shaders/PostProcess/UberPost")]
    public Handle<ComputeShader> uberPostShader;
}

internal partial class OitPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/Oit/OitCopySceneDepth")]
    public Handle<Shader> copySceneDepthShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitPrepareOccupancyArgs")]
    public Handle<ComputeShader> prepareOccupancyArgsShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitOccupancyPrepass")]
    public Handle<ComputeShader> occupancyPrepassShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitBuildDepthWarpLut")]
    public Handle<ComputeShader> buildDepthWarpLutShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitClearExtinction")]
    public Handle<ComputeShader> clearExtinctionShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitIntegrateExtinction")]
    public Handle<ComputeShader> integrateExtinctionShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitSpawnZeroTransQuads")]
    public Handle<ComputeShader> spawnZeroTransQuadsShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitEarlyDepthPrime")]
    public Handle<Shader> earlyDepthPrimeShader;

    [ResolveAsset("EngineResources/Shaders/Oit/OitResolve")]
    public Handle<ComputeShader> resolveShader;
}

internal partial class RayTracingPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/RayTracing/SkinRayTracingProxy")]
    public Handle<ComputeShader> skinRayTracingProxyShader;

    [ResolveAsset("EngineResources/Shaders/RayTracing/SwBvh/SwBvhBuildHlbvhBlas")]
    public Handle<ComputeShader> swBvhBuildHlbvhBlasShader;

    [ResolveAsset("EngineResources/Shaders/RayTracing/SwBvh/SwBvhBuildHlbvhTlas")]
    public Handle<ComputeShader> swBvhBuildHlbvhTlasShader;

    [ResolveAsset("EngineResources/Shaders/RayTracing/SwBvh/SwBvhRadixSort")]
    public Handle<ComputeShader> swBvhRadixSortShader;

    [ResolveAsset("EngineResources/Shaders/RayTracing/SwBvh/SwBvhScan")]
    public Handle<ComputeShader> swBvhScanShader;
}

#if GHOST_EDITOR
internal partial class EditorPickingPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/PickingSeed")]
    public Handle<ComputeShader> pickingSeedShader;

    [ResolveAsset("EngineResources/Shaders/MaterialPipeline/PickingResolvePixel")]
    public Handle<ComputeShader> pickingResolvePixelShader;
}

internal partial class EditorGizmoPipelineResource : IPipelineResource
{
    [ResolveAsset("EngineResources/Shaders/Editor/EditorGizmoGrid")]
    public Handle<Shader> gridShader;

    [ResolveAsset("EngineResources/Shaders/Editor/EditorGizmoLines")]
    public Handle<Shader> linesShader;

    [ResolveAsset("EngineResources/Shaders/Editor/EditorGizmoSolid")]
    public Handle<Shader> solidShader;

    [ResolveAsset("EngineResources/Shaders/Editor/EditorSelectionOutline")]
    public Handle<Shader> selectionOutlineShader;
}
#endif