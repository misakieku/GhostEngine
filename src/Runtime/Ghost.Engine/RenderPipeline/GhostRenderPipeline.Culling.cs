using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Core.Utilities;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct VisibleMeshletEntry
    {
        public uint instanceIndex;
        public uint meshletIndex;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct UnbinnedMeshletEntry
    {
        public uint instanceIndex;
        public uint meshletIndex;
        public uint variantIndex;
    }

    private struct MeshletCullPass1Data
    {
        public IWorkGraphProgram cullWorkGraphProgram;
        public Identifier<RGBuffer> visibleMeshletsPass1;
        public Identifier<RGBuffer> occludedMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> streamingRequestsBuffer;
        public Identifier<RGBuffer> streamingRequestsBitmaskBuffer;
        public Identifier<RGBuffer> residencyTouchBitmaskBuffer;
        public HzbContext hzbContext;
        public uint2 renderSize;
        public uint instanceCount;
        public uint instanceChunkCount;
        public uint instanceChunksBuffer;
        public uint chunkInstanceIndicesBuffer;
        public uint maxVisibleMeshlets;
        public uint maxStreamingRequests;
        public uint pagePoolSlotCount;
        public float lodErrorThreshold;
        public float cullingThreshold;
        public uint threadGroupCount;
        public uint entrypointIndex;
        public uint cullPassSemantic;
        public uint counterBufferSize;
        public uint4 supportedVariantMask0;
        public uint4 supportedVariantMask1;
    }

    private struct MeshletCullPass2Data
    {
        public Identifier<RGBuffer> visibleMeshletsPass2;
        public Identifier<RGBuffer> occludedMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public HzbContext hzbContext;
        public Handle<ComputeShader> shader;
        public uint2 renderSize;
        public uint maxVisibleMeshlets;
        public ulong cullIndirectOffset;

        public ICommandSignature commandSignature;
    }

    private struct PrepareIndirectArgsPassData
    {
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> binScatterCounters;
        public Handle<ComputeShader> shader;
        public uint cullPassIndex;
        public uint maxCount;
        public uint maxVariants;
        public bool skipExecution;
    }

    private struct SoftwareRasterizerPassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGTexture> visBuffer;
        public Handle<ComputeShader> shader;
        public uint2 renderSize;
        public ulong swIndirectOffset;
        public ICommandSignature commandSignature;
    }

    private struct ScatterMeshletsPassData
    {
        public Identifier<RGBuffer> unbinnedBuffer;
        public Identifier<RGBuffer> binnedBuffer;
        public Identifier<RGBuffer> binScatterCounters;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Handle<ComputeShader> shader;
        public uint totalVisibleOffset;
        public uint maxVisibleMeshlets;
        public uint isShadowPass;
        public ulong scatterIndirectOffset;
        public ICommandSignature commandSignature;
        public bool skipExecution;
    }

    private struct BuildHZBMipPassData
    {
        public Identifier<RGTexture> srcBuffer;
        public Identifier<RGTexture> dstTex;
        public Handle<ComputeShader> shader;
        public uint kernelIndex;
        public uint startMip;
        public uint minDstCount;
        public uint isFirstBatch;
        public uint2 srcLimit;
        public uint4 dstSize01;
        public uint4 dstSize23;
        public uint2 dispatchSize;
    }

    private static class CullCommon
    {
        public const uint DEFAULT_MAX_VARIANTS = 1024u;

        // Counter byte offsets matching CullCommon.hlsl
        public const uint OFFSET_PASS1_VISIBLE_COUNT = 0;
        public const uint OFFSET_PASS1_OCCLUDED_COUNT = 4;
        public const uint OFFSET_PASS2_VISIBLE_COUNT = 8;
        public const uint OFFSET_PASS1_VARIANT_COUNTS = 16;
        public static uint GetPass2VariantCountsOffset(uint maxVariants) => 16u + maxVariants * 4u;
        public static uint GetCounterBufferSize(uint maxVariants) => 16u + maxVariants * 8u;

        // Indirect draw arguments byte offsets matching CullCommon.hlsl
        public const uint INDIRECT_OFFSET_PASS1_VARIANTS = 0;
        public static uint GetPass2VariantsIndirectOffset(uint maxVariants) => maxVariants * 16u;
        public static uint GetPass2CullIndirectOffset(uint maxVariants) => maxVariants * 32u;
        public static uint GetPass1SwIndirectOffset(uint maxVariants) => maxVariants * 32u + 16u;
        public static uint GetScatterIndirectOffset(uint maxVariants) => maxVariants * 32u + 32u;
        public static uint GetIndirectArgsBufferSize(uint maxVariants) => maxVariants * 32u + 48u;
        public static uint GetBinOffsetsBufferSize(uint maxVariants) => maxVariants * 4u;
    }

    private uint GetMaxCullVariants()
    {
        var count = (uint)(_assetManager?.ShaderVariants?.Count ?? 0);
        return Math.Max(CullCommon.DEFAULT_MAX_VARIANTS, (count + 63u) & ~63u);
    }

    private ICommandSignature _dispatchCommandSignature = null!;

    private void InitializeCulling(RenderEngine renderEngine, AssetManager assetManager)
    {
        _dispatchCommandSignature = renderEngine.GraphicsEngine.CreateCommandSignature(new CommandSignatureDesc
        {
            Stride = 12,
            Arguments = new IndirectArgumentDesc[]
            {
                new() { Type = IndirectArgumentType.Dispatch }
            }
        }, default);
    }

    private void AddMeshletCullPass1(RenderGraph rg, HzbContext hzbContext, uint2 screenSize, uint instanceCount, Identifier<RGBuffer> streamingRequests,
        Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask, out Identifier<RGBuffer> visibleMeshlets, out Identifier<RGBuffer> occludedMeshlets,
        out Identifier<RGBuffer> counterBuffer)
    {
        AddMeshletCullPassInternal(rg, hzbContext, screenSize, instanceCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask, PassSemantic.Visibility, "MeshletCull_Pass1",
            out visibleMeshlets, out occludedMeshlets, out counterBuffer);
    }

    private void AddMeshletCullPassInternal(RenderGraph rg, HzbContext hzbContext, uint2 screenSize, uint instanceCount, Identifier<RGBuffer> streamingRequests,
        Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask, PassSemantic cullSemantic, string passName, out Identifier<RGBuffer> visibleMeshlets,
        out Identifier<RGBuffer> occludedMeshlets, out Identifier<RGBuffer> counterBuffer)
    {
        Logger.DebugAssert(_meshPipelineResource.cullWorkGraphProgram != null, "Cull work graph program should be initialized.");

        var cullProgram = _meshPipelineResource.cullWorkGraphProgram;
        var entrypointIndex = cullProgram.GetEntrypointIndex("ClearCountersNode");
        if (entrypointIndex == uint.MaxValue)
        {
            entrypointIndex = 0;
        }

        var isTransparent = cullSemantic != PassSemantic.Visibility;
        var maxVariants = GetMaxCullVariants();
        var counterBufferSize = CullCommon.GetCounterBufferSize(maxVariants);

        counterBuffer = rg.CreateBuffer(new BufferDesc
        {
            Size = counterBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, isTransparent ? "TransparentCounterBuffer" : "CounterBuffer");

        using var builder = rg.AddComputeRenderPass<MeshletCullPass1Data>(passName);

        // This pass carries the one-time backing memory initialization, so it must never be culled.
        if (!isTransparent)
        {
            builder.AllowPassCulling(false);
        }

        var entrySize = (uint)sizeof(UnbinnedMeshletEntry);
        var bufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;

        visibleMeshlets = builder.CreateBuffer(new BufferDesc
        {
            Size = bufferSize,
            Stride = entrySize,
            Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, isTransparent ? "UnbinnedTransparentMeshlets" : "UnbinnedMeshlets_Pass1");

        occludedMeshlets = builder.CreateBuffer(new BufferDesc
        {
            Size = isTransparent ? 16u : _settings.MaxVisibleMeshletsOnScreen * 12,
            Stride = 12,
            Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, isTransparent ? "TransparentOccludedScratch" : "OccludedInstances");

        builder.UseBuffer(visibleMeshlets, AccessFlags.Write);
        builder.UseBuffer(occludedMeshlets, AccessFlags.Write);
        builder.UseBuffer(counterBuffer, AccessFlags.Write);
        builder.UseBuffer(streamingRequests, AccessFlags.ReadWrite);
        builder.UseBuffer(streamingRequestsBitmask, AccessFlags.ReadWrite);
        builder.UseBuffer(residencyTouchBitmask, AccessFlags.ReadWrite);
        builder.UseTexture(hzbContext.texture, AccessFlags.Read);

        var cullPassSemantic = (uint)cullSemantic;
        var supportedVariants = _assetManager.ShaderVariants.GetVariants(cullSemantic);
        Span<uint> maskWords = stackalloc uint[8];
        for (var i = 0; i < supportedVariants.Length; i++)
        {
            var idx = (uint)supportedVariants[i].Value;
            if (idx < 256)
            {
                maskWords[(int)(idx >> 5)] |= 1u << (int)(idx & 31);
            }
        }

        var instanceChunkCount = _gpuScene.InstanceChunkCount;
        var passData = new MeshletCullPass1Data
        {
            cullWorkGraphProgram = cullProgram,
            visibleMeshletsPass1 = visibleMeshlets,
            occludedMeshlets = occludedMeshlets,
            counterBuffer = counterBuffer,
            streamingRequestsBuffer = streamingRequests,
            streamingRequestsBitmaskBuffer = streamingRequestsBitmask,
            residencyTouchBitmaskBuffer = residencyTouchBitmask,
            hzbContext = hzbContext,
            renderSize = screenSize,
            instanceCount = instanceCount,
            instanceChunkCount = instanceChunkCount,
            instanceChunksBuffer = _gpuScene.InstanceChunksBufferSrvIndex,
            chunkInstanceIndicesBuffer = _gpuScene.ChunkInstanceIndicesBufferSrvIndex,
            maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
            maxStreamingRequests = _assetManager.MeshletStreamingManager.MaxStreamingRequestsPerFrame,
            pagePoolSlotCount = _assetManager.MeshletStreamingManager.PagePoolSlotCount,
            lodErrorThreshold = _settings.MeshletLodErrorThreshold + _assetManager.MeshletStreamingManager.DynamicLodErrorBias,
            cullingThreshold = _settings.InstanceCullingThreshold,
            threadGroupCount = instanceChunkCount > 0u ? (instanceChunkCount + 63u) / 64u : 0u,
            entrypointIndex = entrypointIndex,
            cullPassSemantic = cullPassSemantic,
            counterBufferSize = counterBufferSize,
            supportedVariantMask0 = new uint4(maskWords[0], maskWords[1], maskWords[2], maskWords[3]),
            supportedVariantMask1 = new uint4(maskWords[4], maskWords[5], maskWords[6], maskWords[7]),
        };

        builder.SetPassData(passData);
        builder.SetRenderFunc<MeshletCullPass1Data>(static (ref readonly passData, computeCtx) =>
        {
            var visibleUav = computeCtx.GetActualBindlessIndex(passData.visibleMeshletsPass1, BindlessAccess.UnorderedAccess);
            var occludedUav = computeCtx.GetActualBindlessIndex(passData.occludedMeshlets, BindlessAccess.UnorderedAccess);
            var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess);
            var streamingRequestsUav = computeCtx.GetActualBindlessIndex(passData.streamingRequestsBuffer, BindlessAccess.UnorderedAccess);
            var streamingRequestsBitmaskUav = computeCtx.GetActualBindlessIndex(passData.streamingRequestsBitmaskBuffer, BindlessAccess.UnorderedAccess);
            var residencyTouchBitmaskUav = computeCtx.GetActualBindlessIndex(passData.residencyTouchBitmaskBuffer, BindlessAccess.UnorderedAccess);
            var hzbTextureIndex = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);

            var props = new InternalMeshletCullGraphShaderProperties
            {
                hzbMipCount = passData.hzbContext.mipCount,
                renderWidth = passData.renderSize.x,
                renderHeight = passData.renderSize.y,
                cullPassIndex = 0,
                visibleMeshletsUav = visibleUav,
                occludedMeshletsUav = occludedUav,
                counterBufferUav = counterUav,
                counterBufferDwordCount = passData.counterBufferSize >> 2,
                maxVisibleMeshlets = passData.maxVisibleMeshlets,
                lodErrorThreshold = passData.lodErrorThreshold,
                cullingThreshold = passData.cullingThreshold,
                instanceCount = passData.instanceCount,
                instanceChunkCount = passData.instanceChunkCount,
                instanceChunksBuffer = passData.instanceChunksBuffer,
                chunkInstanceIndicesBuffer = passData.chunkInstanceIndicesBuffer,
                hzbTexture = hzbTextureIndex,
                hzbBaseWidth = passData.hzbContext.size.x,
                hzbBaseHeight = passData.hzbContext.size.y,
                cullPassSemantic = passData.cullPassSemantic,
                streamingRequestsUav = streamingRequestsUav,
                maxStreamingRequests = passData.maxStreamingRequests,
                streamingRequestsBitmaskUav = streamingRequestsBitmaskUav,
                residencyTouchBitmaskUav = residencyTouchBitmaskUav,
                pagePoolSlotCount = passData.pagePoolSlotCount,
                supportedVariantMask0 = passData.supportedVariantMask0,
                supportedVariantMask1 = passData.supportedVariantMask1,
            };

            computeCtx.SetWorkGraph(passData.cullWorkGraphProgram);
            computeCtx.SetPassProperties(in props);

            var record = new WorkGraphDispatchGridRecord(passData.threadGroupCount, 1, 1);
            var dispatchDesc = DispatchGraphDesc.ForCPUInput(passData.entrypointIndex, 1, &record, (ulong)sizeof(WorkGraphDispatchGridRecord));
            computeCtx.DispatchGraph(in dispatchDesc);
        });
    }

    private void AddPrepareIndirectArgsPass(RenderGraph rg, Identifier<RGBuffer> counterBuffer, uint cullPassIndex, out Identifier<RGBuffer> indirectArgs, out Identifier<RGBuffer> binOffsets, out Identifier<RGBuffer> binScatterCounters, bool isTransparent = false)
    {
        var passLabel = isTransparent ? "PrepareTransparentIndirectArgs" : StringUtility.DebugFormat("PrepareIndirectArgs_Pass{0}", cullPassIndex + 1);
        using var builder = rg.AddComputeRenderPass<PrepareIndirectArgsPassData>(passLabel);

        var maxVariants = GetMaxCullVariants();
        var suffix = isTransparent ? "Transparent" : StringUtility.DebugFormat("Pass{0}", cullPassIndex + 1);

        indirectArgs = builder.CreateBuffer(new BufferDesc
        {
            Size = CullCommon.GetIndirectArgsBufferSize(maxVariants),
            Stride = 4,
            Usage = BufferUsage.IndirectArgument | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, StringUtility.DebugFormat("IndirectArgsBuffer_{0}", suffix));

        binOffsets = builder.CreateBuffer(new BufferDesc
        {
            Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, StringUtility.DebugFormat("BinOffsetsBuffer_{0}", suffix));

        binScatterCounters = builder.CreateBuffer(new BufferDesc
        {
            Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, StringUtility.DebugFormat("BinScatterCounters_{0}", suffix));

        builder.UseBuffer(counterBuffer, AccessFlags.Read);
        builder.UseBuffer(indirectArgs, AccessFlags.Write);
        builder.UseBuffer(binOffsets, AccessFlags.Write);
        builder.UseBuffer(binScatterCounters, AccessFlags.Write);

        builder.SetPassData(new PrepareIndirectArgsPassData
        {
            counterBuffer = counterBuffer,
            indirectArgsBuffer = indirectArgs,
            binOffsetsBuffer = binOffsets,
            binScatterCounters = binScatterCounters,
            shader = _meshPipelineResource.prepareIndirectArgsShader,
            cullPassIndex = isTransparent ? 2u : cullPassIndex,
            maxCount = _settings.MaxVisibleMeshletsOnScreen,
            maxVariants = maxVariants
        });

        builder.SetRenderFunc<PrepareIndirectArgsPassData>(static (ref readonly passData, computeCtx) =>
        {
            var isPass1Opaque = passData.cullPassIndex == 0;
            var isPass2Opaque = passData.cullPassIndex == 1;
            var variantCountsOffset = isPass2Opaque ? CullCommon.GetPass2VariantCountsOffset(passData.maxVariants) : CullCommon.OFFSET_PASS1_VARIANT_COUNTS;
            var visibleArgsOffset = isPass2Opaque ? CullCommon.GetPass2VariantsIndirectOffset(passData.maxVariants) : CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS;
            var occludedCountOffset = isPass1Opaque ? CullCommon.OFFSET_PASS1_OCCLUDED_COUNT : uint.MaxValue;
            var cullArgsOffset = isPass1Opaque ? CullCommon.GetPass2CullIndirectOffset(passData.maxVariants) : uint.MaxValue;
            var swArgsOffset = isPass1Opaque ? CullCommon.GetPass1SwIndirectOffset(passData.maxVariants) : uint.MaxValue;

            var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource);
            var indirectUav = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess);
            var binOffsetsUav = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.UnorderedAccess);
            var binCountersUav = computeCtx.GetActualBindlessIndex(passData.binScatterCounters, BindlessAccess.UnorderedAccess);

            var props = new InternalPrepareMeshletIndirectArgsShaderProperties
            {
                counterBuffer = counterUav,
                indirectArgsBuffer = indirectUav,
                binOffsetsBuffer = binOffsetsUav,
                binScatterCounters = binCountersUav,
                variantCountsOffset = variantCountsOffset,
                visibleArgsOffset = visibleArgsOffset,
                maxCount = passData.maxCount,
                maxVariants = passData.maxVariants,
                occludedCountOffset = occludedCountOffset,
                cullArgsOffset = cullArgsOffset,
                swArgsOffset = swArgsOffset,
                totalVisibleOffset = isPass2Opaque ? CullCommon.OFFSET_PASS2_VISIBLE_COUNT : CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                scatterArgsOffset = CullCommon.GetScatterIndirectOffset(passData.maxVariants),
                isTransparent = passData.cullPassIndex == 2u ? 1u : 0u,
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(1, 1, 1);
        });
    }

    private Identifier<RGBuffer> AddScatterMeshletsPass(RenderGraph rg, Identifier<RGBuffer> unbinnedBuffer, Identifier<RGBuffer> binScatterCounters, Identifier<RGBuffer> counterBuffer,
        Identifier<RGBuffer> indirectArgsBuffer, uint cullPassIndex, bool isTransparent = false)
    {
        var passLabel = isTransparent ? "ScatterTransparentMeshlets" : StringUtility.DebugFormat("ScatterMeshlets_Pass{0}", cullPassIndex + 1);
        using var builder = rg.AddComputeRenderPass<ScatterMeshletsPassData>(passLabel);

        var entrySize = (uint)sizeof(VisibleMeshletEntry);
        var bufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;

        var binnedBuffer = builder.CreateBuffer(new BufferDesc
        {
            Size = bufferSize,
            Stride = entrySize,
            Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, isTransparent ? "BinnedTransparentMeshlets" : StringUtility.DebugFormat("BinnedVisibleMeshlets_Pass{0}", cullPassIndex + 1));

        builder.UseBuffer(unbinnedBuffer, AccessFlags.Read);
        builder.UseBuffer(binnedBuffer, AccessFlags.Write);
        builder.UseBuffer(binScatterCounters, AccessFlags.ReadWrite);
        builder.UseBuffer(counterBuffer, AccessFlags.Read);
        builder.UseBuffer(indirectArgsBuffer, AccessFlags.Read);

        var totalVisibleOffset = cullPassIndex == 0 ? CullCommon.OFFSET_PASS1_VISIBLE_COUNT : CullCommon.OFFSET_PASS2_VISIBLE_COUNT;

        builder.SetPassData(new ScatterMeshletsPassData
        {
            unbinnedBuffer = unbinnedBuffer,
            binnedBuffer = binnedBuffer,
            binScatterCounters = binScatterCounters,
            counterBuffer = counterBuffer,
            indirectArgsBuffer = indirectArgsBuffer,
            shader = _meshPipelineResource.scatterMeshletsShader,
            totalVisibleOffset = totalVisibleOffset,
            maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
            isShadowPass = 0,
            scatterIndirectOffset = CullCommon.GetScatterIndirectOffset(GetMaxCullVariants()),
            commandSignature = _dispatchCommandSignature
        });

        builder.SetRenderFunc<ScatterMeshletsPassData>(static (ref readonly passData, computeCtx) => ExecuteScatterMeshletsPass(in passData, computeCtx));

        return binnedBuffer;
    }

    private static void ExecuteScatterMeshletsPass(ref readonly ScatterMeshletsPassData passData, IComputeRenderContext computeCtx)
    {
        if (passData.skipExecution)
        {
            return;
        }

        var unbinnedSrv = computeCtx.GetActualBindlessIndex(passData.unbinnedBuffer, BindlessAccess.ShaderResource);
        var binnedUav = computeCtx.GetActualBindlessIndex(passData.binnedBuffer, BindlessAccess.UnorderedAccess);
        var countersUav = computeCtx.GetActualBindlessIndex(passData.binScatterCounters, BindlessAccess.UnorderedAccess);
        var counterBuf = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource);

        var props = new InternalScatterMeshletsShaderProperties
        {
            unbinnedBuffer = unbinnedSrv,
            binnedBuffer = binnedUav,
            binScatterCounters = countersUav,
            counterBuffer = counterBuf,
            totalVisibleOffset = passData.totalVisibleOffset,
            maxVisibleMeshlets = passData.maxVisibleMeshlets,
            isShadowPass = passData.isShadowPass
        };

        computeCtx.SetActiveCompute(passData.shader, 0);
        computeCtx.SetPassProperties(in props);

        var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
        computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, passData.scatterIndirectOffset);
    }

    private void AddSoftwareRasterizerPass(RenderGraph rg, Identifier<RGBuffer> visibleMeshlets, Identifier<RGBuffer> binOffsetsBuffer, Identifier<RGBuffer> indirectArgsBuffer, Identifier<RGTexture> visBuffer, uint2 renderSize)
    {
        using var builder = rg.AddComputeRenderPass<SoftwareRasterizerPassData>("Rasterize_Software");

        builder.UseBuffer(visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(binOffsetsBuffer, AccessFlags.Read);
        builder.UseBuffer(indirectArgsBuffer, AccessFlags.Read);
        builder.UseTexture(visBuffer, AccessFlags.ReadWrite);

        var maxVariants = GetMaxCullVariants();

        builder.SetPassData(new SoftwareRasterizerPassData
        {
            visibleMeshlets = visibleMeshlets,
            binOffsetsBuffer = binOffsetsBuffer,
            indirectArgsBuffer = indirectArgsBuffer,
            visBuffer = visBuffer,
            shader = _meshPipelineResource.rasterizeSwShader,
            renderSize = renderSize,
            swIndirectOffset = CullCommon.GetPass1SwIndirectOffset(maxVariants),
            commandSignature = _dispatchCommandSignature
        });

        builder.SetRenderFunc<SoftwareRasterizerPassData>(static (ref readonly passData, computeCtx) =>
        {
            var visibleBufferIndex = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource);
            var binOffsetsIndex = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
            var visBufferUav = computeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.UnorderedAccess);

            var props = new InternalRasterizeSwShaderProperties
            {
                visBufferIndex = visBufferUav,
                visibleMeshletsBuffer = visibleBufferIndex,
                binOffsetsBuffer = binOffsetsIndex,
                renderWidth = passData.renderSize.x,
                renderHeight = passData.renderSize.y
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, passData.swIndirectOffset);
        });
    }

    private void AddBuildHZBPasses(RenderGraph rg, Identifier<RGTexture> visBuffer, HzbContext hzbContext, uint2 renderSize, uint kernelIndex = 0u)
    {
        if (hzbContext.mipCount == 0)
        {
            return;
        }

        Span<uint2> mipSizes = stackalloc uint2[(int)hzbContext.mipCount];
        mipSizes[0] = hzbContext.size;

        for (var i = 1; i < (int)hzbContext.mipCount; ++i)
        {
            var prev = mipSizes[i - 1];
            mipSizes[i] = new uint2(Math.Max(1u, prev.x / 2), Math.Max(1u, prev.y / 2));
        }

        var startMip = 0u;
        var batchIndex = 0u;

        while (startMip < hzbContext.mipCount)
        {
            var mipsInThisBatch = Math.Min(hzbContext.mipCount - startMip, 4u);
            var isFirstBatch = (startMip == 0);

            var srcLimit = isFirstBatch
                ? new uint2(renderSize.x, renderSize.y)
                : new uint2(mipSizes[(int)startMip - 1].x, mipSizes[(int)startMip - 1].y);

            var s0 = (mipsInThisBatch >= 1) ? mipSizes[(int)startMip] : default;
            var s1 = (mipsInThisBatch >= 2) ? mipSizes[(int)startMip + 1] : default;
            var s2 = (mipsInThisBatch >= 3) ? mipSizes[(int)startMip + 2] : default;
            var s3 = (mipsInThisBatch >= 4) ? mipSizes[(int)startMip + 3] : default;

            var passName = (kernelIndex == 0u)
                ? StringUtility.DebugFormat("BuildHZB_Batch{0}", batchIndex)
                : StringUtility.DebugFormat("BuildPrevSsrHZB_Batch{0}", batchIndex);
            using (var builder = rg.AddComputeRenderPass<BuildHZBMipPassData>(passName))
            {
                if (isFirstBatch)
                {
                    builder.UseTexture(visBuffer, AccessFlags.Read);
                    builder.UseTexture(hzbContext.texture, AccessFlags.Write);
                }
                else
                {
                    builder.UseTexture(hzbContext.texture, AccessFlags.ReadWrite);
                }

                builder.SetPassData(new BuildHZBMipPassData
                {
                    srcBuffer = visBuffer,
                    dstTex = hzbContext.texture,
                    shader = _meshPipelineResource.buildHZBShader,
                    kernelIndex = kernelIndex,
                    startMip = startMip,
                    minDstCount = mipsInThisBatch,
                    isFirstBatch = isFirstBatch ? 1u : 0u,
                    srcLimit = srcLimit,
                    dstSize01 = new uint4(s0.x, s0.y, s1.x, s1.y),
                    dstSize23 = new uint4(s2.x, s2.y, s3.x, s3.y),
                    dispatchSize = s0
                });

                builder.SetRenderFunc<BuildHZBMipPassData>(static (ref readonly passData, computeCtx) =>
                {
                    ExecuteHZBDownsamplePass(in passData, computeCtx);
                });
            }

            startMip += mipsInThisBatch;
            batchIndex++;
        }
    }

    private static void ExecuteHZBDownsamplePass(scoped in BuildHZBMipPassData passData, IComputeRenderContext computeCtx)
    {
        uint srcBuffer = 0;
        uint srcUavMip = 0;

        if (passData.isFirstBatch != 0)
        {
            srcBuffer = computeCtx.GetActualBindlessIndex(passData.srcBuffer, BindlessAccess.ShaderResource);
        }
        else
        {
            srcUavMip = computeCtx.GetActualBindlessIndex(passData.dstTex, BindlessAccess.UnorderedAccess, passData.startMip - 1);
        }

        Span<uint> requestedMips = stackalloc uint[4];
        Span<uint> dstUavs = stackalloc uint[4];
        for (var i = 0u; i < passData.minDstCount; i++)
        {
            requestedMips[(int)i] = passData.startMip + i;
        }

        computeCtx.GetActualBindlessIndices(passData.dstTex, requestedMips.Slice(0, (int)passData.minDstCount), dstUavs.Slice(0, (int)passData.minDstCount), BindlessAccess.UnorderedAccess);

        var props = new InternalBuildHZBShaderProperties
        {
            srcBuffer = srcBuffer,
            srcUavMip = srcUavMip,
            dstUavMip0 = dstUavs[0],
            dstUavMip1 = passData.minDstCount >= 2 ? dstUavs[1] : RHIUtility.INVALID_BINDLESS_INDEX,
            dstUavMip2 = passData.minDstCount >= 3 ? dstUavs[2] : RHIUtility.INVALID_BINDLESS_INDEX,
            dstUavMip3 = passData.minDstCount >= 4 ? dstUavs[3] : RHIUtility.INVALID_BINDLESS_INDEX,
            minDstCount = passData.minDstCount,
            isFirstBatch = passData.isFirstBatch,
            srcLimit = passData.srcLimit,
            _padding = default,
            dstSize01 = passData.dstSize01,
            dstSize23 = passData.dstSize23,
        };

        computeCtx.SetActiveCompute(passData.shader, (int)passData.kernelIndex);
        computeCtx.SetPassProperties(in props);

        var threadGroupsX = Math.Max(1u, (passData.dispatchSize.x + 7) / 8);
        var threadGroupsY = Math.Max(1u, (passData.dispatchSize.y + 7) / 8);
        computeCtx.DispatchCompute(threadGroupsX, threadGroupsY, 1);
    }

    private Identifier<RGBuffer> AddMeshletCullPass2(RenderGraph rg, Identifier<RGBuffer> occludedMeshlets, Identifier<RGBuffer> counter, Identifier<RGBuffer> indirectArgument, HzbContext hzbContext,
        uint2 renderSize)
    {
        using var builder = rg.AddComputeRenderPass<MeshletCullPass2Data>("MeshletCull_Pass2");

        var entrySize = (uint)sizeof(UnbinnedMeshletEntry);
        var bufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;

        var unbinnedMeshlets2 = builder.CreateBuffer(new BufferDesc
        {
            Size = bufferSize,
            Stride = entrySize,
            Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, "UnbinnedMeshlets_Pass2");

        builder.UseBuffer(unbinnedMeshlets2, AccessFlags.Write);
        builder.UseBuffer(occludedMeshlets, AccessFlags.Read);
        builder.UseBuffer(counter, AccessFlags.ReadWrite);
        builder.UseBuffer(indirectArgument, AccessFlags.Read);
        builder.UseTexture(hzbContext.texture, AccessFlags.Read);

        var maxVariants = GetMaxCullVariants();

        var passData = new MeshletCullPass2Data
        {
            visibleMeshletsPass2 = unbinnedMeshlets2,
            occludedMeshlets = occludedMeshlets,
            counterBuffer = counter,
            indirectArgsBuffer = indirectArgument,
            hzbContext = hzbContext,
            shader = _meshPipelineResource.occludedMeshletCullShader,
            renderSize = renderSize,
            maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
            cullIndirectOffset = CullCommon.GetPass2CullIndirectOffset(maxVariants),
            commandSignature = _dispatchCommandSignature
        };

        builder.SetPassData(passData);
        builder.SetRenderFunc<MeshletCullPass2Data>(static (ref readonly passData, computeCtx) =>
        {
            var visibleUav = computeCtx.GetActualBindlessIndex(passData.visibleMeshletsPass2, BindlessAccess.UnorderedAccess);
            var occludedSrv = computeCtx.GetActualBindlessIndex(passData.occludedMeshlets, BindlessAccess.ShaderResource);
            var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess);
            var hzbTextureIndex = computeCtx.GetActualBindlessIndex(passData.hzbContext.texture, BindlessAccess.ShaderResource);

            var props = new InternalOccludedMeshletCullShaderProperties
            {
                hzbMipCount = passData.hzbContext.mipCount,
                renderWidth = passData.renderSize.x,
                renderHeight = passData.renderSize.y,
                visibleMeshletsUav = visibleUav,
                occludedMeshletsUav = occludedSrv,
                counterBufferUav = counterUav,
                maxVisibleMeshlets = passData.maxVisibleMeshlets,
                hzbTexture = hzbTextureIndex,
                hzbBaseWidth = passData.hzbContext.size.x,
                hzbBaseHeight = passData.hzbContext.size.y,
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, passData.cullIndirectOffset);
        });

        return unbinnedMeshlets2;
    }

    private TransparentVisibilityData AddTransparentCullingPasses(RenderGraph rg, HzbContext hzbContext, uint2 renderSize, uint instanceCount,
        Identifier<RGBuffer> streamingRequests, Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask)
    {
        if (instanceCount == 0 || _assetManager.ShaderVariants.GetVariants(PassSemantic.TransparentForward).Length == 0)
        {
            var emptyData = new TransparentVisibilityData { isValid = false };
            rg.Blackboard.Add(ref emptyData);
            return emptyData;
        }

        AddMeshletCullPassInternal(rg, hzbContext, renderSize, instanceCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask,
            PassSemantic.TransparentForward, "TransparentMeshletCull", out var unbinnedTransparent, out _, out var counterBuffer);

        AddPrepareIndirectArgsPass(rg, counterBuffer, 0, out var indirectArgs, out var binOffsets, out var binScatterCounters, isTransparent: true);
        var visibleTransparent = AddScatterMeshletsPass(rg, unbinnedTransparent, binScatterCounters, counterBuffer, indirectArgs, 0, isTransparent: true);

        var data = new TransparentVisibilityData
        {
            visibleMeshlets = visibleTransparent,
            binOffsetsBuffer = binOffsets,
            indirectArgsBuffer = indirectArgs,
            counterBuffer = counterBuffer,
            depthPostpassBinOffset = GetMaxCullVariants() >> 1,
            isValid = true,
        };
        rg.Blackboard.Add(ref data);
        return data;
    }

    private void DisposeCulling()
    {
        _dispatchCommandSignature?.Dispose();
        _dispatchCommandSignature = null!;
    }
}
