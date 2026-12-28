using Ghost.Core;
using Ghost.Engine.ShaderProperties;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private delegate Identifier<RGTexture> DebugViewRecorder(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize);

    private struct DebugVisualizePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> target;
        public uint debugMode;
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGBuffer> visibleMeshlets0;
        public Identifier<RGBuffer> visibleMeshlets1;
        public Identifier<RGBuffer> binOffsets0;
        public Identifier<RGBuffer> indirectArg0;
        public uint swArgsOffset;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGBuffer> tileShadingModelMask;
        public Identifier<RGBuffer> tileLightList;
        public Identifier<RGBuffer> clusterLightGrid;
        public Identifier<RGTexture> gbuffer0;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> gbuffer2;
        public Identifier<RGTexture> gbuffer3;
        public Identifier<RGTexture> gbuffer4;
        public Identifier<RGTexture> motionVectors;
        public Identifier<RGTexture> ssaoTexture;
        public Identifier<RGTexture> ssrTexture;
        public uint sliceCount;
    }

    private DebugViewRecorder?[] _debugViews = Array.Empty<DebugViewRecorder?>();

    private void InitializeDebugViews()
    {
        var values = Enum.GetValues<RenderPipelineDebugMode>();
        var maxIndex = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var index = (int)values[i];
            if (index > maxIndex)
            {
                maxIndex = index;
            }
        }

        _debugViews = new DebugViewRecorder?[maxIndex + 1];

        RegisterDebugView(RenderPipelineDebugMode.Meshlet, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.MeshletLod, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Primitive, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.InstanceId, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.HwVsSwRaster, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.EarlyZVsLateZ, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Depth, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.TileClassification, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.TileLightHeatmap, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.ClusterLightHeatmap, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Albedo, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.WorldNormal, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Roughness, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Metallic, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.MaterialAO, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Emissive, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.ShadingModel, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.MotionVectors, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.ScreenSpaceAO, RecordDebugVisualizePass);
        RegisterDebugView(RenderPipelineDebugMode.Ssr, RecordDebugVisualizePass);

        RegisterDebugView(RenderPipelineDebugMode.VsmPageStateHeatmap, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmClipmapLevels, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmStaticDynamicLayer, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmReceiverMask, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmInvalidation, RecordVsmDebugView);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RegisterDebugView(RenderPipelineDebugMode mode, DebugViewRecorder recorder)
    {
        var index = (int)mode;
        Logger.DebugAssert(mode != RenderPipelineDebugMode.None && (uint)index < (uint)_debugViews.Length, "Invalid debug view mode registration.");
        _debugViews[index] = recorder;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsDebugModeActive(RenderPipelineDebugMode mode) => _settings.DebugMode == mode;

    private Identifier<RGTexture> AddDebugViewPass(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize)
    {
        var mode = _settings.DebugMode;
        if (mode == RenderPipelineDebugMode.None)
        {
            return target;
        }

        var index = (int)mode;
        if ((uint)index >= (uint)_debugViews.Length)
        {
            return target;
        }

        var recorder = _debugViews[index];
        if (recorder == null)
        {
            return target;
        }

        return recorder(renderGraph, target, depthTexture, screenSize);
    }

    private Identifier<RGTexture> RecordDebugVisualizePass(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize)
    {
        _ = target;
        _ = screenSize;

        if (!_meshPipelineResource.debugVisualizeShader.IsValid)
        {
            return target;
        }

        ref readonly var visData = ref renderGraph.Blackboard.Get<GeometryVisibilityData>();
        ref readonly var tileData = ref renderGraph.Blackboard.TryGet<TileClassificationData>(out var hasTileData);
        ref readonly var gbufferData = ref renderGraph.Blackboard.TryGet<GBufferPassData>(out var hasGbufferData);
        ref readonly var clusterData = ref renderGraph.Blackboard.TryGet<ClusterLightData>(out var hasClusterData);
        ref readonly var ssaoData = ref renderGraph.Blackboard.TryGet<ScreenSpaceAoData>(out var hasSsaoData);
        ref readonly var ssrData = ref renderGraph.Blackboard.TryGet<SsrPassData>(out var hasSsrData);

        var mode = _settings.DebugMode;
        var needVis = mode <= RenderPipelineDebugMode.Depth || mode == RenderPipelineDebugMode.TileClassification;
        var needMask = mode == RenderPipelineDebugMode.TileClassification && hasTileData;
        var needTileLights = mode == RenderPipelineDebugMode.TileLightHeatmap && hasGbufferData;
        var needClusterLights = mode == RenderPipelineDebugMode.ClusterLightHeatmap && hasClusterData;
        var needGbuffer = mode >= RenderPipelineDebugMode.Albedo && mode <= RenderPipelineDebugMode.MotionVectors && hasGbufferData;
        var needSsao = mode == RenderPipelineDebugMode.ScreenSpaceAO && hasSsaoData;
        var needSsr = mode == RenderPipelineDebugMode.Ssr && hasSsrData;

        using var builder = renderGraph.AddComputeRenderPass<DebugVisualizePassData>("DebugVisualize");

        var outputDesc = RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R8G8B8A8_UNorm,
            clearAtFirstUse: false,
            discardAtLastUse: true,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var outputTex = builder.CreateTexture(in outputDesc, "DebugVisualizeOutput");

        var visBuffer = needVis ? visData.visBuffer : Identifier<RGTexture>.Invalid;
        var visibleMeshlets0 = needVis ? visData.visibleMeshlets0 : Identifier<RGBuffer>.Invalid;
        var visibleMeshlets1 = needVis ? visData.visibleMeshlets1 : Identifier<RGBuffer>.Invalid;
        var binOffsets0 = mode == RenderPipelineDebugMode.HwVsSwRaster ? visData.binOffsets0 : Identifier<RGBuffer>.Invalid;
        var indirectArg0 = mode == RenderPipelineDebugMode.HwVsSwRaster ? visData.indirectArg0 : Identifier<RGBuffer>.Invalid;
        var tileMask = needMask ? tileData.tileShadingModelMaskBuffer : Identifier<RGBuffer>.Invalid;
        var tileLightList = needTileLights ? gbufferData.tileLightList : Identifier<RGBuffer>.Invalid;
        var clusterLightGrid = needClusterLights ? clusterData.clusterLightGrid : Identifier<RGBuffer>.Invalid;
        var gb0 = needGbuffer ? gbufferData.gbuffer.GBuffer0 : Identifier<RGTexture>.Invalid;
        var gb1 = needGbuffer ? gbufferData.gbuffer.GBuffer1 : Identifier<RGTexture>.Invalid;
        var gb2 = needGbuffer ? gbufferData.gbuffer.GBuffer2 : Identifier<RGTexture>.Invalid;
        var gb3 = needGbuffer ? gbufferData.gbuffer.GBuffer3 : Identifier<RGTexture>.Invalid;
        var gb4 = needGbuffer ? gbufferData.gbuffer.GBuffer4 : Identifier<RGTexture>.Invalid;
        var motionVectors = needGbuffer && mode == RenderPipelineDebugMode.MotionVectors ? gbufferData.gbuffer.MotionVectors : Identifier<RGTexture>.Invalid;
        var ssaoTex = needSsao ? ssaoData.ssaoTexture : Identifier<RGTexture>.Invalid;
        var ssrTex = needSsr ? ssrData.ssrTexture : Identifier<RGTexture>.Invalid;

        builder.UseTexture(outputTex, AccessFlags.WriteAll);
        builder.UseTexture(depthTexture, AccessFlags.Read);
        builder.UseTexture(visBuffer, AccessFlags.Read);
        builder.UseBuffer(visibleMeshlets0, AccessFlags.Read);
        builder.UseBuffer(visibleMeshlets1, AccessFlags.Read);
        builder.UseBuffer(binOffsets0, AccessFlags.Read);
        builder.UseBuffer(indirectArg0, AccessFlags.Read);
        builder.UseBuffer(tileMask, AccessFlags.Read);
        builder.UseBuffer(tileLightList, AccessFlags.Read);
        builder.UseBuffer(clusterLightGrid, AccessFlags.Read);
        builder.UseTexture(gb0, AccessFlags.Read);
        builder.UseTexture(gb1, AccessFlags.Read);
        builder.UseTexture(gb2, AccessFlags.Read);
        builder.UseTexture(gb3, AccessFlags.Read);
        builder.UseTexture(gb4, AccessFlags.Read);
        builder.UseTexture(motionVectors, AccessFlags.Read);
        builder.UseTexture(ssaoTex, AccessFlags.Read);
        builder.UseTexture(ssrTex, AccessFlags.Read);

        builder.SetPassData(new DebugVisualizePassData
        {
            shader = _meshPipelineResource.debugVisualizeShader,
            target = outputTex,
            debugMode = (uint)mode,
            visBuffer = visBuffer,
            visibleMeshlets0 = visibleMeshlets0,
            visibleMeshlets1 = visibleMeshlets1,
            binOffsets0 = binOffsets0,
            indirectArg0 = indirectArg0,
            swArgsOffset = visData.swArgsOffset,
            depthTexture = depthTexture,
            tileShadingModelMask = tileMask,
            tileLightList = tileLightList,
            clusterLightGrid = clusterLightGrid,
            gbuffer0 = gb0,
            gbuffer1 = gb1,
            gbuffer2 = gb2,
            gbuffer3 = gb3,
            gbuffer4 = gb4,
            motionVectors = motionVectors,
            ssaoTexture = ssaoTex,
            ssrTexture = ssrTex,
            sliceCount = needClusterLights ? clusterData.sliceCount : 0u
        });

        builder.SetRenderFunc<DebugVisualizePassData>(static (ref readonly passData, computeCtx) =>
        {
            var screenWidth = (uint)computeCtx.ScreenSize.x;
            var screenHeight = (uint)computeCtx.ScreenSize.y;
            var tilesX = (screenWidth + CLASSIFICATION_TILE_SIZE - 1u) / CLASSIFICATION_TILE_SIZE;

            var props = new UtilitiesDebugVisualizeShaderProperties
            {
                targetUav = computeCtx.GetActualBindlessIndex(passData.target, BindlessAccess.UnorderedAccess),
                debugMode = passData.debugMode,
                visBufferSrv = computeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.ShaderResource),
                visibleMeshlets0Srv = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets0, BindlessAccess.ShaderResource),
                visibleMeshlets1Srv = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets1, BindlessAccess.ShaderResource),
                binOffsets0Srv = computeCtx.GetActualBindlessIndex(passData.binOffsets0, BindlessAccess.ShaderResource),
                indirectArg0Srv = computeCtx.GetActualBindlessIndex(passData.indirectArg0, BindlessAccess.ShaderResource),
                swArgsOffset = passData.swArgsOffset,
                depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                tileShadingModelMaskSrv = computeCtx.GetActualBindlessIndex(passData.tileShadingModelMask, BindlessAccess.ShaderResource),
                tileLightListSrv = computeCtx.GetActualBindlessIndex(passData.tileLightList, BindlessAccess.ShaderResource),
                clusterLightGridSrv = computeCtx.GetActualBindlessIndex(passData.clusterLightGrid, BindlessAccess.ShaderResource),
                gbuffer0Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer0, BindlessAccess.ShaderResource),
                gbuffer1Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.ShaderResource),
                gbuffer2Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer2, BindlessAccess.ShaderResource),
                gbuffer3Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer3, BindlessAccess.ShaderResource),
                gbuffer4Srv = computeCtx.GetActualBindlessIndex(passData.gbuffer4, BindlessAccess.ShaderResource),
                motionVectorSrv = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.ShaderResource),
                ssaoTextureSrv = computeCtx.GetActualBindlessIndex(passData.ssaoTexture, BindlessAccess.ShaderResource),
                ssrTextureSrv = computeCtx.GetActualBindlessIndex(passData.ssrTexture, BindlessAccess.ShaderResource),
                tilesX = tilesX,
                sliceCount = passData.sliceCount
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute((screenWidth + 7u) / 8u, (screenHeight + 7u) / 8u, 1u);
        });

        return outputTex;
    }
}
