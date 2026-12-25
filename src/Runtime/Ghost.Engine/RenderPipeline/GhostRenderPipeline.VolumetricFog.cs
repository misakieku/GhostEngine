using Ghost.Core;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Volumes;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private struct VolumetricFogLightInjectionPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> outputVolume;
        public Identifier<RGTexture> historyVolume;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public Identifier<RGTexture> stbnTexture;
        public Identifier<RGBuffer> clusterLightGrid;
        public Identifier<RGBuffer> clusterLightIndexList;
        public Identifier<RGTexture> shadowAtlas;
        public Identifier<RGTexture> evsmShadowAtlas;
        public uint shadowViewsBufferSrv;
        public uint shadowIndicesBufferSrv;
        public Identifier<RGTexture> directionalShadowAtlas;
        public Identifier<RGTexture> directionalTransmittanceAtlas;
        public Identifier<RGTexture> directionalTransmittanceDepthAtlas;
        public uint directionalShadowViewsBufferSrv;
        public HzbContext hzbContext;
        public uint viewId;
        public uint frameIndex;
        public uint historyValid;
        public uint tileSize;
        public uint3 volumeSize;
        public uint clusterTilesX;
        public uint clusterSliceCount;
        public uint cascadeCount;
        public uint coloredShadowCascadeCount;
        public float coloredShadowAtlasTexelSize;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public float maxDistance;
        public float depthDistribution;
        public float2 uvScale;
        public float3 albedo;
        public float extinction;
        public float anisotropy;
        public float baseHeight;
        public float heightFalloff;
        public float ambientIntensity;
        public float temporalBlend;
        public Identifier<RGTexture> vsmPhysicalPagePool;
        public Identifier<RGBuffer> vsmPageTable;
        public Identifier<RGBuffer> vsmDynamicPageTable;
        public uint vsmProjectionBufferSrv;
        public uint vsmClipmapCount;
        public float vsmFirstLevelExtent;
        public float vsmLodBias;
    }

    private struct VolumetricFogIntegratePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> inputVolume;
        public Identifier<RGTexture> integratedVolume;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint3 volumeSize;
        public float maxDistance;
        public float depthDistribution;
    }

    private struct VolumetricFogFilterPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> inputVolume;
        public Identifier<RGTexture> outputVolume;
        public uint3 volumeSize;
    }

    private struct VolumetricFogCompositePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> integratedFog;
        public Identifier<RGTexture> litColor;
        public Identifier<RGTexture> fogTransmittance;
        public SkyContext skyContext;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint volumeDepth;
        public float maxDistance;
        public float depthDistribution;
        public float2 uvScale;
        public float skyFogFactor;
        public float extinction;
        public float3 albedo;
        public float heightFalloff;
        public float baseHeight;
    }

    private struct VolumetricFogMultipleScatteringPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> colorPyramid;
        public Identifier<RGTexture> fogTransmittance;
        public Identifier<RGTexture> litColor;
        public uint pyramidMipCount;
        public float intensity;
    }

    private static float4 ResolveHeightFogParams(in VolumetricFogSettings fogSettings, float nearClipPlane, float farClipPlane)
    {
        var defaults = VolumetricFogSettings.Default;
        if (!fogSettings.enabled.GetValueOrDefault(defaults.enabled!.Value))
        {
            return float4.zero;
        }

        var nearClip = math.max(nearClipPlane, 1e-4f);
        var farClip = math.max(farClipPlane, nearClip + 0.01f);
        var maxDistance = math.clamp(fogSettings.maxDistance.GetValueOrDefault(defaults.maxDistance!.Value), nearClip + 0.01f, farClip);
        var extinction = math.max(fogSettings.extinction.GetValueOrDefault(defaults.extinction!.Value), 0.0f);
        var heightFalloff = math.max(fogSettings.heightFalloff.GetValueOrDefault(defaults.heightFalloff!.Value), 0.0f);
        var baseHeight = fogSettings.baseHeight.GetValueOrDefault(defaults.baseHeight!.Value);
        return new float4(extinction, heightFalloff, baseHeight, maxDistance);
    }

    private void AddVolumetricFogPasses(RenderGraph renderGraph, GPUViewContext viewContext, in RenderRequest request, GhostRenderPayload payload, Identifier<RGBuffer> persistentViewStateBuffer,
        HzbContext hzbContext, uint frameIndex, uint2 renderSize)
    {
        if (renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        ref readonly var fogSettings = ref payload.GetViewVolumeData<VolumetricFogSettings>(request.viewId);
        var defaults = VolumetricFogSettings.Default;
        if (!fogSettings.enabled.GetValueOrDefault(defaults.enabled!.Value))
        {
            return;
        }

        if (!_lightingPipelineResource.volumetricFogLightInjectionShader.IsValid || !_lightingPipelineResource.volumetricFogIntegrateShader.IsValid)
        {
            return;
        }

        var tileSize = _settings.VolumetricFogTileSize;
        var volumeWidth = Math.Max(1u, (renderSize.x + tileSize - 1u) / tileSize);
        var volumeHeight = Math.Max(1u, (renderSize.y + tileSize - 1u) / tileSize);
        var volumeDepth = _settings.VolumetricFogSliceCount;
        var volumeSize = new uint3(volumeWidth, volumeHeight, volumeDepth);
        var uvScale = new float2((float)renderSize.x / (volumeWidth * tileSize), (float)renderSize.y / (volumeHeight * tileSize));

        var fogParams = ResolveHeightFogParams(in fogSettings, request.view.nearClipPlane, request.view.farClipPlane);
        var extinction = fogParams.x;
        var heightFalloff = fogParams.y;
        var baseHeight = fogParams.z;
        var maxDistance = fogParams.w;
        var depthDistribution = math.clamp(fogSettings.depthDistribution.GetValueOrDefault(defaults.depthDistribution!.Value), 0.1f, 4.0f);
        var albedo = math.max(fogSettings.albedo.GetValueOrDefault(defaults.albedo!.Value), float3.zero);
        var anisotropy = math.clamp(fogSettings.anisotropy.GetValueOrDefault(defaults.anisotropy!.Value), -0.95f, 0.95f);
        var ambientIntensity = math.max(fogSettings.ambientIntensity.GetValueOrDefault(defaults.ambientIntensity!.Value), 0.0f);
        var skyFogFactor = math.clamp(fogSettings.skyFogFactor.GetValueOrDefault(defaults.skyFogFactor!.Value), 0.0f, 1.0f);
        var temporalBlend = math.clamp(fogSettings.temporalBlend.GetValueOrDefault(defaults.temporalBlend!.Value), 0.0f, 0.98f);
        var multipleScatteringIntensity = math.clamp(fogSettings.multipleScatteringIntensity.GetValueOrDefault(defaults.multipleScatteringIntensity!.Value), 0.0f, 2.0f);

        var fogResource = viewContext.GetOrCreateResource<VolumetricFogViewResource, VolumetricFogViewResource.Desc>(new VolumetricFogViewResource.Desc
        {
            volumeSize = volumeSize
        });

        var historyValid = fogResource.HasHistory && temporalBlend > 0.0f;
        var readHistory = fogResource.HasHistory
            ? renderGraph.ImportTexture(fogResource.GetReadHistory(), ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGTexture>.Invalid;
        var writeHistory = renderGraph.ImportTexture(fogResource.GetWriteHistory(), ResourceBarrierData.Common, ResourceBarrierData.Common);

        var integratedDesc = RGTextureDesc.Absolute(volumeWidth, volumeHeight, TextureFormat.R16G16B16A16_Float, clearAtFirstUse: false, discardAtLastUse: true,
            dimension: TextureDimension.Texture3D, mipLevels: 1, slice: (ushort)volumeDepth, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var integratedVolume = renderGraph.CreateTexture(in integratedDesc, "VolumetricFogIntegrated");

        ref readonly var clusterLightData = ref renderGraph.Blackboard.Get<ClusterLightData>();
        ref readonly var shadowMap = ref renderGraph.Blackboard.TryGet<ShadowMapPassData>(out var hasShadowMap);
        ref readonly var vsmData = ref renderGraph.Blackboard.TryGet<VsmPassData>(out var hasVsm);
        var hasVsmDir = hasVsm && vsmData.physicalPagePool.IsValid && vsmData.clipmapCount > 0u;

        var stbnTexture = _lightingPipelineResource.stbnTexture.IsValid
            ? renderGraph.ImportTexture(_lightingPipelineResource.stbnTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource)
            : Identifier<RGTexture>.Invalid;

        var clusterLightGrid = clusterLightData.clusterLightGrid;
        var clusterLightIndexList = clusterLightData.clusterLightIndexList;
        var shadowAtlas = hasShadowMap ? shadowMap.shadowAtlas : Identifier<RGTexture>.Invalid;
        var evsmShadowAtlas = hasShadowMap ? shadowMap.evsmShadowAtlas : Identifier<RGTexture>.Invalid;
        var directionalShadowAtlas = hasShadowMap ? shadowMap.directionalShadowAtlas : Identifier<RGTexture>.Invalid;
        var directionalTransmittanceAtlas = hasShadowMap ? shadowMap.directionalTransmittanceAtlas : Identifier<RGTexture>.Invalid;
        var directionalTransmittanceDepthAtlas = hasShadowMap ? shadowMap.directionalTransmittanceDepthAtlas : Identifier<RGTexture>.Invalid;

        using (var builder = renderGraph.AddComputeRenderPass<VolumetricFogLightInjectionPassData>("VolumetricFogLightInjection"))
        {
            builder.UseTexture(writeHistory, AccessFlags.Write);
            builder.UseTexture(readHistory, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(stbnTexture, AccessFlags.Read);
            builder.UseBuffer(clusterLightGrid, AccessFlags.Read);
            builder.UseBuffer(clusterLightIndexList, AccessFlags.Read);
            builder.UseTexture(shadowAtlas, AccessFlags.Read);
            builder.UseTexture(evsmShadowAtlas, AccessFlags.Read);
            builder.UseTexture(directionalShadowAtlas, AccessFlags.Read);
            builder.UseTexture(directionalTransmittanceAtlas, AccessFlags.Read);
            builder.UseTexture(directionalTransmittanceDepthAtlas, AccessFlags.Read);
            builder.UseTexture(hzbContext.texture, AccessFlags.Read);
            if (hasVsmDir)
            {
                builder.UseTexture(vsmData.physicalPagePool, AccessFlags.Read);
                builder.UseBuffer(vsmData.pageTable, AccessFlags.Read);
                builder.UseBuffer(vsmData.dynamicPageTable, AccessFlags.Read);
            }

            builder.SetPassData(new VolumetricFogLightInjectionPassData
            {
                shader = _lightingPipelineResource.volumetricFogLightInjectionShader,
                outputVolume = writeHistory,
                historyVolume = readHistory,
                persistentViewStateBuffer = persistentViewStateBuffer,
                stbnTexture = stbnTexture,
                clusterLightGrid = clusterLightGrid,
                clusterLightIndexList = clusterLightIndexList,
                shadowAtlas = shadowAtlas,
                evsmShadowAtlas = evsmShadowAtlas,
                shadowViewsBufferSrv = hasShadowMap ? shadowMap.shadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
                shadowIndicesBufferSrv = hasShadowMap ? shadowMap.shadowIndicesBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
                directionalShadowAtlas = directionalShadowAtlas,
                directionalTransmittanceAtlas = directionalTransmittanceAtlas,
                directionalTransmittanceDepthAtlas = directionalTransmittanceDepthAtlas,
                directionalShadowViewsBufferSrv = hasShadowMap ? shadowMap.directionalShadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
                hzbContext = hzbContext,
                viewId = request.viewId,
                frameIndex = frameIndex,
                historyValid = historyValid ? 1u : 0u,
                tileSize = tileSize,
                volumeSize = volumeSize,
                clusterTilesX = clusterLightData.tilesX,
                clusterSliceCount = clusterLightData.sliceCount,
                cascadeCount = hasShadowMap ? shadowMap.cascadeCount : 0u,
                coloredShadowCascadeCount = hasShadowMap ? shadowMap.coloredShadowCascadeCount : 0u,
                coloredShadowAtlasTexelSize = hasShadowMap ? shadowMap.coloredShadowAtlasTexelSize : 0.0f,
                maxShadowDistance = hasShadowMap ? shadowMap.maxShadowDistance : 0.0f,
                shadowFadeRange = hasShadowMap ? shadowMap.shadowFadeRange : 0.0f,
                cascadeSplits = hasShadowMap ? shadowMap.cascadeSplits : default,
                cascadeBlends = hasShadowMap ? shadowMap.cascadeBlends : default,
                maxDistance = maxDistance,
                depthDistribution = depthDistribution,
                uvScale = uvScale,
                albedo = albedo,
                extinction = extinction,
                anisotropy = anisotropy,
                baseHeight = baseHeight,
                heightFalloff = heightFalloff,
                ambientIntensity = ambientIntensity,
                temporalBlend = temporalBlend,
                vsmPhysicalPagePool = hasVsmDir ? vsmData.physicalPagePool : Identifier<RGTexture>.Invalid,
                vsmPageTable = hasVsmDir ? vsmData.pageTable : Identifier<RGBuffer>.Invalid,
                vsmDynamicPageTable = hasVsmDir ? vsmData.dynamicPageTable : Identifier<RGBuffer>.Invalid,
                vsmProjectionBufferSrv = hasVsmDir ? vsmData.projectionDataBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
                vsmClipmapCount = hasVsmDir ? vsmData.clipmapCount : 0u,
                vsmFirstLevelExtent = hasVsmDir ? vsmData.firstLevelExtent : 0.0f,
                vsmLodBias = hasVsmDir ? vsmData.lodBias : 0.0f
            });

            builder.SetRenderFunc<VolumetricFogLightInjectionPassData>(static (ref readonly passData, computeCtx) =>
            {
                var historySrv = computeCtx.GetActualBindlessIndex(passData.historyVolume, BindlessAccess.ShaderResource);
                var viewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);
                var stbnSrv = computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource);
                var clusterGridSrv = computeCtx.GetActualBindlessIndex(passData.clusterLightGrid, BindlessAccess.ShaderResource);
                var clusterIndicesSrv = computeCtx.GetActualBindlessIndex(passData.clusterLightIndexList, BindlessAccess.ShaderResource);
                var shadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.ShaderResource);
                var evsmShadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.evsmShadowAtlas, BindlessAccess.ShaderResource);
                var dirShadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalShadowAtlas, BindlessAccess.ShaderResource);
                var dirTransAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceAtlas, BindlessAccess.ShaderResource);
                var dirTransDepthAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceDepthAtlas, BindlessAccess.ShaderResource);
                var hzbSrv = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);

                var props = new LightingVolumetricFogLightInjectionShaderProperties
                {
                    outputVolumeUav = computeCtx.GetActualBindlessIndex(passData.outputVolume, BindlessAccess.UnorderedAccess),
                    historyVolumeSrv = historySrv,
                    persistentViewStateBufferSrv = viewStateSrv,
                    stbnTextureSrv = stbnSrv,
                    clusterLightGridSrv = clusterGridSrv,
                    clusterLightIndexListSrv = clusterIndicesSrv,
                    shadowAtlasSrv = shadowAtlasSrv,
                    evsmShadowAtlasSrv = evsmShadowAtlasSrv,
                    shadowViewsBufferSrv = passData.shadowViewsBufferSrv,
                    shadowIndicesBufferSrv = passData.shadowIndicesBufferSrv,
                    directionalShadowAtlasSrv = dirShadowAtlasSrv,
                    directionalTransmittanceAtlasSrv = dirTransAtlasSrv,
                    directionalTransmittanceDepthAtlasSrv = dirTransDepthAtlasSrv,
                    directionalShadowViewsBufferSrv = passData.directionalShadowViewsBufferSrv,
                    hzbTextureSrv = hzbSrv,
                    hzbMipCount = passData.hzbContext.mipCount,
                    hzbBaseSize = passData.hzbContext.size,
                    viewId = passData.viewId,
                    frameIndex = passData.frameIndex,
                    historyValid = passData.historyValid,
                    tileSize = passData.tileSize,
                    volumeWidth = passData.volumeSize.x,
                    volumeHeight = passData.volumeSize.y,
                    volumeDepth = passData.volumeSize.z,
                    clusterTilesX = passData.clusterTilesX,
                    clusterSliceCount = passData.clusterSliceCount,
                    cascadeCount = passData.cascadeCount,
                    coloredShadowCascadeCount = passData.coloredShadowCascadeCount,
                    coloredShadowAtlasTexelSize = passData.coloredShadowAtlasTexelSize,
                    maxShadowDistance = passData.maxShadowDistance,
                    shadowFadeRange = passData.shadowFadeRange,
                    cascadeSplits = passData.cascadeSplits,
                    cascadeBlends = passData.cascadeBlends,
                    maxDistance = passData.maxDistance,
                    depthDistribution = passData.depthDistribution,
                    uvScale = passData.uvScale,
                    albedo = passData.albedo,
                    extinction = passData.extinction,
                    anisotropy = passData.anisotropy,
                    baseHeight = passData.baseHeight,
                    heightFalloff = passData.heightFalloff,
                    ambientIntensity = passData.ambientIntensity,
                    temporalBlend = passData.temporalBlend,
                    vsmPhysicalPagePoolSrv = computeCtx.GetActualBindlessIndex(passData.vsmPhysicalPagePool, BindlessAccess.ShaderResource),
                    vsmPageTableSrv = computeCtx.GetActualBindlessIndex(passData.vsmPageTable, BindlessAccess.ShaderResource),
                    vsmDynamicPageTableSrv = computeCtx.GetActualBindlessIndex(passData.vsmDynamicPageTable, BindlessAccess.ShaderResource),
                    vsmProjectionBufferSrv = passData.vsmProjectionBufferSrv,
                    vsmClipmapCount = passData.vsmClipmapCount,
                    vsmFirstLevelExtent = passData.vsmFirstLevelExtent,
                    vsmLodBias = passData.vsmLodBias
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.volumeSize.x + 3u) / 4u, (passData.volumeSize.y + 3u) / 4u, (passData.volumeSize.z + 3u) / 4u);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VolumetricFogIntegratePassData>("VolumetricFogIntegrate"))
        {
            builder.UseTexture(writeHistory, AccessFlags.Read);
            builder.UseTexture(integratedVolume, AccessFlags.Write);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);

            builder.SetPassData(new VolumetricFogIntegratePassData
            {
                shader = _lightingPipelineResource.volumetricFogIntegrateShader,
                inputVolume = writeHistory,
                integratedVolume = integratedVolume,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = request.viewId,
                volumeSize = volumeSize,
                maxDistance = maxDistance,
                depthDistribution = depthDistribution
            });

            builder.SetRenderFunc<VolumetricFogIntegratePassData>(static (ref readonly passData, computeCtx) =>
            {
                var viewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);

                var props = new LightingVolumetricFogIntegrateShaderProperties
                {
                    inputVolumeSrv = computeCtx.GetActualBindlessIndex(passData.inputVolume, BindlessAccess.ShaderResource),
                    integratedVolumeUav = computeCtx.GetActualBindlessIndex(passData.integratedVolume, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = viewStateSrv,
                    viewId = passData.viewId,
                    volumeWidth = passData.volumeSize.x,
                    volumeHeight = passData.volumeSize.y,
                    volumeDepth = passData.volumeSize.z,
                    maxDistance = passData.maxDistance,
                    depthDistribution = passData.depthDistribution
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.volumeSize.x + 7u) / 8u, (passData.volumeSize.y + 7u) / 8u, 1u);
            });
        }

        var finalIntegratedVolume = integratedVolume;
        if (_lightingPipelineResource.volumetricFogFilterShader.IsValid)
        {
            var filteredDesc = RGTextureDesc.Absolute(volumeWidth, volumeHeight, TextureFormat.R16G16B16A16_Float, clearAtFirstUse: false, discardAtLastUse: true,
                dimension: TextureDimension.Texture3D, mipLevels: 1, slice: (ushort)volumeDepth, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
            var filteredVolume = renderGraph.CreateTexture(in filteredDesc, "VolumetricFogFiltered");

            using (var builder = renderGraph.AddComputeRenderPass<VolumetricFogFilterPassData>("VolumetricFogFilter"))
            {
                builder.UseTexture(integratedVolume, AccessFlags.Read);
                builder.UseTexture(filteredVolume, AccessFlags.Write);

                builder.SetPassData(new VolumetricFogFilterPassData
                {
                    shader = _lightingPipelineResource.volumetricFogFilterShader,
                    inputVolume = integratedVolume,
                    outputVolume = filteredVolume,
                    volumeSize = volumeSize
                });

                builder.SetRenderFunc<VolumetricFogFilterPassData>(static (ref readonly passData, computeCtx) =>
                {
                    var props = new LightingVolumetricFogFilterShaderProperties
                    {
                        inputVolumeSrv = computeCtx.GetActualBindlessIndex(passData.inputVolume, BindlessAccess.ShaderResource),
                        outputVolumeUav = computeCtx.GetActualBindlessIndex(passData.outputVolume, BindlessAccess.UnorderedAccess),
                        volumeWidth = passData.volumeSize.x,
                        volumeHeight = passData.volumeSize.y,
                        volumeDepth = passData.volumeSize.z
                    };

                    computeCtx.SetActiveCompute(passData.shader, 0);
                    computeCtx.SetPassProperties(in props);
                    computeCtx.DispatchCompute((passData.volumeSize.x + 7u) / 8u, (passData.volumeSize.y + 7u) / 8u, passData.volumeSize.z);
                });
            }

            finalIntegratedVolume = filteredVolume;
        }

        fogResource.AdvanceFrame();

        var fogPassData = new VolumetricFogPassData
        {
            integratedVolume = finalIntegratedVolume,
            volumeDepth = volumeDepth,
            maxDistance = maxDistance,
            depthDistribution = depthDistribution,
            uvScale = uvScale,
            skyFogFactor = skyFogFactor,
            albedo = albedo,
            extinction = extinction,
            heightFalloff = heightFalloff,
            baseHeight = baseHeight,
            multipleScatteringIntensity = multipleScatteringIntensity
        };
        renderGraph.Blackboard.Add(ref fogPassData);
    }

    private Identifier<RGTexture> AddVolumetricFogCompositePass(RenderGraph renderGraph, in SkyContext skyContext, Identifier<RGBuffer> persistentViewStateBuffer, uint viewId, Identifier<RGTexture> litColor, Identifier<RGTexture> depthTexture)
    {
        if (!_lightingPipelineResource.volumetricFogCompositeShader.IsValid)
        {
            return Identifier<RGTexture>.Invalid;
        }

        ref readonly var fogData = ref renderGraph.Blackboard.TryGet<VolumetricFogPassData>(out var hasFog);
        if (!hasFog || !fogData.integratedVolume.IsValid)
        {
            return Identifier<RGTexture>.Invalid;
        }

        var fogTransmittance = Identifier<RGTexture>.Invalid;
        if (fogData.multipleScatteringIntensity > 0.0f && _lightingPipelineResource.volumetricFogMultipleScatteringShader.IsValid && _lightingPipelineResource.buildColorPyramidShader.IsValid)
        {
            var transmittanceDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16_Float, clearAtFirstUse: false, discardAtLastUse: true,
                usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
            fogTransmittance = renderGraph.CreateTexture(in transmittanceDesc, "VolumetricFogTransmittance");
        }

        using (var builder = renderGraph.AddComputeRenderPass<VolumetricFogCompositePassData>("VolumetricFogComposite"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(fogData.integratedVolume, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(litColor, AccessFlags.ReadWrite);
            builder.UseTexture(fogTransmittance, AccessFlags.Write);
            builder.UseTexture(skyContext.skyboxTexture, AccessFlags.Read);

            builder.SetPassData(new VolumetricFogCompositePassData
            {
                shader = _lightingPipelineResource.volumetricFogCompositeShader,
                depthTexture = depthTexture,
                integratedFog = fogData.integratedVolume,
                litColor = litColor,
                fogTransmittance = fogTransmittance,
                skyContext = skyContext,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                volumeDepth = fogData.volumeDepth,
                maxDistance = fogData.maxDistance,
                depthDistribution = fogData.depthDistribution,
                uvScale = fogData.uvScale,
                skyFogFactor = fogData.skyFogFactor,
                extinction = fogData.extinction,
                albedo = fogData.albedo,
                heightFalloff = fogData.heightFalloff,
                baseHeight = fogData.baseHeight
            });

            builder.SetRenderFunc<VolumetricFogCompositePassData>(static (ref readonly passData, computeCtx) =>
            {
                var skyboxSrv = computeCtx.GetActualBindlessIndex(passData.skyContext.skyboxTexture, BindlessAccess.ShaderResource);
                var viewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);

                var props = new LightingVolumetricFogCompositeShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    integratedFogSrv = computeCtx.GetActualBindlessIndex(passData.integratedFog, BindlessAccess.ShaderResource),
                    litColorUav = computeCtx.GetActualBindlessIndex(passData.litColor, BindlessAccess.UnorderedAccess),
                    fogTransmittanceUav = computeCtx.GetActualBindlessIndex(passData.fogTransmittance, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = viewStateSrv,
                    skyboxTextureSrv = skyboxSrv,
                    skyboxMipCount = passData.skyContext.skyboxMipCount,
                    viewId = passData.viewId,
                    volumeDepth = passData.volumeDepth,
                    maxDistance = passData.maxDistance,
                    depthDistribution = passData.depthDistribution,
                    uvScale = passData.uvScale,
                    skyFogFactor = passData.skyFogFactor,
                    extinction = passData.extinction,
                    albedo = passData.albedo,
                    heightFalloff = passData.heightFalloff,
                    baseHeight = passData.baseHeight,
                    skyboxRotationSinCos = passData.skyContext.skyRotationSinCos,
                    skyboxTintAndIntensity = passData.skyContext.skyTintAndIntensity
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
            });
        }

        return fogTransmittance;
    }

    private void AddVolumetricFogMultipleScatteringPass(RenderGraph renderGraph, Identifier<RGTexture> litColor, Identifier<RGTexture> fogTransmittance)
    {
        if (!fogTransmittance.IsValid || !_lightingPipelineResource.volumetricFogMultipleScatteringShader.IsValid)
        {
            return;
        }

        ref readonly var fogData = ref renderGraph.Blackboard.TryGet<VolumetricFogPassData>(out var hasFog);
        ref readonly var colorPyramidData = ref renderGraph.Blackboard.TryGet<LitColorPyramidData>(out var hasColorPyramid);
        if (!hasFog || fogData.multipleScatteringIntensity <= 0.0f || !hasColorPyramid || !colorPyramidData.colorPyramid.IsValid)
        {
            return;
        }

        using var builder = renderGraph.AddComputeRenderPass<VolumetricFogMultipleScatteringPassData>("VolumetricFogMultipleScattering");
        builder.UseTexture(colorPyramidData.colorPyramid, AccessFlags.Read);
        builder.UseTexture(fogTransmittance, AccessFlags.Read);
        builder.UseTexture(litColor, AccessFlags.Write);

        builder.SetPassData(new VolumetricFogMultipleScatteringPassData
        {
            shader = _lightingPipelineResource.volumetricFogMultipleScatteringShader,
            colorPyramid = colorPyramidData.colorPyramid,
            fogTransmittance = fogTransmittance,
            litColor = litColor,
            pyramidMipCount = colorPyramidData.mipCount,
            intensity = fogData.multipleScatteringIntensity
        });

        builder.SetRenderFunc<VolumetricFogMultipleScatteringPassData>(static (ref readonly passData, computeCtx) =>
        {
            // Scale the multiplier to keep the blur radius consistent across resolutions (matches HDRP).
            var scaledIntensity = passData.intensity * math.saturate(computeCtx.ScreenSize.y / 1080.0f);

            var props = new LightingVolumetricFogMultipleScatteringShaderProperties
            {
                colorPyramidSrv = computeCtx.GetActualBindlessIndex(passData.colorPyramid, BindlessAccess.ShaderResource),
                fogTransmittanceSrv = computeCtx.GetActualBindlessIndex(passData.fogTransmittance, BindlessAccess.ShaderResource),
                litColorUav = computeCtx.GetActualBindlessIndex(passData.litColor, BindlessAccess.UnorderedAccess),
                pyramidMipCount = passData.pyramidMipCount,
                intensity = scaledIntensity
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
        });
    }
}
