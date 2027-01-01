using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private struct FrameData : IDisposable
    {
        public Handle<GPUBuffer> frameBuffer;
        public UnsafeList<PunctualLightRequest> punctualLights;
        public UnsafeList<DecalRequest> decals;

        public void Dispose()
        {
            punctualLights.Dispose();
            decals.Dispose();
        }
    }

    private static Handle<GPUBuffer> CreateFrameBuffer(ResourceContext ctx, in FrameBufferDesc desc)
    {
        var frameData = new FrameBuffer
        {
            frameIndex = desc.frameIndex,
            sceneBuffer = desc.sceneBuffer,
            paletteOffsetBuffer = ctx.ResourceManager.PaletteOffsetBufferBindlessIndex,
            materialIndexBuffer = ctx.ResourceManager.MaterialIndexBufferBindlessIndex,
            materialBuffer = ctx.ResourceManager.MaterialBufferBindlessIndex,
            punctualLightsBuffer = desc.punctualLightsBuffer,
            punctualLightCount = desc.punctualLightCount,
            areaLightCount = desc.areaLightCount,
            directionalLightBuffer = desc.directionalLightBuffer,
            directionalLightCount = desc.directionalLightCount,
            primaryDirectionalLightIndex = desc.primaryDirectionalLightIndex,
            activeInstanceIndicesBuffer = desc.activeInstanceIndicesBuffer,
            pagePoolBuffer = desc.pagePoolBuffer,
            pageTableBuffer = desc.pageTableBuffer,
            vtTableBuffer = desc.vtTableBuffer,
            vtTableCount = desc.vtTableCount,
            vtIndirectionBuffer = desc.vtIndirectionBuffer,
            vtIndirectionCount = desc.vtIndirectionCount,
            vtMinMipBuffer = desc.vtMinMipBuffer,
            vtTouchedBitmaskUav = desc.vtTouchedBitmaskUav,
            skinInstanceBuffer = desc.skinInstanceBuffer,
            bonePaletteBuffer = desc.bonePaletteBuffer,
            decalsBuffer = desc.decalsBuffer,
            decalCount = desc.decalCount
        };

        var alignedSize = ((uint)sizeof(FrameBuffer) + 255u) & ~255u;
        var frameDesc = new BufferDesc
        {
            Size = alignedSize,
            Stride = alignedSize,
            Usage = BufferUsage.Constant | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        };

        var frameGpuBuffer = ctx.ResourceManager.CreateTransientBuffer(in frameDesc, "FrameDataBuffer");
        var pFrameData = (FrameBuffer*)ctx.ResourceDatabase.MapResource(frameGpuBuffer.AsResource(), 0, null);
        *pFrameData = frameData;
        ctx.ResourceDatabase.UnmapResource(frameGpuBuffer.AsResource(), 0, null);
        return frameGpuBuffer;
    }

    private static Handle<GPUBuffer> CreateViewDataBuffer(ResourceContext ctx, RenderRequest request, ViewBufferDesc desc)
    {
        var camPos = request.view.localToWorld.c3.xyz;
        var camDelta = camPos - desc.prevCameraPos;

        // Translation in camera-relative coordinates: column 3 is translation in column-major matrices
        var translation = float4x4.identity;
        translation.c3 = new float4(camDelta, 1.0f);

        // Projects positions relative to current camera into previous clip space:
        // preVP * [posRWS, 1] = prevVP * translation * [posRWS, 1] = prevVP * [posRWS + (C_curr - C_prev), 1]
        var preVP = math.mul(desc.prevVP, translation);

        var viewData = new ViewBuffer
        {
            viewMatrix = desc.viewMatrix,
            projectionMatrix = desc.projMatrix,
            viewProjectionMatrix = desc.viewProjMatrix,
            preVPMatrix = preVP,
            invViewProjectionMatrix = math.inverse(desc.unjitteredViewProjMatrix),
            cameraPositionWS = camPos,
            nearClip = request.view.nearClipPlane,
            cameraDirection = request.view.localToWorld.c2.xyz,
            farClip = request.view.farClipPlane,
            screenSize = new float4(desc.screenSize.x, desc.screenSize.y, 1.0f / desc.screenSize.x, 1.0f / desc.screenSize.y),
            jitterParams = new float4(desc.currentJitterUV.x, desc.currentJitterUV.y, desc.prevJitterUV.x, desc.prevJitterUV.y),
            renderingLayerMask = desc.renderingLayerMask,
            heightFogParams = desc.heightFogParams,
            frustum = desc.frustum,
            scaleBias = desc.scaleBias
        };

        desc.prevVP = desc.unjitteredViewProjMatrix;
        desc.prevCameraPos = camPos;
        desc.prevJitterUV = desc.currentJitterUV;

        var alignedSize = ((uint)sizeof(ViewBuffer) + 255u) & ~255u;
        var viewDesc = new BufferDesc
        {
            Size = alignedSize,
            Stride = alignedSize,
            Usage = BufferUsage.Constant | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        };

        var viewGpuBuffer = ctx.ResourceManager.CreateTransientBuffer(in viewDesc, "ViewDataBuffer");
        var pViewData = (ViewBuffer*)ctx.ResourceDatabase.MapResource(viewGpuBuffer.AsResource(), 0, null);
        *pViewData = viewData;
        ctx.ResourceDatabase.UnmapResource(viewGpuBuffer.AsResource(), 0, null);
        return viewGpuBuffer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ModifyVolumeSettings(ref ShadowSettings shadowSettings)
    {
        if (!_hardwareFeatures.useRayTracing)
        {
            if (shadowSettings.shadowMode == ShadowMode.RayTraced)
            {
                shadowSettings.shadowMode = ShadowMode.ShadowMap;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsColoredShadowActive(GhostRenderPayload ghostPayload, in ShadowSettings shadowSettings)
    {
        if (!shadowSettings.enableColoredShadows.GetValueOrDefault(true) || !_settings.EnableOit || shadowSettings.shadowMode is not (ShadowMode.ShadowMap or ShadowMode.VirtualShadowMap) ||
            ghostPayload.InstanceCount == 0 || ghostPayload.PrimaryDirectionalLightIndex < 0 ||
            _assetManager.ShaderVariants.GetVariants(PassSemantic.TransparentShadow).Length == 0)
        {
            return false;
        }

        ref readonly var dirRequest = ref ghostPayload.DirectionalLightRequests[ghostPayload.PrimaryDirectionalLightIndex];
        return dirRequest.light.castShadows != 0 && dirRequest.light.shadowDimmer > 0.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private KeywordMask128 BuildViewKeywords(in ShadowSettings shadowSettings, bool enableColoredShadow)
    {
        var viewKeywords = KeywordMask128.Empty;

        switch (_settings.DirectLightingMode)
        {
            case DirectLightingMode.Standard:
                viewKeywords = viewKeywords.Set(s_kwDirectLightingStandard.Id);
                break;
#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
            case DirectLightingMode.Stochastic:
                viewKeywords = viewKeywords.Set(s_kwDirectLightingStochastic.Id);
                break;
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
        }

        switch (shadowSettings.shadowMode)
        {
            case ShadowMode.ShadowMap:
                viewKeywords = viewKeywords.Set(_settings.DirectionalShadowFilteringQuality == ShadowFilteringQuality.High ? s_kwShadowShadowMapHigh.Id : s_kwShadowShadowMapLow.Id);
                if (enableColoredShadow)
                {
                    viewKeywords = viewKeywords.Set(s_kwColoredShadow.Id);
                }
                break;
            case ShadowMode.RayTraced:
                viewKeywords = viewKeywords.Set(s_kwShadowRayTraced.Id);
                break;
            case ShadowMode.VirtualShadowMap:
                viewKeywords = viewKeywords.Set(s_kwShadowVirtualShadowMap.Id);
                if (enableColoredShadow)
                {
                    viewKeywords = viewKeywords.Set(s_kwColoredShadow.Id);
                }
                break;
        }

        if (_hardwareFeatures.useRayTracing)
        {
            viewKeywords = viewKeywords.Set(_hardwareFeatures.rtBackend == RayTracingBackendMode.Software ? s_kwRtBackendSw.Id : s_kwRtBackendHw.Id);
        }

        return viewKeywords;
    }

    private FrameData SetUpFrame(scoped in ResourceContext ctx, GhostRenderPayload payload, uint frameIndex)
    {
        var lights = UploadLights(ctx, payload,
            out var punctualLightsSrv, out var punctualLightCount, out var areaLightCount,
            out var directionalLightSrv, out var directionalLightCount, out var primaryDirectionalLightIndex);
        var decals = UploadDecals(ctx, payload, out var decalsSrv, out var decalCount);

        var frameBufferDesc = new FrameBufferDesc
        {
            frameIndex = frameIndex,
            sceneBuffer = _gpuScene.SceneBufferSrvIndex,
            punctualLightsBuffer = punctualLightsSrv,
            punctualLightCount = punctualLightCount,
            areaLightCount = areaLightCount,
            directionalLightBuffer = directionalLightSrv,
            directionalLightCount = directionalLightCount,
            primaryDirectionalLightIndex = primaryDirectionalLightIndex,
            pagePoolBuffer = _assetManager.MeshletStreamingManager.PagePoolSrvIndex,
            pageTableBuffer = _assetManager.MeshletStreamingManager.PageTableSrvIndex,
            vtTableBuffer = _assetManager.VirtualTextureStreamingManager.TableBufferSrvIndex,
            vtTableCount = _assetManager.VirtualTextureStreamingManager.TableEntryCount,
            vtIndirectionBuffer = _assetManager.VirtualTextureStreamingManager.IndirectionBufferSrvIndex,
            vtIndirectionCount = _assetManager.VirtualTextureStreamingManager.IndirectionEntryCount,
            vtMinMipBuffer = _assetManager.VirtualTextureStreamingManager.MinMipBufferSrvIndex,
            vtTouchedBitmaskUav = _assetManager.VirtualTextureStreamingManager.TouchedBitmaskUavIndex,
            activeInstanceIndicesBuffer = _gpuScene.ActiveIndicesBufferSrvIndex,
            skinInstanceBuffer = _gpuSkinManager.SkinInstanceBufferSrvIndex,
            bonePaletteBuffer = _gpuSkinManager.BonePaletteBufferSrvIndex,
            decalsBuffer = decalsSrv,
            decalCount = decalCount,
        };

        var frameBuffer = CreateFrameBuffer(ctx, frameBufferDesc);
        return new FrameData
        {
            frameBuffer = frameBuffer,
            punctualLights = lights,
            decals = decals
        };
    }
}
