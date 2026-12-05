#if GHOST_EDITOR
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Collections.Concurrent;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private struct PickingSeedPassData
    {
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGBuffer> visibleMeshlets0;
        public Identifier<RGBuffer> visibleMeshlets1;
        public Identifier<RGTexture> pickingIdTex;
        public Handle<ComputeShader> shader;
        public uint2 pixelCoord;
        public uint2 renderSize;
    }

    private struct PickingCopyDepthPassData
    {
        public Identifier<RGTexture> sceneDepthTexture;
        public Handle<Shader> shader;
        public uint2 renderSize;
    }

    private struct TransparentPickingPassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ICommandSignature commandSignature;
        public ShaderVariantRegistry variantRegistry;
        public uint2 scissorOrigin;
        public uint2 scissorSize;
        public uint2 renderSize;
        public float alphaThreshold;
    }

    private struct PickingResolvePassData
    {
        public Identifier<RGTexture> pickingIdTex;
        public Identifier<RGBuffer> resultBuffer;
        public Handle<ComputeShader> shader;
        public uint2 pixelCoord;
        public uint requestToken;
    }

    private struct PickingCopyReadbackPassData
    {
        public Identifier<RGBuffer> resultBuffer;
        public Handle<GPUBuffer> readbackBuffer;
    }

    private EditorPickingPipelineResource _pickingPipelineResource = null!;
    private readonly ConcurrentQueue<PickingCompletedResult> _completedPickingResults = new();

    private void InitializePicking(AssetManager assetManager)
    {
        _pickingPipelineResource = new EditorPickingPipelineResource(assetManager);
        _pickingPipelineResource.Resolve();
    }

    private void DisposePicking()
    {
        _pickingPipelineResource?.Dispose();
        _pickingPipelineResource = null!;
        _completedPickingResults.Clear();
    }

    /// <summary>
    /// Dequeues a completed GPU picking result for editor consumption on the main thread.
    /// </summary>
    internal bool TryDequeuePickingResult(out PickingCompletedResult result)
    {
        return _completedPickingResults.TryDequeue(out result);
    }

    private void PollCompletedPickingForView(GPUViewContext viewContext, uint viewId, int frameIndex)
    {
        if (!viewContext.TryGetResource<PickingViewResource>(out var pickingResource))
        {
            return;
        }

        if (pickingResource.TryReadCompletedSlot(frameIndex, out var gpuResult))
        {
            _completedPickingResults.Enqueue(new PickingCompletedResult
            {
                viewId = viewId,
                entityId = gpuResult.entityId,
                requestToken = gpuResult.requestToken
            });
        }
    }

    private void AddPickingPassesIfRequested(RenderGraph rg, GPUViewContext viewContext, GhostRenderPayload ghostPayload, uint viewId, int frameIndex, int frameBufferCount, Identifier<RGTexture> sceneDepthTexture, uint2 renderSize)
    {
        if (!ghostPayload.TryGetPickingRequest(viewId, out var pickReq) || renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        if (!_pickingPipelineResource.pickingSeedShader.IsValid || !_pickingPipelineResource.pickingResolvePixelShader.IsValid)
        {
            return;
        }

        ref readonly var visData = ref rg.Blackboard.TryGet<GeometryVisibilityData>(out var hasVisData);
        if (!hasVisData)
        {
            return;
        }

        var pickingViewResource = viewContext.GetOrCreateResource<PickingViewResource, PickingViewResource.Desc>(new PickingViewResource.Desc
        {
            frameBufferCount = frameBufferCount
        });

        var readbackSlot = pickingViewResource.MarkAndGetReadbackSlot(frameIndex);
        if (!readbackSlot.IsValid)
        {
            return;
        }

        var pixelCoord = new uint2(Math.Min(pickReq.pixelCoord.x, renderSize.x - 1u), Math.Min(pickReq.pixelCoord.y, renderSize.y - 1u));

        var pickingIdDesc = RGTextureDesc.Absolute(renderSize.x, renderSize.y, TextureFormat.R32_UInt, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.RenderTarget | TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
        var pickingIdTex = rg.CreateTexture(in pickingIdDesc, "PickingIdTex");

        rg.AddClearRenderTargetPass(pickingIdTex, default, passName: "ClearPickingId");
        AddPickingSeedPass(rg, in visData, pickingIdTex, pixelCoord, renderSize);

        ref readonly var transVis = ref rg.Blackboard.TryGet<TransparentVisibilityData>(out var hasTransVis);
        var hasTransparentPicking = pickReq.includeTransparent && hasTransVis && transVis.isValid && _assetManager.ShaderVariants.GetVariants(PassSemantic.TransparentPicking).Length > 0 && _oitPipelineResource.copySceneDepthShader.IsValid;
        if (hasTransparentPicking)
        {
            var pickingDepthDesc = RGTextureDesc.AbsoluteDepth(renderSize.x, renderSize.y, TextureFormat.D32_Float, clearDepth: 0.0f, clearAtFirstUse: true, discardAtLastUse: true, usage: TextureUsage.DepthStencil);
            var pickingDepthTex = rg.CreateTexture(in pickingDepthDesc, "PickingDepthTex");

            AddPickingCopyDepthPass(rg, sceneDepthTexture, pickingDepthTex, renderSize);
            AddTransparentPickingPass(rg, in transVis, pickingIdTex, pickingDepthTex, pixelCoord, new uint2(1u, 1u), renderSize, pickReq.alphaThreshold);
        }

        var resultBufDesc = new BufferDesc
        {
            Size = (ulong)sizeof(PickingGpuResult),
            Stride = (uint)sizeof(PickingGpuResult),
            Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var resultBuffer = rg.CreateBuffer(in resultBufDesc, "PickingResultBuffer");

        AddPickingResolvePass(rg, pickingIdTex, resultBuffer, pixelCoord, pickReq.requestToken);
        AddPickingCopyReadbackPass(rg, resultBuffer, readbackSlot);
    }

    private void AddPickingSeedPass(RenderGraph rg, in GeometryVisibilityData visData, Identifier<RGTexture> pickingIdTex, uint2 pixelCoord, uint2 renderSize)
    {
        using var builder = rg.AddComputeRenderPass<PickingSeedPassData>("PickingSeed");
        builder.UseTexture(visData.visBuffer, AccessFlags.Read);
        builder.UseBuffer(visData.visibleMeshlets0, AccessFlags.Read);
        builder.UseBuffer(visData.visibleMeshlets1, AccessFlags.Read);
        builder.UseTexture(pickingIdTex, AccessFlags.WriteAll);

        builder.SetPassData(new PickingSeedPassData
        {
            visBuffer = visData.visBuffer,
            visibleMeshlets0 = visData.visibleMeshlets0,
            visibleMeshlets1 = visData.visibleMeshlets1,
            pickingIdTex = pickingIdTex,
            shader = _pickingPipelineResource.pickingSeedShader,
            pixelCoord = pixelCoord,
            renderSize = renderSize
        });

        builder.SetRenderFunc<PickingSeedPassData>(static (ref readonly passData, computeCtx) =>
        {
            var visSrv = computeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.ShaderResource);
            var vis0Srv = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets0, BindlessAccess.ShaderResource);
            var vis1Srv = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets1, BindlessAccess.ShaderResource);
            var pickingUav = computeCtx.GetActualBindlessIndex(passData.pickingIdTex, BindlessAccess.UnorderedAccess);

            var props = new PickingSeedShaderProperties
            {
                visBufferIndex = visSrv,
                visibleMeshletsPass1 = vis0Srv,
                visibleMeshletsPass2 = vis1Srv,
                pickingIdUav = pickingUav,
                pixelX = passData.pixelCoord.x,
                pixelY = passData.pixelCoord.y,
                renderWidth = passData.renderSize.x,
                renderHeight = passData.renderSize.y
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetUserDataWithProperties(in props);
            computeCtx.DispatchCompute(1u, 1u, 1u);
        });
    }

    private void AddPickingCopyDepthPass(RenderGraph rg, Identifier<RGTexture> sceneDepthTexture, Identifier<RGTexture> pickingDepthTex, uint2 renderSize)
    {
        using var builder = rg.AddRasterRenderPass<PickingCopyDepthPassData>("PickingCopyDepth");
        builder.SetDepthAttachment(pickingDepthTex, AccessFlags.WriteAll);
        builder.UseTexture(sceneDepthTexture, AccessFlags.Read);

        builder.SetPassData(new PickingCopyDepthPassData
        {
            sceneDepthTexture = sceneDepthTexture,
            shader = _oitPipelineResource.copySceneDepthShader,
            renderSize = renderSize
        });

        builder.SetRenderFunc<PickingCopyDepthPassData>(static (ref readonly passData, rasterCtx) =>
        {
            if (!passData.shader.IsValid || !rasterCtx.TrySetActiveShaderPass(passData.shader, 0))
            {
                return;
            }

            var props = new OitCopySceneDepthShaderProperties
            {
                sceneDepthSrv = rasterCtx.GetActualBindlessIndex(passData.sceneDepthTexture, BindlessAccess.ShaderResource),
                fullWidth = passData.renderSize.x,
                fullHeight = passData.renderSize.y,
                oitWidth = passData.renderSize.x,
                oitHeight = passData.renderSize.y
            };

            rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
            rasterCtx.DispatchMesh(1u, 1u, 1u);
        });
    }

    private void AddTransparentPickingPass(RenderGraph rg, in TransparentVisibilityData transVis, Identifier<RGTexture> pickingIdTex, Identifier<RGTexture> pickingDepthTex, uint2 scissorOrigin, uint2 scissorSize, uint2 renderSize, float alphaThreshold)
    {
        using var builder = rg.AddRasterRenderPass<TransparentPickingPassData>("TransparentPicking");
        builder.SetColorAttachment(pickingIdTex, 0, AccessFlags.ReadWrite);
        builder.SetDepthAttachment(pickingDepthTex, AccessFlags.ReadWrite);
        builder.UseBuffer(transVis.visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(transVis.binOffsetsBuffer, AccessFlags.Read);
        builder.UseBuffer(transVis.indirectArgsBuffer, AccessFlags.Read);

        builder.SetPassData(new TransparentPickingPassData
        {
            visibleMeshlets = transVis.visibleMeshlets,
            binOffsetsBuffer = transVis.binOffsetsBuffer,
            indirectArgsBuffer = transVis.indirectArgsBuffer,
            commandSignature = _dispatchMeshCommandSignature,
            variantRegistry = _assetManager.ShaderVariants,
            scissorOrigin = scissorOrigin,
            scissorSize = scissorSize,
            renderSize = renderSize,
            alphaThreshold = alphaThreshold
        });

        builder.SetRenderFunc<TransparentPickingPassData>(static (ref readonly passData, rasterCtx) =>
        {
            rasterCtx.SetViewport(new ViewportDesc { X = 0, Y = 0, Width = passData.renderSize.x, Height = passData.renderSize.y, MinDepth = 0.0f, MaxDepth = 1.0f });
            rasterCtx.SetScissorRect(new RectDesc { Left = passData.scissorOrigin.x, Top = passData.scissorOrigin.y, Right = passData.scissorOrigin.x + passData.scissorSize.x, Bottom = passData.scissorOrigin.y + passData.scissorSize.y });

            var actualIndirectBuf = rasterCtx.GetActualBuffer(passData.indirectArgsBuffer);
            var visibleSrv = rasterCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource);
            var binOffsetsSrv = rasterCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);

            var variants = passData.variantRegistry.GetVariants(PassSemantic.TransparentPicking);
            for (var i = 0; i < variants.Length; i++)
            {
                var variantIndex = variants[i];
                ref readonly var variant = ref passData.variantRegistry.GetVariant(variantIndex);
                if (!passData.variantRegistry.IsBytecodeReady(variant.Index) || !rasterCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.TransparentPicking))
                {
                    continue;
                }

                var bin = (uint)variantIndex.Value;
                var props = new TransparentPickingShaderProperties
                {
                    visibleMeshletsBufferIndex = visibleSrv,
                    binOffsetsBufferIndex = binOffsetsSrv,
                    binIndex = bin,
                    alphaThreshold = passData.alphaThreshold
                };

                rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
                rasterCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, (ulong)bin * INDIRECT_ARGS_STRIDE);
            }
        });
    }

    private void AddPickingResolvePass(RenderGraph rg, Identifier<RGTexture> pickingIdTex, Identifier<RGBuffer> resultBuffer, uint2 pixelCoord, uint requestToken)
    {
        using var builder = rg.AddComputeRenderPass<PickingResolvePassData>("PickingResolvePixel");
        builder.UseTexture(pickingIdTex, AccessFlags.Read);
        builder.UseBuffer(resultBuffer, AccessFlags.Write);

        builder.SetPassData(new PickingResolvePassData
        {
            pickingIdTex = pickingIdTex,
            resultBuffer = resultBuffer,
            shader = _pickingPipelineResource.pickingResolvePixelShader,
            pixelCoord = pixelCoord,
            requestToken = requestToken
        });

        builder.SetRenderFunc<PickingResolvePassData>(static (ref readonly passData, computeCtx) =>
        {
            var pickingSrv = computeCtx.GetActualBindlessIndex(passData.pickingIdTex, BindlessAccess.ShaderResource);
            var resultUav = computeCtx.GetActualBindlessIndex(passData.resultBuffer, BindlessAccess.UnorderedAccess);

            var props = new PickingResolveShaderProperties
            {
                pickingIdSrv = pickingSrv,
                resultBufferUav = resultUav,
                pixelX = passData.pixelCoord.x,
                pixelY = passData.pixelCoord.y,
                requestToken = passData.requestToken
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetUserDataWithProperties(in props);
            computeCtx.DispatchCompute(1u, 1u, 1u);
        });
    }

    private void AddPickingCopyReadbackPass(RenderGraph rg, Identifier<RGBuffer> resultBuffer, Handle<GPUBuffer> readbackBuffer)
    {
        using var builder = rg.AddUnsafeRenderPass<PickingCopyReadbackPassData>("PickingCopyReadback");
        builder.AllowPassCulling(false);
        builder.UseBuffer(resultBuffer, AccessFlags.Read);

        builder.SetPassData(new PickingCopyReadbackPassData
        {
            resultBuffer = resultBuffer,
            readbackBuffer = readbackBuffer
        });

        builder.SetRenderFunc<PickingCopyReadbackPassData>(static (ref readonly passData, unsafeCtx) =>
        {
            var cmd = unsafeCtx.GetCommandBufferUnsafe();
            var actualSrc = unsafeCtx.GetActualBuffer(passData.resultBuffer);
            cmd.Barrier(BarrierDesc.Buffer(actualSrc, BarrierSync.All, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopySource));
            cmd.CopyBuffer(passData.readbackBuffer, actualSrc, 0, 0, (ulong)sizeof(PickingGpuResult));
            cmd.Barrier(BarrierDesc.Buffer(actualSrc, BarrierSync.Copy, BarrierSync.All, BarrierAccess.CopySource, BarrierAccess.ShaderResource));
        });
    }
}
#endif
