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
    private const uint GTAO_DEPTH_MIP_COUNT = 5u;

    private struct ScreenSpaceAoPrefilterDepthPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> linearDepthPyramid;
        public uint2 renderSize;
        public float effectRadius;
    }

    private struct VisibilityBitmaskGtaoPassData
    {
        public Handle<ComputeShader> shader;
        public Handle<GPUTexture> stbnTexture;
        public Identifier<RGTexture> linearDepthPyramid;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> outputRaw;
        public uint2 renderSize;
        public uint2 dispatchSize;
        public uint halfResolution;
        public uint sliceCount;
        public uint stepsPerSide;
        public uint frameIndex;
        public float radius;
        public float thickness;
        public float intensity;
    }

    private struct ScreenSpaceAoTemporalPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> linearDepthPyramid;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> motionVectors;
        public Identifier<RGTexture> rawAoTexture;
        public Identifier<RGTexture> historyAo;
        public Identifier<RGTexture> historyDepth;
        public Identifier<RGTexture> outputTemporal;
        public Identifier<RGTexture> outputDepth;
        public uint2 renderSize;
        public uint2 rawSize;
        public uint halfResolution;
        public uint historyValid;
        public uint frameIndex;
        public float temporalBlend;
    }

    private struct ScreenSpaceAoSpatialPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> linearDepthPyramid;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> temporalAoTexture;
        public Identifier<RGTexture> outputFinal;
        public uint2 renderSize;
    }

    private void AddScreenSpaceAoPasses(RenderGraph rg, GPUViewContext viewContext, GhostRenderPayload payload, uint viewId, Identifier<RGTexture> depthTexture, uint2 renderSize, uint frameIndex)
    {
        if (renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        var ssaoResource = viewContext.GetOrCreateResource<ScreenSpaceLightingViewResource, ScreenSpaceLightingViewResource.Desc>(new ScreenSpaceLightingViewResource.Desc
        {
            renderSize = renderSize
        });

        ref readonly var aoSettings = ref payload.GetViewVolumeData<ScreenSpaceAmbientOcclusionSettings>(viewId);
        var defaults = ScreenSpaceAmbientOcclusionSettings.Default;
        var enabled = aoSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);

        if (!enabled || !_lightingPipelineResource.screenSpaceAoPrefilterDepthShader.IsValid || !_lightingPipelineResource.visibilityBitmaskGtaoShader.IsValid || !_lightingPipelineResource.screenSpaceAoDenoiseShader.IsValid || !ssaoResource.SsaoHistory.IsValid || !ssaoResource.SsaoDepthHistory.IsValid)
        {
            ssaoResource.HasSsaoHistory = false;
            return;
        }

        ref readonly var gbufferData = ref rg.Blackboard.Get<GBufferPassData>();
        ref readonly var gbuffer = ref gbufferData.gbuffer;

        var halfRes = aoSettings.halfResolution.GetValueOrDefault(defaults.halfResolution!.Value);
        var intensity = math.clamp(aoSettings.intensity.GetValueOrDefault(defaults.intensity!.Value), 0.0f, 2.0f);
        var radius = math.clamp(aoSettings.radius.GetValueOrDefault(defaults.radius!.Value), 0.1f, 10.0f);
        var thickness = math.clamp(aoSettings.thickness.GetValueOrDefault(defaults.thickness!.Value), 0.05f, 2.0f);
        var sliceCount = (uint)math.clamp(aoSettings.sliceCount.GetValueOrDefault(defaults.sliceCount!.Value), 1, 6);
        var stepsPerSide = (uint)math.clamp(aoSettings.stepsPerSide.GetValueOrDefault(defaults.stepsPerSide!.Value), 2, 8);
        var multiBounce = aoSettings.multiBounce.GetValueOrDefault(defaults.multiBounce!.Value);
        var specOcclusionStrength = math.clamp(aoSettings.specularOcclusionStrength.GetValueOrDefault(defaults.specularOcclusionStrength!.Value), 0.0f, 1.0f);
        var temporalBlend = math.clamp(aoSettings.temporalBlend.GetValueOrDefault(defaults.temporalBlend!.Value), 0.0f, 0.95f);

        var pyramidDesc = RGTextureDesc.Absolute(renderSize.x, renderSize.y, TextureFormat.R16_Float, mipLevels: GTAO_DEPTH_MIP_COUNT, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var linearDepthPyramid = rg.CreateTexture(in pyramidDesc, "GTAO_LinearDepthPyramid");

        using (var builder = rg.AddComputeRenderPass<ScreenSpaceAoPrefilterDepthPassData>("GTAO_PrefilterDepth"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(linearDepthPyramid, AccessFlags.Write);

            builder.SetPassData(new ScreenSpaceAoPrefilterDepthPassData
            {
                shader = _lightingPipelineResource.screenSpaceAoPrefilterDepthShader,
                depthTexture = depthTexture,
                linearDepthPyramid = linearDepthPyramid,
                renderSize = renderSize,
                effectRadius = radius
            });

            builder.SetRenderFunc<ScreenSpaceAoPrefilterDepthPassData>(static (ref readonly passData, computeCtx) =>
            {
                Span<uint> mips = stackalloc uint[5] { 0u, 1u, 2u, 3u, 4u };
                Span<uint> dstUavs = stackalloc uint[5];
                computeCtx.GetActualBindlessIndices(passData.linearDepthPyramid, mips, dstUavs, BindlessAccess.UnorderedAccess);

                var mip1Size = new uint2(Math.Max(1u, passData.renderSize.x >> 1), Math.Max(1u, passData.renderSize.y >> 1));
                var mip2Size = new uint2(Math.Max(1u, mip1Size.x >> 1), Math.Max(1u, mip1Size.y >> 1));
                var mip3Size = new uint2(Math.Max(1u, mip2Size.x >> 1), Math.Max(1u, mip2Size.y >> 1));
                var mip4Size = new uint2(Math.Max(1u, mip3Size.x >> 1), Math.Max(1u, mip3Size.y >> 1));

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(new LightingScreenSpaceAOPrefilterDepthShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    dstUavMip0 = dstUavs[0],
                    dstUavMip1 = dstUavs[1],
                    dstUavMip2 = dstUavs[2],
                    dstUavMip3 = dstUavs[3],
                    dstUavMip4 = dstUavs[4],
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    mip1Size = mip1Size,
                    mip2Size = mip2Size,
                    mip3Size = mip3Size,
                    mip4Size = mip4Size,
                    effectRadius = passData.effectRadius
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 15u) / 16u, (passData.renderSize.y + 15u) / 16u, 1u);
            });
        }

        var dispatchWidth = halfRes ? Math.Max(1u, (renderSize.x + 1u) >> 1) : renderSize.x;
        var dispatchHeight = halfRes ? Math.Max(1u, (renderSize.y + 1u) >> 1) : renderSize.y;
        var dispatchSize = new uint2(dispatchWidth, dispatchHeight);

        var rawDesc = RGTextureDesc.Absolute(dispatchWidth, dispatchHeight, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var rawAo = rg.CreateTexture(in rawDesc, "GTAO_Raw");

        using (var builder = rg.AddComputeRenderPass<VisibilityBitmaskGtaoPassData>("VisibilityBitmaskGTAO"))
        {
            builder.UseTexture(linearDepthPyramid, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(rawAo, AccessFlags.Write);

            builder.SetPassData(new VisibilityBitmaskGtaoPassData
            {
                shader = _lightingPipelineResource.visibilityBitmaskGtaoShader,
                stbnTexture = _lightingPipelineResource.stbnTexture,
                linearDepthPyramid = linearDepthPyramid,
                gbuffer1 = gbuffer.GBuffer1,
                outputRaw = rawAo,
                renderSize = renderSize,
                dispatchSize = dispatchSize,
                halfResolution = halfRes ? 1u : 0u,
                sliceCount = sliceCount,
                stepsPerSide = stepsPerSide,
                frameIndex = frameIndex,
                radius = radius,
                thickness = thickness,
                intensity = intensity
            });

            builder.SetRenderFunc<VisibilityBitmaskGtaoPassData>(static (ref readonly passData, computeCtx) =>
            {
                var stbnSrv = computeCtx.ResourceDatabase.GetBindlessIndex(passData.stbnTexture.AsResource());

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(new LightingVisibilityBitmaskGTAOShaderProperties
                {
                    linearDepthPyramidSrv = computeCtx.GetActualBindlessIndex(passData.linearDepthPyramid, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    stbnTextureSrv = stbnSrv,
                    outputRawUav = computeCtx.GetActualBindlessIndex(passData.outputRaw, BindlessAccess.UnorderedAccess),
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    dispatchWidth = passData.dispatchSize.x,
                    dispatchHeight = passData.dispatchSize.y,
                    halfResolution = passData.halfResolution,
                    sliceCount = passData.sliceCount,
                    stepsPerSide = passData.stepsPerSide,
                    frameIndex = passData.frameIndex,
                    radius = passData.radius,
                    thickness = passData.thickness,
                    intensity = passData.intensity
                });

                computeCtx.DispatchCompute((passData.dispatchSize.x + 7u) / 8u, (passData.dispatchSize.y + 7u) / 8u, 1u);
            });
        }

        var historyAoTex = rg.ImportTexture(ssaoResource.SsaoHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var historyDepthTex = rg.ImportTexture(ssaoResource.SsaoDepthHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var temporalDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var depthHistDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R32_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var temporalAo = rg.CreateTexture(in temporalDesc, "GTAO_Temporal");
        var currentLinearDepth = rg.CreateTexture(in depthHistDesc, "GTAO_LinearDepth");

        using (var builder = rg.AddComputeRenderPass<ScreenSpaceAoTemporalPassData>("GTAO_TemporalAndUpsample"))
        {
            builder.UseTexture(linearDepthPyramid, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(gbuffer.MotionVectors, AccessFlags.Read);
            builder.UseTexture(rawAo, AccessFlags.Read);
            builder.UseTexture(historyAoTex, AccessFlags.Read);
            builder.UseTexture(historyDepthTex, AccessFlags.Read);
            builder.UseTexture(temporalAo, AccessFlags.Write);
            builder.UseTexture(currentLinearDepth, AccessFlags.Write);
            builder.QueueTextureExtraction(temporalAo, ssaoResource.SsaoHistory);
            builder.QueueTextureExtraction(currentLinearDepth, ssaoResource.SsaoDepthHistory);

            builder.SetPassData(new ScreenSpaceAoTemporalPassData
            {
                shader = _lightingPipelineResource.screenSpaceAoDenoiseShader,
                linearDepthPyramid = linearDepthPyramid,
                gbuffer1 = gbuffer.GBuffer1,
                motionVectors = gbuffer.MotionVectors,
                rawAoTexture = rawAo,
                historyAo = historyAoTex,
                historyDepth = historyDepthTex,
                outputTemporal = temporalAo,
                outputDepth = currentLinearDepth,
                renderSize = renderSize,
                rawSize = dispatchSize,
                halfResolution = halfRes ? 1u : 0u,
                historyValid = ssaoResource.HasSsaoHistory ? 1u : 0u,
                frameIndex = frameIndex,
                temporalBlend = temporalBlend
            });

            builder.SetRenderFunc<ScreenSpaceAoTemporalPassData>(static (ref readonly passData, computeCtx) =>
            {
                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(new LightingScreenSpaceAODenoiseShaderProperties
                {
                    linearDepthPyramidSrv = computeCtx.GetActualBindlessIndex(passData.linearDepthPyramid, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    motionVectorTextureSrv = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.ShaderResource),
                    rawAoTextureSrv = computeCtx.GetActualBindlessIndex(passData.rawAoTexture, BindlessAccess.ShaderResource),
                    historyAoTextureSrv = computeCtx.GetActualBindlessIndex(passData.historyAo, BindlessAccess.ShaderResource),
                    historyDepthTextureSrv = computeCtx.GetActualBindlessIndex(passData.historyDepth, BindlessAccess.ShaderResource),
                    outputTemporalUav = computeCtx.GetActualBindlessIndex(passData.outputTemporal, BindlessAccess.UnorderedAccess),
                    outputDepthUav = computeCtx.GetActualBindlessIndex(passData.outputDepth, BindlessAccess.UnorderedAccess),
                    outputFinalUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    rawWidth = passData.rawSize.x,
                    rawHeight = passData.rawSize.y,
                    halfResolution = passData.halfResolution,
                    historyValid = passData.historyValid,
                    frameIndex = passData.frameIndex,
                    temporalBlend = passData.temporalBlend
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 7u) / 8u, (passData.renderSize.y + 7u) / 8u, 1u);
            });
        }

        ssaoResource.HasSsaoHistory = true;

        var finalAo = rg.CreateTexture(in temporalDesc, "GTAO_Final");
        using (var builder = rg.AddComputeRenderPass<ScreenSpaceAoSpatialPassData>("GTAO_SpatialFilter"))
        {
            builder.UseTexture(linearDepthPyramid, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(temporalAo, AccessFlags.Read);
            builder.UseTexture(finalAo, AccessFlags.Write);

            builder.SetPassData(new ScreenSpaceAoSpatialPassData
            {
                shader = _lightingPipelineResource.screenSpaceAoDenoiseShader,
                linearDepthPyramid = linearDepthPyramid,
                gbuffer1 = gbuffer.GBuffer1,
                temporalAoTexture = temporalAo,
                outputFinal = finalAo,
                renderSize = renderSize
            });

            builder.SetRenderFunc<ScreenSpaceAoSpatialPassData>(static (ref readonly passData, computeCtx) =>
            {
                computeCtx.SetActiveCompute(passData.shader, 1);
                computeCtx.SetPassProperties(new LightingScreenSpaceAODenoiseShaderProperties
                {
                    linearDepthPyramidSrv = computeCtx.GetActualBindlessIndex(passData.linearDepthPyramid, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    motionVectorTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    rawAoTextureSrv = computeCtx.GetActualBindlessIndex(passData.temporalAoTexture, BindlessAccess.ShaderResource),
                    historyAoTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    historyDepthTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    outputTemporalUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    outputDepthUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    outputFinalUav = computeCtx.GetActualBindlessIndex(passData.outputFinal, BindlessAccess.UnorderedAccess),
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    rawWidth = passData.renderSize.x,
                    rawHeight = passData.renderSize.y
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 7u) / 8u, (passData.renderSize.y + 7u) / 8u, 1u);
            });
        }

        var aoData = new ScreenSpaceAoData
        {
            ssaoTexture = finalAo,
            multiBounce = multiBounce,
            specularOcclusionStrength = specOcclusionStrength
        };
        rg.Blackboard.Add(ref aoData);
    }
}
