using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private const uint OIT_TILE_SCALE = 4u;
    private const uint OIT_OCC_TILE_SIZE = 8u;
    private const uint OIT_ZERO_TRANS_QUAD_SIZE = 16u;
    private const uint OIT_TILE_DWORD_STRIDE = 5u;

    private const uint OIT_INDIRECT_CLEAR_EXTINCTION = 0u;
    private const uint OIT_INDIRECT_INTEGRATE_EXTINCTION = 16u;
    private const uint OIT_INDIRECT_SPAWN_QUADS = 32u;
    private const uint OIT_INDIRECT_EARLY_DEPTH_PRIME = 48u;
    private const uint OIT_INDIRECT_RESOLVE = 64u;
    private const uint OIT_INDIRECT_BUFFER_BYTE_SIZE = 80u;

    private struct OitFrameConfig
    {
        public uint2 oitSize;
        public uint2 occTiles;
        public uint2 quadTiles;
        public uint physicalSliceCount;
        public uint maxVirtualSliceCount;
        public uint scalarExtinctionSlices;
        public uint occupancyWordsPerTile;
        public uint totalOccTiles;
        public uint maxQuadCount;
        public uint maxVisibleMeshlets;
        public float linearizationFactor;
        public float farPlane;
        public float zeroTransThreshold;
        public float sampleBias;
        public uint viewId;
    }

    private struct OitFrameResources
    {
        public Identifier<RGBuffer> globalOccupancy;
        public Identifier<RGBuffer> tileFlagsBuffer;
        public Identifier<RGBuffer> depthWarpLut;
        public Identifier<RGBuffer> oitIndirectArgs;
        public Identifier<RGBuffer> occupancyDispatchArgs;
        public Identifier<RGBuffer> quadBuffer;
        public Identifier<RGTexture> d32Depth;
        public Identifier<RGTexture> oitDepth;
        public Identifier<RGTexture> scalarExtinction;
        public Identifier<RGTexture> rgbExtinction;
        public Identifier<RGTexture> scalarOverflowMin;
        public Identifier<RGTexture> rgbOverflowMin;
        public Identifier<RGTexture> integralLut;
        public Identifier<RGTexture> zeroTransDepth;
        public Identifier<RGTexture> mrt0;
        public Identifier<RGTexture> mrt1;
        public Identifier<RGTexture> mrt2;
    }

    private struct OitCopyDepthPassData
    {
        public Identifier<RGTexture> sceneDepthTexture;
        public Handle<Shader> shader;
        public int passIndex;
        public uint2 oitSize;
    }

    private struct OitPrepareOccupancyArgsPassData
    {
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Handle<ComputeShader> shader;
        public uint maxVisibleMeshlets;
    }

    private struct OitOccupancyPrepassPassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> globalOccupancy;
        public Identifier<RGBuffer> tileFlagsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public Handle<ComputeShader> shader;
        public OitFrameConfig config;
    }

    private struct OitBuildDepthWarpLutPassData
    {
        public Identifier<RGBuffer> globalOccupancy;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> depthWarpLut;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGBuffer> quadBuffer;
        public Handle<ComputeShader> shader;
        public OitFrameConfig config;
    }

    private struct OitClearExtinctionPassData
    {
        public Identifier<RGBuffer> depthWarpLut;
        public Identifier<RGBuffer> tileFlagsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGTexture> scalarExtinction;
        public Identifier<RGTexture> rgbExtinction;
        public Identifier<RGTexture> scalarOverflowMin;
        public Identifier<RGTexture> rgbOverflowMin;
        public ICommandSignature commandSignature;
        public Handle<ComputeShader> shader;
        public OitFrameConfig config;
    }

    private struct OitTransparentPrepassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGBuffer> depthWarpLut;
        public Identifier<RGBuffer> clusterDecalGrid;
        public Identifier<RGBuffer> clusterDecalIndexList;
        public uint clusterTilesX;
        public uint clusterSliceCount;
        public Identifier<RGTexture> scalarExtinction;
        public Identifier<RGTexture> rgbExtinction;
        public Identifier<RGTexture> scalarOverflowMin;
        public Identifier<RGTexture> rgbOverflowMin;
        public ICommandSignature commandSignature;
        public ShaderVariantRegistry variantRegistry;
        public OitFrameConfig config;
    }

    private struct OitIntegrateExtinctionPassData
    {
        public Identifier<RGBuffer> depthWarpLut;
        public Identifier<RGBuffer> tileFlagsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGTexture> scalarExtinction;
        public Identifier<RGTexture> rgbExtinction;
        public Identifier<RGTexture> scalarOverflowMin;
        public Identifier<RGTexture> rgbOverflowMin;
        public Identifier<RGTexture> integralLut;
        public Identifier<RGTexture> zeroTransDepth;
        public ICommandSignature commandSignature;
        public Handle<ComputeShader> shader;
        public OitFrameConfig config;
    }

    private struct OitSpawnZeroTransQuadsPassData
    {
        public Identifier<RGTexture> zeroTransDepth;
        public Identifier<RGBuffer> quadBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public Handle<ComputeShader> shader;
        public OitFrameConfig config;
    }

    private struct OitEarlyDepthPrimePassData
    {
        public Identifier<RGBuffer> quadBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public Handle<Shader> shader;
        public OitFrameConfig config;
    }

    private struct OitTransparentForwardPassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGTexture> sceneDepthTexture;
        public Identifier<RGBuffer> clusterLightGrid;
        public Identifier<RGBuffer> clusterLightIndexList;
        public uint clusterTilesX;
        public uint clusterSliceCount;
        public Identifier<RGBuffer> clusterDecalGrid;
        public Identifier<RGBuffer> clusterDecalIndexList;
        public Identifier<RGTexture> integralLut;
        public Identifier<RGBuffer> depthWarpLut;
        public Identifier<RGTexture> shadowAtlas;
        public Identifier<RGTexture> evsmShadowAtlas;
        public uint shadowViewsBufferSrv;
        public uint shadowIndicesBufferSrv;
        public Identifier<RGTexture> directionalShadowAtlas;
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
        public uint pcssJitterFrameIndex;
        public SkyContext skyContext;
        public Identifier<RGTexture> ltcLutTexture;
        public Identifier<RGBuffer> persistentViewStateBuffer;
        public HzbContext hzbContext;
        public Identifier<RGTexture> litColorPyramid;
        public uint litColorPyramidMipCount;
        public uint ssrEnableTransparent;
        public uint ssrMaxSteps;
        public float ssrMaxDistance;
        public float ssrDepthThickness;
        public float ssrRoughnessFadeStart;
        public float ssrMaxRoughness;
        public float ssrEdgeFade;
        public uint enableContactShadows;
        public uint contactShadowSteps;
        public float contactShadowDistance;
        public float contactShadowNearThickness;
        public float contactShadowNearThicknessDistance;
        public float contactShadowRelativeThickness;
        public float contactShadowMaxThickness;
        public Identifier<RGTexture> volumetricFogIntegrated;
        public float2 volumetricFogUvScale;
        public float volumetricFogMaxDistance;
        public float volumetricFogDepthDistribution;
        public uint volumetricFogSliceCount;
        public float volumetricFogExtinction;
        public float volumetricFogHeightFalloff;
        public float volumetricFogBaseHeight;
        public float3 volumetricFogAlbedo;
        public ICommandSignature commandSignature;
        public ShaderVariantRegistry variantRegistry;
        public OitFrameConfig config;
    }

    private struct OitResolvePassData
    {
        public Identifier<RGTexture> mrt0;
        public Identifier<RGTexture> mrt1;
        public Identifier<RGTexture> mrt2;
        public Identifier<RGTexture> litColor;
        public Identifier<RGBuffer> tileFlagsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public Handle<ComputeShader> shader;
        public uint2 occTiles;
    }

    private struct TransparentDepthPostpassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public ShaderVariantRegistry variantRegistry;
        public uint depthPostpassBinOffset;
    }

    private void InitializeOit()
    {
    }

    private void DisposeOit()
    {
    }

    private Identifier<RGTexture> AddOitPasses(RenderGraph rg, uint viewId, GhostRenderPayload ghostPayload, in SkyContext skyContext, Identifier<RGBuffer> persistentViewStateBuffer,
        Identifier<RGTexture> litColor, Identifier<RGTexture> sceneDepthTexture, HzbContext hzbContext, Identifier<RGTexture> motionVectors, uint2 renderSize)
    {
        if (!_settings.EnableOit || renderSize.x == 0u || renderSize.y == 0u)
        {
            return sceneDepthTexture;
        }

        ref readonly var transVis = ref rg.Blackboard.Get<TransparentVisibilityData>();
        if (!transVis.isValid)
        {
            return sceneDepthTexture;
        }

        ref readonly var clusterLightData = ref rg.Blackboard.Get<ClusterLightData>();

        ref readonly var oitSettings = ref ghostPayload.GetViewVolumeData<OitSettings>(viewId);
        var config = BuildOitFrameConfig(viewId, renderSize, in oitSettings);
        var resources = CreateOitFrameResources(rg, in config);

        rg.AddClearBufferPass(resources.globalOccupancy, _meshPipelineResource.clearBufferShader, (ulong)config.occupancyWordsPerTile * sizeof(uint), passName: "OitClearGlobalOccupancy");
        rg.AddClearBufferPass(resources.tileFlagsBuffer, _meshPipelineResource.clearBufferShader, (ulong)config.totalOccTiles * OIT_TILE_DWORD_STRIDE * sizeof(uint), passName: "OitClearTileFlags");

        AddOitPrepareOccupancyArgsPass(rg, in transVis, in resources, in config);
        AddOitOccupancyPrepassPass(rg, in transVis, in resources, in config);
        AddOitCopySceneDepthPass(rg, sceneDepthTexture, resources.d32Depth, 0, in config, "OitCopySceneDepthFullRes");
        AddOitCopySceneDepthPass(rg, sceneDepthTexture, resources.oitDepth, 1, in config, "OitMinDownsampleSceneDepth");
        AddOitBuildDepthWarpLutPass(rg, in transVis, in resources, in config);
        AddOitClearExtinctionPass(rg, in resources, in config);
        AddOitTransparentPrepass(rg, in transVis, in resources, in config);
        AddOitIntegrateExtinctionPass(rg, in resources, in config);
        AddOitSpawnZeroTransQuadsPass(rg, in resources, in config);
        AddOitEarlyDepthPrimePass(rg, in resources, in config);
        AddOitTransparentForwardPass(rg, ghostPayload, in transVis, in clusterLightData, in skyContext, persistentViewStateBuffer, sceneDepthTexture, hzbContext, in resources, in config);
        AddOitResolvePass(rg, litColor, in resources, in config);

        if (_renderEngine.ResourceManager.HasTransparentDepthMaterials &&
            _assetManager.ShaderVariants.GetVariants(PassSemantic.TransparentDepthPostpass).Length > 0 &&
            _oitPipelineResource.copySceneDepthShader.IsValid)
        {
            var postTransparentDepthDesc = RGTextureDesc.RelativeDepth(1.0f, clearDepth: 0.0f, clearAtFirstUse: false, discardAtLastUse: true,
                format: TextureFormat.R32_Typeless, usage: TextureUsage.DepthStencil | TextureUsage.ShaderResource,
                typelessViewFormat: new TypelessFormatDesc { Dsv = TextureFormat.D32_Float, Srv = TextureFormat.R32_Float });
            var postTransparentDepth = rg.CreateTexture(in postTransparentDepthDesc, "PostTransparentDepth");
            AddOitCopySceneDepthPass(rg, sceneDepthTexture, postTransparentDepth, 0, in config, "OitCopySceneDepthForPostpass");
            AddOitTransparentDepthPostpass(rg, in transVis, postTransparentDepth, motionVectors);
            return postTransparentDepth;
        }

        return sceneDepthTexture;
    }

    private OitFrameConfig BuildOitFrameConfig(uint viewId, uint2 renderSize, in OitSettings oitSettings)
    {
        var oitDefaults = OitSettings.Default;
        var oitWidth = Math.Max(1u, (renderSize.x + OIT_TILE_SCALE - 1u) / OIT_TILE_SCALE);
        var oitHeight = Math.Max(1u, (renderSize.y + OIT_TILE_SCALE - 1u) / OIT_TILE_SCALE);
        var occTilesX = Math.Max(1u, (oitWidth + OIT_OCC_TILE_SIZE - 1u) / OIT_OCC_TILE_SIZE);
        var occTilesY = Math.Max(1u, (oitHeight + OIT_OCC_TILE_SIZE - 1u) / OIT_OCC_TILE_SIZE);
        var quadTilesX = Math.Max(1u, (renderSize.x + OIT_ZERO_TRANS_QUAD_SIZE - 1u) / OIT_ZERO_TRANS_QUAD_SIZE);
        var quadTilesY = Math.Max(1u, (renderSize.y + OIT_ZERO_TRANS_QUAD_SIZE - 1u) / OIT_ZERO_TRANS_QUAD_SIZE);

        var physSlices = Math.Clamp(_settings.OitPhysicalSliceCount, 4u, 128u);
        physSlices = (physSlices + 3u) & ~3u;
        var maxVirtSlices = Math.Clamp(BitOperations.RoundUpToPowerOf2(_settings.OitMaxVirtualSliceCount), physSlices, 8192u);

        return new OitFrameConfig
        {
            oitSize = new uint2(oitWidth, oitHeight),
            occTiles = new uint2(occTilesX, occTilesY),
            quadTiles = new uint2(quadTilesX, quadTilesY),
            physicalSliceCount = physSlices,
            maxVirtualSliceCount = maxVirtSlices,
            scalarExtinctionSlices = physSlices >> 2,
            occupancyWordsPerTile = (maxVirtSlices + 31u) >> 5,
            totalOccTiles = occTilesX * occTilesY,
            maxQuadCount = quadTilesX * quadTilesY,
            maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
            linearizationFactor = math.clamp(oitSettings.linearizationFactor.GetValueOrDefault(oitDefaults.linearizationFactor!.Value), 0.1f, 10.0f),
            farPlane = math.clamp(oitSettings.farPlane.GetValueOrDefault(oitDefaults.farPlane!.Value), 1.0f, 1000.0f),
            zeroTransThreshold = math.clamp(oitSettings.zeroTransmittanceThreshold.GetValueOrDefault(oitDefaults.zeroTransmittanceThreshold!.Value), 0.0f, 0.1f),
            sampleBias = math.clamp(oitSettings.sampleBias.GetValueOrDefault(oitDefaults.sampleBias!.Value), -4.0f, 0.0f),
            viewId = viewId
        };
    }

    private OitFrameResources CreateOitFrameResources(RenderGraph rg, in OitFrameConfig config)
    {
        var occBufferSize = (ulong)config.occupancyWordsPerTile * sizeof(uint);
        var globalOccDesc = new BufferDesc
        {
            Size = occBufferSize,
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var tileFlagsDesc = new BufferDesc
        {
            Size = (ulong)config.totalOccTiles * OIT_TILE_DWORD_STRIDE * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var warpLutDesc = new BufferDesc
        {
            Size = (4u + config.maxVirtualSliceCount + config.physicalSliceCount) * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var indirectDesc = new BufferDesc
        {
            Size = OIT_INDIRECT_BUFFER_BYTE_SIZE,
            Stride = sizeof(uint),
            Usage = BufferUsage.IndirectArgument | BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var occArgsDesc = new BufferDesc
        {
            Size = 16u,
            Stride = sizeof(uint),
            Usage = BufferUsage.IndirectArgument | BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var quadBufDesc = new BufferDesc
        {
            Size = (4u + (ulong)config.maxQuadCount * 2u) * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };

        var d32DepthDesc = RGTextureDesc.RelativeDepth(1.0f, clearDepth: 0.0f, clearAtFirstUse: false, discardAtLastUse: true, format: TextureFormat.D32_Float, usage: TextureUsage.DepthStencil);
        var oitDepthDesc = RGTextureDesc.AbsoluteDepth(config.oitSize.x, config.oitSize.y, TextureFormat.D32_Float, clearDepth: 0.0f, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.DepthStencil);
        var scalarExtDesc = RGTextureDesc.Absolute(config.oitSize.x, config.oitSize.y, TextureFormat.R32_UInt, clearAtFirstUse: false, discardAtLastUse: true, dimension: TextureDimension.Texture3D, mipLevels: 1, slice: (ushort)config.scalarExtinctionSlices, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var rgbExtDesc = RGTextureDesc.Absolute(config.oitSize.x, config.oitSize.y, TextureFormat.R32_UInt, clearAtFirstUse: false, discardAtLastUse: true, dimension: TextureDimension.Texture3D, mipLevels: 1, slice: (ushort)config.physicalSliceCount, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var scalarOverflowDesc = RGTextureDesc.Absolute(config.oitSize.x, config.oitSize.y, TextureFormat.R32_UInt, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var rgbOverflowDesc = RGTextureDesc.Absolute(config.oitSize.x, config.oitSize.y, TextureFormat.R32_UInt, clearAtFirstUse: false, discardAtLastUse: true, dimension: TextureDimension.Texture3D, mipLevels: 1, slice: 3, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var integralLutDesc = RGTextureDesc.Absolute(config.oitSize.x, config.oitSize.y, TextureFormat.R8G8B8A8_UNorm, clearAtFirstUse: false, discardAtLastUse: true, dimension: TextureDimension.Texture3D, mipLevels: 1, slice: (ushort)config.physicalSliceCount, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var zeroTransDesc = RGTextureDesc.Absolute(config.oitSize.x, config.oitSize.y, TextureFormat.R32_Float, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var mrtDesc = RGTextureDesc.Relative(1.0f, TextureFormat.R11G11B10_Float, clearAtFirstUse: true, discardAtLastUse: true, usage: TextureUsage.RenderTarget | TextureUsage.ShaderResource);

        return new OitFrameResources
        {
            globalOccupancy = rg.CreateBuffer(in globalOccDesc, "OitGlobalOccupancy"),
            tileFlagsBuffer = rg.CreateBuffer(in tileFlagsDesc, "OitTileFlags"),
            depthWarpLut = rg.CreateBuffer(in warpLutDesc, "OitDepthWarpLut"),
            oitIndirectArgs = rg.CreateBuffer(in indirectDesc, "OitIndirectArgs"),
            occupancyDispatchArgs = rg.CreateBuffer(in occArgsDesc, "OitOccupancyDispatchArgs"),
            quadBuffer = rg.CreateBuffer(in quadBufDesc, "OitZeroTransQuadBuffer"),
            d32Depth = rg.CreateTexture(in d32DepthDesc, "OitD32Depth"),
            oitDepth = rg.CreateTexture(in oitDepthDesc, "OitLowResDepth"),
            scalarExtinction = rg.CreateTexture(in scalarExtDesc, "OitScalarExtinction"),
            rgbExtinction = rg.CreateTexture(in rgbExtDesc, "OitRgbExtinction"),
            scalarOverflowMin = rg.CreateTexture(in scalarOverflowDesc, "OitScalarOverflowMin"),
            rgbOverflowMin = rg.CreateTexture(in rgbOverflowDesc, "OitRgbOverflowMin"),
            integralLut = rg.CreateTexture(in integralLutDesc, "OitIntegralLut"),
            zeroTransDepth = rg.CreateTexture(in zeroTransDesc, "OitZeroTransDepth"),
            mrt0 = rg.CreateTexture(in mrtDesc, "OitAccumColorMRT0"),
            mrt1 = rg.CreateTexture(in mrtDesc, "OitAccumAlphaMRT1"),
            mrt2 = rg.CreateTexture(in mrtDesc, "OitTotalExtinctionMRT2")
        };
    }

    private void AddOitPrepareOccupancyArgsPass(RenderGraph rg, in TransparentVisibilityData transVis, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitPrepareOccupancyArgsPassData>("OitPrepareOccupancyArgs");
        builder.UseBuffer(transVis.counterBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.occupancyDispatchArgs, AccessFlags.Write);

        builder.SetPassData(new OitPrepareOccupancyArgsPassData
        {
            counterBuffer = transVis.counterBuffer,
            indirectArgsBuffer = resources.occupancyDispatchArgs,
            shader = _oitPipelineResource.prepareOccupancyArgsShader,
            maxVisibleMeshlets = config.maxVisibleMeshlets
        });

        builder.SetRenderFunc<OitPrepareOccupancyArgsPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitPrepareOccupancyArgsShaderProperties
            {
                counterBufferSrv = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource),
                indirectArgsBufferUav = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess),
                maxVisibleMeshlets = passData.maxVisibleMeshlets
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(1u, 1u, 1u);
        });
    }

    private void AddOitOccupancyPrepassPass(RenderGraph rg, in TransparentVisibilityData transVis, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitOccupancyPrepassPassData>("OitOccupancyPrepass");
        builder.UseBuffer(transVis.visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(transVis.counterBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.occupancyDispatchArgs, AccessFlags.Read);
        builder.UseBuffer(resources.globalOccupancy, AccessFlags.ReadWrite);
        builder.UseBuffer(resources.tileFlagsBuffer, AccessFlags.ReadWrite);

        builder.SetPassData(new OitOccupancyPrepassPassData
        {
            visibleMeshlets = transVis.visibleMeshlets,
            counterBuffer = transVis.counterBuffer,
            globalOccupancy = resources.globalOccupancy,
            tileFlagsBuffer = resources.tileFlagsBuffer,
            indirectArgsBuffer = resources.occupancyDispatchArgs,
            commandSignature = _dispatchCommandSignature,
            shader = _oitPipelineResource.occupancyPrepassShader,
            config = config
        });

        builder.SetRenderFunc<OitOccupancyPrepassPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitOccupancyPrepassShaderProperties
            {
                visibleMeshletsBufferSrv = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource),
                counterBufferSrv = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource),
                globalOccupancyUav = computeCtx.GetActualBindlessIndex(passData.globalOccupancy, BindlessAccess.UnorderedAccess),
                tileFlagsUav = computeCtx.GetActualBindlessIndex(passData.tileFlagsBuffer, BindlessAccess.UnorderedAccess),
                oitWidth = passData.config.oitSize.x,
                oitHeight = passData.config.oitSize.y,
                occTilesX = passData.config.occTiles.x,
                occTilesY = passData.config.occTiles.y,
                virtualSliceCount = passData.config.maxVirtualSliceCount,
                maxVisibleMeshlets = passData.config.maxVisibleMeshlets,
                linearizationFactor = passData.config.linearizationFactor,
                farPlane = passData.config.farPlane
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, 0);
        });
    }

    private void AddOitCopySceneDepthPass(RenderGraph rg, Identifier<RGTexture> sceneDepthTexture, Identifier<RGTexture> targetDepth, int passIndex, in OitFrameConfig config, string passName)
    {
        using var builder = rg.AddRasterRenderPass<OitCopyDepthPassData>(passName);
        builder.SetDepthAttachment(targetDepth, AccessFlags.WriteAll);
        builder.UseTexture(sceneDepthTexture, AccessFlags.Read);

        builder.SetPassData(new OitCopyDepthPassData
        {
            sceneDepthTexture = sceneDepthTexture,
            shader = _oitPipelineResource.copySceneDepthShader,
            passIndex = passIndex,
            oitSize = config.oitSize
        });

        builder.SetRenderFunc<OitCopyDepthPassData>(static (ref readonly passData, rasterCtx) =>
        {
            if (!passData.shader.IsValid || !rasterCtx.TrySetActiveShaderPass(passData.shader, passData.passIndex))
            {
                return;
            }

            var props = new OitCopySceneDepthShaderProperties
            {
                sceneDepthSrv = rasterCtx.GetActualBindlessIndex(passData.sceneDepthTexture, BindlessAccess.ShaderResource),
                oitWidth = passData.oitSize.x,
                oitHeight = passData.oitSize.y
            };

            rasterCtx.SetPassProperties(in props);
            rasterCtx.DispatchMesh(1u, 1u, 1u);
        });
    }

    private void AddOitBuildDepthWarpLutPass(RenderGraph rg, in TransparentVisibilityData transVis, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitBuildDepthWarpLutPassData>("OitBuildDepthWarpLut");
        builder.UseBuffer(resources.globalOccupancy, AccessFlags.Read);
        builder.UseBuffer(transVis.counterBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.depthWarpLut, AccessFlags.Write);
        builder.UseBuffer(resources.oitIndirectArgs, AccessFlags.Write);
        builder.UseBuffer(resources.quadBuffer, AccessFlags.Write);

        builder.SetPassData(new OitBuildDepthWarpLutPassData
        {
            globalOccupancy = resources.globalOccupancy,
            counterBuffer = transVis.counterBuffer,
            depthWarpLut = resources.depthWarpLut,
            indirectArgsBuffer = resources.oitIndirectArgs,
            quadBuffer = resources.quadBuffer,
            shader = _oitPipelineResource.buildDepthWarpLutShader,
            config = config
        });

        builder.SetRenderFunc<OitBuildDepthWarpLutPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitBuildDepthWarpLutShaderProperties
            {
                globalOccupancySrv = computeCtx.GetActualBindlessIndex(passData.globalOccupancy, BindlessAccess.ShaderResource),
                counterBufferSrv = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource),
                depthWarpLutUav = computeCtx.GetActualBindlessIndex(passData.depthWarpLut, BindlessAccess.UnorderedAccess),
                indirectArgsBufferUav = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess),
                quadBufferUav = computeCtx.GetActualBindlessIndex(passData.quadBuffer, BindlessAccess.UnorderedAccess),
                occTilesX = passData.config.occTiles.x,
                occTilesY = passData.config.occTiles.y,
                maxVirtualSliceCount = passData.config.maxVirtualSliceCount,
                targetPhysicalSliceCount = passData.config.physicalSliceCount,
                linearizationFactor = passData.config.linearizationFactor,
                farPlane = passData.config.farPlane
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(1u, 1u, 1u);
        });
    }

    private void AddOitClearExtinctionPass(RenderGraph rg, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitClearExtinctionPassData>("OitClearExtinction");
        builder.UseBuffer(resources.depthWarpLut, AccessFlags.Read);
        builder.UseBuffer(resources.tileFlagsBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.oitIndirectArgs, AccessFlags.Read);
        builder.UseTexture(resources.scalarExtinction, AccessFlags.Write);
        builder.UseTexture(resources.rgbExtinction, AccessFlags.Write);
        builder.UseTexture(resources.scalarOverflowMin, AccessFlags.Write);
        builder.UseTexture(resources.rgbOverflowMin, AccessFlags.Write);

        builder.SetPassData(new OitClearExtinctionPassData
        {
            depthWarpLut = resources.depthWarpLut,
            tileFlagsBuffer = resources.tileFlagsBuffer,
            indirectArgsBuffer = resources.oitIndirectArgs,
            scalarExtinction = resources.scalarExtinction,
            rgbExtinction = resources.rgbExtinction,
            scalarOverflowMin = resources.scalarOverflowMin,
            rgbOverflowMin = resources.rgbOverflowMin,
            commandSignature = _dispatchCommandSignature,
            shader = _oitPipelineResource.clearExtinctionShader,
            config = config
        });

        builder.SetRenderFunc<OitClearExtinctionPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitClearExtinctionShaderProperties
            {
                depthWarpLutSrv = computeCtx.GetActualBindlessIndex(passData.depthWarpLut, BindlessAccess.ShaderResource),
                tileFlagsSrv = computeCtx.GetActualBindlessIndex(passData.tileFlagsBuffer, BindlessAccess.ShaderResource),
                scalarExtinctionUav = computeCtx.GetActualBindlessIndex(passData.scalarExtinction, BindlessAccess.UnorderedAccess),
                rgbExtinctionUav = computeCtx.GetActualBindlessIndex(passData.rgbExtinction, BindlessAccess.UnorderedAccess),
                scalarOverflowMinUav = computeCtx.GetActualBindlessIndex(passData.scalarOverflowMin, BindlessAccess.UnorderedAccess),
                rgbOverflowMinUav = computeCtx.GetActualBindlessIndex(passData.rgbOverflowMin, BindlessAccess.UnorderedAccess),
                oitWidth = passData.config.oitSize.x,
                oitHeight = passData.config.oitSize.y,
                occTilesX = passData.config.occTiles.x
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, OIT_INDIRECT_CLEAR_EXTINCTION);
        });
    }

    private void AddOitTransparentPrepass(RenderGraph rg, in TransparentVisibilityData transVis, in OitFrameResources resources, in OitFrameConfig config)
    {
        ref readonly var clusterDecals = ref rg.Blackboard.Get<ClusterDecalData>();

        using var builder = rg.AddRasterRenderPass<OitTransparentPrepassData>("OitTransparentPrepass");
        builder.SetDepthAttachment(resources.oitDepth, AccessFlags.Read);
        builder.UseBuffer(transVis.visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(transVis.binOffsetsBuffer, AccessFlags.Read);
        builder.UseBuffer(transVis.indirectArgsBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.depthWarpLut, AccessFlags.Read);
        builder.UseBuffer(clusterDecals.clusterDecalGrid, AccessFlags.Read);
        builder.UseBuffer(clusterDecals.clusterDecalIndexList, AccessFlags.Read);
        builder.UseRandomAccessTexture(resources.scalarExtinction);
        builder.UseRandomAccessTexture(resources.rgbExtinction);
        builder.UseRandomAccessTexture(resources.scalarOverflowMin);
        builder.UseRandomAccessTexture(resources.rgbOverflowMin);

        builder.SetPassData(new OitTransparentPrepassData
        {
            visibleMeshlets = transVis.visibleMeshlets,
            binOffsetsBuffer = transVis.binOffsetsBuffer,
            indirectArgsBuffer = transVis.indirectArgsBuffer,
            depthWarpLut = resources.depthWarpLut,
            clusterDecalGrid = clusterDecals.clusterDecalGrid,
            clusterDecalIndexList = clusterDecals.clusterDecalIndexList,
            clusterTilesX = clusterDecals.tilesX,
            clusterSliceCount = clusterDecals.sliceCount,
            scalarExtinction = resources.scalarExtinction,
            rgbExtinction = resources.rgbExtinction,
            scalarOverflowMin = resources.scalarOverflowMin,
            rgbOverflowMin = resources.rgbOverflowMin,
            commandSignature = _dispatchMeshCommandSignature,
            variantRegistry = _assetManager.ShaderVariants,
            config = config
        });

        builder.SetRenderFunc<OitTransparentPrepassData>(static (ref readonly passData, rasterCtx) =>
        {
            var variants = passData.variantRegistry.GetVariants(PassSemantic.TransparentPrepass);
            if (variants.Length == 0)
            {
                return;
            }

            var actualIndirectBuf = rasterCtx.GetActualBuffer(passData.indirectArgsBuffer);
            var visibleSrv = rasterCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource);
            var binOffsetsSrv = rasterCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
            var depthWarpSrv = rasterCtx.GetActualBindlessIndex(passData.depthWarpLut, BindlessAccess.ShaderResource);
            var clusterDecalGridSrv = rasterCtx.GetActualBindlessIndex(passData.clusterDecalGrid, BindlessAccess.ShaderResource);
            var clusterDecalIndexSrv = rasterCtx.GetActualBindlessIndex(passData.clusterDecalIndexList, BindlessAccess.ShaderResource);
            var scalarExtUav = rasterCtx.GetActualBindlessIndex(passData.scalarExtinction, BindlessAccess.UnorderedAccess);
            var rgbExtUav = rasterCtx.GetActualBindlessIndex(passData.rgbExtinction, BindlessAccess.UnorderedAccess);
            var scalarOverflowUav = rasterCtx.GetActualBindlessIndex(passData.scalarOverflowMin, BindlessAccess.UnorderedAccess);
            var rgbOverflowUav = rasterCtx.GetActualBindlessIndex(passData.rgbOverflowMin, BindlessAccess.UnorderedAccess);

            var props = new TransparentPrepassShaderProperties
            {
                visibleMeshletsBufferIndex = visibleSrv,
                binOffsetsBufferIndex = binOffsetsSrv,
                scalarExtinctionUav = scalarExtUav,
                rgbExtinctionUav = rgbExtUav,
                scalarOverflowMinUav = scalarOverflowUav,
                rgbOverflowMinUav = rgbOverflowUav,
                depthWarpLutSrv = depthWarpSrv,
                oitWidth = passData.config.oitSize.x,
                oitHeight = passData.config.oitSize.y,
                oitPhysicalSliceCount = passData.config.physicalSliceCount,
                oitVirtualSliceCount = passData.config.maxVirtualSliceCount,
                oitLinearizationFactor = passData.config.linearizationFactor,
                oitFarPlane = passData.config.farPlane,
                clusterDecalGridBufferIndex = clusterDecalGridSrv,
                clusterDecalIndexBufferIndex = clusterDecalIndexSrv,
                clusterTilesX = passData.clusterTilesX,
                clusterSliceCount = passData.clusterSliceCount
            };
            rasterCtx.SetPassProperties(in props);

            for (var i = 0; i < variants.Length; i++)
            {
                var variantIndex = variants[i];
                ref readonly var variant = ref passData.variantRegistry.GetVariant(variantIndex);
                if (!passData.variantRegistry.IsBytecodeReady(variant.Index) ||
                    !rasterCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.TransparentPrepass))
                {
                    continue;
                }

                var bin = (uint)variantIndex.Value;
                rasterCtx.SetUserData(bin, target: DataTarget.Graphics);
                rasterCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, (ulong)bin * INDIRECT_ARGS_STRIDE);
            }
        });
    }

    private void AddOitIntegrateExtinctionPass(RenderGraph rg, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitIntegrateExtinctionPassData>("OitIntegrateExtinction");
        builder.UseBuffer(resources.depthWarpLut, AccessFlags.Read);
        builder.UseBuffer(resources.tileFlagsBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.oitIndirectArgs, AccessFlags.Read);
        builder.UseTexture(resources.scalarExtinction, AccessFlags.Read);
        builder.UseTexture(resources.rgbExtinction, AccessFlags.Read);
        builder.UseTexture(resources.scalarOverflowMin, AccessFlags.Read);
        builder.UseTexture(resources.rgbOverflowMin, AccessFlags.Read);
        builder.UseTexture(resources.integralLut, AccessFlags.Write);
        builder.UseTexture(resources.zeroTransDepth, AccessFlags.Write);

        builder.SetPassData(new OitIntegrateExtinctionPassData
        {
            depthWarpLut = resources.depthWarpLut,
            tileFlagsBuffer = resources.tileFlagsBuffer,
            indirectArgsBuffer = resources.oitIndirectArgs,
            scalarExtinction = resources.scalarExtinction,
            rgbExtinction = resources.rgbExtinction,
            scalarOverflowMin = resources.scalarOverflowMin,
            rgbOverflowMin = resources.rgbOverflowMin,
            integralLut = resources.integralLut,
            zeroTransDepth = resources.zeroTransDepth,
            commandSignature = _dispatchCommandSignature,
            shader = _oitPipelineResource.integrateExtinctionShader,
            config = config
        });

        builder.SetRenderFunc<OitIntegrateExtinctionPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitIntegrateExtinctionShaderProperties
            {
                depthWarpLutSrv = computeCtx.GetActualBindlessIndex(passData.depthWarpLut, BindlessAccess.ShaderResource),
                tileFlagsSrv = computeCtx.GetActualBindlessIndex(passData.tileFlagsBuffer, BindlessAccess.ShaderResource),
                scalarExtinctionSrv = computeCtx.GetActualBindlessIndex(passData.scalarExtinction, BindlessAccess.ShaderResource),
                rgbExtinctionSrv = computeCtx.GetActualBindlessIndex(passData.rgbExtinction, BindlessAccess.ShaderResource),
                scalarOverflowMinSrv = computeCtx.GetActualBindlessIndex(passData.scalarOverflowMin, BindlessAccess.ShaderResource),
                rgbOverflowMinSrv = computeCtx.GetActualBindlessIndex(passData.rgbOverflowMin, BindlessAccess.ShaderResource),
                integralLutUav = computeCtx.GetActualBindlessIndex(passData.integralLut, BindlessAccess.UnorderedAccess),
                zeroTransDepthUav = computeCtx.GetActualBindlessIndex(passData.zeroTransDepth, BindlessAccess.UnorderedAccess),
                oitWidth = passData.config.oitSize.x,
                oitHeight = passData.config.oitSize.y,
                occTilesX = passData.config.occTiles.x,
                maxVirtualSliceCount = passData.config.maxVirtualSliceCount,
                zeroTransThreshold = passData.config.zeroTransThreshold,
                sampleBias = passData.config.sampleBias
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, OIT_INDIRECT_INTEGRATE_EXTINCTION);
        });
    }

    private void AddOitSpawnZeroTransQuadsPass(RenderGraph rg, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitSpawnZeroTransQuadsPassData>("OitSpawnZeroTransQuads");
        builder.UseTexture(resources.zeroTransDepth, AccessFlags.Read);
        builder.UseBuffer(resources.quadBuffer, AccessFlags.ReadWrite);
        builder.UseBuffer(resources.oitIndirectArgs, AccessFlags.ReadWrite);

        builder.SetPassData(new OitSpawnZeroTransQuadsPassData
        {
            zeroTransDepth = resources.zeroTransDepth,
            quadBuffer = resources.quadBuffer,
            indirectArgsBuffer = resources.oitIndirectArgs,
            commandSignature = _dispatchCommandSignature,
            shader = _oitPipelineResource.spawnZeroTransQuadsShader,
            config = config
        });

        builder.SetRenderFunc<OitSpawnZeroTransQuadsPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitSpawnZeroTransQuadsShaderProperties
            {
                zeroTransDepthSrv = computeCtx.GetActualBindlessIndex(passData.zeroTransDepth, BindlessAccess.ShaderResource),
                quadBufferUav = computeCtx.GetActualBindlessIndex(passData.quadBuffer, BindlessAccess.UnorderedAccess),
                indirectArgsBufferUav = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess),
                oitWidth = passData.config.oitSize.x,
                oitHeight = passData.config.oitSize.y,
                tilesX = passData.config.quadTiles.x,
                tilesY = passData.config.quadTiles.y,
                maxQuadCount = passData.config.maxQuadCount
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, OIT_INDIRECT_SPAWN_QUADS);
        });
    }

    private void AddOitEarlyDepthPrimePass(RenderGraph rg, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddRasterRenderPass<OitEarlyDepthPrimePassData>("OitEarlyDepthPrime");
        builder.SetDepthAttachment(resources.d32Depth, AccessFlags.ReadWrite);
        builder.UseBuffer(resources.quadBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.oitIndirectArgs, AccessFlags.Read);

        builder.SetPassData(new OitEarlyDepthPrimePassData
        {
            quadBuffer = resources.quadBuffer,
            indirectArgsBuffer = resources.oitIndirectArgs,
            commandSignature = _dispatchMeshCommandSignature,
            shader = _oitPipelineResource.earlyDepthPrimeShader,
            config = config
        });

        builder.SetRenderFunc<OitEarlyDepthPrimePassData>(static (ref readonly passData, rasterCtx) =>
        {
            if (!passData.shader.IsValid || !rasterCtx.TrySetActiveShaderPass(passData.shader, 0))
            {
                return;
            }

            var props = new OitEarlyDepthPrimeShaderProperties
            {
                quadBufferSrv = rasterCtx.GetActualBindlessIndex(passData.quadBuffer, BindlessAccess.ShaderResource),
                maxQuadCount = passData.config.maxQuadCount
            };

            rasterCtx.SetPassProperties(in props);

            var actualIndirectBuf = rasterCtx.GetActualBuffer(passData.indirectArgsBuffer);
            rasterCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, OIT_INDIRECT_EARLY_DEPTH_PRIME);
        });
    }

    private void AddOitTransparentForwardPass(RenderGraph rg, GhostRenderPayload ghostPayload, in TransparentVisibilityData transVis, in ClusterLightData clusterLightData, in SkyContext skyContext,
        Identifier<RGBuffer> persistentViewStateBuffer, Identifier<RGTexture> sceneDepthTexture, HzbContext hzbContext, in OitFrameResources resources, in OitFrameConfig config)
    {
        ref readonly var clusterDecals = ref rg.Blackboard.Get<ClusterDecalData>();
        ref readonly var shadowMap = ref rg.Blackboard.TryGet<ShadowMapPassData>(out var hasShadowMap);
        ref readonly var volumetricFog = ref rg.Blackboard.TryGet<VolumetricFogPassData>(out var hasVolumetricFog);
        ref readonly var litColorPyramid = ref rg.Blackboard.TryGet<LitColorPyramidData>(out var hasLitColorPyramid);
        ref readonly var shadowSettings = ref ghostPayload.GetViewVolumeData<ShadowSettings>(config.viewId);
        ref readonly var contactShadowSettings = ref ghostPayload.GetViewVolumeData<ContactShadowSettings>(config.viewId);
        ref readonly var ssrSettings = ref ghostPayload.GetViewVolumeData<ScreenSpaceReflectionSettings>(config.viewId);
        var ssrDefaults = ScreenSpaceReflectionSettings.Default;
        var ssrEnabled = ssrSettings.enabled.GetValueOrDefault(ssrDefaults.enabled!.Value) && ssrSettings.enableTransparentSSR.GetValueOrDefault(ssrDefaults.enableTransparentSSR!.Value);
        var ssrMaxRoughness = math.clamp(ssrSettings.maxRoughness.GetValueOrDefault(ssrDefaults.maxRoughness!.Value), 0.05f, 1.0f);
        var ssrRoughnessFadeStart = math.clamp(ssrSettings.roughnessFadeStart.GetValueOrDefault(ssrDefaults.roughnessFadeStart!.Value), 0.02f, ssrMaxRoughness);
        var ssrMaxSteps = (uint)math.clamp(ssrSettings.maxSteps.GetValueOrDefault(ssrDefaults.maxSteps!.Value), 16, 128);
        var ssrMaxDistance = math.clamp(ssrSettings.maxDistance.GetValueOrDefault(ssrDefaults.maxDistance!.Value), 5.0f, 200.0f);
        var ssrDepthThickness = math.clamp(ssrSettings.depthThickness.GetValueOrDefault(ssrDefaults.depthThickness!.Value), 0.02f, 1.0f);
        var ssrEdgeFade = math.clamp(ssrSettings.edgeFade.GetValueOrDefault(ssrDefaults.edgeFade!.Value), 0.01f, 0.3f);

        using var builder = rg.AddRasterRenderPass<OitTransparentForwardPassData>("OitTransparentForward");
        builder.SetColorAttachment(resources.mrt0, 0, AccessFlags.Write);
        builder.SetColorAttachment(resources.mrt1, 1, AccessFlags.Write);
        builder.SetColorAttachment(resources.mrt2, 2, AccessFlags.Write);
        builder.SetDepthAttachment(resources.d32Depth, AccessFlags.Read);

        builder.UseBuffer(transVis.visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(transVis.binOffsetsBuffer, AccessFlags.Read);
        builder.UseBuffer(transVis.indirectArgsBuffer, AccessFlags.Read);
        builder.UseBuffer(clusterLightData.clusterLightGrid, AccessFlags.Read);
        builder.UseBuffer(clusterLightData.clusterLightIndexList, AccessFlags.Read);
        builder.UseBuffer(clusterDecals.clusterDecalGrid, AccessFlags.Read);
        builder.UseBuffer(clusterDecals.clusterDecalIndexList, AccessFlags.Read);
        builder.UseBuffer(resources.depthWarpLut, AccessFlags.Read);
        builder.UseTexture(resources.integralLut, AccessFlags.Read);
        builder.UseTexture(sceneDepthTexture, AccessFlags.Read);

        builder.UseBuffer(persistentViewStateBuffer, AccessFlags.Read);
        builder.UseTexture(skyContext.skyboxTexture, AccessFlags.Read);
        builder.UseTexture(skyContext.iblLutTexture, AccessFlags.Read);

        var shadowAtlas = hasShadowMap ? shadowMap.shadowAtlas : Identifier<RGTexture>.Invalid;
        var evsmShadowAtlas = hasShadowMap ? shadowMap.evsmShadowAtlas : Identifier<RGTexture>.Invalid;
        var directionalShadowAtlas = hasShadowMap ? shadowMap.directionalShadowAtlas : Identifier<RGTexture>.Invalid;

        builder.UseTexture(shadowAtlas, AccessFlags.Read);
        builder.UseTexture(evsmShadowAtlas, AccessFlags.Read);
        builder.UseTexture(directionalShadowAtlas, AccessFlags.Read);

        var volumetricFogIntegrated = hasVolumetricFog ? volumetricFog.integratedVolume : Identifier<RGTexture>.Invalid;
        builder.UseTexture(volumetricFogIntegrated, AccessFlags.Read);

        var ltcLutTexture = _lightingPipelineResource.ltcLutTexture.IsValid
            ? rg.ImportTexture(_lightingPipelineResource.ltcLutTexture, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource)
            : Identifier<RGTexture>.Invalid;
        builder.UseTexture(ltcLutTexture, AccessFlags.Read);

        var colorPyramidTex = hasLitColorPyramid ? litColorPyramid.colorPyramid : Identifier<RGTexture>.Invalid;
        builder.UseTexture(colorPyramidTex, AccessFlags.Read);
        builder.UseTexture(hzbContext.texture, AccessFlags.Read);

        builder.SetPassData(new OitTransparentForwardPassData
        {
            visibleMeshlets = transVis.visibleMeshlets,
            binOffsetsBuffer = transVis.binOffsetsBuffer,
            indirectArgsBuffer = transVis.indirectArgsBuffer,
            sceneDepthTexture = sceneDepthTexture,
            clusterLightGrid = clusterLightData.clusterLightGrid,
            clusterLightIndexList = clusterLightData.clusterLightIndexList,
            clusterTilesX = clusterLightData.tilesX,
            clusterSliceCount = clusterLightData.sliceCount,
            clusterDecalGrid = clusterDecals.clusterDecalGrid,
            clusterDecalIndexList = clusterDecals.clusterDecalIndexList,
            integralLut = resources.integralLut,
            depthWarpLut = resources.depthWarpLut,
            shadowAtlas = shadowAtlas,
            evsmShadowAtlas = evsmShadowAtlas,
            shadowViewsBufferSrv = hasShadowMap ? shadowMap.shadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
            shadowIndicesBufferSrv = hasShadowMap ? shadowMap.shadowIndicesBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
            directionalShadowAtlas = directionalShadowAtlas,
            directionalShadowViewsBufferSrv = hasShadowMap ? shadowMap.directionalShadowViewsBufferSrv : RHIUtility.INVALID_BINDLESS_INDEX,
            cascadeCount = hasShadowMap ? shadowMap.cascadeCount : (uint)shadowSettings.cascadeCount.GetValueOrDefault(),
            maxShadowDistance = hasShadowMap ? shadowMap.maxShadowDistance : shadowSettings.maxDistance.GetValueOrDefault(),
            shadowFadeRange = hasShadowMap ? shadowMap.shadowFadeRange : 0.0f,
            cascadeSplits = hasShadowMap ? shadowMap.cascadeSplits : default,
            cascadeBlends = hasShadowMap ? shadowMap.cascadeBlends : default,
            dirPcssParams0 = hasShadowMap ? shadowMap.dirPcssParams0 : default,
            dirPcssParams1 = hasShadowMap ? shadowMap.dirPcssParams1 : default,
            pcssBlockerSampleCount = hasShadowMap ? shadowMap.pcssBlockerSampleCount : 0u,
            pcssFilterSampleCount = hasShadowMap ? shadowMap.pcssFilterSampleCount : 0u,
            pcssJitterFrameIndex = hasShadowMap ? shadowMap.pcssJitterFrameIndex : 0u,
            skyContext = skyContext,
            ltcLutTexture = ltcLutTexture,
            persistentViewStateBuffer = persistentViewStateBuffer,
            hzbContext = hzbContext,
            litColorPyramid = colorPyramidTex,
            litColorPyramidMipCount = hasLitColorPyramid ? litColorPyramid.mipCount : 0u,
            ssrEnableTransparent = (ssrEnabled && hasLitColorPyramid) ? 1u : 0u,
            ssrMaxSteps = ssrMaxSteps,
            ssrMaxDistance = ssrMaxDistance,
            ssrDepthThickness = ssrDepthThickness,
            ssrRoughnessFadeStart = ssrRoughnessFadeStart,
            ssrMaxRoughness = ssrMaxRoughness,
            ssrEdgeFade = ssrEdgeFade,
            enableContactShadows = contactShadowSettings.enabled.GetValueOrDefault() ? 1u : 0u,
            contactShadowSteps = (uint)math.max(contactShadowSettings.steps.GetValueOrDefault(), 0),
            contactShadowDistance = contactShadowSettings.maxDistance.GetValueOrDefault(),
            contactShadowNearThickness = contactShadowSettings.nearThickness.GetValueOrDefault(),
            contactShadowNearThicknessDistance = contactShadowSettings.nearThicknessDistance.GetValueOrDefault(),
            contactShadowRelativeThickness = contactShadowSettings.relativeThickness.GetValueOrDefault(),
            contactShadowMaxThickness = contactShadowSettings.maxThickness.GetValueOrDefault(),
            volumetricFogIntegrated = volumetricFogIntegrated,
            volumetricFogUvScale = hasVolumetricFog ? volumetricFog.uvScale : float2.one,
            volumetricFogMaxDistance = hasVolumetricFog ? volumetricFog.maxDistance : 0.0f,
            volumetricFogDepthDistribution = hasVolumetricFog ? volumetricFog.depthDistribution : 1.0f,
            volumetricFogSliceCount = hasVolumetricFog ? volumetricFog.volumeDepth : 0u,
            volumetricFogExtinction = hasVolumetricFog ? volumetricFog.extinction : 0.0f,
            volumetricFogHeightFalloff = hasVolumetricFog ? volumetricFog.heightFalloff : 0.0f,
            volumetricFogBaseHeight = hasVolumetricFog ? volumetricFog.baseHeight : 0.0f,
            volumetricFogAlbedo = hasVolumetricFog ? volumetricFog.albedo : float3.one,
            commandSignature = _dispatchMeshCommandSignature,
            variantRegistry = _assetManager.ShaderVariants,
            config = config
        });

        builder.SetRenderFunc<OitTransparentForwardPassData>(static (ref readonly passData, rasterCtx) =>
        {
            var variants = passData.variantRegistry.GetVariants(PassSemantic.TransparentForward);
            if (variants.Length == 0)
            {
                return;
            }

            var actualIndirectBuf = rasterCtx.GetActualBuffer(passData.indirectArgsBuffer);
            var visibleSrv = rasterCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource);
            var binOffsetsSrv = rasterCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
            var depthSrv = rasterCtx.GetActualBindlessIndex(passData.sceneDepthTexture, BindlessAccess.ShaderResource);
            var lightGridSrv = rasterCtx.GetActualBindlessIndex(passData.clusterLightGrid, BindlessAccess.ShaderResource);
            var lightIndicesSrv = rasterCtx.GetActualBindlessIndex(passData.clusterLightIndexList, BindlessAccess.ShaderResource);
            var decalGridSrv = rasterCtx.GetActualBindlessIndex(passData.clusterDecalGrid, BindlessAccess.ShaderResource);
            var decalIndicesSrv = rasterCtx.GetActualBindlessIndex(passData.clusterDecalIndexList, BindlessAccess.ShaderResource);
            var integralLutSrv = rasterCtx.GetActualBindlessIndex(passData.integralLut, BindlessAccess.ShaderResource);
            var depthWarpLutSrv = rasterCtx.GetActualBindlessIndex(passData.depthWarpLut, BindlessAccess.ShaderResource);

            var shadowAtlasSrv = rasterCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.ShaderResource);
            var evsmShadowAtlasSrv = rasterCtx.GetActualBindlessIndex(passData.evsmShadowAtlas, BindlessAccess.ShaderResource);
            var dirShadowAtlasSrv = rasterCtx.GetActualBindlessIndex(passData.directionalShadowAtlas, BindlessAccess.ShaderResource);
            var skyboxSrv = rasterCtx.GetActualBindlessIndex(passData.skyContext.skyboxTexture, BindlessAccess.ShaderResource);
            var iblLutSrv = rasterCtx.GetActualBindlessIndex(passData.skyContext.iblLutTexture, BindlessAccess.ShaderResource);
            var viewStateSrv = rasterCtx.GetActualBindlessIndex(passData.persistentViewStateBuffer, BindlessAccess.ShaderResource);
            var volumetricFogSrv = rasterCtx.GetActualBindlessIndex(passData.volumetricFogIntegrated, BindlessAccess.ShaderResource);
            var ltcLutSrv = rasterCtx.GetActualBindlessIndex(passData.ltcLutTexture, BindlessAccess.ShaderResource);
            var litColorPyramidSrv = rasterCtx.GetActualBindlessIndex(passData.litColorPyramid, BindlessAccess.ShaderResource);
            var hzbSrv = rasterCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);
            var hzbUvFactor = (passData.hzbContext.size.x > 0u && passData.hzbContext.size.y > 0u)
                ? new float2(rasterCtx.ScreenSize.x * 0.5f / passData.hzbContext.size.x, rasterCtx.ScreenSize.y * 0.5f / passData.hzbContext.size.y)
                : new float2(1.0f, 1.0f);

            var props = new TransparentForwardShaderProperties
            {
                visibleMeshletsBufferIndex = visibleSrv,
                binOffsetsBufferIndex = binOffsetsSrv,
                depthTextureIndex = depthSrv,
                clusterLightGridBufferIndex = lightGridSrv,
                clusterLightIndexBufferIndex = lightIndicesSrv,
                clusterTilesX = passData.clusterTilesX,
                clusterSliceCount = passData.clusterSliceCount,
                oitIntegralLutSrv = integralLutSrv,
                oitDepthWarpLutSrv = depthWarpLutSrv,
                oitWidth = passData.config.oitSize.x,
                oitHeight = passData.config.oitSize.y,
                oitPhysicalSliceCount = passData.config.physicalSliceCount,
                oitVirtualSliceCount = passData.config.maxVirtualSliceCount,
                oitLinearizationFactor = passData.config.linearizationFactor,
                oitFarPlane = passData.config.farPlane,
                oitSampleBias = passData.config.sampleBias,
                shadowAtlasSrv = shadowAtlasSrv,
                shadowViewsBufferSrv = passData.shadowViewsBufferSrv,
                shadowIndicesBufferSrv = passData.shadowIndicesBufferSrv,
                skyboxTextureSrv = skyboxSrv,
                iblLutTextureSrv = iblLutSrv,
                persistentViewStateBufferSrv = viewStateSrv,
                viewId = passData.config.viewId,
                skyboxMipCount = passData.skyContext.skyboxMipCount,
                skyboxTintAndIntensity = passData.skyContext.skyTintAndIntensity,
                skyboxRotationSinCos = passData.skyContext.skyRotationSinCos,
                directionalShadowAtlasSrv = dirShadowAtlasSrv,
                directionalShadowViewsBufferSrv = passData.directionalShadowViewsBufferSrv,
                cascadeCount = passData.cascadeCount,
                maxShadowDistance = passData.maxShadowDistance,
                shadowFadeRange = passData.shadowFadeRange,
                cascadeSplits = passData.cascadeSplits,
                cascadeBlends = passData.cascadeBlends,
                enableContactShadows = passData.enableContactShadows,
                contactShadowSteps = passData.contactShadowSteps,
                contactShadowDistance = passData.contactShadowDistance,
                contactShadowNearThickness = passData.contactShadowNearThickness,
                contactShadowNearThicknessDistance = passData.contactShadowNearThicknessDistance,
                contactShadowRelativeThickness = passData.contactShadowRelativeThickness,
                contactShadowMaxThickness = passData.contactShadowMaxThickness,
                volumetricFogIntegratedSrv = volumetricFogSrv,
                volumetricFogUvScale = passData.volumetricFogUvScale,
                volumetricFogMaxDistance = passData.volumetricFogMaxDistance,
                volumetricFogDepthDistribution = passData.volumetricFogDepthDistribution,
                volumetricFogSliceCount = passData.volumetricFogSliceCount,
                volumetricFogExtinction = passData.volumetricFogExtinction,
                volumetricFogHeightFalloff = passData.volumetricFogHeightFalloff,
                volumetricFogBaseHeight = passData.volumetricFogBaseHeight,
                volumetricFogAlbedo = passData.volumetricFogAlbedo,
                ltcLutTextureSrv = ltcLutSrv,
                evsmShadowAtlasSrv = evsmShadowAtlasSrv,
                litColorPyramidSrv = litColorPyramidSrv,
                litColorPyramidMipCount = passData.litColorPyramidMipCount,
                hzbTextureSrv = hzbSrv,
                hzbMipCount = passData.hzbContext.mipCount,
                hzbBaseSize = passData.hzbContext.size,
                hzbUvFactor = hzbUvFactor,
                ssrEnableTransparent = passData.ssrEnableTransparent,
                ssrMaxSteps = passData.ssrMaxSteps,
                ssrMaxDistance = passData.ssrMaxDistance,
                ssrDepthThickness = passData.ssrDepthThickness,
                ssrRoughnessFadeStart = passData.ssrRoughnessFadeStart,
                ssrMaxRoughness = passData.ssrMaxRoughness,
                ssrEdgeFade = passData.ssrEdgeFade,
                dirPcssParams0 = passData.dirPcssParams0,
                dirPcssParams1 = passData.dirPcssParams1,
                pcssBlockerSampleCount = passData.pcssBlockerSampleCount,
                pcssFilterSampleCount = passData.pcssFilterSampleCount,
                pcssJitterFrameIndex = passData.pcssJitterFrameIndex,
                clusterDecalGridBufferIndex = decalGridSrv,
                clusterDecalIndexBufferIndex = decalIndicesSrv
            };
            rasterCtx.SetPassProperties(in props);

            for (var i = 0; i < variants.Length; i++)
            {
                var variantIndex = variants[i];
                ref readonly var variant = ref passData.variantRegistry.GetVariant(variantIndex);
                if (!passData.variantRegistry.IsBytecodeReady(variant.Index) ||
                    !rasterCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.TransparentForward))
                {
                    continue;
                }

                var bin = (uint)variantIndex.Value;
                rasterCtx.SetUserData(bin, target: DataTarget.Graphics);
                rasterCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, (ulong)bin * INDIRECT_ARGS_STRIDE);
            }
        });
    }

    private void AddOitResolvePass(RenderGraph rg, Identifier<RGTexture> litColor, in OitFrameResources resources, in OitFrameConfig config)
    {
        using var builder = rg.AddComputeRenderPass<OitResolvePassData>("OitResolve");
        builder.UseTexture(resources.mrt0, AccessFlags.Read);
        builder.UseTexture(resources.mrt1, AccessFlags.Read);
        builder.UseTexture(resources.mrt2, AccessFlags.Read);
        builder.UseBuffer(resources.tileFlagsBuffer, AccessFlags.Read);
        builder.UseBuffer(resources.oitIndirectArgs, AccessFlags.Read);
        builder.UseTexture(litColor, AccessFlags.ReadWrite);

        builder.SetPassData(new OitResolvePassData
        {
            mrt0 = resources.mrt0,
            mrt1 = resources.mrt1,
            mrt2 = resources.mrt2,
            litColor = litColor,
            tileFlagsBuffer = resources.tileFlagsBuffer,
            indirectArgsBuffer = resources.oitIndirectArgs,
            commandSignature = _dispatchCommandSignature,
            shader = _oitPipelineResource.resolveShader,
            occTiles = config.occTiles
        });

        builder.SetRenderFunc<OitResolvePassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new OitResolveShaderProperties
            {
                mrt0Srv = computeCtx.GetActualBindlessIndex(passData.mrt0, BindlessAccess.ShaderResource),
                mrt1Srv = computeCtx.GetActualBindlessIndex(passData.mrt1, BindlessAccess.ShaderResource),
                mrt2Srv = computeCtx.GetActualBindlessIndex(passData.mrt2, BindlessAccess.ShaderResource),
                litColorUav = computeCtx.GetActualBindlessIndex(passData.litColor, BindlessAccess.UnorderedAccess),
                tileFlagsSrv = computeCtx.GetActualBindlessIndex(passData.tileFlagsBuffer, BindlessAccess.ShaderResource),
                occTilesX = passData.occTiles.x,
                occTilesY = passData.occTiles.y
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, OIT_INDIRECT_RESOLVE);
        });
    }

    private void AddOitTransparentDepthPostpass(RenderGraph rg, in TransparentVisibilityData transVis, Identifier<RGTexture> postTransparentDepth, Identifier<RGTexture> motionVectors)
    {
        using var builder = rg.AddRasterRenderPass<TransparentDepthPostpassData>("TransparentDepthPostpass");
        builder.SetColorAttachment(motionVectors, 0, AccessFlags.ReadWrite);
        builder.SetDepthAttachment(postTransparentDepth, AccessFlags.ReadWrite);
        builder.UseBuffer(transVis.visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(transVis.binOffsetsBuffer, AccessFlags.Read);
        builder.UseBuffer(transVis.indirectArgsBuffer, AccessFlags.Read);

        builder.SetPassData(new TransparentDepthPostpassData
        {
            visibleMeshlets = transVis.visibleMeshlets,
            binOffsetsBuffer = transVis.binOffsetsBuffer,
            indirectArgsBuffer = transVis.indirectArgsBuffer,
            commandSignature = _dispatchMeshCommandSignature,
            variantRegistry = _assetManager.ShaderVariants,
            depthPostpassBinOffset = transVis.depthPostpassBinOffset
        });

        builder.SetRenderFunc<TransparentDepthPostpassData>(static (ref readonly passData, rasterCtx) =>
        {
            var variants = passData.variantRegistry.GetVariants(PassSemantic.TransparentDepthPostpass);
            if (variants.Length == 0)
            {
                return;
            }

            var actualIndirectBuf = rasterCtx.GetActualBuffer(passData.indirectArgsBuffer);
            var visibleSrv = rasterCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource);
            var binOffsetsSrv = rasterCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);

            for (var i = 0; i < variants.Length; i++)
            {
                var variantIndex = variants[i];
                ref readonly var variant = ref passData.variantRegistry.GetVariant(variantIndex);
                if (!passData.variantRegistry.IsBytecodeReady(variant.Index) ||
                    !rasterCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.TransparentDepthPostpass))
                {
                    continue;
                }

                var bin = passData.depthPostpassBinOffset + (uint)variantIndex.Value;
                var props = new TransparentDepthPostpassShaderProperties
                {
                    visibleMeshletsBufferIndex = visibleSrv,
                    binOffsetsBufferIndex = binOffsetsSrv,
                    bin = bin,
                };
                rasterCtx.SetPassProperties(in props);
                rasterCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, (ulong)bin * INDIRECT_ARGS_STRIDE);
            }
        });
    }
}
