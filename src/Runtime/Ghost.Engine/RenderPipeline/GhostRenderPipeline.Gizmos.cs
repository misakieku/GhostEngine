#if GHOST_EDITOR
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private const float GIZMO_XRAY_ALPHA = 0.22f;

    private struct GizmoGridPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Handle<Shader> shader;
        public float4x4 invViewProj;
    }

    private struct GizmoCopyDepthPassData
    {
        public Identifier<RGTexture> sceneDepthTexture;
        public Handle<Shader> shader;
        public uint2 renderSize;
    }

    private struct GizmosPassData
    {
        public Handle<Shader> linesShader;
        public Handle<Shader> solidShader;
        public uint depthLinesSrv;
        public uint depthLineCount;
        public uint xrayLinesSrv;
        public uint xrayLineCount;
        public uint overlayLinesSrv;
        public uint overlayLineCount;
        public uint depthTrisSrv;
        public uint depthTriCount;
        public uint overlayTrisSrv;
        public uint overlayTriCount;
    }

    private struct SelectionOutlinePassData
    {
        public Handle<Shader> shader;
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGBuffer> visibleMeshlets0;
        public Identifier<RGBuffer> visibleMeshlets1;
        public Identifier<RGTexture> transparentIdTex;
        public uint selectedIdsSrv;
        public uint selectedIdCount;
        public uint2 renderSize;
    }

    private EditorGizmoPipelineResource _gizmoPipelineResource = null!;

    private void InitializeGizmos(AssetManager assetManager)
    {
        _gizmoPipelineResource = new EditorGizmoPipelineResource(assetManager);
        _gizmoPipelineResource.Resolve();
    }

    private void DisposeGizmos()
    {
        _gizmoPipelineResource?.Dispose();
        _gizmoPipelineResource = null!;
    }

    private void AddSelectionOutlinePasses(RenderGraph rg, in ResourceContext ctx, GhostRenderPayload ghostPayload, Identifier<RGTexture> colorTarget, Identifier<RGTexture> depthTexture, uint2 renderSize)
    {
        if (renderSize.x == 0u || renderSize.y == 0u || !_gizmoPipelineResource.selectionOutlineShader.IsValid)
        {
            return;
        }

        var selectedIds = ghostPayload.SelectedPickingEntityIds;
        if (selectedIds.Length == 0)
        {
            return;
        }

        ref readonly var visData = ref rg.Blackboard.TryGet<GeometryVisibilityData>(out var hasVisData);
        if (!hasVisData)
        {
            return;
        }

        var selectedIdsSrv = UploadGizmoBuffer(in ctx, selectedIds, "SelectionOutlineIds", out var selectedIdCount);
        if (selectedIdCount == 0u || selectedIdsSrv == RHIUtility.INVALID_BINDLESS_INDEX)
        {
            return;
        }

        var transparentIdTex = Identifier<RGTexture>.Invalid;
        if (ghostPayload.HasTransparentSelection && _oitPipelineResource.copySceneDepthShader.IsValid && _assetManager.ShaderVariants.GetVariants(PassSemantic.TransparentPicking).Length > 0)
        {
            ref readonly var transVis = ref rg.Blackboard.TryGet<TransparentVisibilityData>(out var hasTransVis);
            if (hasTransVis && transVis.isValid)
            {
                var idDesc = RGTextureDesc.Absolute(renderSize.x, renderSize.y, TextureFormat.R32_UInt, clearAtFirstUse: true, discardAtLastUse: true, usage: TextureUsage.RenderTarget | TextureUsage.ShaderResource);
                transparentIdTex = rg.CreateTexture(in idDesc, "SelectionTransparentIdTex");

                var depthDesc = RGTextureDesc.AbsoluteDepth(renderSize.x, renderSize.y, TextureFormat.D32_Float, clearDepth: 0.0f, clearAtFirstUse: true, discardAtLastUse: true, usage: TextureUsage.DepthStencil);
                var selectionDepthTex = rg.CreateTexture(in depthDesc, "SelectionTransparentDepthTex");

                AddPickingCopyDepthPass(rg, depthTexture, selectionDepthTex, renderSize);
                AddTransparentPickingPass(rg, in transVis, transparentIdTex, selectionDepthTex, uint2.zero, renderSize, renderSize, 0.001f);
            }
        }

        using var builder = rg.AddRasterRenderPass<SelectionOutlinePassData>("EditorSelectionOutline");
        builder.SetColorAttachment(colorTarget, 0, AccessFlags.ReadWrite);
        builder.UseTexture(visData.visBuffer, AccessFlags.Read);
        builder.UseBuffer(visData.visibleMeshlets0, AccessFlags.Read);
        builder.UseBuffer(visData.visibleMeshlets1, AccessFlags.Read);
        if (transparentIdTex.IsValid)
        {
            builder.UseTexture(transparentIdTex, AccessFlags.Read);
        }

        builder.SetPassData(new SelectionOutlinePassData
        {
            shader = _gizmoPipelineResource.selectionOutlineShader,
            visBuffer = visData.visBuffer,
            visibleMeshlets0 = visData.visibleMeshlets0,
            visibleMeshlets1 = visData.visibleMeshlets1,
            transparentIdTex = transparentIdTex,
            selectedIdsSrv = selectedIdsSrv,
            selectedIdCount = selectedIdCount,
            renderSize = renderSize
        });

        builder.SetRenderFunc<SelectionOutlinePassData>(static (ref readonly passData, rasterCtx) =>
        {
            if (!passData.shader.IsValid || !rasterCtx.TrySetActiveShaderPass(passData.shader, 0))
            {
                return;
            }

            var visSrv = rasterCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.ShaderResource);
            var vis0Srv = rasterCtx.GetActualBindlessIndex(passData.visibleMeshlets0, BindlessAccess.ShaderResource);
            var vis1Srv = rasterCtx.GetActualBindlessIndex(passData.visibleMeshlets1, BindlessAccess.ShaderResource);
            var transSrv = passData.transparentIdTex.IsValid ? rasterCtx.GetActualBindlessIndex(passData.transparentIdTex, BindlessAccess.ShaderResource) : RHIUtility.INVALID_BINDLESS_INDEX;

            var props = new EditorSelectionOutlineShaderProperties
            {
                outlineColor = new float4(1.0f, 0.584f, 0.141f, 0.95f),
                visBufferIndex = visSrv,
                visibleMeshletsPass1 = vis0Srv,
                visibleMeshletsPass2 = vis1Srv,
                transparentIdTexIndex = transSrv,
                selectedIdsBufferIndex = passData.selectedIdsSrv,
                selectedIdCount = passData.selectedIdCount,
                renderWidth = passData.renderSize.x,
                renderHeight = passData.renderSize.y
            };

            rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
            rasterCtx.DispatchMesh(1u, 1u, 1u);
        });
    }

    private void AddEditorGizmosPasses(RenderGraph rg, in ResourceContext ctx, GhostRenderPayload ghostPayload, Identifier<RGTexture> colorTarget, Identifier<RGTexture> depthTexture, uint2 renderSize, in float4x4 viewProjMatrix)
    {
        if (renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        if (ghostPayload.EnableEditorGrid && _gizmoPipelineResource.gridShader.IsValid)
        {
            AddEditorGizmoGridPass(rg, colorTarget, depthTexture, in viewProjMatrix);
        }

        var depthLines = ghostPayload.DepthLines;
        var xrayLines = ghostPayload.XRayLines;
        var overlayLines = ghostPayload.OverlayLines;
        var depthTris = ghostPayload.DepthTriangles;
        var overlayTris = ghostPayload.OverlayTriangles;

        var hasLines = _gizmoPipelineResource.linesShader.IsValid && (depthLines.Length > 0 || xrayLines.Length > 0 || overlayLines.Length > 0);
        var hasSolids = _gizmoPipelineResource.solidShader.IsValid && (depthTris.Length > 0 || overlayTris.Length > 0);
        if (!hasLines && !hasSolids)
        {
            return;
        }

        uint depthLineCount = 0u;
        uint xrayLineCount = 0u;
        uint overlayLineCount = 0u;
        uint depthTriCount = 0u;
        uint overlayTriCount = 0u;
        var depthLinesSrv = hasLines ? UploadGizmoBuffer(in ctx, depthLines, "GizmoDepthLines", out depthLineCount) : RHIUtility.INVALID_BINDLESS_INDEX;
        var xrayLinesSrv = hasLines ? UploadGizmoBuffer(in ctx, xrayLines, "GizmoXRayLines", out xrayLineCount) : RHIUtility.INVALID_BINDLESS_INDEX;
        var overlayLinesSrv = hasLines ? UploadGizmoBuffer(in ctx, overlayLines, "GizmoOverlayLines", out overlayLineCount) : RHIUtility.INVALID_BINDLESS_INDEX;
        var depthTrisSrv = hasSolids ? UploadGizmoBuffer(in ctx, depthTris, "GizmoDepthTriangles", out depthTriCount) : RHIUtility.INVALID_BINDLESS_INDEX;
        var overlayTrisSrv = hasSolids ? UploadGizmoBuffer(in ctx, overlayTris, "GizmoOverlayTriangles", out overlayTriCount) : RHIUtility.INVALID_BINDLESS_INDEX;

        var hasDepthTested = (depthLineCount > 0u || xrayLineCount > 0u || depthTriCount > 0u) && _oitPipelineResource.copySceneDepthShader.IsValid;
        var gizmoDepthTex = Identifier<RGTexture>.Invalid;
        if (hasDepthTested)
        {
            var gizmoDepthDesc = RGTextureDesc.AbsoluteDepth(renderSize.x, renderSize.y, TextureFormat.D32_Float, clearDepth: 0.0f, clearAtFirstUse: true, discardAtLastUse: true, usage: TextureUsage.DepthStencil);
            gizmoDepthTex = rg.CreateTexture(in gizmoDepthDesc, "GizmoDepthTex");
            AddGizmoCopyDepthPass(rg, depthTexture, gizmoDepthTex, renderSize);
        }

        using var builder = rg.AddRasterRenderPass<GizmosPassData>("EditorGizmos");
        builder.SetColorAttachment(colorTarget, 0, AccessFlags.ReadWrite);
        if (gizmoDepthTex.IsValid)
        {
            builder.SetDepthAttachment(gizmoDepthTex, AccessFlags.Read);
        }

        builder.SetPassData(new GizmosPassData
        {
            linesShader = _gizmoPipelineResource.linesShader,
            solidShader = _gizmoPipelineResource.solidShader,
            depthLinesSrv = depthLinesSrv,
            depthLineCount = depthLineCount,
            xrayLinesSrv = xrayLinesSrv,
            xrayLineCount = xrayLineCount,
            overlayLinesSrv = overlayLinesSrv,
            overlayLineCount = overlayLineCount,
            depthTrisSrv = depthTrisSrv,
            depthTriCount = depthTriCount,
            overlayTrisSrv = overlayTrisSrv,
            overlayTriCount = overlayTriCount
        });

        builder.SetRenderFunc<GizmosPassData>(static (ref readonly passData, rasterCtx) =>
        {
            if (passData.depthLineCount > 0u && passData.linesShader.IsValid && rasterCtx.TrySetActiveShaderPass(passData.linesShader, 0))
            {
                var props = new EditorGizmoLinesShaderProperties
                {
                    lineBufferSrv = passData.depthLinesSrv,
                    lineCount = passData.depthLineCount,
                    alphaMultiplier = 1.0f,
                    pad0 = 0u
                };
                rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
                rasterCtx.DispatchMesh((passData.depthLineCount + 31u) / 32u, 1u, 1u);
            }

            if (passData.xrayLineCount > 0u && passData.linesShader.IsValid && rasterCtx.TrySetActiveShaderPass(passData.linesShader, 1))
            {
                var props = new EditorGizmoLinesShaderProperties
                {
                    lineBufferSrv = passData.xrayLinesSrv,
                    lineCount = passData.xrayLineCount,
                    alphaMultiplier = GIZMO_XRAY_ALPHA,
                    pad0 = 0u
                };
                rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
                rasterCtx.DispatchMesh((passData.xrayLineCount + 31u) / 32u, 1u, 1u);
            }

            if (passData.depthTriCount > 0u && passData.solidShader.IsValid && rasterCtx.TrySetActiveShaderPass(passData.solidShader, 0))
            {
                var props = new EditorGizmoSolidShaderProperties
                {
                    triBufferSrv = passData.depthTrisSrv,
                    triCount = passData.depthTriCount,
                    alphaMultiplier = 1.0f,
                    pad0 = 0u
                };
                rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
                rasterCtx.DispatchMesh((passData.depthTriCount + 31u) / 32u, 1u, 1u);
            }

            if (passData.overlayTriCount > 0u && passData.solidShader.IsValid && rasterCtx.TrySetActiveShaderPass(passData.solidShader, 1))
            {
                var props = new EditorGizmoSolidShaderProperties
                {
                    triBufferSrv = passData.overlayTrisSrv,
                    triCount = passData.overlayTriCount,
                    alphaMultiplier = 1.0f,
                    pad0 = 0u
                };
                rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
                rasterCtx.DispatchMesh((passData.overlayTriCount + 31u) / 32u, 1u, 1u);
            }

            if (passData.overlayLineCount > 0u && passData.linesShader.IsValid && rasterCtx.TrySetActiveShaderPass(passData.linesShader, 2))
            {
                var props = new EditorGizmoLinesShaderProperties
                {
                    lineBufferSrv = passData.overlayLinesSrv,
                    lineCount = passData.overlayLineCount,
                    alphaMultiplier = 1.0f,
                    pad0 = 0u
                };
                rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
                rasterCtx.DispatchMesh((passData.overlayLineCount + 31u) / 32u, 1u, 1u);
            }
        });
    }

    private void AddEditorGizmoGridPass(RenderGraph rg, Identifier<RGTexture> colorTarget, Identifier<RGTexture> depthTexture, in float4x4 viewProjMatrix)
    {
        using var builder = rg.AddRasterRenderPass<GizmoGridPassData>("EditorGizmoGrid");
        builder.SetColorAttachment(colorTarget, 0, AccessFlags.ReadWrite);
        builder.UseTexture(depthTexture, AccessFlags.Read);

        builder.SetPassData(new GizmoGridPassData
        {
            depthTexture = depthTexture,
            shader = _gizmoPipelineResource.gridShader,
            invViewProj = math.inverse(viewProjMatrix)
        });

        builder.SetRenderFunc<GizmoGridPassData>(static (ref readonly passData, rasterCtx) =>
        {
            if (!passData.shader.IsValid || !rasterCtx.TrySetActiveShaderPass(passData.shader, 0))
            {
                return;
            }

            var props = new EditorGizmoGridShaderProperties
            {
                sceneDepthSrv = rasterCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                gridScale = 1.0f,
                majorGridScale = 10.0f,
                fadeDistance = 150.0f,
                invViewProj = passData.invViewProj
            };

            rasterCtx.SetUserDataWithProperties(in props, target: DataTarget.Graphics);
            rasterCtx.DispatchMesh(1u, 1u, 1u);
        });
    }

    private void AddGizmoCopyDepthPass(RenderGraph rg, Identifier<RGTexture> sceneDepthTexture, Identifier<RGTexture> gizmoDepthTex, uint2 renderSize)
    {
        using var builder = rg.AddRasterRenderPass<GizmoCopyDepthPassData>("GizmoCopyDepth");
        builder.SetDepthAttachment(gizmoDepthTex, AccessFlags.WriteAll);
        builder.UseTexture(sceneDepthTexture, AccessFlags.Read);

        builder.SetPassData(new GizmoCopyDepthPassData
        {
            sceneDepthTexture = sceneDepthTexture,
            shader = _oitPipelineResource.copySceneDepthShader,
            renderSize = renderSize
        });

        builder.SetRenderFunc<GizmoCopyDepthPassData>(static (ref readonly passData, rasterCtx) =>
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

    private static uint UploadGizmoBuffer<T>(in ResourceContext ctx, ReadOnlySpan<T> data, string debugName, out uint count)
        where T : unmanaged
    {
        count = (uint)data.Length;
        if (count == 0u)
        {
            return RHIUtility.INVALID_BINDLESS_INDEX;
        }

        var byteSize = (nuint)count * (nuint)sizeof(T);
        var desc = new BufferDesc
        {
            Size = byteSize,
            Stride = 4u,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var buffer = ctx.ResourceManager.CreateTransientBuffer(in desc, debugName);
        var pDest = ctx.ResourceDatabase.MapResource(buffer.AsResource(), 0, null);
        fixed (T* pSrc = data)
        {
            MemoryUtility.MemCpy(pDest, pSrc, byteSize);
        }
        ctx.ResourceDatabase.UnmapResource(buffer.AsResource(), 0, null);
        return ctx.ResourceDatabase.GetBindlessIndex(buffer.AsResource());
    }
}
#endif
