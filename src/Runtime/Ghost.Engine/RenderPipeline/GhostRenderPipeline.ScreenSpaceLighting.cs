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

        var pyramidDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16_Float, mipLevels: GTAO_DEPTH_MIP_COUNT, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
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

        var dispatchWidth = halfRes ? Math.Max(1u, (uint)(0.5f * renderSize.x)) : renderSize.x;
        var dispatchHeight = halfRes ? Math.Max(1u, (uint)(0.5f * renderSize.y)) : renderSize.y;
        var dispatchSize = new uint2(dispatchWidth, dispatchHeight);

        var rawDesc = RGTextureDesc.Relative(halfRes ? 0.5f : 1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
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

    private struct SsrTracePassData
    {
        public Handle<ComputeShader> shader;
        public Handle<GPUTexture> stbnTexture;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> traceDepthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> motionVectors;
        public HzbContext hzbContext;
        public Identifier<RGTexture> prevHdrColor;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public Identifier<RGTexture> outputRaw;
        public Identifier<RGTexture> outputRayInfo;
        public uint2 renderSize;
        public uint2 dispatchSize;
        public uint halfResolution;
        public uint maxSteps;
        public uint viewId;
        public uint frameIndex;
        public uint usePrevFrameTrace;
        public float maxRoughness;
        public float maxDistance;
        public float depthThickness;
        public float brdfBias;
        public float edgeFade;
    }

    private struct SsrSpatialPassData
    {
        public Handle<ComputeShader> shader;
        public Handle<GPUTexture> stbnTexture;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> rawSsr;
        public Identifier<RGTexture> rayInfo;
        public Identifier<RGTexture> outputSpatial;
        public Identifier<RGTexture> outputRayLen;
        public uint2 renderSize;
        public uint2 rawSize;
        public uint halfResolution;
        public uint frameIndex;
        public float maxRoughness;
    }

    private struct SsrTemporalPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> motionVectors;
        public Identifier<RGTexture> spatialSsr;
        public Identifier<RGTexture> rayLen;
        public Identifier<RGTexture> historySsr;
        public Identifier<RGTexture> outputFinal;
        public uint2 renderSize;
        public uint halfResolution;
        public uint historyValid;
        public float temporalBlend;
        public float maxRoughness;
    }

    private struct SsrImportedHistoryData
    {
        public Identifier<RGTexture> prevHdrColor;
        public Identifier<RGTexture> prevSsrDepth;
        public Identifier<RGTexture> prevSsrHzb;
    }

    private static SsrImportedHistoryData GetImportedHistoryData(RenderGraph rg)
    {
        ref readonly var existingImported = ref rg.Blackboard.TryGet<SsrImportedHistoryData>(out var hasImported);
        return hasImported ? existingImported : default;
    }

    private static Identifier<RGTexture> GetOrImportHistoryTexture(RenderGraph rg, Handle<GPUTexture> handle, ref Identifier<RGTexture> cached)
    {
        if (!cached.IsValid && handle.IsValid)
        {
            cached = rg.ImportTexture(handle, ResourceBarrierData.Common, ResourceBarrierData.Common);
        }

        return cached;
    }

    private struct ExtractPrevHdrColorPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> srcColor;
        public Identifier<RGTexture> dstColor;
        public uint2 renderSize;
    }

    private struct BuildLitColorPyramidPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> srcColor;
        public Identifier<RGTexture> colorPyramid;
        public uint2 renderSize;
    }

    private void AddSsrPasses(RenderGraph rg, GPUViewContext viewContext, GhostRenderPayload payload, uint viewId, HzbContext hzbContext, Identifier<RGTexture> depthTexture,
        Identifier<RGBuffer> persistentViewStateBuffer, uint2 renderSize, uint frameIndex)
    {
        if (renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        var ssaoResource = viewContext.GetOrCreateResource<ScreenSpaceLightingViewResource, ScreenSpaceLightingViewResource.Desc>(new ScreenSpaceLightingViewResource.Desc
        {
            renderSize = renderSize
        });

        ref readonly var ssrSettings = ref payload.GetViewVolumeData<ScreenSpaceReflectionSettings>(viewId);
        var defaults = ScreenSpaceReflectionSettings.Default;
        var enabled = ssrSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);

        if (!enabled || !_lightingPipelineResource.ssrTraceShader.IsValid || !_lightingPipelineResource.ssrTemporalSpatialShader.IsValid || !ssaoResource.PrevHdrColor.IsValid || !ssaoResource.SsrHistory.IsValid)
        {
            ssaoResource.HasSsrHistory = false;
            return;
        }

        if (!ssaoResource.HasPrevHdrColor)
        {
            ssaoResource.HasSsrHistory = false;
            return;
        }

        ref readonly var gbufferData = ref rg.Blackboard.Get<GBufferPassData>();
        ref readonly var gbuffer = ref gbufferData.gbuffer;

        var halfRes = ssrSettings.halfResolution.GetValueOrDefault(defaults.halfResolution!.Value);
        var maxRoughness = math.clamp(ssrSettings.maxRoughness.GetValueOrDefault(defaults.maxRoughness!.Value), 0.05f, 1.0f);
        var roughnessFadeStart = math.clamp(ssrSettings.roughnessFadeStart.GetValueOrDefault(defaults.roughnessFadeStart!.Value), 0.02f, maxRoughness);
        var maxSteps = (uint)math.clamp(ssrSettings.maxSteps.GetValueOrDefault(defaults.maxSteps!.Value), 16, 128);
        var maxDistance = math.clamp(ssrSettings.maxDistance.GetValueOrDefault(defaults.maxDistance!.Value), 5.0f, 200.0f);
        var depthThickness = math.clamp(ssrSettings.depthThickness.GetValueOrDefault(defaults.depthThickness!.Value), 0.02f, 1.0f);
        var temporalBlend = math.clamp(ssrSettings.temporalBlend.GetValueOrDefault(defaults.temporalBlend!.Value), 0.0f, 0.95f);
        var brdfBias = math.clamp(ssrSettings.brdfBias.GetValueOrDefault(defaults.brdfBias!.Value), 0.0f, 1.0f);
        var edgeFade = math.clamp(ssrSettings.edgeFade.GetValueOrDefault(defaults.edgeFade!.Value), 0.01f, 0.3f);

        var dispatchWidth = halfRes ? Math.Max(1u, (uint)(0.5f * renderSize.x)) : renderSize.x;
        var dispatchHeight = halfRes ? Math.Max(1u, (uint)(0.5f * renderSize.y)) : renderSize.y;
        var dispatchSize = new uint2(dispatchWidth, dispatchHeight);

        var importedHistory = GetImportedHistoryData(rg);

        var prevHdrTex = GetOrImportHistoryTexture(rg, ssaoResource.PrevHdrColor, ref importedHistory.prevHdrColor);
        var usePrevSsrTrace = ssaoResource.HasPrevSsrDepth && ssaoResource.PrevSsrDepth.IsValid && ssaoResource.PrevSsrHZB.IsValid && ssaoResource.PrevSsrHzbMipCount > 0u;
        var traceDepthTex = usePrevSsrTrace ? GetOrImportHistoryTexture(rg, ssaoResource.PrevSsrDepth, ref importedHistory.prevSsrDepth) : depthTexture;
        var traceHzbContext = usePrevSsrTrace
            ? new HzbContext
            {
                texture = GetOrImportHistoryTexture(rg, ssaoResource.PrevSsrHZB, ref importedHistory.prevSsrHzb),
                size = ssaoResource.PrevSsrHzbSize,
                mipCount = ssaoResource.PrevSsrHzbMipCount
            }
            : hzbContext;
        rg.Blackboard.Add(ref importedHistory);
        var rawSsrDesc = RGTextureDesc.Relative(halfRes ? 0.5f : 1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var rayInfoDesc = RGTextureDesc.Relative(halfRes ? 0.5f : 1.0f, TextureFormat.R16G16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var rawSsr = rg.CreateTexture(in rawSsrDesc, "SSR_Raw");
        var rayInfo = rg.CreateTexture(in rayInfoDesc, "SSR_RayInfo");

        using (var builder = rg.AddComputeRenderPass<SsrTracePassData>("SSR_Trace"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            if (usePrevSsrTrace)
            {
                builder.UseTexture(traceDepthTex, AccessFlags.Read);
            }
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(gbuffer.MotionVectors, AccessFlags.Read);
            builder.UseTexture(traceHzbContext.texture, AccessFlags.Read);
            builder.UseTexture(prevHdrTex, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(rawSsr, AccessFlags.Write);
            builder.UseTexture(rayInfo, AccessFlags.Write);

            builder.SetPassData(new SsrTracePassData
            {
                shader = _lightingPipelineResource.ssrTraceShader,
                stbnTexture = _lightingPipelineResource.stbnTexture,
                depthTexture = depthTexture,
                traceDepthTexture = traceDepthTex,
                gbuffer1 = gbuffer.GBuffer1,
                motionVectors = gbuffer.MotionVectors,
                hzbContext = traceHzbContext,
                prevHdrColor = prevHdrTex,
                persistentViewStateBuffer = persistentViewStateBuffer,
                outputRaw = rawSsr,
                outputRayInfo = rayInfo,
                renderSize = renderSize,
                dispatchSize = dispatchSize,
                halfResolution = halfRes ? 1u : 0u,
                maxSteps = maxSteps,
                viewId = viewId,
                frameIndex = frameIndex,
                usePrevFrameTrace = usePrevSsrTrace ? 1u : 0u,
                maxRoughness = maxRoughness,
                maxDistance = maxDistance,
                depthThickness = depthThickness,
                brdfBias = brdfBias,
                edgeFade = edgeFade
            });

            builder.SetRenderFunc<SsrTracePassData>(static (ref readonly passData, computeCtx) =>
            {
                var hzbUvFactor = (passData.hzbContext.size.x > 0u && passData.hzbContext.size.y > 0u)
                    ? new float2(passData.renderSize.x * 0.5f / passData.hzbContext.size.x, passData.renderSize.y * 0.5f / passData.hzbContext.size.y)
                    : new float2(1.0f, 1.0f);

                var stbnSrv = computeCtx.ResourceDatabase.GetBindlessIndex(passData.stbnTexture.AsResource());

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(new LightingSsrTraceShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    traceDepthTextureSrv = computeCtx.GetActualBindlessIndex(passData.traceDepthTexture, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    motionVectorTextureSrv = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.ShaderResource),
                    hzbTextureSrv = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource),
                    prevHdrColorSrv = computeCtx.GetActualBindlessIndex(passData.prevHdrColor, BindlessAccess.ShaderResource),
                    stbnTextureSrv = stbnSrv,
                    persistentViewStateBufferSrv = computeCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource),
                    outputRawUav = computeCtx.GetActualBindlessIndex(passData.outputRaw, BindlessAccess.UnorderedAccess),
                    outputRayInfoUav = computeCtx.GetActualBindlessIndex(passData.outputRayInfo, BindlessAccess.UnorderedAccess),
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    dispatchWidth = passData.dispatchSize.x,
                    dispatchHeight = passData.dispatchSize.y,
                    hzbMipCount = passData.hzbContext.mipCount,
                    hzbBaseSize = passData.hzbContext.size,
                    hzbUvFactor = hzbUvFactor,
                    halfResolution = passData.halfResolution,
                    maxSteps = passData.maxSteps,
                    viewId = passData.viewId,
                    frameIndex = passData.frameIndex,
                    usePrevFrameTrace = passData.usePrevFrameTrace,
                    maxRoughness = passData.maxRoughness,
                    maxDistance = passData.maxDistance,
                    depthThickness = passData.depthThickness,
                    brdfBias = passData.brdfBias,
                    edgeFade = passData.edgeFade
                });

                computeCtx.DispatchCompute((passData.dispatchSize.x + 7u) / 8u, (passData.dispatchSize.y + 7u) / 8u, 1u);
            });
        }

        var fullSsrDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var rayLenDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var spatialSsr = rg.CreateTexture(in fullSsrDesc, "SSR_Spatial");
        var resolvedRayLen = rg.CreateTexture(in rayLenDesc, "SSR_RayLen");

        using (var builder = rg.AddComputeRenderPass<SsrSpatialPassData>("SSR_SpatialReuse"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(rawSsr, AccessFlags.Read);
            builder.UseTexture(rayInfo, AccessFlags.Read);
            builder.UseTexture(spatialSsr, AccessFlags.Write);
            builder.UseTexture(resolvedRayLen, AccessFlags.Write);

            builder.SetPassData(new SsrSpatialPassData
            {
                shader = _lightingPipelineResource.ssrTemporalSpatialShader,
                stbnTexture = _lightingPipelineResource.stbnTexture,
                depthTexture = depthTexture,
                gbuffer1 = gbuffer.GBuffer1,
                rawSsr = rawSsr,
                rayInfo = rayInfo,
                outputSpatial = spatialSsr,
                outputRayLen = resolvedRayLen,
                renderSize = renderSize,
                rawSize = dispatchSize,
                halfResolution = halfRes ? 1u : 0u,
                frameIndex = frameIndex,
                maxRoughness = maxRoughness
            });

            builder.SetRenderFunc<SsrSpatialPassData>(static (ref readonly passData, computeCtx) =>
            {
                var stbnSrv = computeCtx.ResourceDatabase.GetBindlessIndex(passData.stbnTexture.AsResource());

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(new LightingSsrTemporalSpatialShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    motionVectorTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    rawSsrSrv = computeCtx.GetActualBindlessIndex(passData.rawSsr, BindlessAccess.ShaderResource),
                    rayInfoSrv = computeCtx.GetActualBindlessIndex(passData.rayInfo, BindlessAccess.ShaderResource),
                    historySsrSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    stbnTextureSrv = stbnSrv,
                    outputSpatialUav = computeCtx.GetActualBindlessIndex(passData.outputSpatial, BindlessAccess.UnorderedAccess),
                    outputRayLenUav = computeCtx.GetActualBindlessIndex(passData.outputRayLen, BindlessAccess.UnorderedAccess),
                    outputFinalUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    rawWidth = passData.rawSize.x,
                    rawHeight = passData.rawSize.y,
                    halfResolution = passData.halfResolution,
                    frameIndex = passData.frameIndex,
                    maxRoughness = passData.maxRoughness
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 7u) / 8u, (passData.renderSize.y + 7u) / 8u, 1u);
            });
        }

        var historySsrTex = rg.ImportTexture(ssaoResource.SsrHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var finalSsr = rg.CreateTexture(in fullSsrDesc, "SSR_Final");

        using (var builder = rg.AddComputeRenderPass<SsrTemporalPassData>("SSR_TemporalResolve"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(gbuffer.GBuffer1, AccessFlags.Read);
            builder.UseTexture(gbuffer.MotionVectors, AccessFlags.Read);
            builder.UseTexture(spatialSsr, AccessFlags.Read);
            builder.UseTexture(resolvedRayLen, AccessFlags.Read);
            builder.UseTexture(historySsrTex, AccessFlags.Read);
            builder.UseTexture(finalSsr, AccessFlags.Write);
            builder.QueueTextureExtraction(finalSsr, ssaoResource.SsrHistory);

            builder.SetPassData(new SsrTemporalPassData
            {
                shader = _lightingPipelineResource.ssrTemporalSpatialShader,
                depthTexture = depthTexture,
                gbuffer1 = gbuffer.GBuffer1,
                motionVectors = gbuffer.MotionVectors,
                spatialSsr = spatialSsr,
                rayLen = resolvedRayLen,
                historySsr = historySsrTex,
                outputFinal = finalSsr,
                renderSize = renderSize,
                halfResolution = halfRes ? 1u : 0u,
                historyValid = ssaoResource.HasSsrHistory ? 1u : 0u,
                temporalBlend = temporalBlend,
                maxRoughness = maxRoughness
            });

            builder.SetRenderFunc<SsrTemporalPassData>(static (ref readonly passData, computeCtx) =>
            {
                computeCtx.SetActiveCompute(passData.shader, 1);
                computeCtx.SetPassProperties(new LightingSsrTemporalSpatialShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                    motionVectorTextureSrv = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.ShaderResource),
                    rawSsrSrv = computeCtx.GetActualBindlessIndex(passData.spatialSsr, BindlessAccess.ShaderResource),
                    rayInfoSrv = computeCtx.GetActualBindlessIndex(passData.rayLen, BindlessAccess.ShaderResource),
                    historySsrSrv = computeCtx.GetActualBindlessIndex(passData.historySsr, BindlessAccess.ShaderResource),
                    stbnTextureSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    outputSpatialUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    outputRayLenUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    outputFinalUav = computeCtx.GetActualBindlessIndex(passData.outputFinal, BindlessAccess.UnorderedAccess),
                    renderWidth = passData.renderSize.x,
                    renderHeight = passData.renderSize.y,
                    rawWidth = passData.renderSize.x,
                    rawHeight = passData.renderSize.y,
                    halfResolution = passData.halfResolution,
                    historyValid = passData.historyValid,
                    temporalBlend = passData.temporalBlend,
                    maxRoughness = passData.maxRoughness
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 7u) / 8u, (passData.renderSize.y + 7u) / 8u, 1u);
            });
        }

        ssaoResource.HasSsrHistory = true;

        var ssrData = new SsrPassData
        {
            ssrTexture = finalSsr,
            roughnessFadeStart = roughnessFadeStart,
            maxRoughness = maxRoughness
        };
        rg.Blackboard.Add(ref ssrData);
    }

    private void AddExtractPrevHdrColorPass(RenderGraph rg, GPUViewContext viewContext, GhostRenderPayload payload, uint viewId, Identifier<RGTexture> litColor, uint2 renderSize)
    {
        if (renderSize.x == 0u || renderSize.y == 0u || !_lightingPipelineResource.buildColorPyramidShader.IsValid)
        {
            return;
        }

        var ssaoResource = viewContext.GetOrCreateResource<ScreenSpaceLightingViewResource, ScreenSpaceLightingViewResource.Desc>(new ScreenSpaceLightingViewResource.Desc
        {
            renderSize = renderSize
        });

        if (!ssaoResource.PrevHdrColor.IsValid)
        {
            ssaoResource.HasPrevHdrColor = false;
            return;
        }

        ref readonly var ssrSettings = ref payload.GetViewVolumeData<ScreenSpaceReflectionSettings>(viewId);
        var defaults = ScreenSpaceReflectionSettings.Default;
        if (!ssrSettings.enabled.GetValueOrDefault(defaults.enabled!.Value))
        {
            ssaoResource.HasPrevHdrColor = false;
            return;
        }

        var importedHistory = GetImportedHistoryData(rg);
        var prevColorOut = GetOrImportHistoryTexture(rg, ssaoResource.PrevHdrColor, ref importedHistory.prevHdrColor);
        rg.Blackboard.Add(ref importedHistory);

        AddBuildColorPyramidPass(rg, litColor, prevColorOut, renderSize, "ExtractPrevHdrColorPyramid");

        ssaoResource.HasPrevHdrColor = true;
    }

    private void AddExtractPrevSsrDepthAndHzbPasses(RenderGraph rg, GPUViewContext viewContext, GhostRenderPayload payload, uint viewId, Identifier<RGTexture> postProcessDepth,
        Identifier<RGTexture> opaqueDepthTexture, uint2 renderSize)
    {
        var ssaoResource = viewContext.GetOrCreateResource<ScreenSpaceLightingViewResource, ScreenSpaceLightingViewResource.Desc>(new ScreenSpaceLightingViewResource.Desc
        {
            renderSize = renderSize
        });

        if (renderSize.x == 0u || renderSize.y == 0u || postProcessDepth == opaqueDepthTexture || !_lightingPipelineResource.screenSpaceCopyColorShader.IsValid
            || !_meshPipelineResource.buildHZBShader.IsValid)
        {
            ssaoResource.HasPrevSsrDepth = false;
            return;
        }

        ref readonly var ssrSettings = ref payload.GetViewVolumeData<ScreenSpaceReflectionSettings>(viewId);
        var defaults = ScreenSpaceReflectionSettings.Default;
        if (!ssrSettings.enabled.GetValueOrDefault(defaults.enabled!.Value))
        {
            ssaoResource.HasPrevSsrDepth = false;
            return;
        }

        ssaoResource.EnsurePrevSsrHzbResource(renderSize);
        if (!ssaoResource.PrevSsrDepth.IsValid || !ssaoResource.PrevSsrHZB.IsValid || ssaoResource.PrevSsrHzbMipCount == 0u)
        {
            ssaoResource.HasPrevSsrDepth = false;
            return;
        }

        var importedHistory = GetImportedHistoryData(rg);
        var prevDepthOut = GetOrImportHistoryTexture(rg, ssaoResource.PrevSsrDepth, ref importedHistory.prevSsrDepth);
        var prevHzbTex = GetOrImportHistoryTexture(rg, ssaoResource.PrevSsrHZB, ref importedHistory.prevSsrHzb);
        rg.Blackboard.Add(ref importedHistory);

        using (var builder = rg.AddComputeRenderPass<ExtractPrevHdrColorPassData>("ExtractPrevSsrDepth"))
        {
            builder.UseTexture(postProcessDepth, AccessFlags.Read);
            builder.UseTexture(prevDepthOut, AccessFlags.Write);

            builder.SetPassData(new ExtractPrevHdrColorPassData
            {
                shader = _lightingPipelineResource.screenSpaceCopyColorShader,
                srcColor = postProcessDepth,
                dstColor = prevDepthOut,
                renderSize = renderSize
            });

            builder.SetRenderFunc<ExtractPrevHdrColorPassData>(static (ref readonly passData, computeCtx) =>
            {
                computeCtx.SetActiveCompute(passData.shader, 1);
                computeCtx.SetPassProperties(new LightingScreenSpaceCopyColorShaderProperties
                {
                    srcColorSrv = computeCtx.GetActualBindlessIndex(passData.srcColor, BindlessAccess.ShaderResource),
                    dstColorUav = computeCtx.GetActualBindlessIndex(passData.dstColor, BindlessAccess.UnorderedAccess),
                    width = passData.renderSize.x,
                    height = passData.renderSize.y
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 7u) / 8u, (passData.renderSize.y + 7u) / 8u, 1u);
            });
        }

        var prevHzbContext = new HzbContext
        {
            texture = prevHzbTex,
            size = ssaoResource.PrevSsrHzbSize,
            mipCount = ssaoResource.PrevSsrHzbMipCount
        };
        AddBuildHZBPasses(rg, postProcessDepth, prevHzbContext, renderSize, 1u);

        ssaoResource.HasPrevSsrDepth = true;
    }

    private const uint LIT_COLOR_PYRAMID_MIP_COUNT = 5u;

    private void AddBuildLitColorPyramidPass(RenderGraph rg, GhostRenderPayload payload, uint viewId, Identifier<RGTexture> litColor, uint2 renderSize, bool forceBuild = false)
    {
        if (renderSize.x == 0u || renderSize.y == 0u || !_lightingPipelineResource.buildColorPyramidShader.IsValid)
        {
            return;
        }

        if (!forceBuild)
        {
            if (!_settings.EnableOit)
            {
                return;
            }

            ref readonly var transVis = ref rg.Blackboard.Get<TransparentVisibilityData>();
            if (!transVis.isValid)
            {
                return;
            }

            ref readonly var ssrSettings = ref payload.GetViewVolumeData<ScreenSpaceReflectionSettings>(viewId);
            var defaults = ScreenSpaceReflectionSettings.Default;
            var ssrEnabled = ssrSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);
            var transparentSsrEnabled = ssrSettings.enableTransparentSSR.GetValueOrDefault(defaults.enableTransparentSSR!.Value);
            if (!ssrEnabled || !transparentSsrEnabled)
            {
                return;
            }
        }

        var pyramidDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, mipLevels: LIT_COLOR_PYRAMID_MIP_COUNT, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess);
        var colorPyramid = rg.CreateTexture(in pyramidDesc, "LitColorPyramid");
        AddBuildColorPyramidPass(rg, litColor, colorPyramid, renderSize, "BuildLitColorPyramid");

        var pyramidData = new LitColorPyramidData
        {
            colorPyramid = colorPyramid,
            mipCount = LIT_COLOR_PYRAMID_MIP_COUNT
        };
        rg.Blackboard.Add(ref pyramidData);
    }

    private void AddBuildColorPyramidPass(RenderGraph rg, Identifier<RGTexture> srcColor, Identifier<RGTexture> dstPyramid, uint2 renderSize, string passName)
    {
        using (var builder = rg.AddComputeRenderPass<BuildLitColorPyramidPassData>(passName))
        {
            builder.UseTexture(srcColor, AccessFlags.Read);
            builder.UseTexture(dstPyramid, AccessFlags.Write);

            builder.SetPassData(new BuildLitColorPyramidPassData
            {
                shader = _lightingPipelineResource.buildColorPyramidShader,
                srcColor = srcColor,
                colorPyramid = dstPyramid,
                renderSize = renderSize
            });

            builder.SetRenderFunc<BuildLitColorPyramidPassData>(static (ref readonly passData, computeCtx) =>
            {
                Span<uint> mips = stackalloc uint[5] { 0u, 1u, 2u, 3u, 4u };
                Span<uint> dstUavs = stackalloc uint[5];
                computeCtx.GetActualBindlessIndices(passData.colorPyramid, mips, dstUavs, BindlessAccess.UnorderedAccess);

                var mip1Size = new uint2(Math.Max(1u, passData.renderSize.x >> 1), Math.Max(1u, passData.renderSize.y >> 1));
                var mip2Size = new uint2(Math.Max(1u, mip1Size.x >> 1), Math.Max(1u, mip1Size.y >> 1));
                var mip3Size = new uint2(Math.Max(1u, mip2Size.x >> 1), Math.Max(1u, mip2Size.y >> 1));
                var mip4Size = new uint2(Math.Max(1u, mip3Size.x >> 1), Math.Max(1u, mip3Size.y >> 1));

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(new LightingBuildColorPyramidShaderProperties
                {
                    srcColorSrv = computeCtx.GetActualBindlessIndex(passData.srcColor, BindlessAccess.ShaderResource),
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
                    mip4Size = mip4Size
                });

                computeCtx.DispatchCompute((passData.renderSize.x + 15u) / 16u, (passData.renderSize.y + 15u) / 16u, 1u);
            });
        }
    }
}
