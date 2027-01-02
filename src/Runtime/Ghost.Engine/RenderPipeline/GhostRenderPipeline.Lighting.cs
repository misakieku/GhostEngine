using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private UnsafeList<PunctualLightRequest> UploadLights(ResourceContext ctx, GhostRenderPayload payload,
        out uint punctualLightsSrv, out uint punctualLightCount, out uint areaLightCount,
        out uint directionalLightSrv, out uint directionalLightCount, out int primaryDirectionalLightIndex)
    {
        UploadDirectionalLights(ctx, payload, out directionalLightSrv, out directionalLightCount, out primaryDirectionalLightIndex);

        punctualLightsSrv = RHIUtility.INVALID_BINDLESS_INDEX;
        punctualLightCount = (uint)payload.PunctualLights.Count;
        areaLightCount = 0u;

        if (punctualLightCount > 0)
        {
            var lights = new UnsafeList<PunctualLightRequest>(payload.PunctualLights.Count, AllocationHandle.TempRender);
            while (payload.PunctualLights.TryDequeue(out var item))
            {
                lights.Add(item);
            }

            // Partition punctual lights (Point/Spot) before area/tube lights so GPU light loops stay wave-coherent.
            var writeIdx = 0;
            for (var i = 0; i < lights.Count; i++)
            {
                var type = lights[i].light.lightTypeAndShadowSize & 0xFu;
                if (type < (uint)GPULightType.Rectangle)
                {
                    if (i != writeIdx)
                    {
                        (lights[writeIdx], lights[i]) = (lights[i], lights[writeIdx]);
                    }
                    writeIdx++;
                }
            }

            areaLightCount = (uint)(lights.Count - writeIdx);

            var bufferSize = punctualLightCount * (nuint)sizeof(GPUPunctualLight);
            var desc = new BufferDesc
            {
                Size = bufferSize,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var lightBuffer = ctx.ResourceManager.CreateTransientBuffer(in desc, "PunctualLightsBuffer");
            var pData = (GPUPunctualLight*)ctx.ResourceDatabase.MapResource(lightBuffer.AsResource(), 0, null);

            for (var i = 0; i < lights.Count; i++)
            {
                pData[i] = lights[i].light;
            }

            ctx.ResourceDatabase.UnmapResource(lightBuffer.AsResource(), 0, null);
            punctualLightsSrv = ctx.ResourceDatabase.GetBindlessIndex(lightBuffer.AsResource());

            return lights;
        }

        return default;
    }

    private static void UploadDirectionalLights(ResourceContext ctx, GhostRenderPayload payload, out uint directionalLightSrv, out uint directionalLightCount, out int primaryDirectionalLightIndex)
    {
        directionalLightSrv = RHIUtility.INVALID_BINDLESS_INDEX;
        directionalLightCount = payload.DirectionalLightCount;
        primaryDirectionalLightIndex = payload.PrimaryDirectionalLightIndex;

        if (directionalLightCount > 0)
        {
            var dirLights = payload.DirectionalLights;
            var dirSize = directionalLightCount * (nuint)sizeof(GPUDirectionalLight);
            var desc = new BufferDesc
            {
                Size = dirSize,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var dirBuffer = ctx.ResourceManager.CreateTransientBuffer(in desc, "DirectionalLightBuffer");
            var pData = (GPUDirectionalLight*)ctx.ResourceDatabase.MapResource(dirBuffer.AsResource(), 0, null);
            MemoryUtility.MemCpy(pData, dirLights.GetUnsafePtr(), dirSize);
            ctx.ResourceDatabase.UnmapResource(dirBuffer.AsResource(), 0, null);

            directionalLightSrv = ctx.ResourceDatabase.GetBindlessIndex(dirBuffer.AsResource());
        }
    }

    private struct ClusterLightCullingPassData
    {
        public Identifier<RGBuffer> clusterLightGrid;
        public Identifier<RGBuffer> clusterLightIndexList;
        public Identifier<RGBuffer> clusterLightCounter;
        public Handle<ComputeShader> shader;
        public uint tilesX;
        public uint tilesY;
        public uint sliceCount;
        public uint maxClusterLightIndices;
    }

    private ClusterLightData AddClusterLightCullingPass(RenderGraph rg, uint2 renderSize)
    {
        var tilesX = (renderSize.x + 15u) / 16u;
        var tilesY = (renderSize.y + 15u) / 16u;
        var sliceCount = PipelineConstants.CLUSTER_SLICE_COUNT;
        var clusterCount = tilesX * tilesY * sliceCount;
        var maxIndices = Math.Min(clusterCount * 32u, PipelineConstants.MAX_CLUSTER_LIGHT_INDICES);

        var gridBufferDesc = new BufferDesc
        {
            Size = (nuint)clusterCount * 8u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        var indexBufferDesc = new BufferDesc
        {
            Size = (nuint)maxIndices * 4u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        var counterBufferDesc = new BufferDesc
        {
            Size = 4u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource,
            HeapType = HeapType.Default
        };

        var clusterLightGrid = rg.CreateBuffer(in gridBufferDesc, "ClusterLightGrid");
        var clusterLightIndexList = rg.CreateBuffer(in indexBufferDesc, "ClusterLightIndexList");
        var clusterLightCounter = rg.CreateBuffer(in counterBufferDesc, "ClusterLightCounter");

        rg.AddClearBufferPass(clusterLightCounter, _meshPipelineResource.clearBufferShader, 4u, passName: "ClearClusterLightCounter");

        using var builder = rg.AddComputeRenderPass<ClusterLightCullingPassData>("ClusterLightCulling");
        builder.UseBuffer(clusterLightGrid, AccessFlags.Write);
        builder.UseBuffer(clusterLightIndexList, AccessFlags.Write);
        builder.UseBuffer(clusterLightCounter, AccessFlags.ReadWrite);

        builder.SetPassData(new ClusterLightCullingPassData
        {
            clusterLightGrid = clusterLightGrid,
            clusterLightIndexList = clusterLightIndexList,
            clusterLightCounter = clusterLightCounter,
            shader = _lightingPipelineResource.clusterLightCullingShader,
            tilesX = tilesX,
            tilesY = tilesY,
            sliceCount = sliceCount,
            maxClusterLightIndices = maxIndices
        });

        builder.SetRenderFunc<ClusterLightCullingPassData>(static (ref readonly passData, computeCtx) =>
        {
            var gridUav = computeCtx.GetActualBindlessIndex(passData.clusterLightGrid, BindlessAccess.UnorderedAccess);
            var indexListUav = computeCtx.GetActualBindlessIndex(passData.clusterLightIndexList, BindlessAccess.UnorderedAccess);
            var counterUav = computeCtx.GetActualBindlessIndex(passData.clusterLightCounter, BindlessAccess.UnorderedAccess);

            var props = new InternalClusterLightCullingShaderProperties
            {
                clusterLightGridUav = gridUav,
                clusterLightIndexListUav = indexListUav,
                clusterLightCounterUav = counterUav,
                tilesX = passData.tilesX,
                tilesY = passData.tilesY,
                sliceCount = passData.sliceCount,
                maxClusterLightIndices = passData.maxClusterLightIndices,
                _pad0 = 0u
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(passData.tilesX, passData.tilesY, 1u);
        });

        var clusterData = new ClusterLightData
        {
            clusterLightGrid = clusterLightGrid,
            clusterLightIndexList = clusterLightIndexList,
            tilesX = tilesX,
            tilesY = tilesY,
            sliceCount = sliceCount
        };
        rg.Blackboard.Add(ref clusterData);
        return clusterData;
    }

    private struct TileLightCullingPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGBuffer> tileLightList;
        public Handle<ComputeShader> shader;
        public uint tilesX;
        public uint tilesY;
    }

    private Identifier<RGBuffer> AddTileLightCullingPass(RenderGraph rg, Identifier<RGTexture> depthTexture, uint2 renderSize)
    {
        // TODO: For Dynamic Resolution Scaling (DRS), size this buffer using the maximum resolution (window/backbuffer size)
        // instead of dynamic renderSize so that BufferDesc.Size remains constant and the render graph hash does not change every frame.
        // Dispatches will continue to use the dynamic viewport tilesX/tilesY.
        var tilesX = (renderSize.x + 15u) / 16u;
        var tilesY = (renderSize.y + 15u) / 16u;
        var bufferSize = (nuint)(tilesX * tilesY * PipelineConstants.DWORDS_PER_TILE * 4u);

        using var builder = rg.AddComputeRenderPass<TileLightCullingPassData>("TileLightCulling");

        var tileBufferDesc = new BufferDesc
        {
            Size = bufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        var tileLightList = builder.CreateBuffer(in tileBufferDesc, "TileLightList");

        builder.UseTexture(depthTexture, AccessFlags.Read);
        builder.UseBuffer(tileLightList, AccessFlags.Write);

        builder.SetPassData(new TileLightCullingPassData
        {
            depthTexture = depthTexture,
            tileLightList = tileLightList,
            shader = _lightingPipelineResource.tileLightCullingShader,
            tilesX = tilesX,
            tilesY = tilesY
        });

        builder.SetRenderFunc<TileLightCullingPassData>(static (ref readonly passData, computeCtx) =>
        {
            var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
            var tileLightListUav = computeCtx.GetActualBindlessIndex(passData.tileLightList, BindlessAccess.UnorderedAccess);

            var props = new InternalTileLightCullingShaderProperties
            {
                depthTextureIndex = depthSrv,
                tileLightListUav = tileLightListUav,
                tilesX = passData.tilesX,
                tilesY = passData.tilesY
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(passData.tilesX, passData.tilesY, 1);
        });

        return tileLightList;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct DeferredLightingShaderProperties
    {
        public uint gbuffer0Srv;
        public uint gbuffer1Srv;
        public uint gbuffer2Srv;
        public uint gbuffer3Srv;
        public uint depthTextureIndex;
        public uint tileLightListBufferIndex;
        public uint tileShadingModelMaskBufferIndex;
        public uint litColorUav;
        public uint tilesPerRow;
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
        public uint hzbTextureSrv;
        public uint hzbMipCount;
        public float2 hzbUvFactor;
        public uint2 hzbBaseSize;
        public uint tlasIndex;
        public uint risResolvedDiffuseSrv;
        public uint risResolvedSpecularSrv;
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
        public uint directionalTransmittanceAtlasSrv;
        public uint coloredShadowCascadeCount;
        public float coloredShadowAtlasTexelSize;
        public uint directionalTransmittanceDepthAtlasSrv;
        public uint screenSpaceDirectionalShadowSrv;
        public uint gbuffer4Srv;
        public uint ltcLutTextureSrv;
        public uint evsmShadowAtlasSrv;
        public uint ssaoTextureSrv;
        public uint aoMultiBounce;
        public float aoSpecularOcclusionStrength;
        public uint _ssaoPad0;
        public uint ssrTextureSrv;
        public float ssrRoughnessFadeStart;
        public float ssrMaxRoughness;
        public uint _ssrPad0;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
        public uint _pcssPad0;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct RisResolveShadingShaderProperties
    {
        public uint depthTextureIndex;
        public uint gbuffer0Srv;
        public uint gbuffer1Srv;
        public uint gbuffer2Srv;
        public uint gbuffer3Srv;
        public uint gbuffer4Srv;
        public uint risLightSamplesIndex;
        public uint risShadowMaskIndex;
        public uint tileShadingModelMaskBufferIndex;
        public uint risResolvedDiffuseUav;
        public uint risResolvedSpecularUav;
        public uint tilesPerRow;
        public uint iblLutTextureSrv;
        public uint persistentViewStateBufferSrv;
        public uint viewId;
        public uint skyboxTextureSrv;
        public uint skyboxMipCount;
        public float4 skyboxTintAndIntensity;
        public float2 skyboxRotationSinCos;
        public uint _pad1;
        public uint _pad2;
    }

    private struct DeferredLightingPassData
    {
        public ShaderVariantRegistry variantRegistry;
        public Identifier<RGTexture> gbuffer0;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> gbuffer2;
        public Identifier<RGTexture> gbuffer3;
        public Identifier<RGTexture> gbuffer4;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGBuffer> tileLightList;
        public Identifier<RGTexture> litColorTarget;
        public Identifier<RGTexture> shadowAtlas;
        public Identifier<RGTexture> evsmShadowAtlas;
        public Identifier<RGBuffer> tileShadingModelMaskBuffer;
        public HzbContext hzbContext;
        public Identifier<RGTexture> risResolvedDiffuse;
        public Identifier<RGTexture> risResolvedSpecular;
        public Identifier<RGTexture> ltcLutTexture;
        public SkyContext skyContext;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint shadowViewsBufferSrv;
        public uint shadowIndicesBufferSrv;
        public Identifier<RGTexture> directionalShadowAtlas;
        public Identifier<RGTexture> directionalTransmittanceAtlas;
        public Identifier<RGTexture> directionalTransmittanceDepthAtlas;
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public uint coloredShadowCascadeCount;
        public float coloredShadowAtlasTexelSize;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
        public Identifier<RGTexture> screenSpaceDirectionalShadow;
        public Identifier<RGTexture> ssaoTexture;
        public bool aoMultiBounce;
        public float aoSpecularOcclusionStrength;
        public Identifier<RGTexture> ssrTexture;
        public float ssrRoughnessFadeStart;
        public float ssrMaxRoughness;

        public bool enableContactShadows;
        public uint contactShadowSteps;
        public float contactShadowDistance;
        public float contactShadowNearThickness;
        public float contactShadowNearThicknessDistance;
        public float contactShadowRelativeThickness;
        public float contactShadowMaxThickness;
    }

    private struct ScreenSpaceDirectionalShadowPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public HzbContext hzbContext;
        public Identifier<RGTexture> shadowMask;
        public Identifier<RGTexture> directionalShadowAtlas;
        public Identifier<RGTexture> directionalTransmittanceAtlas;
        public Identifier<RGTexture> directionalTransmittanceDepthAtlas;
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public uint coloredShadowCascadeCount;
        public float coloredShadowAtlasTexelSize;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
        public bool enableColoredShadow;
        public bool enableContactShadows;
        public uint contactShadowSteps;
        public float contactShadowDistance;
        public float contactShadowNearThickness;
        public float contactShadowNearThicknessDistance;
        public float contactShadowRelativeThickness;
        public float contactShadowMaxThickness;
        public Identifier<RGTexture> vsmPhysicalPagePool;
        public Identifier<RGBuffer> vsmPageTable;
        public Identifier<RGBuffer> vsmDynamicPageTable;
        public uint vsmProjectionBufferSrv;
        public uint vsmClipmapCount;
        public float vsmFirstLevelExtent;
        public float vsmLodBias;
        public float vsmNormalBiasScale;
        public float vsmScreenRayLength;
        public uint vsmSmrtRayCount;
        public uint vsmSmrtSamplesPerRay;
        public uint vsmSmrtAdaptiveRayCount;
        public float vsmSmrtRayLengthScale;
        public float vsmSmrtTexelDitherScale;
        public float vsmSmrtExtrapolateSlope;
        public Identifier<RGTexture> stbnTexture;
    }

    private struct VsmShadowFilterPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> shadowMask;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> motionVectors;
        public Identifier<RGTexture> historyShadow;
        public Identifier<RGTexture> historyDepth;
        public Identifier<RGTexture> stbnTexture;
        public Identifier<RGTexture> filteredShadow;
        public Identifier<RGTexture> outputDepth;
        public bool historyValid;
        public uint frameIndex;
        public float temporalBlend;
    }

    private Identifier<RGTexture> AddVsmShadowFilterPass(RenderGraph renderGraph, VsmViewResource vsmResource, Identifier<RGTexture> shadowMask, Identifier<RGTexture> depthTexture,
        Identifier<RGTexture> gbuffer1, Identifier<RGTexture> motionVectors, TextureFormat maskFormat, uint2 renderSize, uint frameIndex)
    {
        vsmResource.EnsureShadowHistory(renderSize, maskFormat);
        var historyValid = vsmResource.HasShadowHistory && vsmResource.ShadowHistory.IsValid && vsmResource.ShadowHistoryDepth.IsValid;
        var historyShadow = vsmResource.ShadowHistory.IsValid
            ? renderGraph.ImportTexture(vsmResource.ShadowHistory, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGTexture>.Invalid;
        var historyDepth = vsmResource.ShadowHistoryDepth.IsValid
            ? renderGraph.ImportTexture(vsmResource.ShadowHistoryDepth, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGTexture>.Invalid;
        var stbnTexture = _lightingPipelineResource.stbnTexture.IsValid
            ? renderGraph.ImportTexture(_lightingPipelineResource.stbnTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource)
            : Identifier<RGTexture>.Invalid;

        using var builder = renderGraph.AddComputeRenderPass<VsmShadowFilterPassData>("VsmShadowFilter");
        var filteredShadow = builder.CreateTexture(shadowMask, "VsmShadowFiltered");
        var depthHistDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R32_Float, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var outputDepth = builder.CreateTexture(in depthHistDesc, "VsmShadowDepth");

        builder.UseTexture(shadowMask, AccessFlags.Read);
        builder.UseTexture(depthTexture, AccessFlags.Read);
        builder.UseTexture(gbuffer1, AccessFlags.Read);
        builder.UseTexture(motionVectors, AccessFlags.Read);
        builder.UseTexture(historyShadow, AccessFlags.Read);
        builder.UseTexture(historyDepth, AccessFlags.Read);
        builder.UseTexture(stbnTexture, AccessFlags.Read);
        builder.UseTexture(filteredShadow, AccessFlags.WriteAll);
        builder.UseTexture(outputDepth, AccessFlags.WriteAll);
        builder.QueueTextureExtraction(filteredShadow, vsmResource.ShadowHistory);
        builder.QueueTextureExtraction(outputDepth, vsmResource.ShadowHistoryDepth);

        builder.SetPassData(new VsmShadowFilterPassData
        {
            shader = _lightingPipelineResource.vsmShadowFilterShader,
            shadowMask = shadowMask,
            depthTexture = depthTexture,
            gbuffer1 = gbuffer1,
            motionVectors = motionVectors,
            historyShadow = historyShadow,
            historyDepth = historyDepth,
            stbnTexture = stbnTexture,
            filteredShadow = filteredShadow,
            outputDepth = outputDepth,
            historyValid = historyValid,
            frameIndex = frameIndex,
            temporalBlend = 0.85f
        });

        builder.SetRenderFunc<VsmShadowFilterPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new LightingVsmShadowFilterShaderProperties
            {
                shadowMaskSrv = computeCtx.GetActualBindlessIndex(passData.shadowMask, BindlessAccess.ShaderResource),
                depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                motionVectorTextureSrv = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.ShaderResource),
                historyShadowSrv = computeCtx.GetActualBindlessIndex(passData.historyShadow, BindlessAccess.ShaderResource),
                historyDepthSrv = computeCtx.GetActualBindlessIndex(passData.historyDepth, BindlessAccess.ShaderResource),
                stbnTextureSrv = computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource),
                filteredShadowUav = computeCtx.GetActualBindlessIndex(passData.filteredShadow, BindlessAccess.UnorderedAccess),
                outputDepthUav = computeCtx.GetActualBindlessIndex(passData.outputDepth, BindlessAccess.UnorderedAccess),
                historyValid = passData.historyValid ? 1u : 0u,
                frameIndex = passData.frameIndex,
                temporalBlend = passData.temporalBlend
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
        });

        vsmResource.HasShadowHistory = true;
        return filteredShadow;
    }

    private Identifier<RGTexture> AddScreenSpaceDirectionalShadowPass(RenderGraph renderGraph, GhostRenderPayload payload, Identifier<RGTexture> depthTexture, HzbContext hzbContext,
        uint viewId, bool enableColoredShadow, VsmViewResource? vsmResource, uint2 renderSize, uint frameIndex)
    {
        if (payload.PrimaryDirectionalLightIndex < 0 || !_lightingPipelineResource.screenSpaceDirectionalShadowShader.IsValid)
        {
            return Identifier<RGTexture>.Invalid;
        }

        ref readonly var shadowMap = ref renderGraph.Blackboard.TryGet<ShadowMapPassData>(out var hasShadowMap);
        ref readonly var vsmData = ref renderGraph.Blackboard.TryGet<VsmPassData>(out var hasVsm);
        var hasLegacyDirectional = hasShadowMap && shadowMap.directionalShadowAtlas.IsValid && shadowMap.cascadeCount > 0u;
        var hasVsmDirectional = hasVsm && vsmData.physicalPagePool.IsValid && vsmData.clipmapCount > 0u;
        if (!hasLegacyDirectional && !hasVsmDirectional)
        {
            return Identifier<RGTexture>.Invalid;
        }

        ref readonly var gbufferData = ref renderGraph.Blackboard.Get<GBufferPassData>();
        ref readonly var shadowSettings = ref payload.GetViewVolumeData<ShadowSettings>(viewId);
        ref readonly var contactShadowSettings = ref payload.GetViewVolumeData<ContactShadowSettings>(viewId);
        var shadowDefaults = ShadowSettings.Default;

        var useColored = hasShadowMap && enableColoredShadow && shadowMap.coloredShadowCascadeCount > 0u && shadowMap.directionalTransmittanceAtlas.IsValid && shadowMap.directionalTransmittanceDepthAtlas.IsValid;
        var maskFormat = useColored ? TextureFormat.R8G8B8A8_UNorm : TextureFormat.R8_UNorm;
        var shadowMask = renderGraph.CreateTexture(RGTextureDesc.Relative(1.0f, maskFormat, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource), "ScreenSpaceDirectionalShadow");

        var stbnTexture = hasVsmDirectional && _lightingPipelineResource.stbnTexture.IsValid
            ? renderGraph.ImportTexture(_lightingPipelineResource.stbnTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource)
            : Identifier<RGTexture>.Invalid;

        using (var builder = renderGraph.AddComputeRenderPass<ScreenSpaceDirectionalShadowPassData>("ScreenSpaceDirectionalShadow"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbufferData.gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(hzbContext.texture, AccessFlags.Read);

            if (hasLegacyDirectional)
            {
                builder.UseTexture(shadowMap.directionalShadowAtlas, AccessFlags.Read);
            }
            if (useColored)
            {
                builder.UseTexture(shadowMap.directionalTransmittanceAtlas, AccessFlags.Read);
                builder.UseTexture(shadowMap.directionalTransmittanceDepthAtlas, AccessFlags.Read);
            }

            if (hasVsmDirectional)
            {
                builder.UseTexture(vsmData.physicalPagePool, AccessFlags.Read);
                builder.UseBuffer(vsmData.pageTable, AccessFlags.Read);
                builder.UseBuffer(vsmData.dynamicPageTable, AccessFlags.Read);
                builder.UseTexture(stbnTexture, AccessFlags.Read);
            }

            builder.UseTexture(shadowMask, AccessFlags.WriteAll);

            builder.SetPassData(new ScreenSpaceDirectionalShadowPassData
            {
                shader = _lightingPipelineResource.screenSpaceDirectionalShadowShader,
                depthTexture = depthTexture,
                gbuffer1 = gbufferData.gbuffer.GBuffer1,
                hzbContext = hzbContext,
                shadowMask = shadowMask,
                directionalShadowAtlas = hasLegacyDirectional ? shadowMap.directionalShadowAtlas : Identifier<RGTexture>.Invalid,
                directionalTransmittanceAtlas = useColored ? shadowMap.directionalTransmittanceAtlas : Identifier<RGTexture>.Invalid,
                directionalTransmittanceDepthAtlas = useColored ? shadowMap.directionalTransmittanceDepthAtlas : Identifier<RGTexture>.Invalid,
                directionalShadowViewsBufferSrv = (hasLegacyDirectional || useColored) ? shadowMap.directionalShadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
                cascadeCount = hasLegacyDirectional ? shadowMap.cascadeCount : 0u,
                coloredShadowCascadeCount = useColored ? shadowMap.coloredShadowCascadeCount : 0u,
                coloredShadowAtlasTexelSize = useColored ? shadowMap.coloredShadowAtlasTexelSize : 0.0f,
                maxShadowDistance = (hasLegacyDirectional || useColored) ? shadowMap.maxShadowDistance : 0f,
                shadowFadeRange = hasLegacyDirectional ? shadowMap.shadowFadeRange : 0f,
                cascadeSplits = (hasLegacyDirectional || useColored) ? shadowMap.cascadeSplits : default,
                cascadeBlends = hasLegacyDirectional ? shadowMap.cascadeBlends : default,
                dirPcssParams0 = hasVsmDirectional ? vsmData.dirPcssParams0 : (hasLegacyDirectional ? shadowMap.dirPcssParams0 : default),
                dirPcssParams1 = hasVsmDirectional ? vsmData.dirPcssParams1 : (hasLegacyDirectional ? shadowMap.dirPcssParams1 : default),
                pcssBlockerSampleCount = hasVsmDirectional ? vsmData.pcssBlockerSampleCount : (hasLegacyDirectional ? shadowMap.pcssBlockerSampleCount : 0u),
                pcssFilterSampleCount = hasVsmDirectional ? vsmData.pcssFilterSampleCount : (hasLegacyDirectional ? shadowMap.pcssFilterSampleCount : 0u),
                pcssJitterFrameIndex = hasVsmDirectional ? vsmData.pcssJitterFrameIndex : (hasLegacyDirectional ? shadowMap.pcssJitterFrameIndex : 0u),
                enableColoredShadow = useColored,
                enableContactShadows = contactShadowSettings.enabled.GetValueOrDefault(),
                contactShadowSteps = (uint)math.max(contactShadowSettings.steps.GetValueOrDefault(), 0),
                contactShadowDistance = contactShadowSettings.maxDistance.GetValueOrDefault(),
                contactShadowNearThickness = contactShadowSettings.nearThickness.GetValueOrDefault(),
                contactShadowNearThicknessDistance = contactShadowSettings.nearThicknessDistance.GetValueOrDefault(),
                contactShadowRelativeThickness = contactShadowSettings.relativeThickness.GetValueOrDefault(),
                contactShadowMaxThickness = contactShadowSettings.maxThickness.GetValueOrDefault(),
                vsmPhysicalPagePool = hasVsmDirectional ? vsmData.physicalPagePool : Identifier<RGTexture>.Invalid,
                vsmPageTable = hasVsmDirectional ? vsmData.pageTable : Identifier<RGBuffer>.Invalid,
                vsmDynamicPageTable = hasVsmDirectional ? vsmData.dynamicPageTable : Identifier<RGBuffer>.Invalid,
                vsmProjectionBufferSrv = hasVsmDirectional ? vsmData.projectionDataBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
                vsmClipmapCount = hasVsmDirectional ? vsmData.clipmapCount : 0u,
                vsmFirstLevelExtent = hasVsmDirectional ? vsmData.firstLevelExtent : 0.0f,
                vsmLodBias = hasVsmDirectional ? vsmData.lodBias : 0.0f,
                vsmNormalBiasScale = math.clamp(shadowSettings.vsmNormalBiasScale.GetValueOrDefault(shadowDefaults.vsmNormalBiasScale!.Value), 0.0f, 8.0f),
                vsmScreenRayLength = math.clamp(shadowSettings.vsmScreenRayLength.GetValueOrDefault(shadowDefaults.vsmScreenRayLength!.Value), 0.0f, 0.25f),
                vsmSmrtRayCount = math.clamp(shadowSettings.vsmSmrtRayCount.GetValueOrDefault(shadowDefaults.vsmSmrtRayCount!.Value), 1u, 16u),
                vsmSmrtSamplesPerRay = math.clamp(shadowSettings.vsmSmrtSamplesPerRay.GetValueOrDefault(shadowDefaults.vsmSmrtSamplesPerRay!.Value), 2u, 16u),
                vsmSmrtAdaptiveRayCount = math.clamp(shadowSettings.vsmSmrtAdaptiveRayCount.GetValueOrDefault(shadowDefaults.vsmSmrtAdaptiveRayCount!.Value), 0u, 8u),
                vsmSmrtRayLengthScale = math.clamp(shadowSettings.vsmSmrtRayLengthScale.GetValueOrDefault(shadowDefaults.vsmSmrtRayLengthScale!.Value), 0.05f, 5.0f),
                vsmSmrtTexelDitherScale = math.clamp(shadowSettings.vsmSmrtTexelDitherScale.GetValueOrDefault(shadowDefaults.vsmSmrtTexelDitherScale!.Value), 0.0f, 4.0f),
                vsmSmrtExtrapolateSlope = math.clamp(shadowSettings.vsmSmrtExtrapolateSlope.GetValueOrDefault(shadowDefaults.vsmSmrtExtrapolateSlope!.Value), 0.0f, 1.0f),
                stbnTexture = stbnTexture
            });

            builder.SetRenderFunc<ScreenSpaceDirectionalShadowPassData>(static (ref readonly passData, computeCtx) =>
            {
                var hzbSrv = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);
                var screenWidth = (uint)computeCtx.ScreenSize.x;
                var screenHeight = (uint)computeCtx.ScreenSize.y;
                var hzbUvFactor = (passData.hzbContext.size.x > 0 && passData.hzbContext.size.y > 0)
                    ? new float2(screenWidth * 0.5f / passData.hzbContext.size.x, screenHeight * 0.5f / passData.hzbContext.size.y)
                    : new float2(1.0f, 1.0f);
                var dirTransAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceAtlas, BindlessAccess.ShaderResource);
                var dirTransDepthAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceDepthAtlas, BindlessAccess.ShaderResource);

                var props = new LightingScreenSpaceDirectionalShadowShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    hzbTextureSrv = hzbSrv,
                    shadowMaskUav = computeCtx.GetActualBindlessIndex(passData.shadowMask, BindlessAccess.UnorderedAccess),
                    hzbMipCount = passData.hzbContext.mipCount,
                    hzbBaseSize = passData.hzbContext.size,
                    hzbUvFactor = hzbUvFactor,
                    directionalShadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalShadowAtlas, BindlessAccess.ShaderResource),
                    directionalTransmittanceAtlasSrv = dirTransAtlasSrv,
                    directionalTransmittanceDepthAtlasSrv = dirTransDepthAtlasSrv,
                    directionalShadowViewsBufferSrv = passData.directionalShadowViewsBufferSrv,
                    cascadeCount = passData.cascadeCount,
                    coloredShadowCascadeCount = passData.coloredShadowCascadeCount,
                    coloredShadowAtlasTexelSize = passData.coloredShadowAtlasTexelSize,
                    maxShadowDistance = passData.maxShadowDistance,
                    shadowFadeRange = passData.shadowFadeRange,
                    cascadeSplits = passData.cascadeSplits,
                    cascadeBlends = passData.cascadeBlends,
                    enableContactShadows = passData.enableContactShadows ? 1u : 0u,
                    contactShadowSteps = passData.contactShadowSteps,
                    contactShadowDistance = passData.contactShadowDistance,
                    contactShadowNearThickness = passData.contactShadowNearThickness,
                    contactShadowNearThicknessDistance = passData.contactShadowNearThicknessDistance,
                    contactShadowRelativeThickness = passData.contactShadowRelativeThickness,
                    contactShadowMaxThickness = passData.contactShadowMaxThickness,
                    dirPcssParams0 = passData.dirPcssParams0,
                    dirPcssParams1 = passData.dirPcssParams1,
                    pcssBlockerSampleCount = passData.pcssBlockerSampleCount,
                    pcssFilterSampleCount = passData.pcssFilterSampleCount,
                    pcssJitterFrameIndex = passData.pcssJitterFrameIndex,
                    vsmPhysicalPagePoolSrv = computeCtx.GetActualBindlessIndex(passData.vsmPhysicalPagePool, BindlessAccess.ShaderResource),
                    vsmPageTableSrv = computeCtx.GetActualBindlessIndex(passData.vsmPageTable, BindlessAccess.ShaderResource),
                    vsmDynamicPageTableSrv = computeCtx.GetActualBindlessIndex(passData.vsmDynamicPageTable, BindlessAccess.ShaderResource),
                    vsmProjectionBufferSrv = passData.vsmProjectionBufferSrv,
                    vsmClipmapCount = passData.vsmClipmapCount,
                    vsmFirstLevelExtent = passData.vsmFirstLevelExtent,
                    vsmLodBias = passData.vsmLodBias,
                    vsmNormalBiasScale = passData.vsmNormalBiasScale,
                    vsmScreenRayLength = passData.vsmScreenRayLength,
                    vsmSmrtRayCount = passData.vsmSmrtRayCount,
                    vsmSmrtSamplesPerRay = passData.vsmSmrtSamplesPerRay,
                    vsmSmrtAdaptiveRayCount = passData.vsmSmrtAdaptiveRayCount,
                    vsmSmrtRayLengthScale = passData.vsmSmrtRayLengthScale,
                    vsmSmrtTexelDitherScale = passData.vsmSmrtTexelDitherScale,
                    vsmSmrtExtrapolateSlope = passData.vsmSmrtExtrapolateSlope,
                    stbnTextureSrv = computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource)
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((screenWidth + 7u) / 8u, (screenHeight + 7u) / 8u, 1u);
            });
        }

        if (hasVsmDirectional && vsmResource != null && _lightingPipelineResource.vsmShadowFilterShader.IsValid)
        {
            return AddVsmShadowFilterPass(renderGraph, vsmResource, shadowMask, depthTexture, gbufferData.gbuffer.GBuffer1, gbufferData.gbuffer.MotionVectors, maskFormat, renderSize, frameIndex);
        }

        return shadowMask;
    }

    private Identifier<RGTexture> AddDeferredLightingPass(RenderGraph renderGraph, GhostRenderPayload payload, in SkyContext skyContext, Identifier<RGBuffer> persistentViewStateBuffer,
        HzbContext hzbContext, Identifier<RGTexture> depthTexture, Identifier<RGTexture> screenSpaceDirectionalShadow, uint viewId)
    {
        ref readonly var gbufferData = ref renderGraph.Blackboard.Get<GBufferPassData>();
        ref readonly var tile = ref renderGraph.Blackboard.Get<TileClassificationData>();

        ref readonly var shadowMap = ref renderGraph.Blackboard.TryGet<ShadowMapPassData>(out var hasShadowMap);
        ref readonly var ris = ref renderGraph.Blackboard.TryGet<RisPassData>(out var hasRis);
        ref readonly var ssao = ref renderGraph.Blackboard.TryGet<ScreenSpaceAoData>(out var hasSsao);
        ref readonly var ssr = ref renderGraph.Blackboard.TryGet<SsrPassData>(out var hasSsr);

        ref readonly var contactShadowSettings = ref payload.GetViewVolumeData<ContactShadowSettings>(viewId);

        var shadowAtlas = hasShadowMap ? shadowMap.shadowAtlas : Identifier<RGTexture>.Invalid;
        var evsmShadowAtlas = hasShadowMap ? shadowMap.evsmShadowAtlas : Identifier<RGTexture>.Invalid;
        var shadowViewsBufferSrv = hasShadowMap ? shadowMap.shadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX;
        var shadowIndicesBufferSrv = hasShadowMap ? shadowMap.shadowIndicesBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX;
        var directionalShadowAtlas = hasShadowMap ? shadowMap.directionalShadowAtlas : Identifier<RGTexture>.Invalid;
        var directionalTransmittanceAtlas = hasShadowMap ? shadowMap.directionalTransmittanceAtlas : Identifier<RGTexture>.Invalid;
        var directionalTransmittanceDepthAtlas = hasShadowMap ? shadowMap.directionalTransmittanceDepthAtlas : Identifier<RGTexture>.Invalid;
        var directionalShadowViewsBufferSrv = hasShadowMap ? shadowMap.directionalShadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX;
        var cascadeCount = hasShadowMap ? shadowMap.cascadeCount : 0u;
        var coloredShadowCascadeCount = hasShadowMap ? shadowMap.coloredShadowCascadeCount : 0u;
        var coloredShadowAtlasTexelSize = hasShadowMap ? shadowMap.coloredShadowAtlasTexelSize : 0.0f;
        var maxShadowDistance = hasShadowMap ? shadowMap.maxShadowDistance : 0f;
        var shadowFadeRange = hasShadowMap ? shadowMap.shadowFadeRange : 0f;
        var cascadeSplits = hasShadowMap ? shadowMap.cascadeSplits : default;
        var cascadeBlends = hasShadowMap ? shadowMap.cascadeBlends : default;
        var dirPcssParams0 = hasShadowMap ? shadowMap.dirPcssParams0 : default;
        var dirPcssParams1 = hasShadowMap ? shadowMap.dirPcssParams1 : default;
        var pcssBlockerSampleCount = hasShadowMap ? shadowMap.pcssBlockerSampleCount : 0u;
        var pcssFilterSampleCount = hasShadowMap ? shadowMap.pcssFilterSampleCount : 0u;
        var pcssJitterFrameIndex = hasShadowMap ? shadowMap.pcssJitterFrameIndex : 0u;

        var risResolvedDiffuse = hasRis ? ris.resolvedDiffuse : Identifier<RGTexture>.Invalid;
        var risResolvedSpecular = hasRis ? ris.resolvedSpecular : Identifier<RGTexture>.Invalid;
        var ssaoTexture = hasSsao ? ssao.ssaoTexture : Identifier<RGTexture>.Invalid;
        var aoMultiBounce = hasSsao && ssao.multiBounce;
        var aoSpecularOcclusionStrength = hasSsao ? ssao.specularOcclusionStrength : 0.0f;
        var ssrTexture = hasSsr ? ssr.ssrTexture : Identifier<RGTexture>.Invalid;
        var ssrRoughnessFadeStart = hasSsr ? ssr.roughnessFadeStart : 0.45f;
        var ssrMaxRoughness = hasSsr ? ssr.maxRoughness : 0.65f;
        var ltcLutTexture = _lightingPipelineResource.ltcLutTexture.IsValid
            ? renderGraph.ImportTexture(_lightingPipelineResource.ltcLutTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource)
            : Identifier<RGTexture>.Invalid;

        ref readonly var gbuffer = ref gbufferData.gbuffer;
        var tileLightList = gbufferData.tileLightList;
        var tileShadingModelMaskBuffer = tile.tileShadingModelMaskBuffer;

        var litColorDesc = RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R16G16B16A16_Float,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource | TextureUsage.RenderTarget);

        var litColorTarget = renderGraph.CreateTexture(in litColorDesc, "HDRColorBuffer");
        renderGraph.AddDiscardRenderTargetPass(litColorTarget, "ClearHDRColorBuffer");

        using var builder = renderGraph.AddComputeRenderPass<DeferredLightingPassData>("DeferredLighting");

        builder.UseTexture(gbuffer.GBuffer0, AccessFlags.Read);
        builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
        builder.UseTexture(gbuffer.GBuffer2, AccessFlags.Read);
        builder.UseTexture(gbuffer.GBuffer3, AccessFlags.Read);
        builder.UseTexture(gbuffer.GBuffer4, AccessFlags.Read);
        builder.UseTexture(depthTexture, AccessFlags.Read);
        builder.UseBuffer(tileLightList, AccessFlags.Read);
        builder.UseBuffer(tileShadingModelMaskBuffer, AccessFlags.Read);
        builder.UseTexture(hzbContext.texture, AccessFlags.Read);
        builder.UseTexture(shadowAtlas, AccessFlags.Read);
        builder.UseTexture(evsmShadowAtlas, AccessFlags.Read);
        if (screenSpaceDirectionalShadow.IsValid)
        {
            builder.UseTexture(screenSpaceDirectionalShadow, AccessFlags.Read);
        }
        else
        {
            builder.UseTexture(directionalShadowAtlas, AccessFlags.Read);
            builder.UseTexture(directionalTransmittanceAtlas, AccessFlags.Read);
            builder.UseTexture(directionalTransmittanceDepthAtlas, AccessFlags.Read);
        }
        builder.UseTexture(risResolvedDiffuse, AccessFlags.Read);
        builder.UseTexture(risResolvedSpecular, AccessFlags.Read);
        builder.UseTexture(skyContext.skyboxTexture, AccessFlags.Read);
        builder.UseTexture(skyContext.iblLutTexture, AccessFlags.Read);
        builder.UseTexture(ltcLutTexture, AccessFlags.Read);
        builder.UseTexture(ssaoTexture, AccessFlags.Read);
        builder.UseTexture(ssrTexture, AccessFlags.Read);
        builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
        builder.UseTexture(litColorTarget, AccessFlags.Write);

        builder.SetPassData(new DeferredLightingPassData
        {
            gbuffer0 = gbuffer.GBuffer0,
            gbuffer1 = gbuffer.GBuffer1,
            gbuffer2 = gbuffer.GBuffer2,
            gbuffer3 = gbuffer.GBuffer3,
            gbuffer4 = gbuffer.GBuffer4,
            depthTexture = depthTexture,
            tileLightList = tileLightList,
            litColorTarget = litColorTarget,
            shadowAtlas = shadowAtlas,
            evsmShadowAtlas = evsmShadowAtlas,
            tileShadingModelMaskBuffer = tileShadingModelMaskBuffer,
            hzbContext = hzbContext,
            risResolvedDiffuse = risResolvedDiffuse,
            risResolvedSpecular = risResolvedSpecular,
            ltcLutTexture = ltcLutTexture,
            skyContext = skyContext,
            persistentViewStateBuffer = persistentViewStateBuffer,
            viewId = viewId,
            shadowViewsBufferSrv = shadowViewsBufferSrv,
            shadowIndicesBufferSrv = shadowIndicesBufferSrv,
            directionalShadowAtlas = directionalShadowAtlas,
            directionalTransmittanceAtlas = directionalTransmittanceAtlas,
            directionalTransmittanceDepthAtlas = directionalTransmittanceDepthAtlas,
            directionalShadowViewsBufferSrv = directionalShadowViewsBufferSrv,
            cascadeCount = cascadeCount,
            coloredShadowCascadeCount = coloredShadowCascadeCount,
            coloredShadowAtlasTexelSize = coloredShadowAtlasTexelSize,
            maxShadowDistance = maxShadowDistance,
            shadowFadeRange = shadowFadeRange,
            cascadeSplits = cascadeSplits,
            cascadeBlends = cascadeBlends,
            dirPcssParams0 = dirPcssParams0,
            dirPcssParams1 = dirPcssParams1,
            pcssBlockerSampleCount = pcssBlockerSampleCount,
            pcssFilterSampleCount = pcssFilterSampleCount,
            pcssJitterFrameIndex = pcssJitterFrameIndex,
            variantRegistry = _assetManager.ShaderVariants,
            screenSpaceDirectionalShadow = screenSpaceDirectionalShadow,
            ssaoTexture = ssaoTexture,
            aoMultiBounce = aoMultiBounce,
            aoSpecularOcclusionStrength = aoSpecularOcclusionStrength,
            ssrTexture = ssrTexture,
            ssrRoughnessFadeStart = ssrRoughnessFadeStart,
            ssrMaxRoughness = ssrMaxRoughness,

            enableContactShadows = contactShadowSettings.enabled.GetValueOrDefault(),
            contactShadowSteps = (uint)math.max(contactShadowSettings.steps.GetValueOrDefault(), 0),
            contactShadowDistance = contactShadowSettings.maxDistance.GetValueOrDefault(),
            contactShadowNearThickness = contactShadowSettings.nearThickness.GetValueOrDefault(),
            contactShadowNearThicknessDistance = contactShadowSettings.nearThicknessDistance.GetValueOrDefault(),
            contactShadowRelativeThickness = contactShadowSettings.relativeThickness.GetValueOrDefault(),
            contactShadowMaxThickness = contactShadowSettings.maxThickness.GetValueOrDefault(),
        });

        builder.SetRenderFunc<DeferredLightingPassData>(static (ref readonly passData, computeCtx) =>
        {
            var dispatchVariants = passData.variantRegistry.GetDispatchVariants(PassSemantic.DeferredLighting);
            if (dispatchVariants.Length == 0)
            {
                return;
            }

            var gb0Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer0, BindlessAccess.ShaderResource);
            var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
            var gb2Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer2, BindlessAccess.ShaderResource);
            var gb3Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer3, BindlessAccess.ShaderResource);
            var gb4Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer4, BindlessAccess.ShaderResource);
            var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
            var tileLightListSrv = computeCtx.GetActualBindlessIndex(passData.tileLightList, BindlessAccess.ShaderResource);
            var litColorUav = computeCtx.GetActualBindlessIndex(passData.litColorTarget, BindlessAccess.UnorderedAccess);
            var shadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.ShaderResource);
            var evsmShadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.evsmShadowAtlas, BindlessAccess.ShaderResource);
            var directionalShadowAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalShadowAtlas, BindlessAccess.ShaderResource);
            var directionalTransmittanceAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceAtlas, BindlessAccess.ShaderResource);
            var directionalTransmittanceDepthAtlasSrv = computeCtx.GetActualBindlessIndex(passData.directionalTransmittanceDepthAtlas, BindlessAccess.ShaderResource);
            var tileShadingModelMaskSrv = computeCtx.GetActualBindlessIndex(passData.tileShadingModelMaskBuffer, BindlessAccess.ShaderResource);
            var skyboxSrv = computeCtx.GetActualBindlessIndex(passData.skyContext.skyboxTexture, BindlessAccess.ShaderResource);
            var iblLutSrv = computeCtx.GetActualBindlessIndex(passData.skyContext.iblLutTexture, BindlessAccess.ShaderResource);
            var persistentViewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);
            var hzbSrv = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);
            var risDiffSrv = computeCtx.GetActualBindlessIndex(passData.risResolvedDiffuse, BindlessAccess.ShaderResource);
            var risSpecSrv = computeCtx.GetActualBindlessIndex(passData.risResolvedSpecular, BindlessAccess.ShaderResource);
            var tlasSrv = RHIUtility.INVALID_BINDLESS_INDEX;
            var ssDirShadowSrv = computeCtx.GetActualBindlessIndex(passData.screenSpaceDirectionalShadow, BindlessAccess.ShaderResource);
            var ltcLutSrv = computeCtx.GetActualBindlessIndex(passData.ltcLutTexture, BindlessAccess.ShaderResource);
            var ssaoSrv = computeCtx.GetActualBindlessIndex(passData.ssaoTexture, BindlessAccess.ShaderResource);
            var ssrSrv = computeCtx.GetActualBindlessIndex(passData.ssrTexture, BindlessAccess.ShaderResource);

            var screenWidth = (uint)computeCtx.ScreenSize.x;
            var screenHeight = (uint)computeCtx.ScreenSize.y;
            var tilesPerRow = (screenWidth + CLASSIFICATION_TILE_SIZE - 1u) / CLASSIFICATION_TILE_SIZE;
            var tilesY = (screenHeight + CLASSIFICATION_TILE_SIZE - 1u) / CLASSIFICATION_TILE_SIZE;
            var hzbUvFactor = (passData.hzbContext.size.x > 0 && passData.hzbContext.size.y > 0)
                ? new float2(screenWidth * 0.5f / passData.hzbContext.size.x, screenHeight * 0.5f / passData.hzbContext.size.y)
                : new float2(1.0f, 1.0f);

            var props = new DeferredLightingShaderProperties
            {
                gbuffer0Srv = gb0Srv,
                gbuffer1Srv = gb1Srv,
                gbuffer2Srv = gb2Srv,
                gbuffer3Srv = gb3Srv,
                depthTextureIndex = depthSrv,
                tileLightListBufferIndex = tileLightListSrv,
                tileShadingModelMaskBufferIndex = tileShadingModelMaskSrv,
                litColorUav = litColorUav,
                tilesPerRow = tilesPerRow,
                shadowAtlasSrv = shadowAtlasSrv,
                shadowViewsBufferSrv = passData.shadowViewsBufferSrv,
                shadowIndicesBufferSrv = passData.shadowIndicesBufferSrv,
                directionalShadowAtlasSrv = directionalShadowAtlasSrv,
                directionalShadowViewsBufferSrv = passData.directionalShadowViewsBufferSrv,
                cascadeCount = passData.cascadeCount,
                maxShadowDistance = passData.maxShadowDistance,
                shadowFadeRange = passData.shadowFadeRange,
                cascadeSplits = passData.cascadeSplits,
                cascadeBlends = passData.cascadeBlends,
                skyboxTextureSrv = skyboxSrv,
                iblLutTextureSrv = iblLutSrv,
                persistentViewStateBufferSrv = persistentViewStateSrv,
                viewId = passData.viewId,
                enableContactShadows = passData.enableContactShadows ? 1u : 0u,
                contactShadowSteps = passData.contactShadowSteps,
                contactShadowDistance = passData.contactShadowDistance,
                contactShadowNearThickness = passData.contactShadowNearThickness,
                contactShadowNearThicknessDistance = passData.contactShadowNearThicknessDistance,
                contactShadowRelativeThickness = passData.contactShadowRelativeThickness,
                contactShadowMaxThickness = passData.contactShadowMaxThickness,
                directionalTransmittanceAtlasSrv = directionalTransmittanceAtlasSrv,
                coloredShadowCascadeCount = passData.coloredShadowCascadeCount,
                coloredShadowAtlasTexelSize = passData.coloredShadowAtlasTexelSize,
                directionalTransmittanceDepthAtlasSrv = directionalTransmittanceDepthAtlasSrv,
                skyboxMipCount = passData.skyContext.skyboxMipCount,
                skyboxTintAndIntensity = passData.skyContext.skyTintAndIntensity,
                skyboxRotationSinCos = passData.skyContext.skyRotationSinCos,
                hzbTextureSrv = hzbSrv,
                hzbMipCount = passData.hzbContext.mipCount,
                hzbUvFactor = hzbUvFactor,
                hzbBaseSize = passData.hzbContext.size,
                tlasIndex = tlasSrv,
                risResolvedDiffuseSrv = risDiffSrv,
                risResolvedSpecularSrv = risSpecSrv,
                screenSpaceDirectionalShadowSrv = ssDirShadowSrv,
                gbuffer4Srv = gb4Srv,
                ltcLutTextureSrv = ltcLutSrv,
                evsmShadowAtlasSrv = evsmShadowAtlasSrv,
                ssaoTextureSrv = ssaoSrv,
                aoMultiBounce = passData.aoMultiBounce ? 1u : 0u,
                aoSpecularOcclusionStrength = passData.aoSpecularOcclusionStrength,
                ssrTextureSrv = ssrSrv,
                ssrRoughnessFadeStart = passData.ssrRoughnessFadeStart,
                ssrMaxRoughness = passData.ssrMaxRoughness,
                dirPcssParams0 = passData.dirPcssParams0,
                dirPcssParams1 = passData.dirPcssParams1,
                pcssBlockerSampleCount = passData.pcssBlockerSampleCount,
                pcssFilterSampleCount = passData.pcssFilterSampleCount,
                pcssJitterFrameIndex = passData.pcssJitterFrameIndex
            };
            computeCtx.SetPassProperties(in props);

            for (var i = 0; i < dispatchVariants.Length; i++)
            {
                ref readonly var variant = ref dispatchVariants[i];

                if (!passData.variantRegistry.IsBytecodeReady(variant.DenseIndex) ||
                    !computeCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.DeferredLighting))
                {
                    continue;
                }

                computeCtx.DispatchCompute(tilesPerRow, tilesY, 1);
            }
        });

        return litColorTarget;
    }

    private struct RisLightSamplingPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer0;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> gbuffer4;
        public Identifier<RGBuffer> tileLightList;
        public Identifier<RGBuffer> visibleLightHashHistory;
        public Identifier<RGTexture> stbnTexture;
        public Identifier<RGTexture> risLightSamples;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public Handle<ComputeShader> shader;
        public uint frameIndex;
        public uint viewId;
    }

    private struct RisBuildVisibleLightHashPassData
    {
        public Identifier<RGTexture> risLightSamples;
        public Identifier<RGTexture> risShadowMask;
        public Identifier<RGBuffer> visibleLightHashUav;
        public Handle<ComputeShader> shader;
    }

    private struct RisFilterVisibleLightHashPassData
    {
        public Identifier<RGBuffer> rawVisibleLightHash;
        public Identifier<RGBuffer> filteredVisibleLightHash;
        public Handle<ComputeShader> shader;
        public uint tilesPerRow;
        public uint tilesPerColumn;
    }

    private struct RisScreenContactShadowPassData
    {
        public Identifier<RGTexture> depthTexture;
        public HzbContext hzbContext;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> risLightSamples;
        public Identifier<RGTexture> stbnTexture;
        public Identifier<RGTexture> risShadowMask;
        public Identifier<RGBuffer> unresolvedRaysBuffer;
        public Identifier<RGBuffer> counterBuffer;
        public Handle<ComputeShader> shader;
        public uint viewId;
        public uint frameIndex;
        public bool enableContactShadows;
        public uint contactShadowSteps;
        public float contactShadowDistance;
        public float contactShadowNearThickness;
        public float contactShadowNearThicknessDistance;
        public float contactShadowRelativeThickness;
        public float contactShadowMaxThickness;
    }

    private struct PrepareRisRayTraceIndirectArgsPassData
    {
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Handle<ComputeShader> shader;
    }

    private struct RisRayTracePassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> risLightSamples;
        public Identifier<RGTexture> stbnTexture;
        public Identifier<RGTexture> risShadowMask;
        public Identifier<RGBuffer> unresolvedRaysBuffer;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public Handle<ComputeShader> shader;
        public RTSceneResources rtScene;
        public RayTracingManager rayTracingManager;
        public uint viewId;
        public uint frameIndex;
        public float rayBias;
        public float distanceRayBias;
        public float directionalShadowRayLength;
    }

    private struct RisResolveShadingPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer0;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> gbuffer2;
        public Identifier<RGTexture> gbuffer3;
        public Identifier<RGTexture> gbuffer4;
        public Identifier<RGBuffer> tileShadingModelMaskBuffer;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public Identifier<RGTexture> risLightSamples;
        public Identifier<RGTexture> risShadowMask;
        public Identifier<RGTexture> risResolvedDiffuse;
        public Identifier<RGTexture> risResolvedSpecular;
        public ShaderVariantRegistry variantRegistry;
        public uint viewId;
    }

    private struct RisDenoiserTemporalPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> motionVectors;
        public Identifier<RGTexture> currentDiffuse;
        public Identifier<RGTexture> currentSpecular;
        public Identifier<RGTexture> historyDiffuse;
        public Identifier<RGTexture> historySpecular;
        public Identifier<RGTexture> historyMoments;
        public Identifier<RGTexture> outputDiffuse;
        public Identifier<RGTexture> outputSpecular;
        public Identifier<RGTexture> outputMoments;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public Handle<ComputeShader> shader;
        public uint historyValid;
        public uint viewId;
        public uint frameIndex;
        public bool enableContactShadows;
        public uint contactShadowSteps;
        public float contactShadowDistance;
        public float contactShadowNearThickness;
        public float contactShadowNearThicknessDistance;
        public float contactShadowRelativeThickness;
        public float contactShadowMaxThickness;
    }

    private struct RisDenoiserSpatialPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> inputDiffuse;
        public Identifier<RGTexture> inputSpecular;
        public Identifier<RGTexture> inputMoments;
        public Identifier<RGTexture> outputDiffuse;
        public Identifier<RGTexture> outputSpecular;
        public Handle<ComputeShader> shader;
        public uint frameIndex;
    }

    private void AddRisPasses(RenderGraph rg, RisViewResource risResource, Identifier<RGTexture> depthTexture, HzbContext hzbContext,
        in RTSceneResources rtScene, Identifier<RGBuffer> persistentViewStateBuffer, uint2 renderSize, uint frameIndex, uint viewId, in RayTracingSettings rtSettings,
        in ContactShadowSettings contactShadowSettings)
    {
        ref readonly var gbufferData = ref rg.Blackboard.Get<GBufferPassData>();
        ref readonly var tile = ref rg.Blackboard.Get<TileClassificationData>();
        ref readonly var gbuffer = ref gbufferData.gbuffer;

        var tileLightList = gbufferData.tileLightList;
        var tileShadingModelMaskBuffer = tile.tileShadingModelMaskBuffer;

        var tilesX = (renderSize.x + 15u) / 16u;
        var tilesY = (renderSize.y + 15u) / 16u;

        // RisLightSampling (Generates 1 winner light and weight W per pixel)

        var stbnTexture = rg.ImportTexture(_lightingPipelineResource.stbnTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource);
        var visibleLightHashHistory = Identifier<RGBuffer>.Invalid;
        if (risResource.HasHistory && risResource.VisibleLightHashHistory.IsValid)
        {
            visibleLightHashHistory = rg.ImportBuffer(risResource.VisibleLightHashHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        }

        Identifier<RGTexture> risLightSamples;
        using (var builder = rg.AddComputeRenderPass<RisLightSamplingPassData>("RisLightSampling"))
        {
            var samplesDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R32G32_UInt, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
            risLightSamples = builder.CreateTexture(in samplesDesc, "RisLightSamples");

            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer0, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer4, AccessFlags.Read);
            builder.UseBuffer(tileLightList, AccessFlags.Read);
            builder.UseBuffer(visibleLightHashHistory, AccessFlags.Read);
            builder.UseTexture(stbnTexture, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(risLightSamples, AccessFlags.Write);

            builder.SetPassData(new RisLightSamplingPassData
            {
                depthTexture = depthTexture,
                gbuffer0 = gbuffer.GBuffer0,
                gbuffer1 = gbuffer.GBuffer1,
                gbuffer4 = gbuffer.GBuffer4,
                tileLightList = tileLightList,
                visibleLightHashHistory = visibleLightHashHistory,
                stbnTexture = stbnTexture,
                risLightSamples = risLightSamples,
                persistentViewStateBuffer = persistentViewStateBuffer,
                shader = _lightingPipelineResource.risLightSamplingShader,
                frameIndex = frameIndex,
                viewId = viewId
            });

            builder.SetRenderFunc<RisLightSamplingPassData>(static (ref readonly passData, computeCtx) =>
            {
                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
                var gb0Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer0, BindlessAccess.ShaderResource);
                var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
                var gb4Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer4, BindlessAccess.ShaderResource);
                var tileLightListSrv = computeCtx.GetActualBindlessIndex(passData.tileLightList, BindlessAccess.ShaderResource);
                var historyHashSrv = computeCtx.GetActualBindlessIndex(passData.visibleLightHashHistory, BindlessAccess.ShaderResource);
                var stbnSrv = computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource);
                var persistentViewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);
                var samplesUav = computeCtx.GetActualBindlessIndex(passData.risLightSamples, BindlessAccess.UnorderedAccess);
                var screenWidth = (uint)computeCtx.ScreenSize.x;
                var screenHeight = (uint)computeCtx.ScreenSize.y;
                var tilesPerRow = (screenWidth + 15u) / 16u;
                var tilesY = (screenHeight + 15u) / 16u;

                var props = new InternalRisLightSamplingShaderProperties
                {
                    depthTextureIndex = depthSrv,
                    gbuffer0Index = gb0Srv,
                    gbuffer1Index = gb1Srv,
                    gbuffer4Index = gb4Srv,
                    tileLightListBufferIndex = tileLightListSrv,
                    visibleLightHashHistoryBufferIndex = historyHashSrv,
                    stbnTextureIndex = stbnSrv,
                    risLightSamplesUav = samplesUav,
                    tilesPerRow = tilesPerRow,
                    frameIndex = passData.frameIndex,
                    persistentViewStateBufferSrv = persistentViewStateSrv,
                    viewId = passData.viewId
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(tilesPerRow, tilesY, 1);
            });
        }

        // RisScreenContactShadow (Evaluates screen contact shadow & compacts unresolved rays)
        var maxPixels = renderSize.x * renderSize.y;
        var risShadowMask = rg.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8_UNorm, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource), "RisShadowMask");
        var unresolvedRaysBuffer = rg.CreateBuffer(new BufferDesc
        {
            Size = maxPixels * 4u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, "RisUnresolvedRays");
        var counterBuffer = rg.CreateBuffer(new BufferDesc
        {
            Size = 4u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, "RisRayCounter");
        Identifier<RGBuffer> indirectArgsBuffer;

        rg.AddClearBufferPass(counterBuffer, _meshPipelineResource.clearBufferShader, 4, passName: "ClearRisRayCounter");

        using (var builder = rg.AddComputeRenderPass<RisScreenContactShadowPassData>("RisScreenContactShadow"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(hzbContext.texture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(risLightSamples, AccessFlags.Read);
            builder.UseTexture(stbnTexture, AccessFlags.Read);
            builder.UseTexture(risShadowMask, AccessFlags.Write);
            builder.UseBuffer(unresolvedRaysBuffer, AccessFlags.Write);
            builder.UseBuffer(counterBuffer, AccessFlags.ReadWrite);

            builder.SetPassData(new RisScreenContactShadowPassData
            {
                depthTexture = depthTexture,
                hzbContext = hzbContext,
                gbuffer1 = gbuffer.GBuffer1,
                risLightSamples = risLightSamples,
                stbnTexture = stbnTexture,
                risShadowMask = risShadowMask,
                unresolvedRaysBuffer = unresolvedRaysBuffer,
                counterBuffer = counterBuffer,
                shader = _lightingPipelineResource.risScreenContactShadowShader,
                viewId = viewId,
                frameIndex = frameIndex,
                enableContactShadows = contactShadowSettings.enabled.GetValueOrDefault(),
                contactShadowSteps = (uint)math.max(contactShadowSettings.steps.GetValueOrDefault(), 0),
                contactShadowDistance = contactShadowSettings.maxDistance.GetValueOrDefault(),
                contactShadowNearThickness = contactShadowSettings.nearThickness.GetValueOrDefault(),
                contactShadowNearThicknessDistance = contactShadowSettings.nearThicknessDistance.GetValueOrDefault(),
                contactShadowRelativeThickness = contactShadowSettings.relativeThickness.GetValueOrDefault(),
                contactShadowMaxThickness = contactShadowSettings.maxThickness.GetValueOrDefault()
            });

            builder.SetRenderFunc<RisScreenContactShadowPassData>(static (ref readonly passData, computeCtx) =>
            {
                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
                var hzbSrv = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);
                var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
                var samplesSrv = computeCtx.GetActualBindlessIndex(passData.risLightSamples, BindlessAccess.ShaderResource);
                var stbnSrv = computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource);
                var shadowUav = computeCtx.GetActualBindlessIndex(passData.risShadowMask, BindlessAccess.UnorderedAccess);
                var raysUav = computeCtx.GetActualBindlessIndex(passData.unresolvedRaysBuffer, BindlessAccess.UnorderedAccess);
                var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess);

                var screenWidth = (uint)computeCtx.ScreenSize.x;
                var screenHeight = (uint)computeCtx.ScreenSize.y;
                var hzbUvFactor = (passData.hzbContext.size.x > 0 && passData.hzbContext.size.y > 0)
                    ? new float2(screenWidth * 0.5f / passData.hzbContext.size.x, screenHeight * 0.5f / passData.hzbContext.size.y)
                    : new float2(1.0f, 1.0f);

                var props = new InternalRisScreenContactShadowShaderProperties
                {
                    depthTextureIndex = depthSrv,
                    hzbTextureIndex = hzbSrv,
                    gbuffer1Index = gb1Srv,
                    risLightSamplesIndex = samplesSrv,
                    stbnTextureIndex = stbnSrv,
                    risShadowMaskUav = shadowUav,
                    unresolvedRaysBufferUav = raysUav,
                    counterBufferUav = counterUav,
                    hzbMipCount = passData.hzbContext.mipCount,
                    hzbBaseSize = passData.hzbContext.size,
                    hzbUvFactor = hzbUvFactor,
                    viewId = passData.viewId,
                    frameIndex = passData.frameIndex,
                    enableContactShadows = passData.enableContactShadows ? 1u : 0u,
                    contactShadowSteps = passData.contactShadowSteps,
                    contactShadowDistance = passData.contactShadowDistance,
                    contactShadowNearThickness = passData.contactShadowNearThickness,
                    contactShadowNearThicknessDistance = passData.contactShadowNearThicknessDistance,
                    contactShadowRelativeThickness = passData.contactShadowRelativeThickness,
                    contactShadowMaxThickness = passData.contactShadowMaxThickness
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((screenWidth + 7u) / 8u, (screenHeight + 7u) / 8u, 1);
            });
        }

        // PrepareRisRayTraceIndirectArgs (Computes 1D thread group dispatch size from ray count)
        using (var builder = rg.AddComputeRenderPass<PrepareRisRayTraceIndirectArgsPassData>("PrepareRisRayTraceIndirectArgs"))
        {
            var indirectDesc = new BufferDesc
            {
                Size = 12u,
                Stride = 4,
                Usage = BufferUsage.IndirectArgument | BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            };

            indirectArgsBuffer = builder.CreateBuffer(in indirectDesc, "RisRayTraceIndirectArgs");

            builder.UseBuffer(counterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgsBuffer, AccessFlags.Write);

            builder.SetPassData(new PrepareRisRayTraceIndirectArgsPassData
            {
                counterBuffer = counterBuffer,
                indirectArgsBuffer = indirectArgsBuffer,
                shader = _lightingPipelineResource.prepareRisRayTraceIndirectArgsShader
            });

            builder.SetRenderFunc<PrepareRisRayTraceIndirectArgsPassData>(static (ref readonly passData, computeCtx) =>
            {
                var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess);
                var indirectUav = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess);

                var props = new InternalPrepareRisRayTraceIndirectArgsShaderProperties
                {
                    counterBufferUav = counterUav,
                    indirectArgsBufferUav = indirectUav
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(1, 1, 1);
            });
        }

        // RisRayTrace (1D Indirect DXR 1.1 shadow ray query with 100% active lane occupancy)
        using (var builder = rg.AddComputeRenderPass<RisRayTracePassData>("RisRayTrace"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(risLightSamples, AccessFlags.Read);
            builder.UseTexture(stbnTexture, AccessFlags.Read);
            builder.UseBuffer(unresolvedRaysBuffer, AccessFlags.Read);
            builder.UseBuffer(counterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgsBuffer, AccessFlags.Read);
            _rayTracingManager.DeclareSceneReads(builder, in rtScene);
            builder.UseTexture(risShadowMask, AccessFlags.ReadWrite);

            builder.SetPassData(new RisRayTracePassData
            {
                depthTexture = depthTexture,
                gbuffer1 = gbuffer.GBuffer1,
                risLightSamples = risLightSamples,
                stbnTexture = stbnTexture,
                risShadowMask = risShadowMask,
                unresolvedRaysBuffer = unresolvedRaysBuffer,
                counterBuffer = counterBuffer,
                indirectArgsBuffer = indirectArgsBuffer,
                commandSignature = _dispatchCommandSignature,
                shader = _lightingPipelineResource.risRayTraceShader,
                rtScene = rtScene,
                rayTracingManager = _rayTracingManager,
                viewId = viewId,
                frameIndex = frameIndex,
                rayBias = rtSettings.rayBias.GetValueOrDefault(0.001f),
                distanceRayBias = rtSettings.distanceRayBias.GetValueOrDefault(0.01f),
                directionalShadowRayLength = rtSettings.directionalShadowRayLength.GetValueOrDefault(100.0f)
            });

            builder.SetRenderFunc<RisRayTracePassData>(static (ref readonly passData, computeCtx) =>
            {
                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
                var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
                var samplesSrv = computeCtx.GetActualBindlessIndex(passData.risLightSamples, BindlessAccess.ShaderResource);
                var stbnSrv = computeCtx.GetActualBindlessIndex(passData.stbnTexture, BindlessAccess.ShaderResource);
                var shadowUav = computeCtx.GetActualBindlessIndex(passData.risShadowMask, BindlessAccess.UnorderedAccess);
                var raysSrv = computeCtx.GetActualBindlessIndex(passData.unresolvedRaysBuffer, BindlessAccess.ShaderResource);
                var counterSrv = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource);
                var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
                var rtParams = passData.rayTracingManager.GetSceneParams(computeCtx, in passData.rtScene);

                var props = new InternalRisRayTraceShaderProperties
                {
                    depthTextureIndex = depthSrv,
                    gbuffer1Index = gb1Srv,
                    risLightSamplesIndex = samplesSrv,
                    stbnTextureIndex = stbnSrv,
                    risShadowMaskUav = shadowUav,
                    unresolvedRaysBufferSrv = raysSrv,
                    counterBufferSrv = counterSrv,
                    hwTlasSrv = rtParams.hwTlasSrv,
                    swTopBvhSrv = rtParams.swTopBvhSrv,
                    swBottomBvhsSrv = rtParams.swBottomBvhsSrv,
                    swBottomBvhLeavesSrv = rtParams.swBottomBvhLeavesSrv,
                    swInstanceInfosSrv = rtParams.swInstanceInfosSrv,
                    swTraceStackUav = rtParams.swTraceStackUav,
                    swMaxRayCount = rtParams.swMaxRayCount,
                    rtInstanceMetaSrv = rtParams.rtInstanceMetaSrv,
                    rtAlphaMaskBufferSrv = rtParams.rtAlphaMaskBufferSrv,
                    hasNonOpaqueInstances = rtParams.hasNonOpaqueInstances,
                    viewId = passData.viewId,
                    frameIndex = passData.frameIndex,
                    rayBias = passData.rayBias,
                    distanceRayBias = passData.distanceRayBias,
                    directionalShadowRayLength = passData.directionalShadowRayLength
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, 0);
            });
        }

        // RisBuildVisibleLightHash (Constructs per-tile 128-bit Bloom filter of visible lights)
        var hashBufferSize = tilesX * tilesY * 16u;
        var rawHashDesc = new BufferDesc
        {
            Size = hashBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var filteredHashDesc = new BufferDesc
        {
            Size = hashBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };

        Identifier<RGBuffer> rawVisibleLightHash;
        using (var builder = rg.AddComputeRenderPass<RisBuildVisibleLightHashPassData>("RisBuildVisibleLightHash"))
        {
            rawVisibleLightHash = builder.CreateBuffer(in rawHashDesc, "RisVisibleLightHashRaw");
            builder.UseTexture(risLightSamples, AccessFlags.Read);
            builder.UseTexture(risShadowMask, AccessFlags.Read);
            builder.UseBuffer(rawVisibleLightHash, AccessFlags.Write);

            builder.SetPassData(new RisBuildVisibleLightHashPassData
            {
                risLightSamples = risLightSamples,
                risShadowMask = risShadowMask,
                visibleLightHashUav = rawVisibleLightHash,
                shader = _lightingPipelineResource.risBuildVisibleLightHashShader
            });

            builder.SetRenderFunc<RisBuildVisibleLightHashPassData>(static (ref readonly passData, computeCtx) =>
            {
                var samplesSrv = computeCtx.GetActualBindlessIndex(passData.risLightSamples, BindlessAccess.ShaderResource);
                var shadowSrv = computeCtx.GetActualBindlessIndex(passData.risShadowMask, BindlessAccess.ShaderResource);
                var hashUav = computeCtx.GetActualBindlessIndex(passData.visibleLightHashUav, BindlessAccess.UnorderedAccess);
                var tilesPerRow = ((uint)computeCtx.ScreenSize.x + 15u) / 16u;
                var tilesY = ((uint)computeCtx.ScreenSize.y + 15u) / 16u;

                var props = new InternalRisBuildVisibleLightHashShaderProperties
                {
                    risLightSamplesIndex = samplesSrv,
                    risShadowMaskIndex = shadowSrv,
                    visibleLightHashUav = hashUav,
                    tilesPerRow = tilesPerRow
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(tilesPerRow, tilesY, 1);
            });
        }

        // RisFilterVisibleLightHash (Dilates 128-bit Bloom filter cross-tile to preserve penumbra boundaries under motion)
        Identifier<RGBuffer> filteredVisibleLightHash;
        using (var builder = rg.AddComputeRenderPass<RisFilterVisibleLightHashPassData>("RisFilterVisibleLightHash"))
        {
            filteredVisibleLightHash = builder.CreateBuffer(in filteredHashDesc, "RisVisibleLightHashFiltered");
            builder.UseBuffer(rawVisibleLightHash, AccessFlags.Read);
            builder.UseBuffer(filteredVisibleLightHash, AccessFlags.Write);

            builder.SetPassData(new RisFilterVisibleLightHashPassData
            {
                rawVisibleLightHash = rawVisibleLightHash,
                filteredVisibleLightHash = filteredVisibleLightHash,
                shader = _lightingPipelineResource.risFilterVisibleLightHashShader,
                tilesPerRow = tilesX,
                tilesPerColumn = tilesY
            });

            builder.SetRenderFunc<RisFilterVisibleLightHashPassData>(static (ref readonly passData, computeCtx) =>
            {
                var rawSrv = computeCtx.GetActualBindlessIndex(passData.rawVisibleLightHash, BindlessAccess.ShaderResource);
                var filteredUav = computeCtx.GetActualBindlessIndex(passData.filteredVisibleLightHash, BindlessAccess.UnorderedAccess);

                var props = new InternalRisFilterVisibleLightHashShaderProperties
                {
                    rawVisibleLightHashBufferIndex = rawSrv,
                    filteredVisibleLightHashUav = filteredUav,
                    tilesPerRow = passData.tilesPerRow,
                    tilesPerColumn = passData.tilesPerColumn
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.tilesPerRow + 7u) / 8u, (passData.tilesPerColumn + 7u) / 8u, 1);
            });

            if (risResource.VisibleLightHashHistory.IsValid)
            {
                builder.QueueBufferExtraction(filteredVisibleLightHash, risResource.VisibleLightHashHistory);
            }
        }

        // RisResolveShading (Evaluates diffuse irradiance & specular radiance)

        Identifier<RGTexture> resolvedDiffuse;
        Identifier<RGTexture> resolvedSpecular;

        using (var builder = rg.AddComputeRenderPass<RisResolveShadingPassData>("RisResolveShading"))
        {
            var diffuseDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
            var specularDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
            resolvedDiffuse = builder.CreateTexture(in diffuseDesc, "RisResolvedDiffuse");
            resolvedSpecular = builder.CreateTexture(in specularDesc, "RisResolvedSpecular");

            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer0, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer2, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer3, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer4, AccessFlags.Read);
            builder.UseBuffer(tileShadingModelMaskBuffer, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(risLightSamples, AccessFlags.Read);
            builder.UseTexture(risShadowMask, AccessFlags.Read);
            builder.UseTexture(resolvedDiffuse, AccessFlags.Write);
            builder.UseTexture(resolvedSpecular, AccessFlags.Write);

            builder.SetPassData(new RisResolveShadingPassData
            {
                depthTexture = depthTexture,
                gbuffer0 = gbuffer.GBuffer0,
                gbuffer1 = gbuffer.GBuffer1,
                gbuffer2 = gbuffer.GBuffer2,
                gbuffer3 = gbuffer.GBuffer3,
                gbuffer4 = gbuffer.GBuffer4,
                tileShadingModelMaskBuffer = tileShadingModelMaskBuffer,
                persistentViewStateBuffer = persistentViewStateBuffer,
                risLightSamples = risLightSamples,
                risShadowMask = risShadowMask,
                risResolvedDiffuse = resolvedDiffuse,
                risResolvedSpecular = resolvedSpecular,
                variantRegistry = _assetManager.ShaderVariants,
                viewId = viewId
            });

            builder.SetRenderFunc<RisResolveShadingPassData>(static (ref readonly passData, computeCtx) =>
            {
                var dispatchVariants = passData.variantRegistry.GetDispatchVariants(PassSemantic.RisResolveShading);
                if (dispatchVariants.Length == 0)
                {
                    return;
                }

                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
                var gb0Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer0, BindlessAccess.ShaderResource);
                var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
                var gb2Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer2, BindlessAccess.ShaderResource);
                var gb3Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer3, BindlessAccess.ShaderResource);
                var gb4Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer4, BindlessAccess.ShaderResource);
                var maskBufferSrv = computeCtx.GetActualBindlessIndex(passData.tileShadingModelMaskBuffer, BindlessAccess.ShaderResource);
                var persistentViewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);
                var samplesSrv = computeCtx.GetActualBindlessIndex(passData.risLightSamples, BindlessAccess.ShaderResource);
                var shadowSrv = computeCtx.GetActualBindlessIndex(passData.risShadowMask, BindlessAccess.ShaderResource);
                var diffUav = computeCtx.GetActualBindlessIndex(passData.risResolvedDiffuse, BindlessAccess.UnorderedAccess);
                var specUav = computeCtx.GetActualBindlessIndex(passData.risResolvedSpecular, BindlessAccess.UnorderedAccess);

                var tilesPerRow = ((uint)computeCtx.ScreenSize.x + 15u) / 16u;
                var tilesY = ((uint)computeCtx.ScreenSize.y + 15u) / 16u;

                var props = new RisResolveShadingShaderProperties
                {
                    depthTextureIndex = depthSrv,
                    gbuffer0Srv = gb0Srv,
                    gbuffer1Srv = gb1Srv,
                    gbuffer2Srv = gb2Srv,
                    gbuffer3Srv = gb3Srv,
                    gbuffer4Srv = gb4Srv,
                    risLightSamplesIndex = samplesSrv,
                    risShadowMaskIndex = shadowSrv,
                    tileShadingModelMaskBufferIndex = maskBufferSrv,
                    risResolvedDiffuseUav = diffUav,
                    risResolvedSpecularUav = specUav,
                    tilesPerRow = tilesPerRow,
                    iblLutTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    persistentViewStateBufferSrv = persistentViewStateSrv,
                    viewId = passData.viewId,
                    skyboxTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    skyboxMipCount = 0,
                    skyboxTintAndIntensity = default,
                    skyboxRotationSinCos = default,
                    _pad1 = 0,
                    _pad2 = 0
                };
                computeCtx.SetPassProperties(in props);

                for (var i = 0; i < dispatchVariants.Length; i++)
                {
                    ref readonly var variant = ref dispatchVariants[i];

                    if (!passData.variantRegistry.IsBytecodeReady(variant.DenseIndex) ||
                        !computeCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.RisResolveShading))
                    {
                        continue;
                    }

                    computeCtx.DispatchCompute(tilesPerRow, tilesY, 1);
                }
            });
        }

        // RisDenoiserTemporal (Reprojection, variance clamping, EMA accumulation)
        var historyDiffuse = rg.ImportTexture(risResource.DiffuseHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var historySpecular = rg.ImportTexture(risResource.SpecularHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var historyMoments = rg.ImportTexture(risResource.MomentsHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);

        Identifier<RGTexture> temporalDiffuse;
        Identifier<RGTexture> temporalSpecular;
        Identifier<RGTexture> temporalMoments;

        using (var builder = rg.AddComputeRenderPass<RisDenoiserTemporalPassData>("RisDenoiserTemporal"))
        {
            temporalDiffuse = builder.CreateTexture(historyDiffuse, "RisTemporalDiffuse");
            temporalSpecular = builder.CreateTexture(historySpecular, "RisTemporalSpecular");
            temporalMoments = builder.CreateTexture(historyMoments, "RisTemporalMoments");

            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(gbuffer.MotionVectors, AccessFlags.Read);
            builder.UseTexture(resolvedDiffuse, AccessFlags.Read);
            builder.UseTexture(resolvedSpecular, AccessFlags.Read);
            builder.UseTexture(historyDiffuse, AccessFlags.Read);
            builder.UseTexture(historySpecular, AccessFlags.Read);
            builder.UseTexture(historyMoments, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(temporalDiffuse, AccessFlags.Write);
            builder.UseTexture(temporalSpecular, AccessFlags.Write);
            builder.UseTexture(temporalMoments, AccessFlags.Write);

            builder.QueueTextureExtraction(temporalDiffuse, risResource.DiffuseHistory);
            builder.QueueTextureExtraction(temporalSpecular, risResource.SpecularHistory);
            builder.QueueTextureExtraction(temporalMoments, risResource.MomentsHistory);

            builder.SetPassData(new RisDenoiserTemporalPassData
            {
                depthTexture = depthTexture,
                gbuffer1 = gbuffer.GBuffer1,
                motionVectors = gbuffer.MotionVectors,
                currentDiffuse = resolvedDiffuse,
                currentSpecular = resolvedSpecular,
                historyDiffuse = historyDiffuse,
                historySpecular = historySpecular,
                historyMoments = historyMoments,
                outputDiffuse = temporalDiffuse,
                outputSpecular = temporalSpecular,
                outputMoments = temporalMoments,
                persistentViewStateBuffer = persistentViewStateBuffer,
                shader = _lightingPipelineResource.risDenoiserTemporalShader,
                historyValid = risResource.HasHistory ? 1u : 0u,
                viewId = viewId,
                frameIndex = frameIndex,
                enableContactShadows = contactShadowSettings.enabled.GetValueOrDefault(),
                contactShadowSteps = (uint)math.max(contactShadowSettings.steps.GetValueOrDefault(), 0),
                contactShadowDistance = contactShadowSettings.maxDistance.GetValueOrDefault(),
                contactShadowNearThickness = contactShadowSettings.nearThickness.GetValueOrDefault(),
                contactShadowNearThicknessDistance = contactShadowSettings.nearThicknessDistance.GetValueOrDefault(),
                contactShadowRelativeThickness = contactShadowSettings.relativeThickness.GetValueOrDefault(),
                contactShadowMaxThickness = contactShadowSettings.maxThickness.GetValueOrDefault()
            });

            builder.SetRenderFunc<RisDenoiserTemporalPassData>(static (ref readonly passData, computeCtx) =>
            {
                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
                var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
                var motionVecSrv = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.ShaderResource);
                var curDiffSrv = computeCtx.GetActualBindlessIndex(passData.currentDiffuse, BindlessAccess.ShaderResource);
                var curSpecSrv = computeCtx.GetActualBindlessIndex(passData.currentSpecular, BindlessAccess.ShaderResource);
                var histDiffSrv = computeCtx.GetActualBindlessIndex(passData.historyDiffuse, BindlessAccess.ShaderResource);
                var histSpecSrv = computeCtx.GetActualBindlessIndex(passData.historySpecular, BindlessAccess.ShaderResource);
                var histMomentsSrv = computeCtx.GetActualBindlessIndex(passData.historyMoments, BindlessAccess.ShaderResource);
                var persistentViewStateSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);
                var outDiffUav = computeCtx.GetActualBindlessIndex(passData.outputDiffuse, BindlessAccess.UnorderedAccess);
                var outSpecUav = computeCtx.GetActualBindlessIndex(passData.outputSpecular, BindlessAccess.UnorderedAccess);
                var outMomentsUav = computeCtx.GetActualBindlessIndex(passData.outputMoments, BindlessAccess.UnorderedAccess);

                var props = new InternalRisDenoiserTemporalShaderProperties
                {
                    depthTextureIndex = depthSrv,
                    gbuffer1Index = gb1Srv,
                    motionVectorTextureIndex = motionVecSrv,
                    currentDiffuseIndex = curDiffSrv,
                    currentSpecularIndex = curSpecSrv,
                    historyDiffuseIndex = histDiffSrv,
                    historySpecularIndex = histSpecSrv,
                    historyMomentsIndex = histMomentsSrv,
                    outputDiffuseUav = outDiffUav,
                    outputSpecularUav = outSpecUav,
                    outputMomentsUav = outMomentsUav,
                    historyValid = passData.historyValid,
                    persistentViewStateBufferSrv = persistentViewStateSrv,
                    viewId = passData.viewId,
                    frameIndex = passData.frameIndex
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 15u) / 16u, ((uint)computeCtx.ScreenSize.y + 15u) / 16u, 1);
            });
        }

        // RisDenoiserSpatial (Edge-preserving cross-bilateral filter)
        Identifier<RGTexture> filteredDiffuse;
        Identifier<RGTexture> filteredSpecular;

        using (var builder = rg.AddComputeRenderPass<RisDenoiserSpatialPassData>("RisDenoiserSpatial"))
        {
            filteredDiffuse = builder.CreateTexture(resolvedDiffuse, "RisFilteredDiffuse");
            filteredSpecular = builder.CreateTexture(resolvedSpecular, "RisFilteredSpecular");

            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(temporalDiffuse, AccessFlags.Read);
            builder.UseTexture(temporalSpecular, AccessFlags.Read);
            builder.UseTexture(temporalMoments, AccessFlags.Read);
            builder.UseTexture(filteredDiffuse, AccessFlags.Write);
            builder.UseTexture(filteredSpecular, AccessFlags.Write);

            builder.SetPassData(new RisDenoiserSpatialPassData
            {
                depthTexture = depthTexture,
                gbuffer1 = gbuffer.GBuffer1,
                inputDiffuse = temporalDiffuse,
                inputSpecular = temporalSpecular,
                inputMoments = temporalMoments,
                outputDiffuse = filteredDiffuse,
                outputSpecular = filteredSpecular,
                shader = _lightingPipelineResource.risDenoiserSpatialShader,
                frameIndex = frameIndex
            });

            builder.SetRenderFunc<RisDenoiserSpatialPassData>(static (ref readonly passData, computeCtx) =>
            {
                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);
                var gb1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource);
                var inDiffSrv = computeCtx.GetActualBindlessIndex(passData.inputDiffuse, BindlessAccess.ShaderResource);
                var inSpecSrv = computeCtx.GetActualBindlessIndex(passData.inputSpecular, BindlessAccess.ShaderResource);
                var inMomentsSrv = computeCtx.GetActualBindlessIndex(passData.inputMoments, BindlessAccess.ShaderResource);
                var outDiffUav = computeCtx.GetActualBindlessIndex(passData.outputDiffuse, BindlessAccess.UnorderedAccess);
                var outSpecUav = computeCtx.GetActualBindlessIndex(passData.outputSpecular, BindlessAccess.UnorderedAccess);

                var props = new InternalRisDenoiserSpatialShaderProperties
                {
                    depthTextureIndex = depthSrv,
                    gbuffer1Index = gb1Srv,
                    inputDiffuseIndex = inDiffSrv,
                    inputSpecularIndex = inSpecSrv,
                    inputMomentsIndex = inMomentsSrv,
                    outputDiffuseUav = outDiffUav,
                    outputSpecularUav = outSpecUav,
                    frameIndex = passData.frameIndex
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 15u) / 16u, ((uint)computeCtx.ScreenSize.y + 15u) / 16u, 1);
            });
        }

        var risData = new RisPassData
        {
            resolvedDiffuse = filteredDiffuse,
            resolvedSpecular = filteredSpecular
        };
        rg.Blackboard.Add(ref risData);
    }
}
