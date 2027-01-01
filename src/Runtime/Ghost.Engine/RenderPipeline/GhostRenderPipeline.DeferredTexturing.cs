using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct DeferredTexturingShaderProperties
    {
        public uint visBufferIndex;
        public uint visibleMeshletsPass1;
        public uint visibleMeshletsPass2;
        public uint variantTileListIndex;
        public uint tileOffsetsBufferIndex;
        public uint tilesPerRow;
        public uint gbuffer0Uav;
        public uint gbuffer1Uav;
        public uint gbuffer2Uav;
        public uint gbuffer3Uav;
        public uint gbuffer4Uav;
        public uint motionVectorUav;
        public uint clusterDecalGridBufferIndex;
        public uint clusterDecalIndexBufferIndex;
        public uint clusterTilesX;
        public uint clusterSliceCount;
    }

    private readonly struct GBufferResources
    {
        public Identifier<RGTexture> GBuffer0
        {
            get; init;
        }

        public Identifier<RGTexture> GBuffer1
        {
            get; init;
        }

        public Identifier<RGTexture> GBuffer2
        {
            get; init;
        }

        public Identifier<RGTexture> GBuffer3
        {
            get; init;
        }

        public Identifier<RGTexture> GBuffer4
        {
            get; init;
        }

        public Identifier<RGTexture> MotionVectors
        {
            get; init;
        }
    }

    private struct DeferredTexturingPassData
    {
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGBuffer> visibleMeshletsPass1;
        public Identifier<RGBuffer> visibleMeshletsPass2;
        public Identifier<RGBuffer> variantTileList;
        public Identifier<RGBuffer> tileOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGTexture> gbuffer0;
        public Identifier<RGTexture> gbuffer1;
        public Identifier<RGTexture> gbuffer2;
        public Identifier<RGTexture> gbuffer3;
        public Identifier<RGTexture> gbuffer4;
        public Identifier<RGTexture> motionVectors;
        public Identifier<RGBuffer> clusterDecalGrid;
        public Identifier<RGBuffer> clusterDecalIndexList;
        public uint clusterTilesX;
        public uint clusterSliceCount;
        public ICommandSignature commandSignature;
        public ShaderVariantRegistry variantRegistry;
    }

    private ICommandSignature _deferredTexturingCommandSignature = null!;

    private void InitializeDeferredTexturing(RenderEngine renderEngine)
    {
        _deferredTexturingCommandSignature = renderEngine.GraphicsEngine.CreateCommandSignature(new CommandSignatureDesc
        {
            Stride = INDIRECT_ARGS_STRIDE,
            Arguments = new IndirectArgumentDesc[]
            {
                new() { Type = IndirectArgumentType.Dispatch }
            }
        }, default);
    }

    private GBufferResources AddDeferredTexturingPass(RenderGraph rg)
    {
        ref readonly var vis = ref rg.Blackboard.Get<GeometryVisibilityData>();
        ref readonly var tile = ref rg.Blackboard.Get<TileClassificationData>();
        ref readonly var clusterDecals = ref rg.Blackboard.Get<ClusterDecalData>();
        var visBuffer = vis.visBuffer;
        var visibleMeshlets0 = vis.visibleMeshlets0;
        var visibleMeshlets1 = vis.visibleMeshlets1;
        var tileListBuffer = tile.tileListBuffer;
        var tileOffsetsBuffer = tile.tileOffsetsBuffer;
        var indirectArgsBuffer = tile.indirectArgsBuffer;

        var motionVectorDesc = RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R16G16_Float,
            clearAtFirstUse: false,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource | TextureUsage.RenderTarget);
        var motionVector = rg.CreateTexture(in motionVectorDesc, "MotionVectors");
        rg.AddDiscardRenderTargetPass(motionVector, "ClearMotionVectors");

        using var builder = rg.AddComputeRenderPass<DeferredTexturingPassData>("DeferredTexturing");

        // NOTE: Gbuffer layouts are as follows:
        // GBuffer0; // R8G8B8A8_Typeless:  BaseColor (rgb) + Metallic (a)
        // GBuffer1; // R10G10B10A2_UNorm:  Normal (rg) + Roughness (b) + unused (a)
        // GBuffer2; // R8G8B8A8_UNorm:     Occlusion (r) + ShadingModel (g) + unused (b) + Tangent scaler (a)
        // GBuffer3; // R11G11B10F:         Emissive (rgb)
        // GBuffer4; // R32_UInt:           RenderingLayerMask (32-bit uint)
        // 
        // Velocity; // R16G16_Float:       Screen-space Motion Vectors

        var gbuffer0 = builder.CreateTexture(RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R8G8B8A8_Typeless,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource,
            typelessViewFormat: new TypelessFormatDesc { Uav = TextureFormat.R8G8B8A8_UNorm, Srv = TextureFormat.R8G8B8A8_SRGB }), "GBuffer0_AlbedoMetal");

        var gbuffer1 = builder.CreateTexture(RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R10G10B10A2_UNorm,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource), "GBuffer1_NormalRough");

        var gbuffer2 = builder.CreateTexture(RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R8G8B8A8_UNorm,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource), "GBuffer2_AOFlags");

        var gbuffer3 = builder.CreateTexture(RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R11G11B10_Float,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource), "GBuffer3_Emissive");

        var gbuffer4 = builder.CreateTexture(RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R32_UInt,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource), "GBuffer4_RenderingLayer");

        builder.UseTexture(visBuffer, AccessFlags.Read);
        builder.UseBuffer(visibleMeshlets0, AccessFlags.Read);
        builder.UseBuffer(visibleMeshlets1, AccessFlags.Read);
        builder.UseBuffer(tileListBuffer, AccessFlags.Read);
        builder.UseBuffer(tileOffsetsBuffer, AccessFlags.Read);
        builder.UseBuffer(indirectArgsBuffer, AccessFlags.Read);
        builder.UseBuffer(clusterDecals.clusterDecalGrid, AccessFlags.Read);
        builder.UseBuffer(clusterDecals.clusterDecalIndexList, AccessFlags.Read);

        builder.UseTexture(gbuffer0, AccessFlags.Write);
        builder.UseTexture(gbuffer1, AccessFlags.Write);
        builder.UseTexture(gbuffer2, AccessFlags.Write);
        builder.UseTexture(gbuffer3, AccessFlags.Write);
        builder.UseTexture(gbuffer4, AccessFlags.Write);
        builder.UseTexture(motionVector, AccessFlags.ReadWrite);

        builder.SetPassData(new DeferredTexturingPassData
        {
            visBuffer = visBuffer,
            visibleMeshletsPass1 = visibleMeshlets0,
            visibleMeshletsPass2 = visibleMeshlets1,
            variantTileList = tileListBuffer,
            tileOffsetsBuffer = tileOffsetsBuffer,
            indirectArgsBuffer = indirectArgsBuffer,
            gbuffer0 = gbuffer0,
            gbuffer1 = gbuffer1,
            gbuffer2 = gbuffer2,
            gbuffer3 = gbuffer3,
            gbuffer4 = gbuffer4,
            motionVectors = motionVector,
            clusterDecalGrid = clusterDecals.clusterDecalGrid,
            clusterDecalIndexList = clusterDecals.clusterDecalIndexList,
            clusterTilesX = clusterDecals.tilesX,
            clusterSliceCount = clusterDecals.sliceCount,
            commandSignature = _deferredTexturingCommandSignature,
            variantRegistry = _assetManager.ShaderVariants
        });

        builder.SetRenderFunc<DeferredTexturingPassData>(static (ref readonly passData, computeCtx) =>
        {
            var dispatchVariants = passData.variantRegistry.GetDispatchVariants(PassSemantic.DeferredTexturing);
            if (dispatchVariants.Length == 0)
            {
                return;
            }

            var visSrv = computeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.ShaderResource);
            var meshlets0Srv = computeCtx.GetActualBindlessIndex(passData.visibleMeshletsPass1, BindlessAccess.ShaderResource);
            var meshlets1Srv = computeCtx.GetActualBindlessIndex(passData.visibleMeshletsPass2, BindlessAccess.ShaderResource);
            var tileListSrv = computeCtx.GetActualBindlessIndex(passData.variantTileList, BindlessAccess.ShaderResource);
            var tileOffsetsSrv = computeCtx.GetActualBindlessIndex(passData.tileOffsetsBuffer, BindlessAccess.ShaderResource);
            var actualIndirectArgs = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);

            var gb0Uav = computeCtx.GetActualBindlessIndex(passData.gbuffer0, BindlessAccess.UnorderedAccess);
            var gb1Uav = computeCtx.GetActualBindlessIndex(passData.gbuffer1, BindlessAccess.UnorderedAccess);
            var gb2Uav = computeCtx.GetActualBindlessIndex(passData.gbuffer2, BindlessAccess.UnorderedAccess);
            var gb3Uav = computeCtx.GetActualBindlessIndex(passData.gbuffer3, BindlessAccess.UnorderedAccess);
            var gb4Uav = computeCtx.GetActualBindlessIndex(passData.gbuffer4, BindlessAccess.UnorderedAccess);
            var motionVectorUav = computeCtx.GetActualBindlessIndex(passData.motionVectors, BindlessAccess.UnorderedAccess);
            var clusterDecalGridSrv = computeCtx.GetActualBindlessIndex(passData.clusterDecalGrid, BindlessAccess.ShaderResource);
            var clusterDecalIndexSrv = computeCtx.GetActualBindlessIndex(passData.clusterDecalIndexList, BindlessAccess.ShaderResource);

            var props = new DeferredTexturingShaderProperties
            {
                visBufferIndex = visSrv,
                visibleMeshletsPass1 = meshlets0Srv,
                visibleMeshletsPass2 = meshlets1Srv,
                variantTileListIndex = tileListSrv,
                tileOffsetsBufferIndex = tileOffsetsSrv,
                tilesPerRow = ((uint)computeCtx.ScreenSize.x + CLASSIFICATION_TILE_SIZE - 1u) / CLASSIFICATION_TILE_SIZE,
                gbuffer0Uav = gb0Uav,
                gbuffer1Uav = gb1Uav,
                gbuffer2Uav = gb2Uav,
                gbuffer3Uav = gb3Uav,
                gbuffer4Uav = gb4Uav,
                motionVectorUav = motionVectorUav,
                clusterDecalGridBufferIndex = clusterDecalGridSrv,
                clusterDecalIndexBufferIndex = clusterDecalIndexSrv,
                clusterTilesX = passData.clusterTilesX,
                clusterSliceCount = passData.clusterSliceCount
            };
            computeCtx.SetPassProperties(in props);

            for (var i = 0; i < dispatchVariants.Length; i++)
            {
                ref readonly var variant = ref dispatchVariants[i];
                if (!passData.variantRegistry.IsBytecodeReady(variant.DenseIndex) ||
                    !computeCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.DeferredTexturing))
                {
                    continue;
                }

                var v = (uint)variant.DenseIndex;
                computeCtx.SetUserData(v, target: DataTarget.Compute);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectArgs, (ulong)v * INDIRECT_ARGS_STRIDE);
            }
        });

        return new GBufferResources
        {
            GBuffer0 = gbuffer0,
            GBuffer1 = gbuffer1,
            GBuffer2 = gbuffer2,
            GBuffer3 = gbuffer3,
            GBuffer4 = gbuffer4,
            MotionVectors = motionVector
        };
    }

    private void DisposeDeferredTexturing()
    {
        _deferredTexturingCommandSignature?.Dispose();
        _deferredTexturingCommandSignature = null!;
    }
}
