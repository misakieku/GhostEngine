using Ghost.Core;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Volumes;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.IO.Hashing;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private const uint LUMINANCE_HISTOGRAM_BINS = 128u;
    private const uint LUMINANCE_HISTOGRAM_SIZE_BYTES = LUMINANCE_HISTOGRAM_BINS * 4u;

    private struct PrepareExposurePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public ExposureMode mode;
        public uint historyValid;
        public float fixedEV100;
        public float initialEV100;
    }

    private struct ClearLuminanceHistogramPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> histogramBuffer;
    }

    private struct BuildLuminanceHistogramPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> hdrColor;
        public Identifier<RGBuffer> histogramBuffer;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint2 viewSize;
        public MeteringMode meteringMode;
        public float histogramMinEV;
        public float histogramMaxEV;
    }

    private struct AutoExposureAdaptPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> histogramBuffer;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint historyValid;
        public float deltaTime;
        public float minEV100;
        public float maxEV100;
        public float compensation;
        public float speedUp;
        public float speedDown;
        public float lowPercent;
        public float highPercent;
        public float histogramMinEV;
        public float histogramMaxEV;
    }

    private struct TaaPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 viewSize;
        public Identifier<RGTexture> colorSrc;
        public Identifier<RGTexture> depthSrc;
        public Identifier<RGTexture> motionVectorSrc;
        public Identifier<RGTexture> historySrc;
        public Identifier<RGTexture> dst;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public uint historyValid;
        public float baseBlendFactor;
        public float historyClampGamma;
    }

    private struct CasPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 viewSize;
        public Identifier<RGTexture> src;
        public Identifier<RGTexture> dst;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public float sharpness;
    }

    private struct DofCocPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 viewSize;
        public Identifier<RGTexture> depthSrc;
        public Identifier<RGTexture> cocDst;
        public DepthOfFieldMode mode;
        public float focusDistance;
        public float aperture;
        public float focalLength;
        public float sensorHeightMM;
        public float nearStart;
        public float nearEnd;
        public float farStart;
        public float farEnd;
        public float maxBokehRadius;
    }

    private struct DofPrefilterPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 fullSize;
        public uint2 halfSize;
        public Identifier<RGTexture> colorSrc;
        public Identifier<RGTexture> cocSrc;
        public Identifier<RGTexture> prefilterDst;
        public Identifier<RGTexture> nearCocDst;
    }

    private struct DofGatherPassData
    {
        public Handle<ComputeShader> shader;
        public Handle<GPUTexture> stbnTexture;
        public uint2 halfSize;
        public Identifier<RGTexture> prefilterSrc;
        public Identifier<RGTexture> nearCocSrc;
        public Identifier<RGTexture> nearDst;
        public Identifier<RGTexture> farDst;
        public float maxBokehRadius;
        public uint sampleCount;
        public uint frameIndex;
    }

    private struct DofCombinePassData
    {
        public Handle<ComputeShader> shader;
        public uint2 viewSize;
        public Identifier<RGTexture> sharpSrc;
        public Identifier<RGTexture> cocSrc;
        public Identifier<RGTexture> nearSrc;
        public Identifier<RGTexture> farSrc;
        public Identifier<RGTexture> dst;
    }

    private struct MotionBlurTileMaxPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 viewSize;
        public uint2 tileCount;
        public Identifier<RGTexture> motionVectorSrc;
        public Identifier<RGTexture> depthSrc;
        public Identifier<RGTexture> tileMaxDst;
        public float intensity;
        public float maxVelocityPixels;
    }

    private struct MotionBlurNeighborMaxPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 tileCount;
        public Identifier<RGTexture> tileMaxSrc;
        public Identifier<RGTexture> neighborMaxDst;
    }

    private struct MotionBlurGatherPassData
    {
        public Handle<ComputeShader> shader;
        public Handle<GPUTexture> stbnTexture;
        public uint2 viewSize;
        public uint2 tileCount;
        public Identifier<RGTexture> colorSrc;
        public Identifier<RGTexture> depthSrc;
        public Identifier<RGTexture> motionVectorSrc;
        public Identifier<RGTexture> neighborMaxSrc;
        public Identifier<RGTexture> dst;
        public float intensity;
        public float maxVelocityPixels;
        public uint sampleCount;
        public uint frameIndex;
    }

    private struct BloomPrefilterPassData
    {
        public Handle<ComputeShader> shader;
        public uint2 srcSize;
        public uint2 dstSize;
        public Identifier<RGTexture> src;
        public Identifier<RGTexture> dst;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;
        public float threshold;
        public float clampMax;
        public uint highQuality;
    }

    private struct BloomDownsamplePassData
    {
        public Handle<ComputeShader> shader;
        public uint2 srcSize;
        public uint2 dstSize;
        public Identifier<RGTexture> src;
        public Identifier<RGTexture> dst;
        public uint highQuality;
    }

    private struct BloomUpsamplePassData
    {
        public Handle<ComputeShader> shader;
        public uint2 lowSize;
        public uint2 dstSize;
        public Identifier<RGTexture> highSrc;
        public Identifier<RGTexture> lowSrc;
        public Identifier<RGTexture> dst;
        public float scatter;
    }

    private struct LensFlarePassData
    {
        public Handle<ComputeShader> shader;
        public uint2 srcSize;
        public uint2 dstSize;
        public Identifier<RGTexture> bloomMipSrc;
        public Identifier<RGTexture> streakSrc;
        public Identifier<RGTexture> dst;
        public float3 tint;
        public float threshold;
        public float intensity;
        public float firstFlareIntensity;
        public float secondaryFlareIntensity;
        public float haloIntensity;
        public float haloScale;
        public float chromaticAberration;
        public float streakIntensity;
        public float streakLength;
        public float streakOrientation;
        public float vignetteIntensity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ResolvedGradingLutParams
    {
        public uint tonemapMode;
        public uint agxPunchy;
        public float postExposure;
        public float temperature;
        public float tint;
        public float contrast;
        public float hueShift;
        public float saturation;
        public float3 colorFilter;
        public float4 lift;
        public float4 gamma;
        public float4 gain;
        public float4 shadows;
        public float4 midtones;
        public float4 highlights;
        public float shadowsStart;
        public float shadowsEnd;
        public float highlightsStart;
        public float highlightsEnd;
        public float3 channelMixerRed;
        public float3 channelMixerGreen;
        public float3 channelMixerBlue;
        public float3 splitToningShadows;
        public float3 splitToningHighlights;
        public float splitToningBalance;
        public Handle<GPUTexture> userLut;
        public float userLutContribution;
    }

    private struct ColorGradingLutPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> lutDst;
        public ResolvedGradingLutParams lutParams;
    }

    private struct UberPostPassData
    {
        public Handle<ComputeShader> shader;
        public Handle<GPUTexture> stbnTexture;
        public uint2 viewSize;

        public Identifier<RGTexture> src;
        public Identifier<RGTexture> bloomSrc;
        public Handle<GPUTexture> bloomDirtTex;
        public Identifier<RGTexture> lensFlareSrc;
        public Identifier<RGTexture> colorGradingLut;
        public Identifier<RGTexture> dst;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public uint viewId;

        public TonemapMode tonemapMode;
        public bool agxPunchy;
        public float3 bloomTint;
        public float bloomIntensity;
        public float bloomDirtIntensity;
        public float caIntensity;
        public uint caMaxSamples;
        public float3 vignetteColor;
        public float vignetteIntensity;
        public float2 vignetteCenter;
        public float vignetteSmoothness;
        public float vignetteRoundness;
        public uint vignetteRounded;
        public float filmGrainIntensity;
        public float filmGrainResponse;
        public float filmGrainSize;
        public uint frameIndex;
        public float ditherScale;
    }

    private ExposureMode AddPrepareExposurePass(RenderGraph renderGraph, GPUViewContext viewContext, in RenderRequest request, GhostRenderPayload payload, Identifier<RGBuffer> persistentViewStateBuffer)
    {
        ref readonly var exposureSettings = ref payload.GetViewVolumeData<ExposureSettings>(request.viewId);
        var defaults = ExposureSettings.Default;

        var mode = exposureSettings.mode.GetValueOrDefault(defaults.mode!.Value);
        var compensation = exposureSettings.compensation.GetValueOrDefault(defaults.compensation!.Value);
        var minEV100 = exposureSettings.minEV100.GetValueOrDefault(defaults.minEV100!.Value);
        var maxEV100 = math.max(minEV100, exposureSettings.maxEV100.GetValueOrDefault(defaults.maxEV100!.Value));
        var fixedExposure = exposureSettings.fixedExposure.GetValueOrDefault(defaults.fixedExposure!.Value);

        float fixedEV100;
        if (mode == ExposureMode.UsePhysicalCamera)
        {
            var aperture = math.max(request.view.aperture, 0.01f);
            var shutter = math.max(request.view.shutterSpeed, 1e-6f);
            var iso = math.max(request.view.iso, 1.0f);
            var cameraEV100 = math.log2((aperture * aperture) / shutter * (100.0f / iso));
            fixedEV100 = cameraEV100 - compensation;
        }
        else
        {
            fixedEV100 = fixedExposure - compensation;
        }

        var initialEV100 = math.clamp((minEV100 + maxEV100) * 0.5f, minEV100, maxEV100);

        using var builder = renderGraph.AddComputeRenderPass<PrepareExposurePassData>("PrepareExposure");
        builder.AllowPassCulling(false);
        builder.UseBuffer(persistentViewStateBuffer, AccessFlags.ReadWrite);

        builder.SetPassData(new PrepareExposurePassData
        {
            shader = _postProcessPipelineResource.prepareExposureShader,
            persistentViewStateBuffer = persistentViewStateBuffer,
            viewId = request.viewId,
            mode = mode,
            historyValid = viewContext.isExposureInitialized ? 1u : 0u,
            fixedEV100 = fixedEV100,
            initialEV100 = initialEV100,
        });

        builder.SetRenderFunc<PrepareExposurePassData>(static (ref readonly passData, ctx) =>
        {
            if (!passData.shader.IsValid)
            {
                return;
            }

            ctx.SetActiveCompute(passData.shader, 0);
            ctx.SetPassProperties(new PostProcessPrepareExposureShaderProperties
            {
                persistentViewStateUav = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.UnorderedAccess),
                viewId = passData.viewId,
                mode = (uint)passData.mode,
                historyValid = passData.historyValid,
                fixedEV100 = passData.fixedEV100,
                initialEV100 = passData.initialEV100,
            });

            ctx.DispatchCompute(1, 1, 1);
        });

        return mode;
    }

    private void AddAutoExposurePasses(RenderGraph renderGraph, GhostRenderPayload payload, Identifier<RGBuffer> persistentViewStateBuffer, Identifier<RGTexture> hdrColor, uint viewId, uint2 viewSize, bool historyValid)
    {
        ref readonly var exposureSettings = ref payload.GetViewVolumeData<ExposureSettings>(viewId);
        var defaults = ExposureSettings.Default;

        var meteringMode = exposureSettings.meteringMode.GetValueOrDefault(defaults.meteringMode!.Value);
        var compensation = exposureSettings.compensation.GetValueOrDefault(defaults.compensation!.Value);
        var minEV100 = exposureSettings.minEV100.GetValueOrDefault(defaults.minEV100!.Value);
        var maxEV100 = math.max(minEV100, exposureSettings.maxEV100.GetValueOrDefault(defaults.maxEV100!.Value));
        var speedUp = exposureSettings.speedUp.GetValueOrDefault(defaults.speedUp!.Value);
        var speedDown = exposureSettings.speedDown.GetValueOrDefault(defaults.speedDown!.Value);
        var lowPercent = exposureSettings.lowPercent.GetValueOrDefault(defaults.lowPercent!.Value);
        var highPercent = exposureSettings.highPercent.GetValueOrDefault(defaults.highPercent!.Value);
        var histogramMinEV = exposureSettings.histogramMinEV.GetValueOrDefault(defaults.histogramMinEV!.Value);
        var histogramMaxEV = math.max(histogramMinEV + 0.01f, exposureSettings.histogramMaxEV.GetValueOrDefault(defaults.histogramMaxEV!.Value));

        Identifier<RGBuffer> histogramBuffer;
        using (var builder = renderGraph.AddComputeRenderPass<ClearLuminanceHistogramPassData>("ClearLuminanceHistogram"))
        {
            var histDesc = new BufferDesc
            {
                Size = LUMINANCE_HISTOGRAM_SIZE_BYTES,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
                HeapType = HeapType.Default
            };
            histogramBuffer = builder.CreateBuffer(in histDesc, "LuminanceHistogram");
            builder.UseBuffer(histogramBuffer, AccessFlags.Write);

            builder.SetPassData(new ClearLuminanceHistogramPassData
            {
                shader = _postProcessPipelineResource.buildLuminanceHistogramShader,
                histogramBuffer = histogramBuffer,
            });

            builder.SetRenderFunc<ClearLuminanceHistogramPassData>(static (ref readonly passData, ctx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                ctx.SetActiveCompute(passData.shader, 1);
                ctx.SetPassProperties(new PostProcessBuildLuminanceHistogramShaderProperties
                {
                    histogramUav = ctx.GetActualBindlessIndex(passData.histogramBuffer, BindlessAccess.UnorderedAccess),
                });

                ctx.DispatchCompute(1, 1, 1);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<BuildLuminanceHistogramPassData>("BuildLuminanceHistogram"))
        {
            builder.UseTexture(hdrColor, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseBuffer(histogramBuffer, AccessFlags.ReadWrite);

            builder.SetPassData(new BuildLuminanceHistogramPassData
            {
                shader = _postProcessPipelineResource.buildLuminanceHistogramShader,
                hdrColor = hdrColor,
                histogramBuffer = histogramBuffer,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                viewSize = viewSize,
                meteringMode = meteringMode,
                histogramMinEV = histogramMinEV,
                histogramMaxEV = histogramMaxEV,
            });

            builder.SetRenderFunc<BuildLuminanceHistogramPassData>(static (ref readonly passData, ctx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessBuildLuminanceHistogramShaderProperties
                {
                    hdrColorSrv = ctx.GetActualBindlessIndex(passData.hdrColor, BindlessAccess.ShaderResource),
                    histogramUav = ctx.GetActualBindlessIndex(passData.histogramBuffer, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource),
                    viewId = passData.viewId,
                    renderWidth = passData.viewSize.x,
                    renderHeight = passData.viewSize.y,
                    meteringMode = (uint)passData.meteringMode,
                    histogramMinEV = passData.histogramMinEV,
                    histogramMaxEV = passData.histogramMaxEV,
                });

                ctx.DispatchCompute((passData.viewSize.x + 15u) / 16u, (passData.viewSize.y + 15u) / 16u, 1);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<AutoExposureAdaptPassData>("AutoExposureAdapt"))
        {
            builder.AllowPassCulling(false);
            builder.UseBuffer(histogramBuffer, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.ReadWrite);

            builder.SetPassData(new AutoExposureAdaptPassData
            {
                shader = _postProcessPipelineResource.autoExposureAdaptShader,
                histogramBuffer = histogramBuffer,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                historyValid = historyValid ? 1u : 0u,
                deltaTime = payload.DeltaTime,
                minEV100 = minEV100,
                maxEV100 = maxEV100,
                compensation = compensation,
                speedUp = speedUp,
                speedDown = speedDown,
                lowPercent = lowPercent,
                highPercent = highPercent,
                histogramMinEV = histogramMinEV,
                histogramMaxEV = histogramMaxEV,
            });

            builder.SetRenderFunc<AutoExposureAdaptPassData>(static (ref readonly passData, ctx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessAutoExposureAdaptShaderProperties
                {
                    histogramSrv = ctx.GetActualBindlessIndex(passData.histogramBuffer, BindlessAccess.ShaderResource),
                    persistentViewStateUav = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.UnorderedAccess),
                    viewId = passData.viewId,
                    historyValid = passData.historyValid,
                    deltaTime = passData.deltaTime,
                    minEV100 = passData.minEV100,
                    maxEV100 = passData.maxEV100,
                    compensation = passData.compensation,
                    speedUp = passData.speedUp,
                    speedDown = passData.speedDown,
                    lowPercent = passData.lowPercent,
                    highPercent = passData.highPercent,
                    histogramMinEV = passData.histogramMinEV,
                    histogramMaxEV = passData.histogramMaxEV,
                });

                ctx.DispatchCompute(1, 1, 1);
            });
        }
    }

    private Identifier<RGTexture> AddTaaPass(RenderGraph renderGraph, PostProcessViewResource viewResource, in TaaSettings taaSettings, uint2 viewSize, uint viewId, Identifier<RGTexture> color, Identifier<RGTexture> depth, Identifier<RGTexture> motionVectors, Identifier<RGBuffer> persistentViewStateBuffer)
    {
        var defaults = TaaSettings.Default;
        var enabled = taaSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);
        if (!enabled || !_postProcessPipelineResource.taaResolveShader.IsValid || !viewResource.TaaHistory.IsValid)
        {
            viewResource.HasTaaHistory = false;
            return color;
        }

        var baseBlendFactor = math.clamp(taaSettings.baseBlendFactor.GetValueOrDefault(defaults.baseBlendFactor!.Value), 0.01f, 0.5f);
        var historyClampGamma = math.clamp(taaSettings.historyClampGamma.GetValueOrDefault(defaults.historyClampGamma!.Value), 0.5f, 3.0f);

        var historyTex = renderGraph.ImportTexture(viewResource.TaaHistory, ResourceBarrierData.Common, ResourceBarrierData.Common);
        Identifier<RGTexture> taaOutput;
        using (var builder = renderGraph.AddComputeRenderPass<TaaPassData>("TaaResolve"))
        {
            taaOutput = builder.CreateTexture(historyTex, "TaaOutput");

            builder.UseTexture(color, AccessFlags.Read);
            builder.UseTexture(depth, AccessFlags.Read);
            builder.UseTexture(motionVectors, AccessFlags.Read);
            builder.UseTexture(historyTex, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(taaOutput, AccessFlags.WriteAll);
            builder.QueueTextureExtraction(taaOutput, viewResource.TaaHistory);

            builder.SetPassData(new TaaPassData
            {
                shader = _postProcessPipelineResource.taaResolveShader,
                viewSize = viewSize,
                colorSrc = color,
                depthSrc = depth,
                motionVectorSrc = motionVectors,
                historySrc = historyTex,
                dst = taaOutput,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                historyValid = viewResource.HasTaaHistory ? 1u : 0u,
                baseBlendFactor = baseBlendFactor,
                historyClampGamma = historyClampGamma,
            });

            builder.SetRenderFunc<TaaPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessTaaResolveShaderProperties
                {
                    colorSrc = ctx.GetActualBindlessIndex(passData.colorSrc, BindlessAccess.ShaderResource),
                    depthSrc = ctx.GetActualBindlessIndex(passData.depthSrc, BindlessAccess.ShaderResource),
                    motionVectorSrc = ctx.GetActualBindlessIndex(passData.motionVectorSrc, BindlessAccess.ShaderResource),
                    historySrc = ctx.GetActualBindlessIndex(passData.historySrc, BindlessAccess.ShaderResource),
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource),
                    viewId = passData.viewId,
                    historyValid = passData.historyValid,
                    baseBlendFactor = passData.baseBlendFactor,
                    historyClampGamma = passData.historyClampGamma,
                    renderSize = passData.viewSize,
                });

                ctx.DispatchCompute((passData.viewSize.x + 7u) / 8u, (passData.viewSize.y + 7u) / 8u, 1u);
            });
        }

        viewResource.HasTaaHistory = true;
        return taaOutput;
    }

    private Identifier<RGTexture> AddCasPass(RenderGraph renderGraph, in SharpenSettings sharpenSettings, uint2 viewSize, uint viewId, Identifier<RGTexture> color, Identifier<RGBuffer> persistentViewStateBuffer)
    {
        var defaults = SharpenSettings.Default;
        var enabled = sharpenSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);
        var intensity = math.clamp(sharpenSettings.intensity.GetValueOrDefault(defaults.intensity!.Value), 0.0f, 1.0f);
        if (!enabled || intensity <= 0.0f || !_postProcessPipelineResource.casShader.IsValid)
        {
            return color;
        }

        Identifier<RGTexture> output;
        using (var builder = renderGraph.AddComputeRenderPass<CasPassData>("ContrastAdaptiveSharpen"))
        {
            output = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "CasOutput");

            builder.UseTexture(color, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(output, AccessFlags.WriteAll);

            builder.SetPassData(new CasPassData
            {
                shader = _postProcessPipelineResource.casShader,
                viewSize = viewSize,
                src = color,
                dst = output,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                sharpness = intensity,
            });

            builder.SetRenderFunc<CasPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessContrastAdaptiveSharpenShaderProperties
                {
                    src = ctx.GetActualBindlessIndex(passData.src, BindlessAccess.ShaderResource),
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource),
                    viewId = passData.viewId,
                    sharpness = passData.sharpness,
                    renderSize = passData.viewSize,
                });

                ctx.DispatchCompute((passData.viewSize.x + 7u) / 8u, (passData.viewSize.y + 7u) / 8u, 1u);
            });
        }

        return output;
    }

    private Identifier<RGTexture> AddDepthOfFieldPass(RenderGraph renderGraph, in RenderRequest request, in DepthOfFieldSettings dofSettings, uint2 viewSize, Identifier<RGTexture> color, Identifier<RGTexture> depth, uint frameIndex)
    {
        var defaults = DepthOfFieldSettings.Default;
        var enabled = dofSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);
        if (!enabled ||
            !_postProcessPipelineResource.dofCocShader.IsValid ||
            !_postProcessPipelineResource.dofPrefilterShader.IsValid ||
            !_postProcessPipelineResource.dofGatherShader.IsValid ||
            !_postProcessPipelineResource.dofCombineShader.IsValid)
        {
            return color;
        }

        var mode = dofSettings.mode.GetValueOrDefault(defaults.mode!.Value);
        var focusDistance = dofSettings.focusDistance.GetValueOrDefault(defaults.focusDistance!.Value);
        if (focusDistance <= 0.0f)
        {
            focusDistance = math.max(request.view.focusDistance, 0.1f);
        }

        var aperture = dofSettings.aperture.GetValueOrDefault(defaults.aperture!.Value);
        if (aperture <= 0.0f)
        {
            aperture = math.max(request.view.aperture, 0.1f);
        }

        var focalLength = dofSettings.focalLength.GetValueOrDefault(defaults.focalLength!.Value);
        if (focalLength <= 0.0f)
        {
            focalLength = math.max(request.view.focalLength, 1.0f);
        }

        var sensorHeightMM = math.max(request.view.sensorSize.y, 1.0f);
        var nearStart = dofSettings.nearStart.GetValueOrDefault(defaults.nearStart!.Value);
        var nearEnd = math.max(nearStart + 0.01f, dofSettings.nearEnd.GetValueOrDefault(defaults.nearEnd!.Value));
        var farStart = dofSettings.farStart.GetValueOrDefault(defaults.farStart!.Value);
        var farEnd = math.max(farStart + 0.01f, dofSettings.farEnd.GetValueOrDefault(defaults.farEnd!.Value));
        var maxBokehRadius = math.clamp(dofSettings.maxBokehRadius.GetValueOrDefault(defaults.maxBokehRadius!.Value), 2.0f, 32.0f);
        var sampleCount = (uint)math.clamp(dofSettings.sampleCount.GetValueOrDefault(defaults.sampleCount!.Value), 8, 64);

        var halfSize = new uint2(Math.Max(1u, (viewSize.x + 1u) / 2u), Math.Max(1u, (viewSize.y + 1u) / 2u));
        var stbnTex = _lightingPipelineResource.stbnTexture;

        Identifier<RGTexture> cocTex;
        using (var builder = renderGraph.AddComputeRenderPass<DofCocPassData>("DepthOfFieldCoC"))
        {
            cocTex = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "DofCoC");
            builder.UseTexture(depth, AccessFlags.Read);
            builder.UseTexture(cocTex, AccessFlags.WriteAll);

            builder.SetPassData(new DofCocPassData
            {
                shader = _postProcessPipelineResource.dofCocShader,
                viewSize = viewSize,
                depthSrc = depth,
                cocDst = cocTex,
                mode = mode,
                focusDistance = focusDistance,
                aperture = aperture,
                focalLength = focalLength,
                sensorHeightMM = sensorHeightMM,
                nearStart = nearStart,
                nearEnd = nearEnd,
                farStart = farStart,
                farEnd = farEnd,
                maxBokehRadius = maxBokehRadius,
            });

            builder.SetRenderFunc<DofCocPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessDepthOfFieldCoCShaderProperties
                {
                    depthSrc = ctx.GetActualBindlessIndex(passData.depthSrc, BindlessAccess.ShaderResource),
                    cocDst = ctx.GetActualBindlessIndex(passData.cocDst, BindlessAccess.UnorderedAccess),
                    mode = (uint)passData.mode,
                    focusDistance = passData.focusDistance,
                    aperture = passData.aperture,
                    focalLength = passData.focalLength,
                    sensorHeightMM = passData.sensorHeightMM,
                    nearStart = passData.nearStart,
                    nearEnd = passData.nearEnd,
                    farStart = passData.farStart,
                    farEnd = passData.farEnd,
                    maxBokehRadius = passData.maxBokehRadius,
                    renderSize = passData.viewSize,
                });

                ctx.DispatchCompute((passData.viewSize.x + 7u) / 8u, (passData.viewSize.y + 7u) / 8u, 1u);
            });
        }

        Identifier<RGTexture> prefilterTex;
        Identifier<RGTexture> nearCocTex;
        using (var builder = renderGraph.AddComputeRenderPass<DofPrefilterPassData>("DepthOfFieldPrefilter"))
        {
            prefilterTex = builder.CreateTexture(RGTextureDesc.Absolute(halfSize.x, halfSize.y, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "DofPrefilter");
            nearCocTex = builder.CreateTexture(RGTextureDesc.Absolute(halfSize.x, halfSize.y, TextureFormat.R16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "DofNearCoc");
            builder.UseTexture(color, AccessFlags.Read);
            builder.UseTexture(cocTex, AccessFlags.Read);
            builder.UseTexture(prefilterTex, AccessFlags.WriteAll);
            builder.UseTexture(nearCocTex, AccessFlags.WriteAll);

            builder.SetPassData(new DofPrefilterPassData
            {
                shader = _postProcessPipelineResource.dofPrefilterShader,
                fullSize = viewSize,
                halfSize = halfSize,
                colorSrc = color,
                cocSrc = cocTex,
                prefilterDst = prefilterTex,
                nearCocDst = nearCocTex,
            });

            builder.SetRenderFunc<DofPrefilterPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessDepthOfFieldPrefilterShaderProperties
                {
                    colorSrc = ctx.GetActualBindlessIndex(passData.colorSrc, BindlessAccess.ShaderResource),
                    cocSrc = ctx.GetActualBindlessIndex(passData.cocSrc, BindlessAccess.ShaderResource),
                    prefilterDst = ctx.GetActualBindlessIndex(passData.prefilterDst, BindlessAccess.UnorderedAccess),
                    nearCocDst = ctx.GetActualBindlessIndex(passData.nearCocDst, BindlessAccess.UnorderedAccess),
                    fullSize = passData.fullSize,
                    halfSize = passData.halfSize,
                });

                ctx.DispatchCompute((passData.halfSize.x + 7u) / 8u, (passData.halfSize.y + 7u) / 8u, 1u);
            });
        }

        Identifier<RGTexture> nearBokehTex;
        Identifier<RGTexture> farBokehTex;
        using (var builder = renderGraph.AddComputeRenderPass<DofGatherPassData>("DepthOfFieldGather"))
        {
            nearBokehTex = builder.CreateTexture(RGTextureDesc.Absolute(halfSize.x, halfSize.y, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "DofNearBokeh");
            farBokehTex = builder.CreateTexture(RGTextureDesc.Absolute(halfSize.x, halfSize.y, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "DofFarBokeh");
            builder.UseTexture(prefilterTex, AccessFlags.Read);
            builder.UseTexture(nearCocTex, AccessFlags.Read);
            builder.UseTexture(nearBokehTex, AccessFlags.WriteAll);
            builder.UseTexture(farBokehTex, AccessFlags.WriteAll);

            builder.SetPassData(new DofGatherPassData
            {
                shader = _postProcessPipelineResource.dofGatherShader,
                stbnTexture = stbnTex,
                halfSize = halfSize,
                prefilterSrc = prefilterTex,
                nearCocSrc = nearCocTex,
                nearDst = nearBokehTex,
                farDst = farBokehTex,
                maxBokehRadius = maxBokehRadius,
                sampleCount = sampleCount,
                frameIndex = frameIndex,
            });

            builder.SetRenderFunc<DofGatherPassData>(static (ref readonly passData, ctx) =>
            {
                var stbnSrv = passData.stbnTexture.IsValid
                    ? ctx.ResourceDatabase.GetBindlessIndex(passData.stbnTexture.AsResource(), BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;

                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessDepthOfFieldGatherShaderProperties
                {
                    prefilterSrc = ctx.GetActualBindlessIndex(passData.prefilterSrc, BindlessAccess.ShaderResource),
                    nearCocSrc = ctx.GetActualBindlessIndex(passData.nearCocSrc, BindlessAccess.ShaderResource),
                    stbnTexture = stbnSrv,
                    nearDst = ctx.GetActualBindlessIndex(passData.nearDst, BindlessAccess.UnorderedAccess),
                    farDst = ctx.GetActualBindlessIndex(passData.farDst, BindlessAccess.UnorderedAccess),
                    maxBokehRadius = passData.maxBokehRadius,
                    sampleCount = passData.sampleCount,
                    frameIndex = passData.frameIndex,
                    halfSize = passData.halfSize,
                });

                ctx.DispatchCompute((passData.halfSize.x + 7u) / 8u, (passData.halfSize.y + 7u) / 8u, 1u);
            });
        }

        Identifier<RGTexture> combineTex;
        using (var builder = renderGraph.AddComputeRenderPass<DofCombinePassData>("DepthOfFieldCombine"))
        {
            combineTex = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "DofCombine");
            builder.UseTexture(color, AccessFlags.Read);
            builder.UseTexture(cocTex, AccessFlags.Read);
            builder.UseTexture(nearBokehTex, AccessFlags.Read);
            builder.UseTexture(farBokehTex, AccessFlags.Read);
            builder.UseTexture(combineTex, AccessFlags.WriteAll);

            builder.SetPassData(new DofCombinePassData
            {
                shader = _postProcessPipelineResource.dofCombineShader,
                viewSize = viewSize,
                sharpSrc = color,
                cocSrc = cocTex,
                nearSrc = nearBokehTex,
                farSrc = farBokehTex,
                dst = combineTex,
            });

            builder.SetRenderFunc<DofCombinePassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessDepthOfFieldCombineShaderProperties
                {
                    sharpSrc = ctx.GetActualBindlessIndex(passData.sharpSrc, BindlessAccess.ShaderResource),
                    cocSrc = ctx.GetActualBindlessIndex(passData.cocSrc, BindlessAccess.ShaderResource),
                    nearSrc = ctx.GetActualBindlessIndex(passData.nearSrc, BindlessAccess.ShaderResource),
                    farSrc = ctx.GetActualBindlessIndex(passData.farSrc, BindlessAccess.ShaderResource),
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    renderSize = passData.viewSize,
                });

                ctx.DispatchCompute((passData.viewSize.x + 7u) / 8u, (passData.viewSize.y + 7u) / 8u, 1u);
            });
        }

        return combineTex;
    }

    private Identifier<RGTexture> AddMotionBlurPass(RenderGraph renderGraph, in MotionBlurSettings mbSettings, uint2 viewSize, Identifier<RGTexture> color, Identifier<RGTexture> depth, Identifier<RGTexture> motionVectors, uint frameIndex)
    {
        var defaults = MotionBlurSettings.Default;
        var enabled = mbSettings.enabled.GetValueOrDefault(defaults.enabled!.Value);
        var intensity = math.clamp(mbSettings.intensity.GetValueOrDefault(defaults.intensity!.Value), 0.0f, 2.0f);
        if (!enabled ||
            intensity <= 0.0f ||
            !_postProcessPipelineResource.motionBlurTileMaxShader.IsValid ||
            !_postProcessPipelineResource.motionBlurNeighborMaxShader.IsValid ||
            !_postProcessPipelineResource.motionBlurGatherShader.IsValid)
        {
            return color;
        }

        var maxVelocityPixels = math.clamp(mbSettings.maxVelocityPixels.GetValueOrDefault(defaults.maxVelocityPixels!.Value), 4.0f, 96.0f);
        var sampleCount = (uint)math.clamp(mbSettings.sampleCount.GetValueOrDefault(defaults.sampleCount!.Value), 3, 31);
        var tileCount = new uint2(Math.Max(1u, (viewSize.x + 15u) / 16u), Math.Max(1u, (viewSize.y + 15u) / 16u));

        Identifier<RGTexture> tileMaxTex;
        using (var builder = renderGraph.AddComputeRenderPass<MotionBlurTileMaxPassData>("MotionBlurTileMax"))
        {
            tileMaxTex = builder.CreateTexture(RGTextureDesc.Absolute(tileCount.x, tileCount.y, TextureFormat.R16G16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "MotionBlurTileMax");
            builder.UseTexture(motionVectors, AccessFlags.Read);
            builder.UseTexture(depth, AccessFlags.Read);
            builder.UseTexture(tileMaxTex, AccessFlags.WriteAll);

            builder.SetPassData(new MotionBlurTileMaxPassData
            {
                shader = _postProcessPipelineResource.motionBlurTileMaxShader,
                viewSize = viewSize,
                tileCount = tileCount,
                motionVectorSrc = motionVectors,
                depthSrc = depth,
                tileMaxDst = tileMaxTex,
                intensity = intensity,
                maxVelocityPixels = maxVelocityPixels,
            });

            builder.SetRenderFunc<MotionBlurTileMaxPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessMotionBlurTileMaxShaderProperties
                {
                    motionVectorSrc = ctx.GetActualBindlessIndex(passData.motionVectorSrc, BindlessAccess.ShaderResource),
                    depthSrc = ctx.GetActualBindlessIndex(passData.depthSrc, BindlessAccess.ShaderResource),
                    tileMaxDst = ctx.GetActualBindlessIndex(passData.tileMaxDst, BindlessAccess.UnorderedAccess),
                    intensity = passData.intensity,
                    maxVelocityPixels = passData.maxVelocityPixels,
                    renderSize = passData.viewSize,
                    tileCount = passData.tileCount,
                });

                ctx.DispatchCompute(passData.tileCount.x, passData.tileCount.y, 1u);
            });
        }

        Identifier<RGTexture> neighborMaxTex;
        using (var builder = renderGraph.AddComputeRenderPass<MotionBlurNeighborMaxPassData>("MotionBlurNeighborMax"))
        {
            neighborMaxTex = builder.CreateTexture(RGTextureDesc.Absolute(tileCount.x, tileCount.y, TextureFormat.R16G16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "MotionBlurNeighborMax");
            builder.UseTexture(tileMaxTex, AccessFlags.Read);
            builder.UseTexture(neighborMaxTex, AccessFlags.WriteAll);

            builder.SetPassData(new MotionBlurNeighborMaxPassData
            {
                shader = _postProcessPipelineResource.motionBlurNeighborMaxShader,
                tileCount = tileCount,
                tileMaxSrc = tileMaxTex,
                neighborMaxDst = neighborMaxTex,
            });

            builder.SetRenderFunc<MotionBlurNeighborMaxPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessMotionBlurNeighborMaxShaderProperties
                {
                    tileMaxSrc = ctx.GetActualBindlessIndex(passData.tileMaxSrc, BindlessAccess.ShaderResource),
                    neighborMaxDst = ctx.GetActualBindlessIndex(passData.neighborMaxDst, BindlessAccess.UnorderedAccess),
                    tileCount = passData.tileCount,
                });

                ctx.DispatchCompute((passData.tileCount.x + 7u) / 8u, (passData.tileCount.y + 7u) / 8u, 1u);
            });
        }

        Identifier<RGTexture> mbOutput;
        using (var builder = renderGraph.AddComputeRenderPass<MotionBlurGatherPassData>("MotionBlurGather"))
        {
            mbOutput = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R16G16B16A16_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "MotionBlurOutput");
            builder.UseTexture(color, AccessFlags.Read);
            builder.UseTexture(depth, AccessFlags.Read);
            builder.UseTexture(motionVectors, AccessFlags.Read);
            builder.UseTexture(neighborMaxTex, AccessFlags.Read);
            builder.UseTexture(mbOutput, AccessFlags.WriteAll);

            builder.SetPassData(new MotionBlurGatherPassData
            {
                shader = _postProcessPipelineResource.motionBlurGatherShader,
                stbnTexture = _lightingPipelineResource.stbnTexture,
                viewSize = viewSize,
                tileCount = tileCount,
                colorSrc = color,
                depthSrc = depth,
                motionVectorSrc = motionVectors,
                neighborMaxSrc = neighborMaxTex,
                dst = mbOutput,
                intensity = intensity,
                maxVelocityPixels = maxVelocityPixels,
                sampleCount = sampleCount,
                frameIndex = frameIndex,
            });

            builder.SetRenderFunc<MotionBlurGatherPassData>(static (ref readonly passData, ctx) =>
            {
                var stbnSrv = passData.stbnTexture.IsValid
                    ? ctx.ResourceDatabase.GetBindlessIndex(passData.stbnTexture.AsResource(), BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;

                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessMotionBlurGatherShaderProperties
                {
                    colorSrc = ctx.GetActualBindlessIndex(passData.colorSrc, BindlessAccess.ShaderResource),
                    depthSrc = ctx.GetActualBindlessIndex(passData.depthSrc, BindlessAccess.ShaderResource),
                    motionVectorSrc = ctx.GetActualBindlessIndex(passData.motionVectorSrc, BindlessAccess.ShaderResource),
                    neighborMaxSrc = ctx.GetActualBindlessIndex(passData.neighborMaxSrc, BindlessAccess.ShaderResource),
                    stbnTexture = stbnSrv,
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    intensity = passData.intensity,
                    maxVelocityPixels = passData.maxVelocityPixels,
                    sampleCount = passData.sampleCount,
                    frameIndex = passData.frameIndex,
                    renderSize = passData.viewSize,
                    tileCount = passData.tileCount,
                });

                ctx.DispatchCompute((passData.viewSize.x + 7u) / 8u, (passData.viewSize.y + 7u) / 8u, 1u);
            });
        }

        return mbOutput;
    }

    private void AddBloomAndLensFlarePasses(RenderGraph renderGraph, in BloomSettings bloomSettings, in ScreenSpaceLensFlareSettings flareSettings, uint2 viewSize, uint viewId, Identifier<RGTexture> color, Identifier<RGBuffer> persistentViewStateBuffer, out Identifier<RGTexture> bloomResult, out Identifier<RGTexture> lensFlareResult)
    {
        bloomResult = Identifier<RGTexture>.Invalid;
        lensFlareResult = Identifier<RGTexture>.Invalid;

        var bloomDefaults = BloomSettings.Default;
        var flareDefaults = ScreenSpaceLensFlareSettings.Default;

        var bloomIntensity = math.max(bloomSettings.intensity.GetValueOrDefault(bloomDefaults.intensity!.Value), 0.0f);
        var flareEnabled = flareSettings.enabled.GetValueOrDefault(flareDefaults.enabled!.Value);
        var flareIntensity = math.max(flareSettings.intensity.GetValueOrDefault(flareDefaults.intensity!.Value), 0.0f);
        var needLensFlare = flareEnabled && flareIntensity > 0.0f && _postProcessPipelineResource.lensFlareScreenSpaceShader.IsValid;
        var needBloom = (bloomIntensity > 0.0f || needLensFlare)
            && _postProcessPipelineResource.bloomPrefilterShader.IsValid
            && _postProcessPipelineResource.bloomDownsampleShader.IsValid
            && _postProcessPipelineResource.bloomUpsampleShader.IsValid;

        if (!needBloom)
        {
            return;
        }

        const int MAX_BLOOM_MIPS = 6;
        var maxDim = Math.Max(viewSize.x, viewSize.y);
        var mipCount = Math.Clamp((int)Math.Floor(Math.Log2(Math.Max(maxDim, 2u))) - 2, 1, MAX_BLOOM_MIPS);

        var threshold = math.max(bloomSettings.threshold.GetValueOrDefault(bloomDefaults.threshold!.Value), 0.0f);
        var scatter = math.clamp(bloomSettings.scatter.GetValueOrDefault(bloomDefaults.scatter!.Value), 0.0f, 1.0f);
        var clampMax = math.max(bloomSettings.clamp.GetValueOrDefault(bloomDefaults.clamp!.Value), 1.0f);
        var highQuality = bloomSettings.highQuality.GetValueOrDefault(bloomDefaults.highQuality!.Value) ? 1u : 0u;

        Span<Identifier<RGTexture>> downMips = stackalloc Identifier<RGTexture>[MAX_BLOOM_MIPS];
        Span<uint2> mipSizes = stackalloc uint2[MAX_BLOOM_MIPS];

        var curW = Math.Max(1u, viewSize.x / 2u);
        var curH = Math.Max(1u, viewSize.y / 2u);
        for (var i = 0; i < mipCount; i++)
        {
            mipSizes[i] = new uint2(curW, curH);
            curW = Math.Max(1u, curW / 2u);
            curH = Math.Max(1u, curH / 2u);
        }

        using (var builder = renderGraph.AddComputeRenderPass<BloomPrefilterPassData>("BloomPrefilter"))
        {
            downMips[0] = builder.CreateTexture(RGTextureDesc.Absolute(mipSizes[0].x, mipSizes[0].y, TextureFormat.R11G11B10_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "BloomMip0");
            builder.UseTexture(color, AccessFlags.Read);
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(downMips[0], AccessFlags.WriteAll);

            builder.SetPassData(new BloomPrefilterPassData
            {
                shader = _postProcessPipelineResource.bloomPrefilterShader,
                srcSize = viewSize,
                dstSize = mipSizes[0],
                src = color,
                dst = downMips[0],
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                threshold = threshold,
                clampMax = clampMax,
                highQuality = highQuality,
            });

            builder.SetRenderFunc<BloomPrefilterPassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessBloomPrefilterShaderProperties
                {
                    src = ctx.GetActualBindlessIndex(passData.src, BindlessAccess.ShaderResource),
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource),
                    viewId = passData.viewId,
                    threshold = passData.threshold,
                    clampMax = passData.clampMax,
                    highQuality = passData.highQuality,
                    srcSize = passData.srcSize,
                    dstSize = passData.dstSize,
                });

                ctx.DispatchCompute((passData.dstSize.x + 7u) / 8u, (passData.dstSize.y + 7u) / 8u, 1u);
            });
        }

        for (var i = 1; i < mipCount; i++)
        {
            using var builder = renderGraph.AddComputeRenderPass<BloomDownsamplePassData>("BloomDownsample");
            downMips[i] = builder.CreateTexture(RGTextureDesc.Absolute(mipSizes[i].x, mipSizes[i].y, TextureFormat.R11G11B10_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "BloomDownMip");
            builder.UseTexture(downMips[i - 1], AccessFlags.Read);
            builder.UseTexture(downMips[i], AccessFlags.WriteAll);

            builder.SetPassData(new BloomDownsamplePassData
            {
                shader = _postProcessPipelineResource.bloomDownsampleShader,
                srcSize = mipSizes[i - 1],
                dstSize = mipSizes[i],
                src = downMips[i - 1],
                dst = downMips[i],
                highQuality = highQuality,
            });

            builder.SetRenderFunc<BloomDownsamplePassData>(static (ref readonly passData, ctx) =>
            {
                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessBloomDownsampleShaderProperties
                {
                    src = ctx.GetActualBindlessIndex(passData.src, BindlessAccess.ShaderResource),
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    highQuality = passData.highQuality,
                    srcSize = passData.srcSize,
                    dstSize = passData.dstSize,
                });

                ctx.DispatchCompute((passData.dstSize.x + 7u) / 8u, (passData.dstSize.y + 7u) / 8u, 1u);
            });
        }

        if (bloomIntensity > 0.0f)
        {
            var currentUp = downMips[mipCount - 1];
            for (var i = mipCount - 2; i >= 0; i--)
            {
                using var builder = renderGraph.AddComputeRenderPass<BloomUpsamplePassData>("BloomUpsample");
                var upMip = builder.CreateTexture(RGTextureDesc.Absolute(mipSizes[i].x, mipSizes[i].y, TextureFormat.R11G11B10_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "BloomUpMip");
                builder.UseTexture(downMips[i], AccessFlags.Read);
                builder.UseTexture(currentUp, AccessFlags.Read);
                builder.UseTexture(upMip, AccessFlags.WriteAll);

                builder.SetPassData(new BloomUpsamplePassData
                {
                    shader = _postProcessPipelineResource.bloomUpsampleShader,
                    lowSize = mipSizes[i + 1],
                    dstSize = mipSizes[i],
                    highSrc = downMips[i],
                    lowSrc = currentUp,
                    dst = upMip,
                    scatter = scatter,
                });

                builder.SetRenderFunc<BloomUpsamplePassData>(static (ref readonly passData, ctx) =>
                {
                    ctx.SetActiveCompute(passData.shader, 0);
                    ctx.SetPassProperties(new PostProcessBloomUpsampleShaderProperties
                    {
                        highSrc = ctx.GetActualBindlessIndex(passData.highSrc, BindlessAccess.ShaderResource),
                        lowSrc = ctx.GetActualBindlessIndex(passData.lowSrc, BindlessAccess.ShaderResource),
                        dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                        scatter = passData.scatter,
                        lowSize = passData.lowSize,
                        dstSize = passData.dstSize,
                    });

                    ctx.DispatchCompute((passData.dstSize.x + 7u) / 8u, (passData.dstSize.y + 7u) / 8u, 1u);
                });

                currentUp = upMip;
            }

            bloomResult = currentUp;
        }

        if (needLensFlare)
        {
            var flareMipIndex = Math.Min(2, mipCount - 1);
            var flareSrcMip = downMips[flareMipIndex];
            var flareSrcSize = mipSizes[flareMipIndex];
            var flareDstIndex = Math.Min(1, mipCount - 1);
            var flareDstSize = mipSizes[flareDstIndex];

            var flareThreshold = math.max(flareSettings.threshold.GetValueOrDefault(flareDefaults.threshold!.Value), 0.0f);
            var flareTint = flareSettings.tint.GetValueOrDefault(flareDefaults.tint!.Value);
            var firstFlare = math.max(flareSettings.firstFlareIntensity.GetValueOrDefault(flareDefaults.firstFlareIntensity!.Value), 0.0f);
            var secondaryFlare = math.max(flareSettings.secondaryFlareIntensity.GetValueOrDefault(flareDefaults.secondaryFlareIntensity!.Value), 0.0f);
            var haloIntensity = math.max(flareSettings.haloIntensity.GetValueOrDefault(flareDefaults.haloIntensity!.Value), 0.0f);
            var haloScale = math.clamp(flareSettings.haloScale.GetValueOrDefault(flareDefaults.haloScale!.Value), 0.1f, 3.0f);
            var chroma = math.clamp(flareSettings.chromaticAberration.GetValueOrDefault(flareDefaults.chromaticAberration!.Value), 0.0f, 1.0f);
            var streakIntensity = math.max(flareSettings.streakIntensity.GetValueOrDefault(flareDefaults.streakIntensity!.Value), 0.0f);
            var streakLength = math.clamp(flareSettings.streakLength.GetValueOrDefault(flareDefaults.streakLength!.Value), 0.0f, 1.0f);
            var streakOrientation = flareSettings.streakOrientation.GetValueOrDefault(flareDefaults.streakOrientation!.Value);
            var vignette = math.clamp(flareSettings.vignetteIntensity.GetValueOrDefault(flareDefaults.vignetteIntensity!.Value), 0.0f, 1.0f);

            var streakTex = Identifier<RGTexture>.Invalid;
            if (streakIntensity > 0.0f && streakLength > 0.0f)
            {
                using var builder = renderGraph.AddComputeRenderPass<LensFlarePassData>("LensFlareStreaks");
                streakTex = builder.CreateTexture(RGTextureDesc.Absolute(flareDstSize.x, flareDstSize.y, TextureFormat.R11G11B10_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "LensFlareStreaks");
                builder.UseTexture(flareSrcMip, AccessFlags.Read);
                builder.UseTexture(streakTex, AccessFlags.WriteAll);

                builder.SetPassData(new LensFlarePassData
                {
                    shader = _postProcessPipelineResource.lensFlareScreenSpaceShader,
                    srcSize = flareSrcSize,
                    dstSize = flareDstSize,
                    bloomMipSrc = flareSrcMip,
                    dst = streakTex,
                    threshold = flareThreshold,
                    streakLength = streakLength,
                    streakOrientation = streakOrientation,
                });

                builder.SetRenderFunc<LensFlarePassData>(static (ref readonly passData, ctx) =>
                {
                    ctx.SetActiveCompute(passData.shader, 0);
                    ctx.SetPassProperties(new PostProcessLensFlareScreenSpaceShaderProperties
                    {
                        bloomMipSrc = ctx.GetActualBindlessIndex(passData.bloomMipSrc, BindlessAccess.ShaderResource),
                        dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                        threshold = passData.threshold,
                        streakLength = passData.streakLength,
                        streakOrientation = passData.streakOrientation,
                        srcSize = passData.srcSize,
                        dstSize = passData.dstSize,
                    });

                    ctx.DispatchCompute((passData.dstSize.x + 7u) / 8u, (passData.dstSize.y + 7u) / 8u, 1u);
                });
            }

            using (var builder = renderGraph.AddComputeRenderPass<LensFlarePassData>("LensFlareCompose"))
            {
                lensFlareResult = builder.CreateTexture(RGTextureDesc.Absolute(flareDstSize.x, flareDstSize.y, TextureFormat.R11G11B10_Float, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess), "LensFlareOutput");
                builder.UseTexture(flareSrcMip, AccessFlags.Read);
                if (streakTex.IsValid)
                {
                    builder.UseTexture(streakTex, AccessFlags.Read);
                }
                builder.UseTexture(lensFlareResult, AccessFlags.WriteAll);

                builder.SetPassData(new LensFlarePassData
                {
                    shader = _postProcessPipelineResource.lensFlareScreenSpaceShader,
                    srcSize = flareSrcSize,
                    dstSize = flareDstSize,
                    bloomMipSrc = flareSrcMip,
                    streakSrc = streakTex,
                    dst = lensFlareResult,
                    tint = flareTint,
                    threshold = flareThreshold,
                    intensity = flareIntensity,
                    firstFlareIntensity = firstFlare,
                    secondaryFlareIntensity = secondaryFlare,
                    haloIntensity = haloIntensity,
                    haloScale = haloScale,
                    chromaticAberration = chroma,
                    streakIntensity = streakIntensity,
                    streakLength = streakLength,
                    streakOrientation = streakOrientation,
                    vignetteIntensity = vignette,
                });

                builder.SetRenderFunc<LensFlarePassData>(static (ref readonly passData, ctx) =>
                {
                    var streakSrv = passData.streakSrc.IsValid
                        ? ctx.GetActualBindlessIndex(passData.streakSrc, BindlessAccess.ShaderResource)
                        : RHIUtility.INVALID_BINDLESS_INDEX;

                    ctx.SetActiveCompute(passData.shader, 1);
                    ctx.SetPassProperties(new PostProcessLensFlareScreenSpaceShaderProperties
                    {
                        bloomMipSrc = ctx.GetActualBindlessIndex(passData.bloomMipSrc, BindlessAccess.ShaderResource),
                        streakSrc = streakSrv,
                        dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                        tint = passData.tint,
                        threshold = passData.threshold,
                        intensity = passData.intensity,
                        firstFlareIntensity = passData.firstFlareIntensity,
                        secondaryFlareIntensity = passData.secondaryFlareIntensity,
                        haloIntensity = passData.haloIntensity,
                        haloScale = passData.haloScale,
                        chromaticAberration = passData.chromaticAberration,
                        streakIntensity = passData.streakIntensity,
                        streakLength = passData.streakLength,
                        streakOrientation = passData.streakOrientation,
                        vignetteIntensity = passData.vignetteIntensity,
                        srcSize = passData.srcSize,
                        dstSize = passData.dstSize,
                    });

                    ctx.DispatchCompute((passData.dstSize.x + 7u) / 8u, (passData.dstSize.y + 7u) / 8u, 1u);
                });
            }
        }
    }

    private Identifier<RGTexture> AddColorGradingLutPass(RenderGraph renderGraph, PostProcessViewResource ppResource, in ColorGradingSettings gradingSettings, in TonemapSettings tonemapSettings)
    {
        var gDef = ColorGradingSettings.Default;
        var enabled = gradingSettings.enabled.GetValueOrDefault(gDef.enabled!.Value);
        if (!enabled || !_postProcessPipelineResource.colorGradingLut3DShader.IsValid)
        {
            return Identifier<RGTexture>.Invalid;
        }

        ppResource.EnsureColorGradingLut();
        if (!ppResource.ColorGradingLut.IsValid)
        {
            return Identifier<RGTexture>.Invalid;
        }

        var tDef = TonemapSettings.Default;

        var resolved = new ResolvedGradingLutParams
        {
            tonemapMode = (uint)tonemapSettings.mode.GetValueOrDefault(tDef.mode!.Value),
            agxPunchy = tonemapSettings.punchy.GetValueOrDefault(tDef.punchy!.Value) ? 1u : 0u,
            postExposure = math.clamp(gradingSettings.postExposure.GetValueOrDefault(gDef.postExposure!.Value), -10.0f, 10.0f),
            temperature = math.clamp(gradingSettings.temperature.GetValueOrDefault(gDef.temperature!.Value), -100.0f, 100.0f),
            tint = math.clamp(gradingSettings.tint.GetValueOrDefault(gDef.tint!.Value), -100.0f, 100.0f),
            contrast = math.clamp(gradingSettings.contrast.GetValueOrDefault(gDef.contrast!.Value), -100.0f, 100.0f),
            hueShift = math.clamp(gradingSettings.hueShift.GetValueOrDefault(gDef.hueShift!.Value), -180.0f, 180.0f),
            saturation = math.clamp(gradingSettings.saturation.GetValueOrDefault(gDef.saturation!.Value), -100.0f, 100.0f),
            colorFilter = gradingSettings.colorFilter.GetValueOrDefault(gDef.colorFilter!.Value),
            lift = gradingSettings.lift.GetValueOrDefault(gDef.lift!.Value),
            gamma = gradingSettings.gamma.GetValueOrDefault(gDef.gamma!.Value),
            gain = gradingSettings.gain.GetValueOrDefault(gDef.gain!.Value),
            shadows = gradingSettings.shadows.GetValueOrDefault(gDef.shadows!.Value),
            midtones = gradingSettings.midtones.GetValueOrDefault(gDef.midtones!.Value),
            highlights = gradingSettings.highlights.GetValueOrDefault(gDef.highlights!.Value),
            shadowsStart = math.clamp(gradingSettings.shadowsStart.GetValueOrDefault(gDef.shadowsStart!.Value), 0.0f, 1.0f),
            shadowsEnd = math.clamp(gradingSettings.shadowsEnd.GetValueOrDefault(gDef.shadowsEnd!.Value), 0.0f, 1.0f),
            highlightsStart = math.clamp(gradingSettings.highlightsStart.GetValueOrDefault(gDef.highlightsStart!.Value), 0.0f, 1.0f),
            highlightsEnd = math.clamp(gradingSettings.highlightsEnd.GetValueOrDefault(gDef.highlightsEnd!.Value), 0.0f, 1.0f),
            channelMixerRed = gradingSettings.channelMixerRed.GetValueOrDefault(gDef.channelMixerRed!.Value),
            channelMixerGreen = gradingSettings.channelMixerGreen.GetValueOrDefault(gDef.channelMixerGreen!.Value),
            channelMixerBlue = gradingSettings.channelMixerBlue.GetValueOrDefault(gDef.channelMixerBlue!.Value),
            splitToningShadows = gradingSettings.splitToningShadows.GetValueOrDefault(gDef.splitToningShadows!.Value),
            splitToningHighlights = gradingSettings.splitToningHighlights.GetValueOrDefault(gDef.splitToningHighlights!.Value),
            splitToningBalance = math.clamp(gradingSettings.splitToningBalance.GetValueOrDefault(gDef.splitToningBalance!.Value), -100.0f, 100.0f),
            userLut = gradingSettings.userLut.GetValueOrDefault(gDef.userLut!.Value),
            userLutContribution = math.clamp(gradingSettings.userLutContribution.GetValueOrDefault(gDef.userLutContribution!.Value), 0.0f, 1.0f),
        };

        var hash = XxHash64.HashToUInt64(MemoryMarshal.AsBytes(new ReadOnlySpan<ResolvedGradingLutParams>(in resolved)));
        var lutTex = renderGraph.ImportTexture(ppResource.ColorGradingLut, ResourceBarrierData.Common, ResourceBarrierData.Common);

        if (ppResource.HasValidLut && ppResource.LastLutHash == hash)
        {
            return lutTex;
        }

        using (var builder = renderGraph.AddComputeRenderPass<ColorGradingLutPassData>("ColorGradingLut3D"))
        {
            builder.AllowPassCulling(false);
            builder.UseTexture(lutTex, AccessFlags.WriteAll);

            builder.SetPassData(new ColorGradingLutPassData
            {
                shader = _postProcessPipelineResource.colorGradingLut3DShader,
                lutDst = lutTex,
                lutParams = resolved,
            });

            builder.SetRenderFunc<ColorGradingLutPassData>(static (ref readonly passData, ctx) =>
            {
                var p = passData.lutParams;
                var userLutSrv = p.userLut.IsValid
                    ? ctx.ResourceDatabase.GetBindlessIndex(p.userLut.AsResource(), BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;

                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessColorGradingLut3DShaderProperties
                {
                    userLut = userLutSrv,
                    lutDst = ctx.GetActualBindlessIndex(passData.lutDst, BindlessAccess.UnorderedAccess),
                    tonemapMode = p.tonemapMode,
                    agxPunchy = p.agxPunchy,
                    lutSize = PostProcessViewResource.COLOR_GRADING_LUT_SIZE,
                    postExposure = p.postExposure,
                    temperature = p.temperature,
                    tint = p.tint,
                    contrast = p.contrast,
                    hueShift = p.hueShift,
                    colorFilter = p.colorFilter,
                    saturation = p.saturation,
                    lift = p.lift,
                    gamma = p.gamma,
                    gain = p.gain,
                    shadows = p.shadows,
                    midtones = p.midtones,
                    highlights = p.highlights,
                    shadowsStart = p.shadowsStart,
                    shadowsEnd = p.shadowsEnd,
                    highlightsStart = p.highlightsStart,
                    highlightsEnd = p.highlightsEnd,
                    channelMixerRed = p.channelMixerRed,
                    userLutContribution = p.userLutContribution,
                    channelMixerGreen = p.channelMixerGreen,
                    splitToningBalance = p.splitToningBalance,
                    channelMixerBlue = p.channelMixerBlue,
                    splitToningShadows = p.splitToningShadows,
                    splitToningHighlights = p.splitToningHighlights,
                });

                const uint GROUPS = (PostProcessViewResource.COLOR_GRADING_LUT_SIZE + 3u) / 4u;
                ctx.DispatchCompute(GROUPS, GROUPS, GROUPS);
            });
        }

        ppResource.HasValidLut = true;
        ppResource.LastLutHash = hash;
        return lutTex;
    }

    private Identifier<RGTexture> AddPostProcessPass(RenderGraph renderGraph, GPUViewContext viewContext, in RenderRequest request, GhostRenderPayload payload, uint2 viewSize, uint viewId, Identifier<RGTexture> color, Identifier<RGTexture> depth, Identifier<RGTexture> motionVectors, Identifier<RGBuffer> persistentViewStateBuffer, ulong frameNumber, bool useFinal8BitDither)
    {
        var ppResource = viewContext.GetOrCreateResource<PostProcessViewResource, PostProcessViewResource.Desc>(new PostProcessViewResource.Desc { renderSize = viewSize });

        ref readonly var taaSettings = ref payload.GetViewVolumeData<TaaSettings>(viewId);
        ref readonly var sharpenSettings = ref payload.GetViewVolumeData<SharpenSettings>(viewId);
        ref readonly var dofSettings = ref payload.GetViewVolumeData<DepthOfFieldSettings>(viewId);
        ref readonly var mbSettings = ref payload.GetViewVolumeData<MotionBlurSettings>(viewId);
        ref readonly var bloomSettings = ref payload.GetViewVolumeData<BloomSettings>(viewId);
        ref readonly var flareSettings = ref payload.GetViewVolumeData<ScreenSpaceLensFlareSettings>(viewId);
        ref readonly var gradingSettings = ref payload.GetViewVolumeData<ColorGradingSettings>(viewId);
        ref readonly var caSettings = ref payload.GetViewVolumeData<ChromaticAberrationSettings>(viewId);
        ref readonly var vignetteSettings = ref payload.GetViewVolumeData<VignetteSettings>(viewId);
        ref readonly var grainSettings = ref payload.GetViewVolumeData<FilmGrainSettings>(viewId);
        ref readonly var tonemapSettings = ref payload.GetViewVolumeData<TonemapSettings>(viewId);

        var currentColor = AddTaaPass(renderGraph, ppResource, in taaSettings, viewSize, viewId, color, depth, motionVectors, persistentViewStateBuffer);
        currentColor = AddCasPass(renderGraph, in sharpenSettings, viewSize, viewId, currentColor, persistentViewStateBuffer);
        currentColor = AddDepthOfFieldPass(renderGraph, in request, in dofSettings, viewSize, currentColor, depth, (uint)frameNumber);
        currentColor = AddMotionBlurPass(renderGraph, in mbSettings, viewSize, currentColor, depth, motionVectors, (uint)frameNumber);
        AddBloomAndLensFlarePasses(renderGraph, in bloomSettings, in flareSettings, viewSize, viewId, currentColor, persistentViewStateBuffer, out var bloomTex, out var lensFlareTex);
        var lutTex = AddColorGradingLutPass(renderGraph, ppResource, in gradingSettings, in tonemapSettings);

        var bloomDefaults = BloomSettings.Default;
        var bloomIntensity = math.max(bloomSettings.intensity.GetValueOrDefault(bloomDefaults.intensity!.Value), 0.0f);
        var bloomTint = bloomSettings.tint.GetValueOrDefault(bloomDefaults.tint!.Value);
        var bloomDirtTex = bloomSettings.dirtTexture.GetValueOrDefault(bloomDefaults.dirtTexture!.Value);
        var bloomDirtIntensity = math.max(bloomSettings.dirtIntensity.GetValueOrDefault(bloomDefaults.dirtIntensity!.Value), 0.0f);

        var caDefaults = ChromaticAberrationSettings.Default;
        var caIntensity = math.clamp(caSettings.intensity.GetValueOrDefault(caDefaults.intensity!.Value), 0.0f, 1.0f);
        var caMaxSamples = (uint)math.clamp(caSettings.maxSamples.GetValueOrDefault(caDefaults.maxSamples!.Value), 3, 12);

        var vigDefaults = VignetteSettings.Default;
        var vigIntensity = math.clamp(vignetteSettings.intensity.GetValueOrDefault(vigDefaults.intensity!.Value), 0.0f, 1.0f);
        var vigColor = vignetteSettings.color.GetValueOrDefault(vigDefaults.color!.Value);
        var vigCenter = vignetteSettings.center.GetValueOrDefault(vigDefaults.center!.Value);
        var vigSmoothness = math.clamp(vignetteSettings.smoothness.GetValueOrDefault(vigDefaults.smoothness!.Value), 0.01f, 1.0f);
        var vigRoundness = math.clamp(vignetteSettings.roundness.GetValueOrDefault(vigDefaults.roundness!.Value), 0.0f, 1.0f);
        var vigRounded = vignetteSettings.rounded.GetValueOrDefault(vigDefaults.rounded!.Value) ? 1u : 0u;

        var grainDefaults = FilmGrainSettings.Default;
        var grainIntensity = math.clamp(grainSettings.intensity.GetValueOrDefault(grainDefaults.intensity!.Value), 0.0f, 1.0f);
        var grainResponse = math.clamp(grainSettings.response.GetValueOrDefault(grainDefaults.response!.Value), 0.0f, 1.0f);
        var grainSize = math.clamp(grainSettings.size.GetValueOrDefault(grainDefaults.size!.Value), 0.25f, 4.0f);

        var uberDitherScale = useFinal8BitDither ? 0.0f : (1.0f / 1023.0f);

        Identifier<RGTexture> intermediate;
        using (var builder = renderGraph.AddComputeRenderPass<UberPostPassData>("Uber Post"))
        {
            intermediate = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R10G10B10A2_UNorm, usage: TextureUsage.ShaderResource | TextureUsage.UnorderedAccess));

            builder.UseTexture(currentColor, AccessFlags.Read);
            if (bloomTex.IsValid)
            {
                builder.UseTexture(bloomTex, AccessFlags.Read);
            }
            if (lensFlareTex.IsValid)
            {
                builder.UseTexture(lensFlareTex, AccessFlags.Read);
            }
            if (lutTex.IsValid)
            {
                builder.UseTexture(lutTex, AccessFlags.Read);
            }
            builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
            builder.UseTexture(intermediate, AccessFlags.WriteAll);

            builder.SetPassData(new UberPostPassData
            {
                shader = _postProcessPipelineResource.uberPostShader,
                stbnTexture = _lightingPipelineResource.stbnTexture,
                viewSize = viewSize,

                src = currentColor,
                bloomSrc = bloomTex,
                bloomDirtTex = bloomDirtTex,
                lensFlareSrc = lensFlareTex,
                colorGradingLut = lutTex,
                dst = intermediate,
                persistentViewStateBuffer = persistentViewStateBuffer,
                viewId = viewId,
                tonemapMode = tonemapSettings.mode.GetValueOrDefault(TonemapSettings.Default.mode!.Value),
                agxPunchy = tonemapSettings.punchy.GetValueOrDefault(TonemapSettings.Default.punchy!.Value),
                bloomTint = bloomTint,
                bloomIntensity = bloomIntensity,
                bloomDirtIntensity = bloomDirtIntensity,
                caIntensity = caIntensity,
                caMaxSamples = caMaxSamples,
                vignetteColor = vigColor,
                vignetteIntensity = vigIntensity,
                vignetteCenter = vigCenter,
                vignetteSmoothness = vigSmoothness,
                vignetteRoundness = vigRoundness,
                vignetteRounded = vigRounded,
                filmGrainIntensity = grainIntensity,
                filmGrainResponse = grainResponse,
                filmGrainSize = grainSize,
                frameIndex = (uint)frameNumber,
                ditherScale = uberDitherScale,
            });

            builder.SetRenderFunc<UberPostPassData>(static (ref readonly passData, ctx) =>
            {
                var bloomSrv = passData.bloomSrc.IsValid
                    ? ctx.GetActualBindlessIndex(passData.bloomSrc, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var dirtSrv = passData.bloomDirtTex.IsValid
                    ? ctx.ResourceDatabase.GetBindlessIndex(passData.bloomDirtTex.AsResource(), BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var flareSrv = passData.lensFlareSrc.IsValid
                    ? ctx.GetActualBindlessIndex(passData.lensFlareSrc, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var lutSrv = passData.colorGradingLut.IsValid
                    ? ctx.GetActualBindlessIndex(passData.colorGradingLut, BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
                var stbnSrv = passData.stbnTexture.IsValid
                    ? ctx.ResourceDatabase.GetBindlessIndex(passData.stbnTexture.AsResource(), BindlessAccess.ShaderResource)
                    : RHIUtility.INVALID_BINDLESS_INDEX;

                ctx.SetActiveCompute(passData.shader, 0);
                ctx.SetPassProperties(new PostProcessUberPostShaderProperties
                {
                    src = ctx.GetActualBindlessIndex(passData.src, BindlessAccess.ShaderResource),
                    bloomSrc = bloomSrv,
                    bloomDirtTex = dirtSrv,
                    lensFlareSrc = flareSrv,
                    colorGradingLut = lutSrv,
                    stbnTexture = stbnSrv,
                    dst = ctx.GetActualBindlessIndex(passData.dst, BindlessAccess.UnorderedAccess),
                    persistentViewStateBufferSrv = ctx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource),
                    viewId = passData.viewId,
                    tonemapMode = (uint)passData.tonemapMode,
                    agxPunchy = passData.agxPunchy ? 1u : 0u,
                    bloomTint = passData.bloomTint,
                    bloomIntensity = passData.bloomIntensity,
                    bloomDirtIntensity = passData.bloomDirtIntensity,
                    caIntensity = passData.caIntensity,
                    caMaxSamples = passData.caMaxSamples,
                    lutSize = passData.colorGradingLut.IsValid ? PostProcessViewResource.COLOR_GRADING_LUT_SIZE : 0u,
                    vignetteColor = passData.vignetteColor,
                    vignetteIntensity = passData.vignetteIntensity,
                    vignetteCenter = passData.vignetteCenter,
                    vignetteSmoothness = passData.vignetteSmoothness,
                    vignetteRoundness = passData.vignetteRoundness,
                    vignetteRounded = passData.vignetteRounded,
                    filmGrainIntensity = passData.filmGrainIntensity,
                    filmGrainResponse = passData.filmGrainResponse,
                    filmGrainSize = passData.filmGrainSize,
                    frameIndex = passData.frameIndex,
                    ditherScale = passData.ditherScale,
                    renderSize = passData.viewSize,
                });

                ctx.DispatchCompute((passData.viewSize.x + 7) / 8, (passData.viewSize.y + 7) / 8, 1);
            });
        }

        return intermediate;
    }
}
