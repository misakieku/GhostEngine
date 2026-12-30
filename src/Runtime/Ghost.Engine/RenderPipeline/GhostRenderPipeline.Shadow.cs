using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private static readonly float4[] s_directionalQuadrantOffsets =
    [
        new float4(0.0f, 0.0f, 0.5f, 0.5f),
        new float4(0.5f, 0.0f, 0.5f, 0.5f),
        new float4(0.0f, 0.5f, 0.5f, 0.5f),
        new float4(0.5f, 0.5f, 0.5f, 0.5f)
    ];

    private const float DIR_LIGHT_PCSS_MIN_FILTER_MAX_ANGULAR_DIAMETER = 10.0f * (MathF.PI / 180.0f);
    private const float DIR_LIGHT_PCSS_BLOCKER_SEARCH_ANGULAR_DIAMETER = 12.0f * (MathF.PI / 180.0f);
    private const float DIR_LIGHT_PCSS_BLOCKER_SAMPLING_CLUMP_EXPONENT = 2.0f;

    private struct DirectionalShadowSetupResult
    {
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public uint shadowSize;
        public uint atlasResolution;
        public float4 cascadeSplits;
        public float4 cascadeBlends;
        public float maxShadowDistance;
        public float shadowFadeRange;
        public float4 dirPcssParams0;
        public float4 dirPcssParams1;
        public uint pcssBlockerSampleCount;
        public uint pcssFilterSampleCount;
    }

    private struct ClearShadowOccludersPassData
    {
        public Identifier<RGTexture> occluderMap;
        public Handle<ComputeShader> clearShader;
        public uint cascadeCount;
    }

    private struct GenerateShadowOccludersPassData
    {
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGTexture> occluderMap;
        public Handle<ComputeShader> generateShader;
        public uint directionalShadowViewsBufferSrv;
        public uint cascadeCount;
        public float4 cascadeSplits;
    }

    private struct GenerateTransparentShadowOccludersPassData
    {
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> indirectArgsBuffer;
        public Identifier<RGTexture> occluderMap;
        public Handle<ComputeShader> shader;
        public ICommandSignature commandSignature;
        public uint directionalShadowViewsBufferSrv;
        public uint maxVisibleMeshlets;
        public uint cascadeCount;
        public float4 cascadeSplits;
    }

    private struct BuildShadowOccluderHZBPassData
    {
        public Identifier<RGTexture> occluderMap;
        public Handle<ComputeShader> shader;
        public uint cascadeCount;
    }

    private struct DirectionalShadowCullPassData
    {
        public IWorkGraphProgram cullWorkGraphProgram;
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> transparentVisibleMeshlets;
        public Identifier<RGBuffer> transparentCounterBuffer;
        public Identifier<RGBuffer> streamingRequestsBuffer;
        public Identifier<RGBuffer> streamingRequestsBitmaskBuffer;
        public Identifier<RGBuffer> residencyTouchBitmaskBuffer;
        public Identifier<RGTexture> occluderMap;
        public uint instanceCount;
        public uint instanceChunkCount;
        public uint instanceChunksBuffer;
        public uint chunkInstanceIndicesBuffer;
        public uint cascadeCount;
        public uint coloredShadowCascadeCount;
        public uint directionalShadowViewsBufferSrv;
        public uint entrypointIndex;
        public uint maxVisibleMeshlets;
        public uint maxStreamingRequests;
        public uint pagePoolSlotCount;
        public uint maxStreamingRequestCascadeCount;
        public uint counterBufferSize;
        public float cullingThreshold;
        public uint4 supportedTransparentVariantMask0;
        public uint4 supportedTransparentVariantMask1;
    }

    private struct ShadowCullPassData
    {
        public IWorkGraphProgram cullWorkGraphProgram;
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public uint instanceCount;
        public uint instanceChunkCount;
        public uint instanceChunksBuffer;
        public uint chunkInstanceIndicesBuffer;
        public uint shadowViewCount;
        public uint shadowViewsBufferSrv;
        public uint entrypointIndex;
        public uint maxVisibleMeshlets;
        public uint counterBufferSize;
        public float cullingThreshold;
    }

    private struct ClearShadowAtlasPassData
    {
        public Identifier<RGTexture> shadowAtlas;
        public Handle<ComputeShader> shader;
        public uint atlasResolution;
    }

    private struct ClearShadowAtlasRectsPassData
    {
        public Identifier<RGTexture> shadowAtlas;
        public Handle<ComputeShader> shader;
        public uint dirtyRectsBufferSrv;
        public uint rectCount;
        public uint maxTileSize;
    }

    private struct DirtyAreaEvsmRequest
    {
        public uint4 srcRect;
        public float evsmExponent;
        public uint blurPasses;
    }

    private struct EvsmBlurPassData
    {
        public Identifier<RGTexture> depthAtlas;
        public Identifier<RGTexture> srcMoments;
        public Identifier<RGTexture> dstMoments;
        public Handle<ComputeShader> shader;
        public DirtyAreaEvsmRequest[] requests;
        public int kernelIndex;
        public uint blurPassIndex;
    }

    private struct SoftwareShadowRasterPassData
    {
        public Identifier<RGTexture> shadowAtlas;
        public Identifier<RGBuffer> binnedMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgs;
        public Handle<ComputeShader> shader;
        public ICommandSignature commandSignature;
        public uint shadowViewsBufferSrv;
        public uint atlasResolution;
        public uint swIndirectOffset;
        public bool skipExecution;
    }

    private struct PunctualShadowRasterPassData
    {
        public Identifier<RGTexture> shadowAtlas;
        public Identifier<RGBuffer> binnedMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgs;
        public ICommandSignature commandSignature;
        public uint shadowViewsBufferSrv;
        public uint atlasResolution;
        public ShaderVariantRegistry variantRegistry;
        public bool skipExecution;
    }

    private struct TransparentDirectionalShadowRasterPassData
    {
        public Identifier<RGTexture> transmittanceAtlas;
        public Identifier<RGTexture> transmittanceDepthAtlas;
        public Identifier<RGTexture> opaqueShadowAtlas;
        public Identifier<RGBuffer> binnedMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgs;
        public ICommandSignature commandSignature;
        public uint shadowViewsBufferSrv;
        public uint opaqueAtlasResolution;
        public uint transAtlasResolution;
        public ShaderVariantRegistry variantRegistry;
    }

    private readonly struct DirectionalShadowMapResult
    {
        public Identifier<RGTexture> directionalAtlas { get; init; }
        public Identifier<RGTexture> transmittanceAtlas { get; init; }
        public Identifier<RGTexture> transmittanceDepthAtlas { get; init; }
        public uint coloredCascadeCount { get; init; }
        public float transTexelSize { get; init; }

        public static DirectionalShadowMapResult Invalid => new()
        {
            directionalAtlas = Identifier<RGTexture>.Invalid,
            transmittanceAtlas = Identifier<RGTexture>.Invalid,
            transmittanceDepthAtlas = Identifier<RGTexture>.Invalid
        };
    }

    private readonly struct TransparentDirectionalShadowResult
    {
        public Identifier<RGTexture> transmittanceAtlas { get; init; }
        public Identifier<RGTexture> transmittanceDepthAtlas { get; init; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetPointFaceOrientation(int face, out float3 dir, out float3 up)
    {
        switch (face)
        {
            case 0: dir = new float3(1, 0, 0); up = new float3(0, 1, 0); break;
            case 1: dir = new float3(-1, 0, 0); up = new float3(0, 1, 0); break;
            case 2: dir = new float3(0, 1, 0); up = new float3(0, 0, -1); break;
            case 3: dir = new float3(0, -1, 0); up = new float3(0, 0, 1); break;
            case 4: dir = new float3(0, 0, 1); up = new float3(0, 1, 0); break;
            default: dir = new float3(0, 0, -1); up = new float3(0, 1, 0); break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float4x4 CreatePerspectiveReversedZ(float fovRadians, float aspect, float nearClip, float farClip)
    {
        var m11 = 1.0f / math.tan(fovRadians * 0.5f);
        var m00 = m11 / aspect;
        var m22 = nearClip / (nearClip - farClip);
        var m23 = farClip * nearClip / (farClip - nearClip);

        return new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 1.0f, 0.0f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float4x4 CreatePerspectiveAreaReversedZ(float fovRadians, float aspect, float nearClip, float farClip)
    {
        var e = 1.0f / math.tan(fovRadians * 0.5f);
        var m00 = aspect < 1.0f ? e : e / aspect;
        var m11 = aspect < 1.0f ? e * aspect : e;
        var m22 = nearClip / (nearClip - farClip);
        var m23 = farClip * nearClip / (farClip - nearClip);

        return new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 1.0f, 0.0f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetNonDirectionalSoftness(float softnessScale, float viewHeight, float shapeRadius)
    {
        // This derivation has been fitted with quartic regression checking against raytracing reference and with a resolution of 512
        var x = shapeRadius * softnessScale;
        var x2 = x * x;
        var softness = 0.02403461f + 3.452916f * x - 1.362672f * x2 + 0.6700115f * x2 * x + 0.2159474f * x2 * x2;
        softness /= 100.0f;

        softness *= viewHeight / 512;  // Make it resolution independent whereas the baseline is 512

        return softness;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetSlopeBasedBias(float softness)
    {
        // Shadow may select a different meshlet LOD than the main camera, so we need to increase the bias for softer shadows to avoid self-shadowing artifacts.
        const float maxBaseBias = 18.0f;
        var baseBias = 5.0f;
        return math.lerp(baseBias, maxBaseBias, math.min(1.0f, (softness * 100) / 5));
    }

    private struct PunctualShadowSetupResult
    {
        public uint shadowViewsBufferSrv;
        public uint shadowViewCount;
        public uint shadowIndicesBufferSrv;
        public uint dirtyShadowViewsBufferSrv;
        public uint dirtyShadowViewCount;
        public uint dirtyRectsBufferSrv;
        public uint maxDirtyTileSize;
        public DirtyAreaEvsmRequest[]? dirtyAreaEvsmRequests;
    }

    private readonly List<DirtyAreaEvsmRequest> _dirtyAreaEvsmScratch = new();

    private PunctualShadowSetupResult ExecutePerViewShadowSetup(ResourceContext ctx, in Frustum viewFrustum, float viewHeight, ReadOnlyView<PunctualLightRequest> lights, float3 cameraPosition, List<ShadowCacheKey> outDirtyKeys)
    {
        var result = new PunctualShadowSetupResult
        {
            shadowViewsBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX,
            shadowIndicesBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX,
            dirtyShadowViewsBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX,
            dirtyRectsBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX,
        };
        outDirtyKeys.Clear();
        _dirtyAreaEvsmScratch.Clear();

        var lightCount = lights.Length;
        if (lightCount == 0)
        {
            return result;
        }

        using var stackScope = AllocationManager.CreateStackScope();
        using var shadowIndices = new UnsafeArray<int>(lightCount, stackScope.AllocationHandle);
        shadowIndices.AsSpan().Fill(-1);

        using var allShadowViews = new UnsafeList<GPUShadowViewData>(Math.Max(16, lightCount * 6), AllocationHandle.TempRender);
        using var dirtyShadowViews = new UnsafeList<GPUShadowViewData>(Math.Max(16, lightCount * 6), AllocationHandle.TempRender);
        using var dirtyRects = new UnsafeList<uint4>(Math.Max(16, lightCount * 6), AllocationHandle.TempRender);

        Span<ShadowAtlasRegion> faceRegions = stackalloc ShadowAtlasRegion[6];
        Span<bool> faceDirty = stackalloc bool[6];
        var atlasSize = _punctualShadowCache.AtlasSize;

        for (var i = 0; i < lightCount; i++)
        {
            ref readonly var request = ref lights[i];
            ref readonly var light = ref request.light;
            ref readonly var shadowData = ref request.shadowData;

            var lightPosRWS = light.positionWS - cameraPosition;
            var lightDist = math.length(lightPosRWS);

            if (light.shadowDimmer <= 0.0f || (shadowData.fadeDistance > 0.0f && shadowData.fadeDistance < lightDist))
            {
                continue;
            }

            var sphere = new SphereBounds(lightPosRWS, light.range);
            if (!viewFrustum.Intersects(sphere))
            {
                continue;
            }

            var shadowSize = (light.lightTypeAndShadowSize >> 4) & 0xFFFFu;
            if (shadowSize == 0)
            {
                continue;
            }

            Logger.DebugAssert(shadowSize >= 32);

            var shadowFade = 1.0f;
            if (shadowData.fadeDistance > 0.0f)
            {
                var fadeStart = shadowData.fadeDistance * 0.85f;
                if (lightDist > fadeStart)
                {
                    shadowFade = math.saturate((shadowData.fadeDistance - lightDist) / Math.Max(shadowData.fadeDistance - fadeStart, 0.001f));
                }
            }

            var size = new float4(atlasSize, 1.0f / atlasSize, shadowSize, 1.0f / shadowSize);
            var nearPlane = shadowData.nearPlane > 0.0f ? shadowData.nearPlane : 0.05f;
            var farPlane = light.range;
            var lightType = light.lightTypeAndShadowSize & 0xFu;
            var lodErrorScale = shadowData.lodErrorScale > 0 ? shadowData.lodErrorScale : 1.0f;
            var lodErrorThreshold = _settings.MeshletLodErrorThreshold * lodErrorScale;

            var softness = GetNonDirectionalSoftness(1.0f, viewHeight, light.size.x);
            var basis = GetSlopeBasedBias(softness);

            if (lightType == (uint)GPULightType.Spot)
            {
                var cosOuter = (light.spotAngleScale > 0.0001f)
                    ? math.clamp(-light.spotAngleOffset / light.spotAngleScale, -1.0f, 1.0f)
                    : 0.7071f;
                var outerAngle = math.acos(cosOuter);
                var fov = math.clamp(outerAngle * 2.0f, 0.01f, math.radians(175.0f));

                var up = math.abs(light.directionWS.y) > 0.99f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f);
                var projMat = CreatePerspectiveReversedZ(fov, 1.0f, nearPlane, farPlane);

                var worldViewMat = CreateLookAtMatrix(light.positionWS, light.directionWS, up);
                var worldViewProj = math.mul(projMat, worldViewMat);
                var worldFrustum = Frustum.Create(worldViewProj, light.positionWS, light.directionWS, nearPlane, farPlane);

                var query = new ShadowViewCacheQuery
                {
                    entityKey = request.entityKey,
                    faceIndex = 0u,
                    positionWS = light.positionWS,
                    directionWS = light.directionWS,
                    range = farPlane,
                    fovOrAngle = fov,
                    nearPlane = nearPlane,
                    shadowSize = shadowSize,
                    lodErrorScale = lodErrorScale,
                    worldFrustum = worldFrustum,
                    upWS = float3.zero,
                    aspectRatio = 1.0f,
                };

                if (!_punctualShadowCache.TryAcquireView(in query, out var region, out var isDirty))
                {
                    continue;
                }

                var rwsViewMat = CreateLookAtMatrix(lightPosRWS, light.directionWS, up);
                var shadowViewProj = math.mul(projMat, rwsViewMat);
                var shadowFrustum = Frustum.Create(shadowViewProj, lightPosRWS, light.directionWS, nearPlane, farPlane);
                var pro = new float4(projMat[0][0], projMat[1][1], projMat[2][2], projMat[3][2]);
                var worldTexelSize = 2.0f / projMat[0][0] / shadowSize * 1.4142135623731f;

                var svData = new GPUShadowViewData
                {
                    cullingData = new GPUShadowCullingData
                    {
                        planes = shadowFrustum,
                        size = size,
                        lightPosRWSAndProj11 = new float4(lightPosRWS, projMat[1][1]),
                        lodErrorThreshold = lodErrorThreshold,
                        renderingLayerMask = shadowData.renderingLayerMask
                    },
                    samplingData = new GPUShadowSamplingData
                    {
                        shadowViewProj = shadowViewProj,
                        tileOffsetScale = region.tileOffsetScale,
                        shadowProjection = pro,
                        size = size,
                        normalBias = shadowData.normalBias * worldTexelSize,
                        slopeBias = basis * shadowData.depthBias * worldTexelSize,
                        worldTexelSize = worldTexelSize,
                        shadowFade = shadowFade,
                    }
                };

                shadowIndices[i] = allShadowViews.Count;
                allShadowViews.Add(svData);

                if (isDirty)
                {
                    dirtyShadowViews.Add(svData);
                    dirtyRects.Add(new uint4(region.x, region.y, region.width, region.height));
                    result.maxDirtyTileSize = Math.Max(result.maxDirtyTileSize, Math.Max(region.width, region.height));
                    outDirtyKeys.Add(new ShadowCacheKey(request.entityKey, 0u));
                }
            }
            else if (lightType == (uint)GPULightType.Point)
            {
                const float guardPixels = 4.0f;
                var fov = 2.0f * math.atan(shadowSize / (shadowSize - 2.0f * guardPixels));
                var projMat = CreatePerspectiveReversedZ(fov, 1.0f, nearPlane, farPlane);
                var pro = new float4(projMat[0][0], projMat[1][1], projMat[2][2], projMat[3][2]);
                var worldTexelSize = 2.0f / projMat[0][0] / shadowSize * 1.4142135623731f;

                var allAcquired = true;

                for (var f = 0; f < 6; f++)
                {
                    GetPointFaceOrientation(f, out var dir, out var up);
                    var worldViewMat = CreateLookAtMatrix(light.positionWS, dir, up);
                    var worldFrustum = Frustum.Create(math.mul(projMat, worldViewMat), light.positionWS, dir, nearPlane, farPlane);

                    var query = new ShadowViewCacheQuery
                    {
                        entityKey = request.entityKey,
                        faceIndex = (uint)f,
                        positionWS = light.positionWS,
                        directionWS = dir,
                        range = farPlane,
                        fovOrAngle = fov,
                        nearPlane = nearPlane,
                        shadowSize = shadowSize,
                        lodErrorScale = lodErrorScale,
                        worldFrustum = worldFrustum,
                        upWS = float3.zero,
                        aspectRatio = 1.0f,
                    };

                    if (!_punctualShadowCache.TryAcquireView(in query, out faceRegions[f], out faceDirty[f]))
                    {
                        _punctualShadowCache.ReleaseLightFaces(request.entityKey, (uint)f);
                        allAcquired = false;
                        break;
                    }
                }

                if (!allAcquired)
                {
                    continue;
                }

                shadowIndices[i] = allShadowViews.Count;

                for (var f = 0; f < 6; f++)
                {
                    GetPointFaceOrientation(f, out var dir, out var up);
                    var rwsViewMat = CreateLookAtMatrix(lightPosRWS, dir, up);
                    var shadowViewProj = math.mul(projMat, rwsViewMat);
                    var shadowFrustum = Frustum.Create(shadowViewProj, lightPosRWS, dir, nearPlane, farPlane);

                    var svData = new GPUShadowViewData
                    {
                        cullingData = new GPUShadowCullingData
                        {
                            planes = shadowFrustum,
                            size = size,
                            lightPosRWSAndProj11 = new float4(lightPosRWS, projMat[1][1]),
                            lodErrorThreshold = lodErrorThreshold,
                            renderingLayerMask = shadowData.renderingLayerMask
                        },
                        samplingData = new GPUShadowSamplingData
                        {
                            shadowViewProj = shadowViewProj,
                            tileOffsetScale = faceRegions[f].tileOffsetScale,
                            shadowProjection = pro,
                            size = size,
                            normalBias = shadowData.normalBias * worldTexelSize,
                            slopeBias = basis * shadowData.depthBias * worldTexelSize,
                            worldTexelSize = worldTexelSize,
                            shadowFade = shadowFade,
                        }
                    };

                    allShadowViews.Add(svData);

                    if (faceDirty[f])
                    {
                        dirtyShadowViews.Add(svData);
                        dirtyRects.Add(new uint4(faceRegions[f].x, faceRegions[f].y, faceRegions[f].width, faceRegions[f].height));
                        result.maxDirtyTileSize = Math.Max(result.maxDirtyTileSize, Math.Max(faceRegions[f].width, faceRegions[f].height));
                        outDirtyKeys.Add(new ShadowCacheKey(request.entityKey, (uint)f));
                    }
                }
            }
            else if (lightType == (uint)GPULightType.Rectangle)
            {
                var width = shadowData.areaSize.x > 0.001f ? shadowData.areaSize.x : math.max(light.size.x, 0.001f);
                var height = shadowData.areaSize.y > 0.001f ? shadowData.areaSize.y : math.max(light.size.y, 0.001f);
                var aspectRatio = width / height;
                var coneAngle = shadowData.shadowConeAngle > 0.01f ? math.clamp(shadowData.shadowConeAngle, math.radians(10.0f), math.radians(179.0f)) : math.radians(120.0f);

                var halfMinSize = 0.5f * math.min(width, height);
                var forwardOffset = -halfMinSize / math.tan(coneAngle * 0.5f);
                var shadowCamPosWS = light.positionWS + light.directionWS * forwardOffset;
                var shadowCamPosRWS = shadowCamPosWS - cameraPosition;

                var camNear = math.max(0.05f, nearPlane - forwardOffset);
                var camFar = math.max(camNear + 0.1f, farPlane - forwardOffset);

                var areaUp = math.lengthsq(math.cross(shadowData.upWS, light.directionWS)) > 1e-5f
                    ? math.normalize(shadowData.upWS)
                    : (math.abs(light.directionWS.y) > 0.99f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f));

                var projMat = CreatePerspectiveAreaReversedZ(coneAngle, aspectRatio, camNear, camFar);
                var worldViewMat = CreateLookAtMatrix(shadowCamPosWS, light.directionWS, areaUp);
                var worldViewProj = math.mul(projMat, worldViewMat);
                var worldFrustum = Frustum.Create(worldViewProj, shadowCamPosWS, light.directionWS, camNear, camFar);

                var query = new ShadowViewCacheQuery
                {
                    entityKey = request.entityKey,
                    faceIndex = 0u,
                    positionWS = shadowCamPosWS,
                    directionWS = light.directionWS,
                    range = camFar,
                    fovOrAngle = coneAngle,
                    nearPlane = camNear,
                    shadowSize = shadowSize,
                    lodErrorScale = lodErrorScale,
                    worldFrustum = worldFrustum,
                    upWS = areaUp,
                    aspectRatio = aspectRatio,
                };

                if (!_punctualShadowCache.TryAcquireView(in query, out var region, out var isDirty))
                {
                    continue;
                }

                var rwsViewMat = CreateLookAtMatrix(shadowCamPosRWS, light.directionWS, areaUp);
                var shadowViewProj = math.mul(projMat, rwsViewMat);
                var shadowFrustum = Frustum.Create(shadowViewProj, shadowCamPosRWS, light.directionWS, camNear, camFar);
                var pro = new float4(projMat[0][0], projMat[1][1], projMat[2][2], projMat[3][2]);
                var worldTexelSize = 2.0f / math.min(projMat[0][0], projMat[1][1]) / shadowSize * 1.4142135623731f;

                const float LOG2E = 1.44269504089f;
                var evsmExponentLog2 = (shadowData.evsmExponent > 0.0f ? shadowData.evsmExponent : 15.0f) * LOG2E;
                var evsmParams = new float4(evsmExponentLog2, shadowData.evsmLightLeakBias, shadowData.evsmVarianceBias, shadowData.evsmBlurPasses);

                var svData = new GPUShadowViewData
                {
                    cullingData = new GPUShadowCullingData
                    {
                        planes = shadowFrustum,
                        size = size,
                        lightPosRWSAndProj11 = new float4(shadowCamPosRWS, projMat[1][1]),
                        lodErrorThreshold = lodErrorThreshold,
                        renderingLayerMask = shadowData.renderingLayerMask
                    },
                    samplingData = new GPUShadowSamplingData
                    {
                        shadowViewProj = shadowViewProj,
                        tileOffsetScale = region.tileOffsetScale,
                        shadowProjection = pro,
                        size = size,
                        normalBias = 0.0f,
                        slopeBias = 0.0f,
                        worldTexelSize = worldTexelSize,
                        shadowFade = shadowFade,
                        evsmParams = evsmParams,
                    }
                };

                shadowIndices[i] = allShadowViews.Count;
                allShadowViews.Add(svData);

                if (isDirty)
                {
                    dirtyShadowViews.Add(svData);
                    dirtyRects.Add(new uint4(region.x, region.y, region.width, region.height));
                    result.maxDirtyTileSize = Math.Max(result.maxDirtyTileSize, Math.Max(region.width, region.height));
                    outDirtyKeys.Add(new ShadowCacheKey(request.entityKey, 0u));
                    _dirtyAreaEvsmScratch.Add(new DirtyAreaEvsmRequest
                    {
                        srcRect = new uint4(region.x, region.y, region.width, region.height),
                        evsmExponent = evsmExponentLog2,
                        blurPasses = shadowData.evsmBlurPasses,
                    });
                }
            }
        }

        if (_dirtyAreaEvsmScratch.Count > 0)
        {
            result.dirtyAreaEvsmRequests = _dirtyAreaEvsmScratch.ToArray();
        }

        result.shadowViewCount = (uint)allShadowViews.Count;
        if (result.shadowViewCount > 0)
        {
            var bufSize = result.shadowViewCount * (nuint)sizeof(GPUShadowViewData);
            var desc = new BufferDesc
            {
                Size = bufSize,
                Stride = (uint)sizeof(GPUShadowViewData),
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var svBuffer = ctx.ResourceManager.CreateTransientBuffer(in desc, "ShadowViewsBuffer");
            var pData = (GPUShadowViewData*)ctx.ResourceDatabase.MapResource(svBuffer.AsResource(), 0, null);
            MemoryUtility.MemCpy(pData, allShadowViews.GetUnsafePtr(), bufSize);
            ctx.ResourceDatabase.UnmapResource(svBuffer.AsResource(), 0, null);
            result.shadowViewsBufferSrv = ctx.ResourceDatabase.GetBindlessIndex(svBuffer.AsResource());

            var indicesBufSize = (nuint)(lightCount * sizeof(int));
            var indicesDesc = new BufferDesc
            {
                Size = indicesBufSize,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var indicesBuffer = ctx.ResourceManager.CreateTransientBuffer(in indicesDesc, "ShadowIndicesBuffer");
            var pIndicesData = (int*)ctx.ResourceDatabase.MapResource(indicesBuffer.AsResource(), 0, null);
            MemoryUtility.MemCpy(pIndicesData, shadowIndices.GetUnsafePtr(), indicesBufSize);
            ctx.ResourceDatabase.UnmapResource(indicesBuffer.AsResource(), 0, null);
            result.shadowIndicesBufferSrv = ctx.ResourceDatabase.GetBindlessIndex(indicesBuffer.AsResource());
        }

        result.dirtyShadowViewCount = (uint)dirtyShadowViews.Count;
        if (result.dirtyShadowViewCount > 0)
        {
            var dirtyBufSize = result.dirtyShadowViewCount * (nuint)sizeof(GPUShadowViewData);
            var dirtyDesc = new BufferDesc
            {
                Size = dirtyBufSize,
                Stride = (uint)sizeof(GPUShadowViewData),
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var dirtySvBuffer = ctx.ResourceManager.CreateTransientBuffer(in dirtyDesc, "DirtyShadowViewsBuffer");
            var pDirtyData = (GPUShadowViewData*)ctx.ResourceDatabase.MapResource(dirtySvBuffer.AsResource(), 0, null);
            MemoryUtility.MemCpy(pDirtyData, dirtyShadowViews.GetUnsafePtr(), dirtyBufSize);
            ctx.ResourceDatabase.UnmapResource(dirtySvBuffer.AsResource(), 0, null);
            result.dirtyShadowViewsBufferSrv = ctx.ResourceDatabase.GetBindlessIndex(dirtySvBuffer.AsResource());

            var rectsBufSize = result.dirtyShadowViewCount * (nuint)sizeof(uint4);
            var rectsDesc = new BufferDesc
            {
                Size = rectsBufSize,
                Stride = (uint)sizeof(uint4),
                Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var rectsBuffer = ctx.ResourceManager.CreateTransientBuffer(in rectsDesc, "DirtyShadowRectsBuffer");
            var pRectsData = (uint4*)ctx.ResourceDatabase.MapResource(rectsBuffer.AsResource(), 0, null);
            MemoryUtility.MemCpy(pRectsData, dirtyRects.GetUnsafePtr(), rectsBufSize);
            ctx.ResourceDatabase.UnmapResource(rectsBuffer.AsResource(), 0, null);
            result.dirtyRectsBufferSrv = ctx.ResourceDatabase.GetBindlessIndex(rectsBuffer.AsResource());
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float4x4 CreateLookAtMatrix(float3 eye, float3 forward, float3 up)
    {
        var zAxis = math.normalize(forward);
        var xAxis = math.normalize(math.cross(up, zAxis));
        var yAxis = math.cross(zAxis, xAxis);

        return new float4x4(
            xAxis.x, xAxis.y, xAxis.z, -math.dot(xAxis, eye),
            yAxis.x, yAxis.y, yAxis.z, -math.dot(yAxis, eye),
            zAxis.x, zAxis.y, zAxis.z, -math.dot(zAxis, eye),
            0.0f, 0.0f, 0.0f, 1.0f);
    }

    private static float4x4 CreateOrthographicReversedZ(float sizeX, float sizeY, float nearClip, float farClip)
    {
        var m00 = 2.0f / sizeX;
        var m11 = 2.0f / sizeY;
        var range = farClip - nearClip;
        var m22 = -1.0f / range;
        var m23 = farClip / range;

        return new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 0.0f, 1.0f);
    }

    private Identifier<RGTexture> AddPunctualShadowAtlasPass(RenderGraph rg, uint instanceCount, in PunctualShadowSetupResult setup, out Identifier<RGTexture> evsmAtlas)
    {
        evsmAtlas = _punctualShadowCache.EvsmAtlasTexture.IsValid
            ? rg.ImportTexture(_punctualShadowCache.EvsmAtlasTexture, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGTexture>.Invalid;

        if (!_punctualShadowCache.AtlasTexture.IsValid)
        {
            return Identifier<RGTexture>.Invalid;
        }

        var shadowAtlas = rg.ImportTexture(_punctualShadowCache.AtlasTexture, ResourceBarrierData.Common, ResourceBarrierData.Common);

        _meshPipelineResource.EnsureWorkGraphProgram(_renderEngine);
        var shadowProgram = _meshPipelineResource.shadowCullWorkGraphProgram;
        if (shadowProgram == null)
        {
            return shadowAtlas;
        }

        var hasDirtyWork = setup.dirtyShadowViewCount > 0u && instanceCount > 0u;

        var entrypointIndex = shadowProgram.GetEntrypointIndex("ClearCountersNode");
        if (entrypointIndex == uint.MaxValue)
        {
            entrypointIndex = 0;
        }

        var entrySize = (uint)sizeof(UnbinnedMeshletEntry);
        var visibleBufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;

        var maxVariants = GetMaxCullVariants();
        var counterBufferSize = CullCommon.GetCounterBufferSize(maxVariants);

        Identifier<RGBuffer> unbinnedMeshlets;
        var counterBuffer = rg.CreateBuffer(new BufferDesc
        {
            Size = counterBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, "ShadowCounterBuffer");

        using (var builder = rg.AddComputeRenderPass<ShadowCullPassData>("MeshletCull_Shadow"))
        {
            // Work Graph Shadow Culling (dirty views only)
            unbinnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "ShadowUnbinnedMeshlets");

            builder.UseBuffer(unbinnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(counterBuffer, AccessFlags.Write);

            builder.SetPassData(new ShadowCullPassData
            {
                cullWorkGraphProgram = shadowProgram,
                visibleMeshlets = unbinnedMeshlets,
                counterBuffer = counterBuffer,
                instanceCount = instanceCount,
                instanceChunkCount = _gpuScene.InstanceChunkCount,
                instanceChunksBuffer = _gpuScene.InstanceChunksBufferSrvIndex,
                chunkInstanceIndicesBuffer = _gpuScene.ChunkInstanceIndicesBufferSrvIndex,
                shadowViewCount = setup.dirtyShadowViewCount,
                shadowViewsBufferSrv = setup.dirtyShadowViewsBufferSrv,
                entrypointIndex = entrypointIndex,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                counterBufferSize = counterBufferSize,
                cullingThreshold = _settings.InstanceCullingThreshold,
            });

            builder.SetRenderFunc<ShadowCullPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (passData.shadowViewCount == 0u || passData.instanceCount == 0u)
                {
                    return;
                }

                var visibleUav = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.UnorderedAccess);
                var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess);

                var props = new InternalShadowCullGraphShaderProperties
                {
                    visibleMeshletsUav = visibleUav,
                    counterBufferUav = counterUav,
                    counterBufferDwordCount = passData.counterBufferSize >> 2,
                    maxVisibleMeshlets = passData.maxVisibleMeshlets,
                    instanceCount = passData.instanceCount,
                    instanceChunkCount = passData.instanceChunkCount,
                    instanceChunksBuffer = passData.instanceChunksBuffer,
                    chunkInstanceIndicesBuffer = passData.chunkInstanceIndicesBuffer,
                    shadowViewsBuffer = passData.shadowViewsBufferSrv,
                    shadowViewCount = passData.shadowViewCount,
                    cullingThreshold = passData.cullingThreshold,
                    occluderHzbSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    transparentVisibleMeshletsUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    transparentCounterBufferUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    maxTransparentVisibleMeshlets = 0u,
                    transparentShadowViewCount = 0u,
                    streamingRequestsUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    maxStreamingRequests = 0u,
                    streamingRequestsBitmaskUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    residencyTouchBitmaskUav = RHIUtility.INVALID_BINDLESS_INDEX,
                    pagePoolSlotCount = 0u,
                    maxStreamingRequestCascadeCount = 0u,
                };

                computeCtx.SetWorkGraph(passData.cullWorkGraphProgram);
                computeCtx.SetPassProperties(in props);

                var threadGroupsX = passData.instanceChunkCount > 0u ? (passData.instanceChunkCount + 63u) / 64u : 0u;
                var record = new WorkGraphDispatchGridRecord(threadGroupsX, passData.shadowViewCount, 1);
                var dispatchDesc = DispatchGraphDesc.ForCPUInput(passData.entrypointIndex, 1, &record, (ulong)sizeof(WorkGraphDispatchGridRecord));
                computeCtx.DispatchGraph(in dispatchDesc);
            });
        }

        // Prepare Indirect Arguments & Bin Offsets for Shadow
        Identifier<RGBuffer> indirectArgs;
        Identifier<RGBuffer> binOffsets;
        Identifier<RGBuffer> binScatterCounters;
        using (var builder = rg.AddComputeRenderPass<PrepareIndirectArgsPassData>("PrepareShadowIndirectArgs"))
        {
            indirectArgs = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetIndirectArgsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.IndirectArgument | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "ShadowIndirectArgsBuffer");

            binOffsets = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "ShadowBinOffsetsBuffer");

            binScatterCounters = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "ShadowBinScatterCounters");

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
                cullPassIndex = 0,
                maxCount = _settings.MaxVisibleMeshletsOnScreen,
                maxVariants = maxVariants,
                skipExecution = !hasDirtyWork
            });

            builder.SetRenderFunc<PrepareIndirectArgsPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (passData.skipExecution)
                {
                    return;
                }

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
                    variantCountsOffset = CullCommon.OFFSET_PASS1_VARIANT_COUNTS,
                    visibleArgsOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS,
                    maxCount = passData.maxCount,
                    maxVariants = passData.maxVariants,
                    occludedCountOffset = uint.MaxValue,
                    cullArgsOffset = uint.MaxValue,
                    swArgsOffset = uint.MaxValue,
                    totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                    scatterArgsOffset = CullCommon.GetScatterIndirectOffset(passData.maxVariants),
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(1, 1, 1);
            });
        }

        // Scatter Shadow Meshlets into contiguous variant bins
        Identifier<RGBuffer> binnedMeshlets;
        using (var builder = rg.AddComputeRenderPass<ScatterMeshletsPassData>("ScatterShadowMeshlets"))
        {
            binnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "ShadowBinnedMeshlets");

            builder.UseBuffer(unbinnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(binScatterCounters, AccessFlags.ReadWrite);
            builder.UseBuffer(counterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new ScatterMeshletsPassData
            {
                unbinnedBuffer = unbinnedMeshlets,
                binnedBuffer = binnedMeshlets,
                binScatterCounters = binScatterCounters,
                counterBuffer = counterBuffer,
                indirectArgsBuffer = indirectArgs,
                shader = _meshPipelineResource.scatterMeshletsShader,
                totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                isShadowPass = 1,
                scatterIndirectOffset = CullCommon.GetScatterIndirectOffset(maxVariants),
                commandSignature = _dispatchCommandSignature,
                skipExecution = !hasDirtyWork
            });

            builder.SetRenderFunc<ScatterMeshletsPassData>(static (ref readonly passData, computeCtx) => ExecuteScatterMeshletsPass(in passData, computeCtx));
        }

        // Clear only dirty shadow atlas rects
        using (var builder = rg.AddComputeRenderPass<ClearShadowAtlasRectsPassData>("ClearShadowAtlasRects"))
        {
            builder.UseTexture(shadowAtlas, AccessFlags.Write);
            builder.SetPassData(new ClearShadowAtlasRectsPassData
            {
                shadowAtlas = shadowAtlas,
                shader = _lightingPipelineResource.clearShadowAtlasRectsShader,
                dirtyRectsBufferSrv = setup.dirtyRectsBufferSrv,
                rectCount = hasDirtyWork ? setup.dirtyShadowViewCount : 0u,
                maxTileSize = setup.maxDirtyTileSize,
            });

            builder.SetRenderFunc<ClearShadowAtlasRectsPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (passData.rectCount == 0u)
                {
                    return;
                }

                var shadowAtlasUav = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess);
                var props = new InternalClearShadowAtlasRectsShaderProperties
                {
                    shadowAtlasIndex = shadowAtlasUav,
                    dirtyRectsBuffer = passData.dirtyRectsBufferSrv,
                    rectCount = passData.rectCount,
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                var threadGroups = Math.Max(1u, (passData.maxTileSize + 15u) / 16u);
                computeCtx.DispatchCompute(threadGroups, threadGroups, passData.rectCount);
            });
        }

        // Hardware Raster Shadow Depth for Macro-triangles (Bins 0 and 2..N)
        using (var builder = rg.AddUnsafeRenderPass<PunctualShadowRasterPassData>("PunctualShadowRaster"))
        {
            builder.UseRandomAccessTexture(shadowAtlas);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.AllowAsyncComputeOverlap(true);

            builder.SetPassData(new PunctualShadowRasterPassData
            {
                shadowAtlas = shadowAtlas,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                commandSignature = _dispatchMeshCommandSignature,
                shadowViewsBufferSrv = setup.dirtyShadowViewsBufferSrv,
                atlasResolution = _punctualShadowCache.AtlasSize,
                variantRegistry = _assetManager.ShaderVariants,
                skipExecution = !hasDirtyWork,
            });

            builder.SetRenderFunc<PunctualShadowRasterPassData>(static (ref readonly passData, unsafeCtx) =>
            {
                if (passData.skipExecution)
                {
                    return;
                }

                unsafeCtx.SetViewport(new ViewportDesc
                {
                    X = 0,
                    Y = 0,
                    Width = passData.atlasResolution,
                    Height = passData.atlasResolution,
                    MinDepth = 0.0f,
                    MaxDepth = 1.0f
                });
                unsafeCtx.SetScissorRect(new RectDesc
                {
                    Left = 0,
                    Top = 0,
                    Right = passData.atlasResolution,
                    Bottom = passData.atlasResolution
                });

                var binnedMeshletsSrv = unsafeCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource);
                var binOffsetsSrv = unsafeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
                var shadowAtlasUav = unsafeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess);
                var actualIndirectBuf = unsafeCtx.GetActualBuffer(passData.indirectArgs);

                DispatchShadowGeometryBins(unsafeCtx, passData.variantRegistry, passData.commandSignature, actualIndirectBuf, binnedMeshletsSrv, passData.shadowViewsBufferSrv, binOffsetsSrv, shadowAtlasUav, PassSemantic.Shadow);
            });
        }

        // Software Raster Shadow Depth for Micro-triangles (Bin 1)
        using (var builder = rg.AddComputeRenderPass<SoftwareShadowRasterPassData>("RasterizeShadowSw"))
        {
            builder.UseTexture(shadowAtlas, AccessFlags.ReadWrite);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new SoftwareShadowRasterPassData
            {
                shadowAtlas = shadowAtlas,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                shader = _lightingPipelineResource.rasterizeShadowSwShader,
                commandSignature = _dispatchCommandSignature,
                shadowViewsBufferSrv = setup.dirtyShadowViewsBufferSrv,
                atlasResolution = _punctualShadowCache.AtlasSize,
                swIndirectOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS + 16u,
                skipExecution = !hasDirtyWork
            });

            builder.SetRenderFunc<SoftwareShadowRasterPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (passData.skipExecution)
                {
                    return;
                }

                var shadowAtlasUav = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess);
                var binnedMeshletsSrv = computeCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource);
                var binOffsetsSrv = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);

                var props = new InternalRasterizeShadowSwShaderProperties
                {
                    shadowAtlasUavIndex = shadowAtlasUav,
                    binnedMeshletsBuffer = binnedMeshletsSrv,
                    binOffsetsBuffer = binOffsetsSrv,
                    shadowViewsBufferSrv = passData.shadowViewsBufferSrv,
                    atlasResolution = passData.atlasResolution,
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);

                var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgs);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, passData.swIndirectOffset);
            });
        }

        if (hasDirtyWork && evsmAtlas.IsValid && setup.dirtyAreaEvsmRequests is { Length: > 0 } evsmRequests && _lightingPipelineResource.evsmBlurShader.IsValid)
        {
            AddEvsmBlurPasses(rg, shadowAtlas, evsmAtlas, evsmRequests);
        }

        return shadowAtlas;
    }

    private void AddEvsmBlurPasses(RenderGraph rg, Identifier<RGTexture> depthAtlas, Identifier<RGTexture> evsmAtlas, DirtyAreaEvsmRequest[] requests)
    {
        var maxBlurPasses = 0u;
        var anyOddBlurPasses = false;
        for (var i = 0; i < requests.Length; i++)
        {
            var bp = requests[i].blurPasses;
            if (bp > maxBlurPasses)
            {
                maxBlurPasses = bp;
            }
            if ((bp & 1u) != 0u)
            {
                anyOddBlurPasses = true;
            }
        }

        var scratchAtlas = Identifier<RGTexture>.Invalid;
        if (maxBlurPasses > 0u)
        {
            var evsmSize = _punctualShadowCache.EvsmAtlasSize;
            var scratchDesc = RGTextureDesc.Absolute(evsmSize, evsmSize, TextureFormat.R32G32_Float, clearAtFirstUse: false, discardAtLastUse: true, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);
            scratchAtlas = rg.CreateTexture(in scratchDesc, "EvsmScratchAtlas");
        }

        using (var builder = rg.AddComputeRenderPass<EvsmBlurPassData>("EvsmConvertAndBlur"))
        {
            builder.UseTexture(depthAtlas, AccessFlags.Read);
            builder.UseTexture(evsmAtlas, AccessFlags.Write);
            builder.SetPassData(new EvsmBlurPassData
            {
                depthAtlas = depthAtlas,
                srcMoments = Identifier<RGTexture>.Invalid,
                dstMoments = evsmAtlas,
                shader = _lightingPipelineResource.evsmBlurShader,
                requests = requests,
                kernelIndex = 0,
                blurPassIndex = 0u
            });
            builder.SetRenderFunc<EvsmBlurPassData>(static (ref readonly passData, computeCtx) => ExecuteEvsmBlurPass(in passData, computeCtx));
        }

        for (var passIdx = 0u; passIdx < maxBlurPasses; passIdx++)
        {
            var src = (passIdx & 1u) == 0u ? evsmAtlas : scratchAtlas;
            var dst = (passIdx & 1u) == 0u ? scratchAtlas : evsmAtlas;

            using var builder = rg.AddComputeRenderPass<EvsmBlurPassData>("EvsmBlurPass");
            builder.UseTexture(src, AccessFlags.Read);
            builder.UseTexture(dst, AccessFlags.Write);
            builder.SetPassData(new EvsmBlurPassData
            {
                depthAtlas = Identifier<RGTexture>.Invalid,
                srcMoments = src,
                dstMoments = dst,
                shader = _lightingPipelineResource.evsmBlurShader,
                requests = requests,
                kernelIndex = 1,
                blurPassIndex = passIdx
            });
            builder.SetRenderFunc<EvsmBlurPassData>(static (ref readonly passData, computeCtx) => ExecuteEvsmBlurPass(in passData, computeCtx));
        }

        if (anyOddBlurPasses)
        {
            using var builder = rg.AddComputeRenderPass<EvsmBlurPassData>("EvsmCopyOddMoments");
            builder.UseTexture(scratchAtlas, AccessFlags.Read);
            builder.UseTexture(evsmAtlas, AccessFlags.Write);
            builder.SetPassData(new EvsmBlurPassData
            {
                depthAtlas = Identifier<RGTexture>.Invalid,
                srcMoments = scratchAtlas,
                dstMoments = evsmAtlas,
                shader = _lightingPipelineResource.evsmBlurShader,
                requests = requests,
                kernelIndex = 2,
                blurPassIndex = 0u
            });
            builder.SetRenderFunc<EvsmBlurPassData>(static (ref readonly passData, computeCtx) => ExecuteEvsmBlurPass(in passData, computeCtx));
        }
    }

    private static void ExecuteEvsmBlurPass(ref readonly EvsmBlurPassData passData, IComputeRenderContext computeCtx)
    {
        var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthAtlas, BindlessAccess.ShaderResource);
        var srcSrv = computeCtx.GetActualBindlessIndex(passData.srcMoments, BindlessAccess.ShaderResource);
        var dstUav = computeCtx.GetActualBindlessIndex(passData.dstMoments, BindlessAccess.UnorderedAccess);

        computeCtx.SetActiveCompute(passData.shader, passData.kernelIndex);

        for (var i = 0; i < passData.requests.Length; i++)
        {
            ref readonly var req = ref passData.requests[i];
            if (passData.kernelIndex == 1 && req.blurPasses <= passData.blurPassIndex)
            {
                continue;
            }

            if (passData.kernelIndex == 2 && (req.blurPasses & 1u) == 0u)
            {
                continue;
            }

            var halfOffset = req.srcRect.xy >> 1;
            var halfSize = req.srcRect.zw >> 1;
            var srcOffset = passData.kernelIndex == 0 ? req.srcRect.xy : halfOffset;

            var props = new InternalEVSMBlurShaderProperties
            {
                depthAtlasSrv = depthSrv,
                inputMomentSrv = srcSrv,
                outputMomentUav = dstUav,
                srcOffset = srcOffset,
                dstOffset = halfOffset,
                dstSize = halfSize,
                evsmExponent = req.evsmExponent,
            };

            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(Math.Max(1u, (halfSize.x + 7u) / 8u), Math.Max(1u, (halfSize.y + 7u) / 8u), 1u);
        }
    }

    private DirectionalShadowSetupResult ComputeDirectionalCascadeViews(ResourceContext ctx, in DirectionalLightRequest dirRequest, in RenderRequest request, in float4x4 projMatrix, in ShadowSettings shadowSettings, float viewHeight)
    {
        var count = shadowSettings.cascadeCount.GetValueOrDefault(4);
        var cascadeCount = (uint)math.clamp(count, 1, 4);

        var maxDist = shadowSettings.maxDistance.GetValueOrDefault(400.0f);
        maxDist = Math.Min(maxDist, request.view.farClipPlane);
        var shadowFadeRange = maxDist * 0.1f;

        var defaultSplits = new float3(0.1f, 0.3f, 0.6f);
        var userSplits = shadowSettings.splits.GetValueOrDefault(defaultSplits);
        float4 cascadeSplits;
        if (cascadeCount == 1)
        {
            cascadeSplits = new float4(maxDist, maxDist, maxDist, maxDist);
        }
        else if (cascadeCount == 2)
        {
            cascadeSplits = new float4(userSplits.x * maxDist, maxDist, maxDist, maxDist);
        }
        else if (cascadeCount == 3)
        {
            cascadeSplits = new float4(userSplits.x * maxDist, userSplits.y * maxDist, maxDist, maxDist);
        }
        else
        {
            cascadeSplits = new float4(userSplits.x * maxDist, userSplits.y * maxDist, userSplits.z * maxDist, maxDist);
        }

        var cascadeBlends = shadowSettings.blends.GetValueOrDefault(new float4(0.1f, 0.2f, 0.3f, 0.4f));

        var shadowSize = dirRequest.shadowSize > 0 ? dirRequest.shadowSize : 1024u;
        var atlasResolution = shadowSize * 2u;

        var tanHalfFovY = 1.0f / Math.Max(0.0001f, projMatrix[1][1]);
        var tanHalfFovX = 1.0f / Math.Max(0.0001f, projMatrix[0][0]);
        var fovDiag = math.sqrt(tanHalfFovX * tanHalfFovX + tanHalfFovY * tanHalfFovY);

        var camDir = math.normalize(request.view.localToWorld.c2.xyz);
        var lightDir = math.normalize(dirRequest.light.directionWS);
        var lightUp = math.abs(lightDir.y) > 0.99f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f);
        var lightRight = math.normalize(math.cross(lightUp, lightDir));
        lightUp = math.cross(lightDir, lightRight);

        Span<GPUShadowViewData> views = stackalloc GPUShadowViewData[(int)cascadeCount];

        for (var i = 0u; i < cascadeCount; i++)
        {
            var nearDist = (i == 0) ? request.view.nearClipPlane : cascadeSplits[(int)i - 1];
            var farDist = cascadeSplits[(int)i];

            var rNear = nearDist * fovDiag;
            var rFar = farDist * fovDiag;
            var cz = (farDist + nearDist) * 0.5f + (rFar * rFar - rNear * rNear) / Math.Max(0.001f, 2.0f * (farDist - nearDist));
            if (cz > farDist)
            {
                cz = farDist;
            }
            var sphereRadius = math.sqrt(rFar * rFar + (farDist - cz) * (farDist - cz));

            var centerRWS = camDir * cz;
            var worldTexelSize = (2.0f * sphereRadius) / shadowSize;

            var cx = math.dot(centerRWS, lightRight);
            var cy = math.dot(centerRWS, lightUp);
            var snappedCx = math.floor(cx / worldTexelSize) * worldTexelSize;
            var snappedCy = math.floor(cy / worldTexelSize) * worldTexelSize;
            var snappedCenterRWS = centerRWS + lightRight * (snappedCx - cx) + lightUp * (snappedCy - cy);

            var nearExtrusion = Math.Max(200.0f, sphereRadius * 2.0f);
            var farPlane = sphereRadius * 2.0f + nearExtrusion;
            var lightPosRWS = snappedCenterRWS - lightDir * (sphereRadius + nearExtrusion);

            var viewMat = CreateLookAtMatrix(lightPosRWS, lightDir, lightUp);
            var projMat = CreateOrthographicReversedZ(sphereRadius * 2.0f, sphereRadius * 2.0f, 0.05f, farPlane);
            var shadowViewProj = math.mul(projMat, viewMat);
            var shadowFrustum = Frustum.Create(shadowViewProj, lightPosRWS, lightDir, 0.05f, farPlane);

            var size = new float4(atlasResolution, 1.0f / atlasResolution, shadowSize, 1.0f / shadowSize);
            var ndcDepthScale = Math.Abs(projMat[2][2]);

            views[(int)i] = new GPUShadowViewData
            {
                cullingData = new GPUShadowCullingData
                {
                    planes = shadowFrustum,
                    size = size,
                    lightPosRWSAndProj11 = new float4(lightPosRWS, projMat[1][1]),
                    lodErrorThreshold = (_settings.MeshletLodErrorThreshold + _assetManager.MeshletStreamingManager.DynamicLodErrorBias) * (dirRequest.shadowData.lodErrorScale > 0 ? dirRequest.shadowData.lodErrorScale : 1.0f),
                    renderingLayerMask = dirRequest.shadowData.renderingLayerMask
                },
                samplingData = new GPUShadowSamplingData
                {
                    shadowViewProj = shadowViewProj,
                    tileOffsetScale = s_directionalQuadrantOffsets[i],
                    shadowProjection = new float4(projMat[0][0], projMat[1][1], projMat[2][2], projMat[2][3]),
                    size = size,
                    worldTexelSize = worldTexelSize,
                    normalBias = dirRequest.shadowData.normalBias * worldTexelSize,
                    slopeBias = dirRequest.shadowData.depthBias * worldTexelSize * ndcDepthScale
                }
            };
        }

        var viewsBufferSize = cascadeCount * (uint)sizeof(GPUShadowViewData);
        var bufferDesc = new BufferDesc
        {
            Size = viewsBufferSize,
            Stride = (uint)sizeof(GPUShadowViewData),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var shadowViewsBuffer = ctx.ResourceManager.CreateTransientBuffer(in bufferDesc, "DirectionalShadowViewsBuffer");
        var pViews = (GPUShadowViewData*)ctx.ResourceDatabase.MapResource(shadowViewsBuffer.AsResource(), 0, null);
        fixed (GPUShadowViewData* pSrc = views)
        {
            MemoryUtility.MemCpy(pViews, pSrc, viewsBufferSize);
        }
        ctx.ResourceDatabase.UnmapResource(shadowViewsBuffer.AsResource(), 0, null);

        var directionalShadowViewsBufferSrv = ctx.ResourceDatabase.GetBindlessIndex(shadowViewsBuffer.AsResource());

        ComputeDirectionalPcssParams(in dirRequest, out var dirPcssParams0, out var dirPcssParams1, out var blockerSampleCount, out var filterSampleCount);

        return new DirectionalShadowSetupResult
        {
            directionalShadowViewsBufferSrv = directionalShadowViewsBufferSrv,
            cascadeCount = cascadeCount,
            shadowSize = shadowSize,
            atlasResolution = atlasResolution,
            cascadeSplits = cascadeSplits,
            cascadeBlends = cascadeBlends,
            maxShadowDistance = maxDist,
            shadowFadeRange = shadowFadeRange,
            dirPcssParams0 = dirPcssParams0,
            dirPcssParams1 = dirPcssParams1,
            pcssBlockerSampleCount = blockerSampleCount,
            pcssFilterSampleCount = filterSampleCount
        };
    }

    private static void ComputeDirectionalPcssParams(in DirectionalLightRequest dirRequest, out float4 dirPcssParams0, out float4 dirPcssParams1, out uint blockerSampleCount, out uint filterSampleCount)
    {
        // Precompute light-side HDRP directional PCSS parameters once per frame; depth-to-radial scale is derived in HLSL.
        var lightAngularDiameter = math.clamp(dirRequest.light.angularDiameter, 1e-4f, 0.5f * MathF.PI);
        var halfAngularDiameterTan = math.max(math.tan(0.5f * lightAngularDiameter), 1e-5f);
        var minFilterAngularDiameter = math.max(math.max(DIR_LIGHT_PCSS_BLOCKER_SEARCH_ANGULAR_DIAMETER, DIR_LIGHT_PCSS_MIN_FILTER_MAX_ANGULAR_DIAMETER), lightAngularDiameter);
        var halfMinFilterAngularDiameterTan = math.max(math.tan(0.5f * minFilterAngularDiameter), 1e-5f);
        var blockerSearchAngularDiameter = math.max(DIR_LIGHT_PCSS_BLOCKER_SEARCH_ANGULAR_DIAMETER, lightAngularDiameter);
        var halfBlockerSearchAngularDiameterTan = math.max(math.tan(0.5f * blockerSearchAngularDiameter), 1e-5f);

        var maxPenumbraSize = math.max(dirRequest.pcssMaxPenumbraSize, 0.0f);
        var maxSamplingDistance = math.max(dirRequest.pcssMaxSamplingDistance, 0.0f);
        var minFilterSizeTexels = math.max(dirRequest.pcssMinFilterSizeTexels, 0.0f);
        blockerSampleCount = dirRequest.pcssBlockerSampleCount > 0u ? math.clamp(dirRequest.pcssBlockerSampleCount, 1u, 64u) : 24u;
        filterSampleCount = dirRequest.pcssFilterSampleCount > 0u ? math.clamp(dirRequest.pcssFilterSampleCount, 1u, 64u) : 16u;

        dirPcssParams0 = new float4(halfAngularDiameterTan, 1.0f / halfAngularDiameterTan, maxPenumbraSize / (2.0f * halfAngularDiameterTan), maxSamplingDistance);
        dirPcssParams1 = new float4(minFilterSizeTexels, 1.0f / halfMinFilterAngularDiameterTan, 1.0f / halfBlockerSearchAngularDiameterTan, 0.5f * DIR_LIGHT_PCSS_BLOCKER_SAMPLING_CLUMP_EXPONENT);
    }

    private void AddGenerateShadowOccludersPass(RenderGraph rg, Identifier<RGTexture> depthTexture, Identifier<RGTexture> occluderMap, uint directionalShadowViewsBufferSrv, uint cascadeCount, float4 cascadeSplits)
    {
        using (var clearBuilder = rg.AddComputeRenderPass<ClearShadowOccludersPassData>("ClearShadowOccluders"))
        {
            clearBuilder.UseTexture(occluderMap, AccessFlags.Write);
            clearBuilder.SetPassData(new ClearShadowOccludersPassData
            {
                occluderMap = occluderMap,
                clearShader = _lightingPipelineResource.clearShadowOccludersShader,
                cascadeCount = cascadeCount
            });

            clearBuilder.SetRenderFunc<ClearShadowOccludersPassData>(static (ref readonly passData, computeCtx) =>
            {
                Span<uint> uavs = stackalloc uint[4];
                for (var c = 0u; c < 4u; c++)
                {
                    uavs[(int)c] = c < passData.cascadeCount
                        ? computeCtx.GetActualBindlessIndex(passData.occluderMap, BindlessAccess.UnorderedAccess, c * 7u)
                        : RHIUtility.INVALID_BINDLESS_INDEX;
                }

                var clearProps = new InternalClearShadowOccludersShaderProperties
                {
                    occluderUav0 = uavs[0],
                    occluderUav1 = uavs[1],
                    occluderUav2 = uavs[2],
                    occluderUav3 = uavs[3]
                };
                computeCtx.SetActiveCompute(passData.clearShader, 0);
                computeCtx.SetPassProperties(in clearProps);
                computeCtx.DispatchCompute(8, 8, 1);
            });
        }

        using (var builder = rg.AddComputeRenderPass<GenerateShadowOccludersPassData>("GenerateShadowOccluders"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseTexture(occluderMap, AccessFlags.ReadWrite);

            builder.SetPassData(new GenerateShadowOccludersPassData
            {
                depthTexture = depthTexture,
                occluderMap = occluderMap,
                generateShader = _lightingPipelineResource.generateShadowOccludersShader,
                directionalShadowViewsBufferSrv = directionalShadowViewsBufferSrv,
                cascadeCount = cascadeCount,
                cascadeSplits = cascadeSplits
            });

            builder.SetRenderFunc<GenerateShadowOccludersPassData>(static (ref readonly passData, computeCtx) =>
            {
                var depthSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource);

                Span<uint> uavs = stackalloc uint[4];
                for (var c = 0u; c < 4u; c++)
                {
                    uavs[(int)c] = c < passData.cascadeCount
                        ? computeCtx.GetActualBindlessIndex(passData.occluderMap, BindlessAccess.UnorderedAccess, c * 7u)
                        : RHIUtility.INVALID_BINDLESS_INDEX;
                }

                var genProps = new InternalGenerateShadowOccludersShaderProperties
                {
                    cameraDepthTextureIndex = depthSrv,
                    directionalShadowViewsBuffer = passData.directionalShadowViewsBufferSrv,
                    occluderUav0 = uavs[0],
                    occluderUav1 = uavs[1],
                    occluderUav2 = uavs[2],
                    occluderUav3 = uavs[3],
                    cascadeCount = passData.cascadeCount,
                    cascadeSplits = passData.cascadeSplits
                };

                computeCtx.SetActiveCompute(passData.generateShader, 0);
                computeCtx.SetPassProperties(in genProps);
                var groupsX = Math.Max(1u, ((uint)computeCtx.ScreenSize.x + 15u) / 16u);
                var groupsY = Math.Max(1u, ((uint)computeCtx.ScreenSize.y + 15u) / 16u);
                computeCtx.DispatchCompute(groupsX, groupsY, 1);
            });
        }
    }

    private void AddGenerateTransparentShadowOccludersPass(RenderGraph rg, in TransparentVisibilityData transVis, Identifier<RGTexture> occluderMap, uint directionalShadowViewsBufferSrv, uint cascadeCount, float4 cascadeSplits)
    {
        var argsDesc = new BufferDesc
        {
            Size = 16u,
            Stride = sizeof(uint),
            Usage = BufferUsage.IndirectArgument | BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        };
        var argsBuffer = rg.CreateBuffer(in argsDesc, "TransparentShadowOccluderArgs");
        var maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen;

        using (var prepBuilder = rg.AddComputeRenderPass<OitPrepareOccupancyArgsPassData>("PrepareTransparentShadowOccluderArgs"))
        {
            prepBuilder.UseBuffer(transVis.counterBuffer, AccessFlags.Read);
            prepBuilder.UseBuffer(argsBuffer, AccessFlags.Write);

            prepBuilder.SetPassData(new OitPrepareOccupancyArgsPassData
            {
                counterBuffer = transVis.counterBuffer,
                indirectArgsBuffer = argsBuffer,
                shader = _oitPipelineResource.prepareOccupancyArgsShader,
                maxVisibleMeshlets = maxVisibleMeshlets
            });

            prepBuilder.SetRenderFunc<OitPrepareOccupancyArgsPassData>(static (ref readonly passData, computeCtx) =>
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

        using var builder = rg.AddComputeRenderPass<GenerateTransparentShadowOccludersPassData>("GenerateTransparentShadowOccluders");
        builder.UseBuffer(transVis.visibleMeshlets, AccessFlags.Read);
        builder.UseBuffer(transVis.counterBuffer, AccessFlags.Read);
        builder.UseBuffer(argsBuffer, AccessFlags.Read);
        builder.UseTexture(occluderMap, AccessFlags.ReadWrite);

        builder.SetPassData(new GenerateTransparentShadowOccludersPassData
        {
            visibleMeshlets = transVis.visibleMeshlets,
            counterBuffer = transVis.counterBuffer,
            indirectArgsBuffer = argsBuffer,
            occluderMap = occluderMap,
            shader = _lightingPipelineResource.generateTransparentShadowOccludersShader,
            commandSignature = _dispatchCommandSignature,
            directionalShadowViewsBufferSrv = directionalShadowViewsBufferSrv,
            maxVisibleMeshlets = maxVisibleMeshlets,
            cascadeCount = cascadeCount,
            cascadeSplits = cascadeSplits
        });

        builder.SetRenderFunc<GenerateTransparentShadowOccludersPassData>(static (ref readonly passData, computeCtx) =>
        {
            Span<uint> uavs = stackalloc uint[4];
            for (var c = 0u; c < 4u; c++)
            {
                uavs[(int)c] = c < passData.cascadeCount
                    ? computeCtx.GetActualBindlessIndex(passData.occluderMap, BindlessAccess.UnorderedAccess, c * 7u)
                    : RHIUtility.INVALID_BINDLESS_INDEX;
            }

            var props = new InternalGenerateTransparentShadowOccludersShaderProperties
            {
                visibleMeshletsBufferSrv = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.ShaderResource),
                counterBufferSrv = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource),
                directionalShadowViewsBuffer = passData.directionalShadowViewsBufferSrv,
                occluderUav0 = uavs[0],
                occluderUav1 = uavs[1],
                occluderUav2 = uavs[2],
                occluderUav3 = uavs[3],
                maxVisibleMeshlets = passData.maxVisibleMeshlets,
                cascadeCount = passData.cascadeCount,
                cascadeSplits = passData.cascadeSplits
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);

            var actualArgs = computeCtx.GetActualBuffer(passData.indirectArgsBuffer);
            computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualArgs, 0);
        });
    }

    private void AddBuildShadowOccluderHZBPass(RenderGraph rg, Identifier<RGTexture> occluderMap, uint cascadeCount)
    {
        using var builder = rg.AddComputeRenderPass<BuildShadowOccluderHZBPassData>("BuildShadowOccluderHZB");
        builder.UseTexture(occluderMap, AccessFlags.ReadWrite);

        builder.SetPassData(new BuildShadowOccluderHZBPassData
        {
            occluderMap = occluderMap,
            shader = _lightingPipelineResource.buildShadowOccluderHZBShader,
            cascadeCount = cascadeCount
        });

        builder.SetRenderFunc<BuildShadowOccluderHZBPassData>(static (ref readonly passData, computeCtx) =>
        {
            var baseOccluderUav = computeCtx.GetActualBindlessIndex(passData.occluderMap, BindlessAccess.UnorderedAccess, 0);

            var props = new InternalBuildShadowOccluderHZBShaderProperties
            {
                baseOccluderUav = baseOccluderUav,
                cascadeCount = passData.cascadeCount
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(1, 1, passData.cascadeCount);
        });
    }

    private Identifier<RGTexture> AddCascadeOccluderMapPasses(RenderGraph rg, Identifier<RGTexture> depthTexture, uint directionalShadowViewsBufferSrv, uint cascadeCount, float4 cascadeSplits)
    {
        var occluderMapDesc = RGTextureDesc.Absolute(
            64,
            64,
            TextureFormat.R32_Typeless,
            clearColor: default,
            clearAtFirstUse: false,
            discardAtLastUse: true,
            dimension: TextureDimension.Texture2DArray,
            mipLevels: 7,
            slice: cascadeCount,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource,
            typelessViewFormat: new TypelessFormatDesc { Srv = TextureFormat.R32_Float, Uav = TextureFormat.R32_UInt });

        var occluderMap = rg.CreateTexture(in occluderMapDesc, "CascadeOccluderMap");
        AddGenerateShadowOccludersPass(rg, depthTexture, occluderMap, directionalShadowViewsBufferSrv, cascadeCount, cascadeSplits);
        if (_lightingPipelineResource.generateTransparentShadowOccludersShader.IsValid && _oitPipelineResource.prepareOccupancyArgsShader.IsValid)
        {
            ref readonly var transVis = ref rg.Blackboard.Get<TransparentVisibilityData>();
            if (transVis.isValid)
            {
                AddGenerateTransparentShadowOccludersPass(rg, in transVis, occluderMap, directionalShadowViewsBufferSrv, cascadeCount, cascadeSplits);
            }
        }

        AddBuildShadowOccluderHZBPass(rg, occluderMap, cascadeCount);
        return occluderMap;
    }

    private const uint MAX_DIRECTIONAL_SHADOW_STREAMING_CASCADES = 2u;

    private DirectionalShadowMapResult AddDirectionalShadowMapPass(RenderGraph rg, uint instanceCount, Identifier<RGTexture> occluderMap, uint directionalShadowViewsBufferSrv, uint cascadeCount, uint atlasResolution, uint maxColoredShadowCascades, Identifier<RGBuffer> streamingRequests, Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask, bool skipOpaqueRaster = false)
    {
        if (cascadeCount == 0 || instanceCount == 0)
        {
            return DirectionalShadowMapResult.Invalid;
        }

        _meshPipelineResource.EnsureWorkGraphProgram(_renderEngine);
        var shadowProgram = _meshPipelineResource.directionalShadowCullWorkGraphProgram;
        if (shadowProgram == null)
        {
            return DirectionalShadowMapResult.Invalid;
        }

        var entrypointIndex = shadowProgram.GetEntrypointIndex("ClearCountersNode");
        if (entrypointIndex == uint.MaxValue)
        {
            entrypointIndex = 0;
        }

        var entrySize = (uint)sizeof(UnbinnedMeshletEntry);
        var visibleBufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;

        var maxVariants = GetMaxCullVariants();
        var counterBufferSize = CullCommon.GetCounterBufferSize(maxVariants);

        var transparentVariants = maxColoredShadowCascades > 0u ? _assetManager.ShaderVariants.GetVariants(PassSemantic.TransparentShadow) : ReadOnlySpan<ShaderVariantIndex>.Empty;
        var coloredShadowCascadeCount = (maxColoredShadowCascades > 0u && transparentVariants.Length > 0)
            ? Math.Min(cascadeCount, Math.Clamp(maxColoredShadowCascades, 1u, 4u))
            : 0u;

        Span<uint> transMaskWords = stackalloc uint[8];
        for (var i = 0; i < transparentVariants.Length; i++)
        {
            var idx = (uint)transparentVariants[i].Value;
            if (idx < 256u)
            {
                transMaskWords[(int)(idx >> 5)] |= 1u << (int)(idx & 31);
            }
        }

        Identifier<RGBuffer> unbinnedMeshlets;
        var transUnbinnedMeshlets = Identifier<RGBuffer>.Invalid;
        var transCounterBuffer = Identifier<RGBuffer>.Invalid;

        var counterBuffer = rg.CreateBuffer(new BufferDesc
        {
            Size = counterBufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
        }, "DirectionalShadowCounterBuffer");

        if (coloredShadowCascadeCount > 0u)
        {
            transCounterBuffer = rg.CreateBuffer(new BufferDesc
            {
                Size = counterBufferSize,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "TransparentDirectionalShadowCounterBuffer");
        }

        using (var builder = rg.AddComputeRenderPass<DirectionalShadowCullPassData>("MeshletCull_DirectionalShadow"))
        {
            unbinnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "DirectionalShadowUnbinnedMeshlets");

            builder.UseBuffer(unbinnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(counterBuffer, AccessFlags.Write);
            builder.UseBuffer(streamingRequests, AccessFlags.ReadWrite);
            builder.UseBuffer(streamingRequestsBitmask, AccessFlags.ReadWrite);
            builder.UseBuffer(residencyTouchBitmask, AccessFlags.ReadWrite);
            if (coloredShadowCascadeCount > 0u)
            {
                transUnbinnedMeshlets = builder.CreateBuffer(new BufferDesc
                {
                    Size = visibleBufferSize,
                    Stride = entrySize,
                    Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "TransparentDirectionalShadowUnbinnedMeshlets");

                builder.UseBuffer(transUnbinnedMeshlets, AccessFlags.Write);
                builder.UseBuffer(transCounterBuffer, AccessFlags.Write);
            }
            builder.UseTexture(occluderMap, AccessFlags.Read);

            builder.SetPassData(new DirectionalShadowCullPassData
            {
                cullWorkGraphProgram = shadowProgram,
                visibleMeshlets = unbinnedMeshlets,
                counterBuffer = counterBuffer,
                transparentVisibleMeshlets = transUnbinnedMeshlets,
                transparentCounterBuffer = transCounterBuffer,
                streamingRequestsBuffer = streamingRequests,
                streamingRequestsBitmaskBuffer = streamingRequestsBitmask,
                residencyTouchBitmaskBuffer = residencyTouchBitmask,
                occluderMap = occluderMap,
                instanceCount = instanceCount,
                instanceChunkCount = _gpuScene.InstanceChunkCount,
                instanceChunksBuffer = _gpuScene.InstanceChunksBufferSrvIndex,
                chunkInstanceIndicesBuffer = _gpuScene.ChunkInstanceIndicesBufferSrvIndex,
                cascadeCount = cascadeCount,
                coloredShadowCascadeCount = coloredShadowCascadeCount,
                directionalShadowViewsBufferSrv = directionalShadowViewsBufferSrv,
                entrypointIndex = entrypointIndex,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                maxStreamingRequests = _assetManager.MeshletStreamingManager.MaxStreamingRequestsPerFrame,
                pagePoolSlotCount = _assetManager.MeshletStreamingManager.PagePoolSlotCount,
                maxStreamingRequestCascadeCount = Math.Min(cascadeCount, MAX_DIRECTIONAL_SHADOW_STREAMING_CASCADES),
                counterBufferSize = counterBufferSize,
                cullingThreshold = _settings.InstanceCullingThreshold,
                supportedTransparentVariantMask0 = new uint4(transMaskWords[0], transMaskWords[1], transMaskWords[2], transMaskWords[3]),
                supportedTransparentVariantMask1 = new uint4(transMaskWords[4], transMaskWords[5], transMaskWords[6], transMaskWords[7]),
            });

            builder.SetRenderFunc<DirectionalShadowCullPassData>(static (ref readonly passData, computeCtx) =>
            {
                var visibleUav = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.UnorderedAccess);
                var counterUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess);
                var transVisibleUav = computeCtx.GetActualBindlessIndex(passData.transparentVisibleMeshlets, BindlessAccess.UnorderedAccess);
                var transCounterUav = computeCtx.GetActualBindlessIndex(passData.transparentCounterBuffer, BindlessAccess.UnorderedAccess);
                var streamingRequestsUav = computeCtx.GetActualBindlessIndex(passData.streamingRequestsBuffer, BindlessAccess.UnorderedAccess);
                var streamingRequestsBitmaskUav = computeCtx.GetActualBindlessIndex(passData.streamingRequestsBitmaskBuffer, BindlessAccess.UnorderedAccess);
                var residencyTouchBitmaskUav = computeCtx.GetActualBindlessIndex(passData.residencyTouchBitmaskBuffer, BindlessAccess.UnorderedAccess);
                var occluderHzbSrv = computeCtx.GetActualBindlessIndex(passData.occluderMap, BindlessAccess.ShaderResource);

                var props = new InternalShadowCullGraphShaderProperties
                {
                    visibleMeshletsUav = visibleUav,
                    counterBufferUav = counterUav,
                    counterBufferDwordCount = passData.counterBufferSize >> 2,
                    maxVisibleMeshlets = passData.maxVisibleMeshlets,
                    instanceCount = passData.instanceCount,
                    instanceChunkCount = passData.instanceChunkCount,
                    instanceChunksBuffer = passData.instanceChunksBuffer,
                    chunkInstanceIndicesBuffer = passData.chunkInstanceIndicesBuffer,
                    shadowViewsBuffer = passData.directionalShadowViewsBufferSrv,
                    shadowViewCount = passData.cascadeCount,
                    cullingThreshold = passData.cullingThreshold,
                    occluderHzbSrv = occluderHzbSrv,
                    transparentVisibleMeshletsUav = transVisibleUav,
                    transparentCounterBufferUav = transCounterUav,
                    maxTransparentVisibleMeshlets = passData.coloredShadowCascadeCount > 0u ? passData.maxVisibleMeshlets : 0u,
                    transparentShadowViewCount = passData.coloredShadowCascadeCount,
                    supportedTransparentVariantMask0 = passData.supportedTransparentVariantMask0,
                    supportedTransparentVariantMask1 = passData.supportedTransparentVariantMask1,
                    streamingRequestsUav = streamingRequestsUav,
                    maxStreamingRequests = passData.maxStreamingRequests,
                    streamingRequestsBitmaskUav = streamingRequestsBitmaskUav,
                    residencyTouchBitmaskUav = residencyTouchBitmaskUav,
                    pagePoolSlotCount = passData.pagePoolSlotCount,
                    maxStreamingRequestCascadeCount = passData.maxStreamingRequestCascadeCount,
                };

                computeCtx.SetWorkGraph(passData.cullWorkGraphProgram);
                computeCtx.SetPassProperties(in props);

                var threadGroupsX = passData.instanceChunkCount > 0u ? (passData.instanceChunkCount + 63u) / 64u : 0u;
                var record = new WorkGraphDispatchGridRecord(threadGroupsX, passData.cascadeCount, 1);
                var dispatchDesc = DispatchGraphDesc.ForCPUInput(passData.entrypointIndex, 1, &record, (ulong)sizeof(WorkGraphDispatchGridRecord));
                computeCtx.DispatchGraph(in dispatchDesc);
            });
        }

        var directionalAtlas = Identifier<RGTexture>.Invalid;
        if (!skipOpaqueRaster)
        {
        Identifier<RGBuffer> indirectArgs;
        Identifier<RGBuffer> binOffsets;
        Identifier<RGBuffer> binScatterCounters;
        using (var builder = rg.AddComputeRenderPass<PrepareIndirectArgsPassData>("PrepareDirectionalShadowIndirectArgs"))
        {
            indirectArgs = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetIndirectArgsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.IndirectArgument | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "DirectionalShadowIndirectArgsBuffer");

            binOffsets = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "DirectionalShadowBinOffsetsBuffer");

            binScatterCounters = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "DirectionalShadowBinScatterCounters");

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
                cullPassIndex = 0,
                maxCount = _settings.MaxVisibleMeshletsOnScreen,
                maxVariants = maxVariants
            });

            builder.SetRenderFunc<PrepareIndirectArgsPassData>(static (ref readonly passData, computeCtx) =>
            {
                var counterSrv = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource);
                var indirectUav = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess);
                var binOffsetsUav = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.UnorderedAccess);
                var binCountersUav = computeCtx.GetActualBindlessIndex(passData.binScatterCounters, BindlessAccess.UnorderedAccess);

                var props = new InternalPrepareMeshletIndirectArgsShaderProperties
                {
                    counterBuffer = counterSrv,
                    indirectArgsBuffer = indirectUav,
                    binOffsetsBuffer = binOffsetsUav,
                    binScatterCounters = binCountersUav,
                    variantCountsOffset = CullCommon.OFFSET_PASS1_VARIANT_COUNTS,
                    visibleArgsOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS,
                    maxCount = passData.maxCount,
                    maxVariants = passData.maxVariants,
                    occludedCountOffset = uint.MaxValue,
                    cullArgsOffset = uint.MaxValue,
                    swArgsOffset = uint.MaxValue,
                    totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                    scatterArgsOffset = CullCommon.GetScatterIndirectOffset(passData.maxVariants),
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(1, 1, 1);
            });
        }

        Identifier<RGBuffer> binnedMeshlets;
        using (var builder = rg.AddComputeRenderPass<ScatterMeshletsPassData>("ScatterDirectionalShadowMeshlets"))
        {
            binnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "DirectionalShadowBinnedMeshlets");

            builder.UseBuffer(unbinnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(binScatterCounters, AccessFlags.ReadWrite);
            builder.UseBuffer(counterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new ScatterMeshletsPassData
            {
                unbinnedBuffer = unbinnedMeshlets,
                binnedBuffer = binnedMeshlets,
                binScatterCounters = binScatterCounters,
                counterBuffer = counterBuffer,
                indirectArgsBuffer = indirectArgs,
                shader = _meshPipelineResource.scatterMeshletsShader,
                totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                isShadowPass = 1,
                scatterIndirectOffset = CullCommon.GetScatterIndirectOffset(maxVariants),
                commandSignature = _dispatchCommandSignature
            });

            builder.SetRenderFunc<ScatterMeshletsPassData>(static (ref readonly passData, computeCtx) => ExecuteScatterMeshletsPass(in passData, computeCtx));
        }

            using (var builder = rg.AddComputeRenderPass<ClearShadowAtlasPassData>("ClearDirectionalShadowAtlas"))
        {
            var atlasDesc = RGTextureDesc.Absolute(
                atlasResolution,
                atlasResolution,
                TextureFormat.R32_Typeless,
                clearAtFirstUse: false,
                usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource,
                typelessViewFormat: new TypelessFormatDesc { Srv = TextureFormat.R32_Float, Uav = TextureFormat.R32_UInt });

            directionalAtlas = builder.CreateTexture(in atlasDesc, "DirectionalShadowAtlas");
            builder.UseTexture(directionalAtlas, AccessFlags.Write);

            builder.SetPassData(new ClearShadowAtlasPassData
            {
                shadowAtlas = directionalAtlas,
                shader = _lightingPipelineResource.clearShadowAtlasShader,
                atlasResolution = atlasResolution
            });

            builder.SetRenderFunc<ClearShadowAtlasPassData>(static (ref readonly passData, computeCtx) =>
            {
                var shadowAtlasUav = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess);
                var props = new InternalClearShadowAtlasShaderProperties
                {
                    shadowAtlasIndex = shadowAtlasUav,
                    atlasResolution = passData.atlasResolution
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                var threadGroups = Math.Max(1u, (passData.atlasResolution + 15u) / 16u);
                computeCtx.DispatchCompute(threadGroups, threadGroups, 1);
            });
        }

        using (var builder = rg.AddUnsafeRenderPass<PunctualShadowRasterPassData>("DirectionalShadowRaster"))
        {
            builder.UseRandomAccessTexture(directionalAtlas);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.AllowAsyncComputeOverlap(true);

            builder.SetPassData(new PunctualShadowRasterPassData
            {
                shadowAtlas = directionalAtlas,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                commandSignature = _dispatchMeshCommandSignature,
                shadowViewsBufferSrv = directionalShadowViewsBufferSrv,
                atlasResolution = atlasResolution,
                variantRegistry = _assetManager.ShaderVariants,
            });

            builder.SetRenderFunc<PunctualShadowRasterPassData>(static (ref readonly passData, unsafeCtx) =>
            {
                unsafeCtx.SetViewport(new ViewportDesc
                {
                    X = 0,
                    Y = 0,
                    Width = passData.atlasResolution,
                    Height = passData.atlasResolution,
                    MinDepth = 0.0f,
                    MaxDepth = 1.0f
                });
                unsafeCtx.SetScissorRect(new RectDesc
                {
                    Left = 0,
                    Top = 0,
                    Right = passData.atlasResolution,
                    Bottom = passData.atlasResolution
                });

                var binnedMeshletsSrv = unsafeCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource);
                var binOffsetsSrv = unsafeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
                var shadowAtlasUav = unsafeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess);
                var actualIndirectBuf = unsafeCtx.GetActualBuffer(passData.indirectArgs);

                DispatchShadowGeometryBins(unsafeCtx, passData.variantRegistry, passData.commandSignature, actualIndirectBuf, binnedMeshletsSrv, passData.shadowViewsBufferSrv, binOffsetsSrv, shadowAtlasUav, PassSemantic.Shadow);
            });
        }

        using (var builder = rg.AddComputeRenderPass<SoftwareShadowRasterPassData>("RasterizeDirectionalShadowSw"))
        {
            builder.UseTexture(directionalAtlas, AccessFlags.ReadWrite);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new SoftwareShadowRasterPassData
            {
                shadowAtlas = directionalAtlas,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                shader = _lightingPipelineResource.rasterizeShadowSwShader,
                commandSignature = _dispatchCommandSignature,
                shadowViewsBufferSrv = directionalShadowViewsBufferSrv,
                atlasResolution = atlasResolution,
                swIndirectOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS + 16u
            });

            builder.SetRenderFunc<SoftwareShadowRasterPassData>(static (ref readonly passData, computeCtx) =>
            {
                var shadowAtlasUav = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess);
                var binnedMeshletsSrv = computeCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource);
                var binOffsetsSrv = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);

                var props = new InternalRasterizeShadowSwShaderProperties
                {
                    shadowAtlasUavIndex = shadowAtlasUav,
                    binnedMeshletsBuffer = binnedMeshletsSrv,
                    binOffsetsBuffer = binOffsetsSrv,
                    shadowViewsBufferSrv = passData.shadowViewsBufferSrv,
                    atlasResolution = passData.atlasResolution,
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);

                var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgs);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, passData.swIndirectOffset);
            });
        }
        } // !skipOpaqueRaster

        var transmittanceAtlas = Identifier<RGTexture>.Invalid;
        var transmittanceDepthAtlas = Identifier<RGTexture>.Invalid;
        var transTexelSize = 0.0f;
        if (coloredShadowCascadeCount > 0u)
        {
            var transAtlasResolution = Math.Max(1u, atlasResolution / 2u);
            transTexelSize = 1.0f / transAtlasResolution;
            var transResult = AddTransparentDirectionalShadowPasses(
                rg, transUnbinnedMeshlets, transCounterBuffer, directionalAtlas, directionalShadowViewsBufferSrv,
                atlasResolution, transAtlasResolution, maxVariants);
            transmittanceAtlas = transResult.transmittanceAtlas;
            transmittanceDepthAtlas = transResult.transmittanceDepthAtlas;
        }

        return new DirectionalShadowMapResult
        {
            directionalAtlas = directionalAtlas,
            transmittanceAtlas = transmittanceAtlas,
            transmittanceDepthAtlas = transmittanceDepthAtlas,
            coloredCascadeCount = coloredShadowCascadeCount,
            transTexelSize = transTexelSize
        };
    }

    private TransparentDirectionalShadowResult AddTransparentDirectionalShadowPasses(
        RenderGraph rg, Identifier<RGBuffer> transUnbinnedMeshlets, Identifier<RGBuffer> transCounterBuffer,
        Identifier<RGTexture> opaqueShadowAtlas, uint directionalShadowViewsBufferSrv,
        uint opaqueAtlasResolution, uint transAtlasResolution, uint maxVariants)
    {
        var entrySize = (uint)sizeof(UnbinnedMeshletEntry);
        var visibleBufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;

        Identifier<RGBuffer> indirectArgs;
        Identifier<RGBuffer> binOffsets;
        Identifier<RGBuffer> binScatterCounters;
        using (var builder = rg.AddComputeRenderPass<PrepareIndirectArgsPassData>("PrepareTransparentShadowIndirectArgs"))
        {
            indirectArgs = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetIndirectArgsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.IndirectArgument | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "TransparentShadowIndirectArgsBuffer");

            binOffsets = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "TransparentShadowBinOffsetsBuffer");

            binScatterCounters = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "TransparentShadowBinScatterCounters");

            builder.UseBuffer(transCounterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Write);
            builder.UseBuffer(binOffsets, AccessFlags.Write);
            builder.UseBuffer(binScatterCounters, AccessFlags.Write);

            builder.SetPassData(new PrepareIndirectArgsPassData
            {
                counterBuffer = transCounterBuffer,
                indirectArgsBuffer = indirectArgs,
                binOffsetsBuffer = binOffsets,
                binScatterCounters = binScatterCounters,
                shader = _meshPipelineResource.prepareIndirectArgsShader,
                cullPassIndex = 0,
                maxCount = _settings.MaxVisibleMeshletsOnScreen,
                maxVariants = maxVariants
            });

            builder.SetRenderFunc<PrepareIndirectArgsPassData>(static (ref readonly passData, computeCtx) =>
            {
                var props = new InternalPrepareMeshletIndirectArgsShaderProperties
                {
                    counterBuffer = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource),
                    indirectArgsBuffer = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess),
                    binOffsetsBuffer = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.UnorderedAccess),
                    binScatterCounters = computeCtx.GetActualBindlessIndex(passData.binScatterCounters, BindlessAccess.UnorderedAccess),
                    variantCountsOffset = CullCommon.OFFSET_PASS1_VARIANT_COUNTS,
                    visibleArgsOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS,
                    maxCount = passData.maxCount,
                    maxVariants = passData.maxVariants,
                    occludedCountOffset = uint.MaxValue,
                    cullArgsOffset = uint.MaxValue,
                    swArgsOffset = uint.MaxValue,
                    totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                    scatterArgsOffset = CullCommon.GetScatterIndirectOffset(passData.maxVariants),
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(1, 1, 1);
            });
        }

        Identifier<RGBuffer> binnedMeshlets;
        using (var builder = rg.AddComputeRenderPass<ScatterMeshletsPassData>("ScatterTransparentShadowMeshlets"))
        {
            binnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, "TransparentShadowBinnedMeshlets");

            builder.UseBuffer(transUnbinnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(binScatterCounters, AccessFlags.ReadWrite);
            builder.UseBuffer(transCounterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new ScatterMeshletsPassData
            {
                unbinnedBuffer = transUnbinnedMeshlets,
                binnedBuffer = binnedMeshlets,
                binScatterCounters = binScatterCounters,
                counterBuffer = transCounterBuffer,
                indirectArgsBuffer = indirectArgs,
                shader = _meshPipelineResource.scatterMeshletsShader,
                totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                isShadowPass = 1,
                scatterIndirectOffset = CullCommon.GetScatterIndirectOffset(maxVariants),
                commandSignature = _dispatchCommandSignature
            });

            builder.SetRenderFunc<ScatterMeshletsPassData>(static (ref readonly passData, computeCtx) => ExecuteScatterMeshletsPass(in passData, computeCtx));
        }

        // Suballocated RT aliasing expects optimized clear alpha = 1.0f; R11G11B10_Float stores extinction RGB (0, 0, 0).
        var transDesc = RGTextureDesc.Absolute(
            transAtlasResolution,
            transAtlasResolution,
            TextureFormat.R11G11B10_Float,
            clearColor: new Color128(0.0f, 0.0f, 0.0f, 1.0f),
            clearAtFirstUse: true,
            discardAtLastUse: true,
            usage: TextureUsage.RenderTarget | TextureUsage.ShaderResource);

        var transmittanceAtlas = rg.CreateTexture(in transDesc, "DirectionalTransmittanceAtlas");

        var transDepthDesc = RGTextureDesc.Absolute(
            transAtlasResolution,
            transAtlasResolution,
            TextureFormat.R32_Typeless,
            clearAtFirstUse: false,
            discardAtLastUse: true,
            usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource,
            typelessViewFormat: new TypelessFormatDesc { Srv = TextureFormat.R32_Float, Uav = TextureFormat.R32_UInt });

        var transmittanceDepthAtlas = rg.CreateTexture(in transDepthDesc, "DirectionalTransmittanceDepthAtlas");

        using (var clearDepthBuilder = rg.AddComputeRenderPass<ClearShadowAtlasPassData>("ClearDirectionalTransmittanceDepthAtlas"))
        {
            clearDepthBuilder.UseTexture(transmittanceDepthAtlas, AccessFlags.Write);
            clearDepthBuilder.SetPassData(new ClearShadowAtlasPassData
            {
                shadowAtlas = transmittanceDepthAtlas,
                shader = _lightingPipelineResource.clearShadowAtlasShader,
                atlasResolution = transAtlasResolution
            });
            clearDepthBuilder.SetRenderFunc<ClearShadowAtlasPassData>(static (ref readonly passData, computeCtx) =>
            {
                var props = new InternalClearShadowAtlasShaderProperties
                {
                    shadowAtlasIndex = computeCtx.GetActualBindlessIndex(passData.shadowAtlas, BindlessAccess.UnorderedAccess),
                    atlasResolution = passData.atlasResolution
                };
                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                var groups = Math.Max(1u, (passData.atlasResolution + 15u) / 16u);
                computeCtx.DispatchCompute(groups, groups, 1);
            });
        }

        using (var builder = rg.AddRasterRenderPass<TransparentDirectionalShadowRasterPassData>("TransparentDirectionalShadowRaster"))
        {
            builder.SetColorAttachment(transmittanceAtlas, 0, AccessFlags.Write);
            builder.UseRandomAccessTexture(transmittanceDepthAtlas);
            builder.UseTexture(opaqueShadowAtlas, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new TransparentDirectionalShadowRasterPassData
            {
                transmittanceAtlas = transmittanceAtlas,
                transmittanceDepthAtlas = transmittanceDepthAtlas,
                opaqueShadowAtlas = opaqueShadowAtlas,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                commandSignature = _dispatchMeshCommandSignature,
                shadowViewsBufferSrv = directionalShadowViewsBufferSrv,
                opaqueAtlasResolution = opaqueAtlasResolution,
                transAtlasResolution = transAtlasResolution,
                variantRegistry = _assetManager.ShaderVariants,
            });

            builder.SetRenderFunc<TransparentDirectionalShadowRasterPassData>(static (ref readonly passData, rasterCtx) =>
            {
                var variants = passData.variantRegistry.GetVariants(PassSemantic.TransparentShadow);
                if (variants.Length == 0)
                {
                    return;
                }

                var binnedSrv = rasterCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource);
                var binOffsetsSrv = rasterCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
                var opaqueAtlasSrv = rasterCtx.GetActualBindlessIndex(passData.opaqueShadowAtlas, BindlessAccess.ShaderResource);
                var transDepthUav = rasterCtx.GetActualBindlessIndex(passData.transmittanceDepthAtlas, BindlessAccess.UnorderedAccess);
                var actualIndirectBuf = rasterCtx.GetActualBuffer(passData.indirectArgs);

                var props = new TransparentShadowShaderProperties
                {
                    visibleMeshletsBufferIndex = binnedSrv,
                    binOffsetsBufferIndex = binOffsetsSrv,
                    shadowViewsBufferSrv = passData.shadowViewsBufferSrv,
                    directionalShadowAtlasSrv = opaqueAtlasSrv,
                    opaqueAtlasResolution = passData.opaqueAtlasResolution,
                    transAtlasResolution = passData.transAtlasResolution,
                    directionalTransmittanceDepthUav = transDepthUav,
                };
                rasterCtx.SetPassProperties(in props);

                for (var i = 0; i < variants.Length; i++)
                {
                    var variantIndex = variants[i];
                    ref readonly var variant = ref passData.variantRegistry.GetVariant(variantIndex);
                    if (!passData.variantRegistry.IsBytecodeReady(variant.Index) ||
                        !rasterCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.TransparentShadow))
                    {
                        continue;
                    }

                    var bin = (uint)variantIndex.Value;
                    rasterCtx.SetUserData(bin, target: DataTarget.Graphics);
                    rasterCtx.ExecuteIndirect(passData.commandSignature, 1, actualIndirectBuf, (ulong)bin * INDIRECT_ARGS_STRIDE);
                }
            });
        }

        return new TransparentDirectionalShadowResult
        {
            transmittanceAtlas = transmittanceAtlas,
            transmittanceDepthAtlas = transmittanceDepthAtlas
        };
    }

    private readonly List<ShadowCacheKey> _dirtyShadowKeysScratch = new();

    private void AddShadowPasses(RenderGraph renderGraph, scoped in ResourceContext ctx, in RenderRequest request, in Frustum frustum, in float4x4 projMatrix, GhostRenderPayload ghostPayload, ReadOnlyView<PunctualLightRequest> lights, in ShadowSettings shadowSettings, Identifier<RGTexture> depthTexture, uint renderHeight, bool enableColoredShadow, uint pcssJitterFrameIndex, Identifier<RGBuffer> streamingRequests, Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask)
    {
        var shadowAtlas = Identifier<RGTexture>.Invalid;
        var evsmShadowAtlas = Identifier<RGTexture>.Invalid;
        var shadowViewsBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX;
        var shadowIndicesBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX;

        if (shadowSettings.shadowMode is ShadowMode.ShadowMap or ShadowMode.VirtualShadowMap)
        {
            var setup = ExecutePerViewShadowSetup(ctx, in frustum, renderHeight, lights, request.view.localToWorld.c3.xyz, _dirtyShadowKeysScratch);
            shadowViewsBufferSrv = setup.shadowViewsBufferSrv;
            shadowIndicesBufferSrv = setup.shadowIndicesBufferSrv;

            shadowAtlas = AddPunctualShadowAtlasPass(renderGraph, ghostPayload.InstanceCount, in setup, out evsmShadowAtlas);

            if (setup.dirtyShadowViewCount > 0 && ghostPayload.InstanceCount > 0)
            {
                for (var k = 0; k < _dirtyShadowKeysScratch.Count; k++)
                {
                    var key = _dirtyShadowKeysScratch[k];
                    _punctualShadowCache.MarkRendered(key.EntityKey, key.FaceIndex);
                }
            }
        }

        var directionalShadowAtlas = Identifier<RGTexture>.Invalid;
        var directionalTransmittanceAtlas = Identifier<RGTexture>.Invalid;
        var directionalTransmittanceDepthAtlas = Identifier<RGTexture>.Invalid;
        var directionalShadowViewsBufferSrv = RHIUtility.INVALID_BINDLESS_INDEX;
        var cascadeCount = 0u;
        var coloredShadowCascadeCount = 0u;
        var coloredShadowAtlasTexelSize = 0.0f;
        var cascadeSplits = default(float4);
        var cascadeBlends = default(float4);
        var maxShadowDistance = 0f;
        var shadowFadeRange = 0f;
        var dirPcssParams0 = default(float4);
        var dirPcssParams1 = default(float4);
        var pcssBlockerSampleCount = 0u;
        var pcssFilterSampleCount = 0u;

        var wantsColoredVsm = shadowSettings.shadowMode == ShadowMode.VirtualShadowMap && enableColoredShadow;
        if (ghostPayload.PrimaryDirectionalLightIndex >= 0 && (shadowSettings.shadowMode == ShadowMode.ShadowMap || wantsColoredVsm))
        {
            ref readonly var dirRequest = ref ghostPayload.DirectionalLightRequests[ghostPayload.PrimaryDirectionalLightIndex];
            if (dirRequest.light.castShadows != 0 && dirRequest.light.shadowDimmer > 0.0f)
            {
                var setupResult = ComputeDirectionalCascadeViews(ctx, in dirRequest, in request, in projMatrix, in shadowSettings, renderHeight);
                directionalShadowViewsBufferSrv = setupResult.directionalShadowViewsBufferSrv;
                cascadeCount = setupResult.cascadeCount;
                cascadeSplits = setupResult.cascadeSplits;
                cascadeBlends = setupResult.cascadeBlends;
                maxShadowDistance = setupResult.maxShadowDistance;
                shadowFadeRange = setupResult.shadowFadeRange;
                dirPcssParams0 = setupResult.dirPcssParams0;
                dirPcssParams1 = setupResult.dirPcssParams1;
                pcssBlockerSampleCount = setupResult.pcssBlockerSampleCount;
                pcssFilterSampleCount = setupResult.pcssFilterSampleCount;

                var maxColoredCascades = enableColoredShadow ? (uint)Math.Clamp(shadowSettings.coloredShadowMaxCascades.GetValueOrDefault(2), 1, 4) : 0u;
                var occluderMap = AddCascadeOccluderMapPasses(renderGraph, depthTexture, directionalShadowViewsBufferSrv, cascadeCount, cascadeSplits);
                var shadowMapResult = AddDirectionalShadowMapPass(renderGraph, ghostPayload.InstanceCount, occluderMap, directionalShadowViewsBufferSrv, cascadeCount, setupResult.atlasResolution, maxColoredCascades, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask, skipOpaqueRaster: wantsColoredVsm);
                directionalShadowAtlas = shadowMapResult.directionalAtlas;
                directionalTransmittanceAtlas = shadowMapResult.transmittanceAtlas;
                directionalTransmittanceDepthAtlas = shadowMapResult.transmittanceDepthAtlas;
                coloredShadowCascadeCount = shadowMapResult.coloredCascadeCount;
                coloredShadowAtlasTexelSize = shadowMapResult.transTexelSize;
            }
        }

        var shadowMapData = new ShadowMapPassData
        {
            shadowAtlas = shadowAtlas,
            evsmShadowAtlas = evsmShadowAtlas,
            shadowViewsBufferSrv = shadowViewsBufferSrv,
            shadowIndicesBufferSrv = shadowIndicesBufferSrv,
            directionalShadowAtlas = directionalShadowAtlas,
            directionalTransmittanceAtlas = directionalTransmittanceAtlas,
            directionalTransmittanceDepthAtlas = directionalTransmittanceDepthAtlas,
            directionalShadowViewsBufferSrv = directionalShadowViewsBufferSrv,
            cascadeCount = cascadeCount,
            coloredShadowCascadeCount = coloredShadowCascadeCount,
            coloredShadowAtlasTexelSize = coloredShadowAtlasTexelSize,
            cascadeSplits = cascadeSplits,
            cascadeBlends = cascadeBlends,
            maxShadowDistance = maxShadowDistance,
            shadowFadeRange = shadowFadeRange,
            dirPcssParams0 = dirPcssParams0,
            dirPcssParams1 = dirPcssParams1,
            pcssBlockerSampleCount = pcssBlockerSampleCount,
            pcssFilterSampleCount = pcssFilterSampleCount,
            pcssJitterFrameIndex = pcssJitterFrameIndex
        };

        renderGraph.Blackboard.Add(ref shadowMapData);
    }

    // NOTE: Bindless descriptor indices are passed via PassProperties CBV (b3) rather than RootConstants (b0) to avoid NVIDIA driver root-constant specialization reading stale descriptors after RenderGraph heap reallocation.
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct ShadowRasterShaderProperties
    {
        public uint visibleBufferIndex;
        public uint viewsBufferSrv;
        public uint binOffsetsIndex;
        public uint atlasUav;
        public uint targetVariantIndex;
        public uint _pad0;
        public uint _pad1;
        public uint _pad2;
    }

    private static void DispatchShadowGeometryBins(IUnsafeRenderContext unsafeCtx, ShaderVariantRegistry variantRegistry, ICommandSignature commandSignature, Handle<GPUBuffer> actualIndirectBuf, uint binnedMeshletsSrv, uint shadowViewsBufferSrv, uint binOffsetsSrv, uint shadowAtlasUav, PassSemantic passSemantic)
    {
        var variants = variantRegistry.GetVariants(passSemantic);
        if (variants.Length == 0)
        {
            return;
        }

        // Bin 0: HW opaque shadow casters using any ready shader (targetVariant = 0 skips alpha clip).
        for (var i = 0; i < variants.Length; i++)
        {
            var variantIndex = variants[i];
            if (!variantRegistry.IsBytecodeReady(variantIndex))
            {
                continue;
            }

            ref readonly var opaqueVariant = ref variantRegistry.GetVariant(variantIndex);
            if (opaqueVariant.Shader.IsValid && unsafeCtx.TrySetActiveShaderPass(opaqueVariant.Shader, passSemantic))
            {
                var props = new ShadowRasterShaderProperties
                {
                    visibleBufferIndex = binnedMeshletsSrv,
                    viewsBufferSrv = shadowViewsBufferSrv,
                    binOffsetsIndex = binOffsetsSrv,
                    atlasUav = shadowAtlasUav,
                    targetVariantIndex = 0u,
                };
                unsafeCtx.SetPassProperties(in props);
                unsafeCtx.ExecuteIndirect(commandSignature, 1, actualIndirectBuf, 0);
                break;
            }
        }

        // Bins 2 + variantIndex: alpha-clipped shadow casters (Bin 1 is SW Opaque).
        for (var i = 0; i < variants.Length; i++)
        {
            var variantIndex = variants[i];
            if (!variantRegistry.IsBytecodeReady(variantIndex))
            {
                continue;
            }

            ref readonly var variant = ref variantRegistry.GetVariant(variantIndex);
            if (variant.Shader.IsValid && unsafeCtx.TrySetActiveShaderPass(variant.Shader, passSemantic))
            {
                var targetVariant = 2u + (uint)variantIndex.Value;
                var props = new ShadowRasterShaderProperties
                {
                    visibleBufferIndex = binnedMeshletsSrv,
                    viewsBufferSrv = shadowViewsBufferSrv,
                    binOffsetsIndex = binOffsetsSrv,
                    atlasUav = shadowAtlasUav,
                    targetVariantIndex = targetVariant,
                };
                unsafeCtx.SetPassProperties(in props);
                unsafeCtx.ExecuteIndirect(commandSignature, 1, actualIndirectBuf, (ulong)targetVariant * INDIRECT_ARGS_STRIDE);
            }
        }
    }
}
