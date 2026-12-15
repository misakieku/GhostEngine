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
        public Identifier<RGTexture> hzbTexture;
        public uint hzbMipCount;
        public uint2 hzbSize;
        public uint viewId;
        public uint frameIndex;
        public uint historyValid;
        public uint tileSize;
        public uint3 volumeSize;
        public uint2 renderSize;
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
        public SkyContext skyContext;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint2 renderSize;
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
        Identifier<RGTexture> hzbTexture, uint hzbMipCount, uint2 hzbSize, uint frameIndex, uint2 renderSize)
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

        ref readonly var clusterLightData = ref renderGraph.Blackboard.TryGet<ClusterLightData>(out var hasClusterLight);
        ref readonly var shadowMap = ref renderGraph.Blackboard.TryGet<ShadowMapPassData>(out var hasShadowMap);

        var stbnTexture = _lightingPipelineResource.stbnTexture.IsValid
            ? renderGraph.ImportTexture(_lightingPipelineResource.stbnTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource)
            : Identifier<RGTexture>.Invalid;

        var clusterLightGrid = hasClusterLight ? clusterLightData.clusterLightGrid : Identifier<RGBuffer>.Invalid;
        var clusterLightIndexList = hasClusterLight ? clusterLightData.clusterLightIndexList : Identifier<RGBuffer>.Invalid;
        var shadowAtlas = hasShadowMap ? shadowMap.shadowAtlas : Identifier<RGTexture>.Invalid;
        var evsmShadowAtlas = hasShadowMap ? shadowMap.evsmShadowAtlas : Identifier<RGTexture>.Invalid;
        var directionalShadowAtlas = hasShadowMap ? shadowMap.directionalShadowAtlas : Identifier<RGTexture>.Invalid;
        var directionalTransmittanceAtlas = hasShadowMap ? shadowMap.directionalTransmittanceAtlas : Identifier<RGTexture>.Invalid;
        var directionalTransmittanceDepthAtlas = hasShadowMap ? shadowMap.directionalTransmittanceDepthAtlas : Identifier<RGTexture>.Invalid;

        using (var builder = renderGraph.AddComputeRenderPass<VolumetricFogLightInjectionPassData>("VolumetricFogLightInjection"))
        {
            builder.UseTexture(writeHistory, AccessFlags.Write);
            if (readHistory.IsValid)
            {
                builder.UseTexture(readHistory, AccessFlags.Read);
            }

            if (persistentViewStateBuffer.IsValid)
            {
                builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            }

            if (stbnTexture.IsValid)
            {
                builder.UseTexture(stbnTexture, AccessFlags.Read);
            }

            if (clusterLightGrid.IsValid)
            {
                builder.UseBuffer(clusterLightGrid, AccessFlags.Read);
            }

            if (clusterLightIndexList.IsValid)
            {
                builder.UseBuffer(clusterLightIndexList, AccessFlags.Read);
            }

            if (shadowAtlas.IsValid)
            {
                builder.UseTexture(shadowAtlas, AccessFlags.Read);
            }

            if (evsmShadowAtlas.IsValid)
            {
                builder.UseTexture(evsmShadowAtlas, AccessFlags.Read);
            }

            if (directionalShadowAtlas.IsValid)
            {
                builder.UseTexture(directionalShadowAtlas, AccessFlags.Read);
            }

            if (directionalTransmittanceAtlas.IsValid)
            {
                builder.UseTexture(directionalTransmittanceAtlas, AccessFlags.Read);
            }

            if (directionalTransmittanceDepthAtlas.IsValid)
            {
                builder.UseTexture(directionalTransmittanceDepthAtlas, AccessFlags.Read);
            }

            if (hzbTexture.IsValid)
            {
                builder.UseTexture(hzbTexture, AccessFlags.Read);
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
                hzbTexture = hzbTexture,
                hzbMipCount = hzbMipCount,
                hzbSize = hzbSize,
                viewId = request.viewId,
                frameIndex = frameIndex,
                historyValid = historyValid ? 1u : 0u,
                tileSize = tileSize,
                volumeSize = volumeSize,
                renderSize = renderSize,
                clusterTilesX = hasClusterLight ? clusterLightData.tilesX : 0u,
                clusterSliceCount = hasClusterLight ? clusterLightData.sliceCount : 0u,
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
                temporalBlend = temporalBlend
            });

            builder.SetRenderFunc<VolumetricFogLightInjectionPassData>(static (ref readonly passData, computeCtx) =>
            {
                var historySrv = passData.historyVolume.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.historyVolume, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var viewStateSrv = passData.persistentViewStateBuffer.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var stbnSrv = passData.stbnTexture.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var clusterGridSrv = passData.clusterLightGrid.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.clusterLightGrid, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var clusterIndicesSrv = passData.clusterLightIndexList.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.clusterLightIndexList, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var shadowAtlasSrv = passData.shadowAtlas.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var evsmShadowAtlasSrv = passData.evsmShadowAtlas.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.evsmShadowAtlas, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var dirShadowAtlasSrv = passData.directionalShadowAtlas.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.directionalShadowAtlas, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var dirTransAtlasSrv = passData.directionalTransmittanceAtlas.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceAtlas, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var dirTransDepthAtlasSrv = passData.directionalTransmittanceDepthAtlas.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceDepthAtlas, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var hzbSrv = passData.hzbTexture.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.hzbTexture, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;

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
                    hzbMipCount = passData.hzbMipCount,
                    hzbBaseSize = passData.hzbSize,
                    viewId = passData.viewId,
                    frameIndex = passData.frameIndex,
                    historyValid = passData.historyValid,
                    tileSize = passData.tileSize,
                    volumeWidth = passData.volumeSize.x,
                    volumeHeight = passData.volumeSize.y,
                    volumeDepth = passData.volumeSize.z,
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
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
                    temporalBlend = passData.temporalBlend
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
            if (persistentViewStateBuffer.IsValid)
            {
                builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            }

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
                var viewStateSrv = passData.persistentViewStateBuffer.IsValid
                    ? computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;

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
            baseHeight = baseHeight
        };
        renderGraph.Blackboard.Add(ref fogPassData);
    }

    private void AddVolumetricFogCompositePass(RenderGraph renderGraph, in SkyContext skyContext, Identifier<RGBuffer> persistentViewStateBuffer, uint viewId, Identifier<RGTexture> litColor, Identifier<RGTexture> depthTexture, uint2 renderSize)
    {
        if (renderSize.x == 0u || renderSize.y == 0u || !_lightingPipelineResource.volumetricFogCompositeShader.IsValid)
        {
            return;
        }

        ref readonly var fogData = ref renderGraph.Blackboard.TryGet<VolumetricFogPassData>(out var hasFog);
        if (!hasFog || !fogData.integratedVolume.IsValid)
        {
            return;
        }

        using var builder = renderGraph.AddComputeRenderPass<VolumetricFogCompositePassData>("VolumetricFogComposite");
        builder.UseTexture(depthTexture, AccessFlags.Read);
        builder.UseTexture(fogData.integratedVolume, AccessFlags.Read);
        if (skyContext.hasSky && skyContext.skyboxTexture.IsValid)
        {
            builder.UseTexture(skyContext.skyboxTexture, AccessFlags.Read);
        }
        if (persistentViewStateBuffer.IsValid)
        {
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
        }
        builder.UseTexture(litColor, AccessFlags.ReadWrite);

        builder.SetPassData(new VolumetricFogCompositePassData
        {
            shader = _lightingPipelineResource.volumetricFogCompositeShader,
            depthTexture = depthTexture,
            integratedFog = fogData.integratedVolume,
            litColor = litColor,
            skyContext = skyContext,
            persistentViewStateBuffer = persistentViewStateBuffer,
            viewId = viewId,
            renderSize = renderSize,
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
            var skyboxSrv = passData.skyContext.hasSky && passData.skyContext.skyboxTexture.IsValid
                ? computeCtx.GetActualBindlessIndex(passData.skyContext.skyboxTexture, BindlessAccess.ShaderResource)
                : RHIUtility.INVALID_BINDLESS_INDEX;
            var viewStateSrv = passData.persistentViewStateBuffer.IsValid
                ? computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource)
                : RHIUtility.INVALID_BINDLESS_INDEX;

            var props = new LightingVolumetricFogCompositeShaderProperties
            {
                depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                integratedFogSrv = computeCtx.GetActualBindlessIndex(passData.integratedFog, BindlessAccess.ShaderResource),
                litColorUav = computeCtx.GetActualBindlessIndex(passData.litColor, BindlessAccess.UnorderedAccess),
                persistentViewStateBufferSrv = viewStateSrv,
                skyboxTextureSrv = skyboxSrv,
                skyboxMipCount = passData.skyContext.hasSky ? passData.skyContext.skyboxMipCount : 0u,
                viewId = passData.viewId,
                renderWidth = passData.renderSize.x,
                renderHeight = passData.renderSize.y,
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
            computeCtx.DispatchCompute((passData.renderSize.x + 7u) / 8u, (passData.renderSize.y + 7u) / 8u, 1u);
        });
    }
}
