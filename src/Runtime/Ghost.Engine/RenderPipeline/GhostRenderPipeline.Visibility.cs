using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private struct ClearVisibilityBufferPassData
    {
        public Identifier<RGTexture> visBuffer;
        public Handle<ComputeShader> shader;
    }

    // Bindless indices are passed via GPU-resident PassProperties CBV (b3) rather than RootConstants (b0) to prevent NVIDIA driver constant-specialization from baking stale descriptors across RenderGraph reallocations.
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct VisibilityShaderProperties
    {
        public uint visibleBufferIndex;
        public uint visBufferIndex;
        public uint binOffsetsIndex;
        public uint packedBinAndPass;
    }

    private struct VisibilityPassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public ulong indirectArgsOffset;
        public uint passIndex;
        public uint sceneBuffer;
        public ShaderVariantRegistry variantRegistry;
        public ICommandSignature commandSignature;
    }

    private struct ExportVisibilityDepthPassData
    {
        public Identifier<RGTexture> visBuffer;
        public Identifier<RGTexture> depthTexture;
        public Handle<ComputeShader> shader;
    }

    private ICommandSignature _dispatchMeshCommandSignature = null!;

    private void InitializeVisibility(RenderEngine renderEngine, AssetManager assetManager)
    {
        var indirectDesc = new CommandSignatureDesc
        {
            Stride = 12,
            Arguments = new IndirectArgumentDesc[]
            {
                new() { Type = IndirectArgumentType.DispatchMesh }
            }
        };
        _dispatchMeshCommandSignature = renderEngine.GraphicsEngine.CreateCommandSignature(in indirectDesc, default);
    }

    private Identifier<RGTexture> AddClearVisibilityBufferPass(RenderGraph rg)
    {
        using var builder = rg.AddComputeRenderPass<ClearVisibilityBufferPassData>("ClearVisibilityBuffer");

        var vbufferDesc = RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R32G32_UInt,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource,
            clearAtFirstUse: false);
        var visBuffer = builder.CreateTexture(in vbufferDesc, "VisibilityBuffer");

        builder.UseTexture(visBuffer, AccessFlags.Write);
        builder.SetPassData(new ClearVisibilityBufferPassData
        {
            visBuffer = visBuffer,
            shader = _materialPipelineResource.clearVisibilityBufferShader
        });

        builder.SetRenderFunc<ClearVisibilityBufferPassData>(static (ref readonly passData, computeCtx) =>
        {
            var visBufferUav = computeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.UnorderedAccess);
            var props = new InternalClearVisibilityBufferShaderProperties
            {
                visBufferIndex = visBufferUav
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            var threadGroupsX = Math.Max(1u, ((uint)computeCtx.ScreenSize.x + 15u) / 16u);
            var threadGroupsY = Math.Max(1u, ((uint)computeCtx.ScreenSize.y + 15u) / 16u);
            computeCtx.DispatchCompute(threadGroupsX, threadGroupsY, 1);
        });

        return visBuffer;
    }

    private void AddVisibilityBufferPass(RenderGraph rg, Identifier<RGBuffer> visibleMeshlets, Identifier<RGBuffer> binOffsetsBuffer, Identifier<RGBuffer> indirectArgsBuffer, uint cullPassIndex, uint sceneBuffer, ref Identifier<RGTexture> existingVisBuffer)
    {
        var isPass1 = cullPassIndex == 0;
        var passName = isPass1 ? "Visibility_Pass1_EarlyZ" : "Visibility_Pass2_LateZ";

        if (existingVisBuffer.IsInvalid)
        {
            existingVisBuffer = AddClearVisibilityBufferPass(rg);
        }

        using var builder = rg.AddUnsafeRenderPass<VisibilityPassData>(passName);

        builder.UseBuffer(visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(binOffsetsBuffer, AccessFlags.Read);
        builder.UseRandomAccessTexture(existingVisBuffer);
        builder.UseBuffer(indirectArgsBuffer, AccessFlags.Read);

        builder.AllowAsyncComputeOverlap(true);

        var maxVariants = GetMaxCullVariants();

        builder.SetPassData(new VisibilityPassData
        {
            visibleMeshlets = visibleMeshlets,
            binOffsetsBuffer = binOffsetsBuffer,
            visBuffer = existingVisBuffer,
            indirectArgsBuffer = indirectArgsBuffer,
            indirectArgsOffset = isPass1 ? CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS : CullCommon.GetPass2VariantsIndirectOffset(maxVariants),
            passIndex = cullPassIndex,
            sceneBuffer = sceneBuffer,
            variantRegistry = _assetManager.ShaderVariants,
            commandSignature = _dispatchMeshCommandSignature
        });

        builder.SetRenderFunc<VisibilityPassData>(static (ref readonly passData, unsafeCtx) =>
        {
            var screenWidth = (uint)unsafeCtx.ScreenSize.x;
            var screenHeight = (uint)unsafeCtx.ScreenSize.y;
            unsafeCtx.SetViewport(new ViewportDesc
            {
                X = 0,
                Y = 0,
                Width = screenWidth,
                Height = screenHeight,
                MinDepth = 0.0f,
                MaxDepth = 1.0f
            });
            unsafeCtx.SetScissorRect(new RectDesc
            {
                Left = 0,
                Top = 0,
                Right = screenWidth,
                Bottom = screenHeight
            });

            var actualIndirectBuf = unsafeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            var visibleBufferIndex = unsafeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource);
            var binOffsetsIndex = unsafeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
            var visBufferUav = unsafeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.UnorderedAccess);

            var variants = passData.variantRegistry.GetVariants(PassSemantic.Visibility);
            if (variants.Length == 0)
            {
                return;
            }

            // Bin 0..31 (merged at indirect arg 0): HW opaque meshlets using any ready Visibility shader (targetVariant = 0 skips alpha clip).
            for (var i = 0; i < variants.Length; i++)
            {
                var variantIndex = variants[i];
                if (!passData.variantRegistry.IsBytecodeReady(variantIndex))
                {
                    continue;
                }

                ref readonly var opaqueVariant = ref passData.variantRegistry.GetVariant(variantIndex);
                if (opaqueVariant.Shader.IsValid && unsafeCtx.TrySetActiveShaderPass(opaqueVariant.Shader, PassSemantic.Visibility))
                {
                    var visProps = new VisibilityShaderProperties
                    {
                        visibleBufferIndex = visibleBufferIndex,
                        visBufferIndex = visBufferUav,
                        binOffsetsIndex = binOffsetsIndex,
                        packedBinAndPass = passData.passIndex & 1u,
                    };
                    unsafeCtx.SetPassProperties(in visProps);
                    unsafeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, passData.indirectArgsOffset);
                    break;
                }
            }

            // Bins 64 + variantIndex: alpha-clipped meshlets rendered with each material shader's own ALPHA_STRATEGY.
            for (var i = 0; i < variants.Length; i++)
            {
                var variantIndex = variants[i];
                if (!passData.variantRegistry.IsBytecodeReady(variantIndex))
                {
                    continue;
                }

                ref readonly var variant = ref passData.variantRegistry.GetVariant(variantIndex);
                if (variant.Shader.IsValid && unsafeCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.Visibility))
                {
                    var bin = 64u + (uint)variantIndex.Value;
                    var visProps = new VisibilityShaderProperties
                    {
                        visibleBufferIndex = visibleBufferIndex,
                        visBufferIndex = visBufferUav,
                        binOffsetsIndex = binOffsetsIndex,
                        packedBinAndPass = (bin << 1) | (passData.passIndex & 1u),
                    };
                    unsafeCtx.SetPassProperties(in visProps);
                    var variantIndirectOffset = passData.indirectArgsOffset + bin * 16UL;
                    unsafeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, variantIndirectOffset);
                }
            }
        });
    }

    private Identifier<RGTexture> AddExportVisibilityDepthPass(RenderGraph rg, Identifier<RGTexture> visBuffer)
    {
        using var builder = rg.AddComputeRenderPass<ExportVisibilityDepthPassData>("ExportVisibilityDepth");

        var depthDesc = RGTextureDesc.Relative(
            1.0f,
            TextureFormat.R32_Float,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource,
            clearAtFirstUse: false);
        var depthTexture = builder.CreateTexture(in depthDesc, "SceneDepthBuffer");

        builder.UseTexture(visBuffer, AccessFlags.Read);
        builder.UseTexture(depthTexture, AccessFlags.Write);

        builder.SetPassData(new ExportVisibilityDepthPassData
        {
            visBuffer = visBuffer,
            depthTexture = depthTexture,
            shader = _materialPipelineResource.exportVisibilityDepthShader
        });

        builder.SetRenderFunc<ExportVisibilityDepthPassData>(static (ref readonly passData, computeCtx) =>
        {
            var visBufferIndex = computeCtx.GetActualBindlessIndex(passData.visBuffer, BindlessAccess.ShaderResource);
            var depthUavIndex = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.UnorderedAccess);

            var props = new InternalExportVisibilityDepthShaderProperties
            {
                visBufferIndex = visBufferIndex,
                depthTextureUav = depthUavIndex
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var threadGroupsX = Math.Max(1u, ((uint)computeCtx.ScreenSize.x + 15u) / 16u);
            var threadGroupsY = Math.Max(1u, ((uint)computeCtx.ScreenSize.y + 15u) / 16u);
            computeCtx.DispatchCompute(threadGroupsX, threadGroupsY, 1);
        });

        return depthTexture;
    }

    private void DisposeVisibility()
    {
        _dispatchMeshCommandSignature?.Dispose();
        _dispatchMeshCommandSignature = null!;
    }
}
