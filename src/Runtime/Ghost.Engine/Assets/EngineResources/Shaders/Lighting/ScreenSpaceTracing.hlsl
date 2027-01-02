#ifndef GHOST_SCREEN_SPACE_TRACING_HLSL
#define GHOST_SCREEN_SPACE_TRACING_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/Random.hlsl"
#include "EngineResources/Shaders/Utilities/SpaceTransforms.hlsl"

// Computes distance-adaptive depth-relative contact shadow thickness in linear view-space meters.
// Uses a larger world-space thickness near the ray origin to bridge close-range proxy BLAS gaps,
// fading smoothly to depth-relative thickness further along the ray.
float ComputeContactShadowThickness(float hitSceneDepth, float rayTravelDist, float nearThickness, float nearThicknessDistance, float relativeThickness, float maxThickness)
{
    float farThickness = min(hitSceneDepth * relativeThickness, maxThickness);
    float nearWeight = (nearThicknessDistance > 1e-5f) ? (1.0f - smoothstep(0.0f, nearThicknessDistance, rayTravelDist)) : 0.0f;
    return lerp(farThickness, max(nearThickness, farThickness), nearWeight);
}

// Lifts the contact shadow ray origin off the receiver by the screen-pixel footprint so distant curved surfaces do not self-shadow.
float3 ComputeContactShadowRayOrigin(float3 positionRWS, float3 normalWS, float centerDepth, float NdotL)
{
    float n = g_ViewData.nearClip;
    float f = g_ViewData.farClip;
    float startViewZ = (n * f) * rcp(max((f - n) * centerDepth + n, 1e-6f));
    float m00 = max(abs(g_ViewData.projectionMatrix[0][0]), 1e-5f);
    float m11 = max(abs(g_ViewData.projectionMatrix[1][1]), 1e-5f);
    float halfPixelSize = max((g_ViewData.screenSize.z / m00) * startViewZ, (g_ViewData.screenSize.w / m11) * startViewZ);
    float texelNormalBias = halfPixelSize * (1.0f + 2.0f * (1.0f - saturate(NdotL)));
    float minNormalBias = 0.002f + 0.004f * (1.0f - saturate(NdotL));
    return positionRWS + normalWS * max(texelNormalBias, minNormalBias);
}

// Marches a micro-contact ray through the full-resolution depth buffer.
// Bridges the geometric gap between full-res rendered geometry and shadow maps/proxy BLAS.
bool TraceScreenContactShadow(float3 positionRWS, float3 normalWS, uint2 pixelCoord, TEXTURE2D depthTextureIndex, float3 rayDirWS, float maxDistance, uint maxSteps, float nearThickness, float nearThicknessDistance, float relativeThickness, float maxThickness, out float hitDistance, out float traversedDistance)
{
    hitDistance = 0.0f;
    traversedDistance = 0.0f;

    if (!IS_VALID_TEXTURE(depthTextureIndex) || maxDistance <= 0.0f || maxSteps == 0u)
    {
        return false;
    }

    float NdotL = saturate(dot(normalWS, rayDirWS));
    if (NdotL <= 0.0f)
    {
        return false;
    }

    Texture2D<float> depthTex = GET_TEXTURE2D(depthTextureIndex);
    float startDepth = depthTex[pixelCoord];
    if (startDepth <= 0.0f)
    {
        return false;
    }

    float contactDist = maxDistance;
    float clippedDist = contactDist;

    float3 rayOriginWS = ComputeContactShadowRayOrigin(positionRWS, normalWS, startDepth, NdotL);
    float3 rayEndWS = rayOriginWS + rayDirWS * contactDist;

    // Project start and end positions into homogeneous clip space
    float4 rayStartClip = TransformWorldToHClip(rayOriginWS);
    float4 rayEndClip = TransformWorldToHClip(rayEndWS);

    if (rayStartClip.w <= 0.0f)
    {
        return false;
    }

    // Clip ray against near plane if necessary
    float nearPlane = g_ViewData.nearClip;
    if (rayEndClip.w < nearPlane)
    {
        float t = saturate((rayStartClip.w - nearPlane) / max(rayStartClip.w - rayEndClip.w, 1e-5f));
        rayEndClip = lerp(rayStartClip, rayEndClip, t);
        clippedDist *= t;
    }

    // Perspective divide to get NDC coordinates [-1, 1] and Reversed-Z [1, 0]
    float3 rayStart = rayStartClip.xyz / rayStartClip.w;
    float3 rayEnd = rayEndClip.xyz / rayEndClip.w;
    float3 rayStep = rayEnd - rayStart;

    // Screen-space pixel travel distance
    float2 rayStepPixels = (rayEnd.xy - rayStart.xy) * 0.5f * g_ViewData.screenSize.xy;
    float pixelDist = length(rayStepPixels);

    if (pixelDist < 1.0f)
    {
        return false;
    }

    int numSteps = (int)maxSteps;
    float step = 1.0f / float(numSteps);
    // Ensure the first evaluation sample is outside the origin pixel cell without skipping large portions of the ray
    float minStepTime = min(1.0f / max(pixelDist, 1.0f), step * 0.5f);
    step = (1.0f - minStepTime) / float(numSteps);

    float n = g_ViewData.nearClip;
    float f = g_ViewData.farClip;
    float nf = n * f;
    float fMinusN = f - n;
    float invRayEndW = rcp(max(rayEndClip.w, 1e-5f));

    // Low-discrepancy dither
    float dither = ConstructFloat(JenkinsHash(pixelCoord));
    float sampleTime = minStepTime + (dither * 0.5f) * step;
    float lastTraversedTime = 0.0f;
    bool completedAllSteps = true;

    [loop]
    for (int i = 0; i < numSteps; ++i)
    {
        float3 samplePos = rayStart + rayStep * sampleTime;
        float2 sampleUV = samplePos.xy * float2(0.5f, -0.5f) + 0.5f;

        // Off-screen boundary check [0, 1]
        if (any(sampleUV < 0.0f) || any(sampleUV > 1.0f))
        {
            completedAllSteps = false;
            break;
        }

        // Point sampled depth on full-resolution depth buffer
        float sampleDepth = SampleTexture2DLevel<float>(depthTextureIndex, POINT_CLAMP_SAMPLER, sampleUV, 0.0f);

        // Skip sky/background and origin pixel
        if (sampleDepth > 0.0f && sampleDepth != startDepth)
        {
            float hitSceneDepth = nf * rcp(max(fMinusN * sampleDepth + n, 1e-6f));
            float raySceneDepth = nf * rcp(max(fMinusN * samplePos.z + n, 1e-6f));
            float depthDiff = raySceneDepth - hitSceneDepth;

            float minDepthDiff = max(0.0005f, hitSceneDepth * 0.00025f);
            if (depthDiff > minDepthDiff)
            {
                float rayTravelDist = saturate(sampleTime * raySceneDepth * invRayEndW) * clippedDist;
                float thickness = ComputeContactShadowThickness(hitSceneDepth, rayTravelDist, nearThickness, nearThicknessDistance, relativeThickness, maxThickness);
                if (depthDiff < thickness)
                {
                    hitDistance = rayTravelDist;
                    traversedDistance = hitDistance;
                    return true;
                }
            }
        }

        lastTraversedTime = sampleTime;
        sampleTime += step;
    }

    float finalTime = completedAllSteps ? 1.0f : saturate(lastTraversedTime);
    float3 finalPos = rayStart + rayStep * finalTime;
    float finalSceneDepth = nf * rcp(max(fMinusN * finalPos.z + n, 1e-6f));
    traversedDistance = saturate(finalTime * finalSceneDepth * invRayEndW) * clippedDist;
    return false;
}

bool TraceScreenContactShadow(float3 positionRWS, float3 normalWS, uint2 pixelCoord, TEXTURE2D depthTextureIndex, float3 rayDirWS, float maxDistance, uint maxSteps, float nearThickness, float nearThicknessDistance, float relativeThickness, float maxThickness, out float hitDistance)
{
    float dummyTraversed;
    return TraceScreenContactShadow(positionRWS, normalWS, pixelCoord, depthTextureIndex, rayDirWS, maxDistance, maxSteps, nearThickness, nearThicknessDistance, relativeThickness, maxThickness, hitDistance, dummyTraversed);
}

// UE5-style screen-space smart bias ray (VirtualShadowMapScreenRayCast).
// Traces a short ray from the normal-biased receiver surface toward the light to skip past ambiguous
// CLOD-mismatched receiver geometry. Never shadows the pixel directly: if the ray goes behind any
// scene depth (regardless of thickness), it backs up safely along the ray and hands off to VSM.
float TraceVsmScreenRayOffset(float3 biasedOriginRWS, TEXTURE2D depthTextureIndex, float3 rayDirWS, float rayLength, float dither)
{
    if (!IS_VALID_TEXTURE(depthTextureIndex) || rayLength <= 0.0f)
    {
        return 0.0f;
    }

    float3 rayEndRWS = biasedOriginRWS + rayDirWS * rayLength;
    float4 rayStartClip = TransformWorldToHClip(biasedOriginRWS);
    float4 rayEndClip = TransformWorldToHClip(rayEndRWS);
    if (rayStartClip.w <= 0.0f)
    {
        return 0.0f;
    }

    float clippedLength = rayLength;
    float nearPlane = g_ViewData.nearClip;
    if (rayEndClip.w < nearPlane)
    {
        float t = saturate((rayStartClip.w - nearPlane) / max(rayStartClip.w - rayEndClip.w, 1e-5f));
        rayEndClip = lerp(rayStartClip, rayEndClip, t);
        clippedLength *= t;
    }

    float3 rayStartNdc = rayStartClip.xyz / rayStartClip.w;
    float3 rayEndNdc = rayEndClip.xyz / rayEndClip.w;
    float3 rayStartUVz = float3(rayStartNdc.xy * float2(0.5f, -0.5f) + 0.5f, rayStartNdc.z);
    float3 rayEndUVz = float3(rayEndNdc.xy * float2(0.5f, -0.5f) + 0.5f, rayEndNdc.z);
    if (any(rayStartUVz.xy < 0.0f) || any(rayStartUVz.xy > 1.0f))
    {
        return 0.0f;
    }

    float3 rayStepUVz = rayEndUVz - rayStartUVz;
    Texture2D<float> depthTex = GET_TEXTURE2D(depthTextureIndex);
    SamplerState ptSamp = GET_SAMPLER(POINT_CLAMP_SAMPLER);
    float startDepth = depthTex.SampleLevel(ptSamp, rayStartUVz.xy, 0.0f);
    if (rayStartUVz.z < startDepth)
    {
        return 0.0f;
    }

    float2 rayStepPixels = rayStepUVz.xy * g_ViewData.screenSize.xy;
    if (dot(rayStepPixels, rayStepPixels) < 1.0f)
    {
        // Within a single pixel we only know the ray is unobstructed when moving toward the camera (increasing Reversed-Z).
        return (rayStepUVz.z >= 0.0f) ? clippedLength : 0.0f;
    }

    const int steps = 8;
    const float step = 1.0f / (float)steps;
    float sampleTime = (dither - 0.5f) * step + step;

    [unroll]
    for (int i = 0; i < steps; ++i)
    {
        float3 sampleUVz = rayStartUVz + rayStepUVz * sampleTime;
        if (any(sampleUVz.xy < 0.0f) || any(sampleUVz.xy > 1.0f))
        {
            return clippedLength * max(0.0f, sampleTime - 1.5f * step);
        }

        float sampleDepth = depthTex.SampleLevel(ptSamp, sampleUVz.xy, 0.0f);
        if (sampleDepth != startDepth)
        {
            // Reversed-Z (near=1, far=0): sampleUVz.z < sampleDepth means the ray went behind scene geometry.
            if (sampleUVz.z < sampleDepth)
            {
                return clippedLength * max(0.0f, sampleTime - 1.5f * step);
            }
        }

        sampleTime += step;
    }

    return clippedLength;
}

float3 ReconstructRWSFromHzbUVZ(float2 hzbUV, float deviceZ, float2 invHzbUvFactor, float nf, float fMinusN, float n)
{
    float2 screenUV = hzbUV * invHzbUvFactor;
    float viewZ = nf * rcp(max(fMinusN * deviceZ + n, 1e-6f));
    float2 ndc = float2(screenUV.x * 2.0f - 1.0f, 1.0f - screenUV.y * 2.0f);
    ndc -= float2(g_ViewData.projectionMatrix[0][2], g_ViewData.projectionMatrix[1][2]);
    float3 posVS = float3((ndc.x / g_ViewData.projectionMatrix[0][0]) * viewZ, (ndc.y / g_ViewData.projectionMatrix[1][1]) * viewZ, viewZ);
    return TransformViewToWorld(posVS);
}

// Marches a screen-space contact ray hierarchically through the HZB pyramid (UE5 HZBTracing style).
// Mip -1 samples full-resolution scene depth (point + bilinear min) without Z-plane edge self-intersection;
// mip 0+ traverses hzbTex.y (closest depth) down to full-res before validating depth-relative thickness.
bool TraceScreenContactShadowHZB(float3 positionRWS, float3 normalWS, uint2 pixelCoord, TEXTURE2D depthTextureIndex, TEXTURE2D hzbTextureIndex, uint hzbMipCount, uint2 hzbBaseSize, float2 hzbUvFactor, float3 rayDirWS, float maxDistance, uint maxSteps, float nearThickness, float nearThicknessDistance, float relativeThickness, float maxThickness, out float hitDistance, out float traversedDistance)
{
    if (!IS_VALID_TEXTURE(hzbTextureIndex) || hzbMipCount == 0u || hzbBaseSize.x == 0u || hzbBaseSize.y == 0u)
    {
        return TraceScreenContactShadow(positionRWS, normalWS, pixelCoord, depthTextureIndex, rayDirWS, maxDistance, maxSteps, nearThickness, nearThicknessDistance, relativeThickness, maxThickness, hitDistance, traversedDistance);
    }

    hitDistance = 0.0f;
    traversedDistance = 0.0f;

    if (!IS_VALID_TEXTURE(depthTextureIndex) || maxDistance <= 0.0f || maxSteps == 0u)
    {
        return false;
    }

    float NdotL = saturate(dot(normalWS, rayDirWS));
    if (NdotL <= 0.0f)
    {
        return false;
    }

    float n = g_ViewData.nearClip;
    float f = g_ViewData.farClip;
    float nf = n * f;
    float fMinusN = f - n;

    Texture2D<float> depthTex = GET_TEXTURE2D(depthTextureIndex);
    float centerDepth = depthTex[pixelCoord];
    if (centerDepth <= 0.0f)
    {
        return false;
    }

    float3 rayOriginRWS = ComputeContactShadowRayOrigin(positionRWS, normalWS, centerDepth, NdotL);

    float originViewZ = TransformWorldToView(rayOriginRWS).z;
    if (originViewZ <= n)
    {
        return false;
    }

    float3 viewRayDir = TransformWorldToView(rayDirWS);
    float rayEndWorldDist = (viewRayDir.z < -1e-5f) ? min(max((n * 1.01f - originViewZ) / viewRayDir.z, 0.0f), maxDistance) : maxDistance;
    if (rayEndWorldDist <= 0.0f)
    {
        return false;
    }

    float3 rayWorldEndRWS = rayOriginRWS + rayDirWS * rayEndWorldDist;
    float4 rayStartClip = TransformWorldToHClip(rayOriginRWS);
    float4 rayEndClip = TransformWorldToHClip(rayWorldEndRWS);
    if (rayStartClip.w <= 0.0f || rayEndClip.w <= 0.0f)
    {
        return false;
    }

    float3 rayStartNDC = rayStartClip.xyz / rayStartClip.w;
    float3 rayEndNDC = rayEndClip.xyz / rayEndClip.w;

    float3 rayStart = float3((rayStartNDC.xy * float2(0.5f, -0.5f) + 0.5f) * hzbUvFactor, rayStartNDC.z);
    float3 rayEnd = float3((rayEndNDC.xy * float2(0.5f, -0.5f) + 0.5f) * hzbUvFactor, rayEndNDC.z);

    if (any(rayStart.xy < 0.0f) || any(rayStart.xy >= hzbUvFactor) || rayStart.z <= 0.0f || rayStart.z > 1.0f)
    {
        return false;
    }

    float3 rawDir = rayEnd - rayStart;
    float tClipMax = 1.0f;
    if (rawDir.x > 1e-7f) { tClipMax = min(tClipMax, (hzbUvFactor.x - rayStart.x) / rawDir.x); }
    else if (rawDir.x < -1e-7f) { tClipMax = min(tClipMax, -rayStart.x / rawDir.x); }
    if (rawDir.y > 1e-7f) { tClipMax = min(tClipMax, (hzbUvFactor.y - rayStart.y) / rawDir.y); }
    else if (rawDir.y < -1e-7f) { tClipMax = min(tClipMax, -rayStart.y / rawDir.y); }
    if (rawDir.z > 1e-7f) { tClipMax = min(tClipMax, (1.0f - rayStart.z) / rawDir.z); }
    else if (rawDir.z < -1e-7f) { tClipMax = min(tClipMax, -rayStart.z / rawDir.z); }

    if (tClipMax <= 0.0f)
    {
        return false;
    }

    rayEnd = rayStart + rawDir * tClipMax;
    float3 rayDir = rayEnd - rayStart;

    float2 invHzbUvFactor = rcp(max(hzbUvFactor, 1e-5f));
    float2 rayStepPixels = (rayEnd.xy - rayStart.xy) * invHzbUvFactor * g_ViewData.screenSize.xy;
    if (length(rayStepPixels) < 1.0f)
    {
        return false;
    }

    float2 hzbBaseTexelSize = rcp(float2(hzbBaseSize));
    float2 floorOffset = float2(rayDir.x < 0.0f ? 0.0f : 1.0f, rayDir.y < 0.0f ? 0.0f : 1.0f);
    float2 uvOffsetSign = float2(rayDir.x < 0.0f ? -0.005f : 0.005f, rayDir.y < 0.0f ? -0.005f : 0.005f);

    // Step out of the origin full-res pixel cell without testing it to avoid self-intersection.
    float2 stepOutTexelSize = 0.5f * hzbBaseTexelSize;
    float2 stepOutResolution = float2(hzbBaseSize) * 2.0f;
    float2 stepOutPlane = (floor(rayStart.xy * stepOutResolution) + floorOffset) * stepOutTexelSize + uvOffsetSign * stepOutTexelSize;
    float stepTx = (abs(rayDir.x) > 1e-7f) ? (stepOutPlane.x - rayStart.x) / rayDir.x : 1e9f;
    float stepTy = (abs(rayDir.y) > 1e-7f) ? (stepOutPlane.y - rayStart.y) / rayDir.y : 1e9f;
    float currentT = max(min(stepTx, stepTy), 0.0f);

    if (currentT >= 1.0f)
    {
        return false;
    }

    float3 rayScreenUV = rayStart + currentT * rayDir;
    float lastAboveSurfaceT = 0.0f;

    Texture2D<float2> hzbTex = GET_TEXTURE2D(hzbTextureIndex);
    const int BASE_MIP_LEVEL = -1;
    int maxIterations = (int)(maxSteps * 2u);
    int maxMipLevel = (int)hzbMipCount - 1;
    int mipLevel = BASE_MIP_LEVEL;

    [loop]
    for (int iter = 0; iter < maxIterations && mipLevel >= BASE_MIP_LEVEL && currentT < 1.0f; ++iter)
    {
        float2 currentMipTexelSize = exp2((float)mipLevel) * hzbBaseTexelSize;
        float2 currentMipResolution = rcp(currentMipTexelSize);
        float2 xyPlane = (floor(rayScreenUV.xy * currentMipResolution) + floorOffset) * currentMipTexelSize + uvOffsetSign * currentMipTexelSize;

        float tileZ;
        if (mipLevel < 0)
        {
            float2 screenUV = saturate(rayScreenUV.xy * invHzbUvFactor);
            float pointZ = SampleTexture2DLevel<float>(depthTextureIndex, POINT_CLAMP_SAMPLER, screenUV, 0.0f);
            float bilinearZ = SampleTexture2DLevel<float>(depthTextureIndex, LINEAR_CLAMP_SAMPLER, screenUV, 0.0f);
            tileZ = min(pointZ, bilinearZ);
        }
        else
        {
            int2 mipRes = max(int2(hzbBaseSize >> (uint)mipLevel), int2(1, 1));
            int2 mipCoord = clamp(int2(floor(rayScreenUV.xy * float2(mipRes))), int2(0, 0), mipRes - 1);
            tileZ = hzbTex.Load(int3(mipCoord, mipLevel)).y;
        }

        float tx = (abs(rayDir.x) > 1e-7f) ? (xyPlane.x - rayStart.x) / rayDir.x : 1e9f;
        float ty = (abs(rayDir.y) > 1e-7f) ? (xyPlane.y - rayStart.y) / rayDir.y : 1e9f;
        float intersectionT = min(tx, ty);

        bool bAboveSurface = rayScreenUV.z > tileZ;
        bool bSkippedTile = bAboveSurface;

        // Skip Z-plane intersection at BASE_MIP_LEVEL to prevent oblique pixel-edge self-shadowing on flat surfaces.
        if (mipLevel > BASE_MIP_LEVEL && rayDir.z < -1e-7f)
        {
            float zTime = (tileZ - rayStart.z) / rayDir.z;
            if (zTime < intersectionT)
            {
                intersectionT = zTime;
                bSkippedTile = false;
            }
        }

        if (bSkippedTile)
        {
            lastAboveSurfaceT = intersectionT;
        }

        currentT = bAboveSurface ? max(intersectionT, currentT) : currentT;
        rayScreenUV = rayStart + min(currentT, 1.0f) * rayDir;
        mipLevel = bSkippedTile ? min(mipLevel + 1, maxMipLevel) : (mipLevel - 1);
    }

    if (mipLevel < BASE_MIP_LEVEL && currentT < 1.0f && all(rayScreenUV.xy >= 0.0f) && all(rayScreenUV.xy < hzbUvFactor))
    {
        float2 hitScreenUV = rayScreenUV.xy * invHzbUvFactor;
        float hitTileZ = SampleTexture2DLevel<float>(depthTextureIndex, POINT_CLAMP_SAMPLER, hitScreenUV, 0.0f);
        if (hitTileZ > 0.0f)
        {
            float hitSceneDepth = nf * rcp(max(fMinusN * hitTileZ + n, 1e-6f));
            float raySceneDepth = nf * rcp(max(fMinusN * rayScreenUV.z + n, 1e-6f));
            float depthDiff = raySceneDepth - hitSceneDepth;
            float minDepthDiff = max(0.0005f, hitSceneDepth * 0.00025f);
            if (depthDiff > minDepthDiff)
            {
                float3 hitRWS = ReconstructRWSFromHzbUVZ(rayScreenUV.xy, rayScreenUV.z, invHzbUvFactor, nf, fMinusN, n);
                float rayTravelDist = clamp(length(hitRWS - rayOriginRWS), 0.0f, maxDistance);
                float thickness = ComputeContactShadowThickness(hitSceneDepth, rayTravelDist, nearThickness, nearThicknessDistance, relativeThickness, maxThickness);
                if (depthDiff < thickness)
                {
                    hitDistance = rayTravelDist;
                    traversedDistance = hitDistance;
                    return true;
                }
            }
        }
    }

    if (currentT >= 1.0f)
    {
        float3 endRWS = ReconstructRWSFromHzbUVZ(rayEnd.xy, rayEnd.z, invHzbUvFactor, nf, fMinusN, n);
        traversedDistance = clamp(length(endRWS - rayOriginRWS), 0.0f, maxDistance);
    }
    else
    {
        float3 lastClearPos = rayStart + saturate(lastAboveSurfaceT) * rayDir;
        float3 lastClearRWS = ReconstructRWSFromHzbUVZ(lastClearPos.xy, lastClearPos.z, invHzbUvFactor, nf, fMinusN, n);
        traversedDistance = clamp(length(lastClearRWS - rayOriginRWS), 0.0f, maxDistance);
    }

    return false;
}

// Marches a reflection ray hierarchically through the HZB pyramid (Unity HDRP ScreenSpaceReflections.compute DDA loop, Reversed-Z).
// Supports both opaque origins (stepOutOriginCell = true), transparent forward origins (stepOutOriginCell = false),
// and previous-frame post-transparent HZB tracing (usePrevFrameProjection = true).
bool TraceScreenSpaceReflectionHZB(float3 positionRWS, float3 normalWS, uint2 pixelCoord, TEXTURE2D depthTextureIndex, TEXTURE2D hzbTextureIndex, uint hzbMipCount, uint2 hzbBaseSize, float2 hzbUvFactor,
    float3 rayDirWS, float maxDistance, uint maxSteps, float depthThickness, float edgeFade, bool stepOutOriginCell, bool usePrevFrameProjection,
    out float2 hitScreenUV, out float hitDeviceZ, out float3 hitPositionRWS, out float rayLength, out float confidence)
{
    hitScreenUV = float2(0.0f, 0.0f);
    hitDeviceZ = 0.0f;
    hitPositionRWS = float3(0.0f, 0.0f, 0.0f);
    rayLength = 0.0f;
    confidence = 0.0f;

    if (!IS_VALID_TEXTURE(hzbTextureIndex) || !IS_VALID_TEXTURE(depthTextureIndex) || hzbMipCount == 0u || hzbBaseSize.x == 0u || hzbBaseSize.y == 0u || maxDistance <= 0.0f || maxSteps == 0u)
    {
        return false;
    }

    float n = g_ViewData.nearClip;
    float f = g_ViewData.farClip;
    float2 renderSize = g_ViewData.screenSize.xy;
    float2 invRenderSize = g_ViewData.screenSize.zw;

    // HDRP camera-distance origin bias (camera is at origin in RWS)
    float3 V = normalize(-positionRWS);
    float3 biasedPosRWS = stepOutOriginCell
        ? (positionRWS * (1.0f - 0.001f * rcp(max(dot(normalWS, V), 1e-4f))))
        : (positionRWS + normalWS * max(0.002f, length(positionRWS) * 0.001f));

    float originViewZ = TransformWorldToView(biasedPosRWS).z;
    if (originViewZ <= n)
    {
        return false;
    }

    float3 viewRayDir = TransformWorldToView(rayDirWS);
    float maxSafeStep = (viewRayDir.z < -1e-5f) ? max((originViewZ - n * 1.02f) / (-viewRayDir.z) * 0.5f, 0.0f) : 1.0f;
    float stepScale = min(1.0f, maxSafeStep);
    if (stepScale <= 1e-5f)
    {
        return false;
    }
    float3 reflPosRWS = biasedPosRWS + rayDirWS * stepScale;

    float4 originClip = usePrevFrameProjection ? mul(g_ViewData.preVPMatrix, float4(biasedPosRWS, 1.0f)) : TransformWorldToHClip(biasedPosRWS);
    float4 reflClip = usePrevFrameProjection ? mul(g_ViewData.preVPMatrix, float4(reflPosRWS, 1.0f)) : TransformWorldToHClip(reflPosRWS);
    if (originClip.w <= n || reflClip.w <= n)
    {
        return false;
    }

    float3 originNDC = originClip.xyz / originClip.w;
    float3 reflNDC = reflClip.xyz / reflClip.w;

    float2 originUV = originNDC.xy * float2(0.5f, -0.5f) + 0.5f;
    float2 reflUV = reflNDC.xy * float2(0.5f, -0.5f) + 0.5f;
    if (usePrevFrameProjection)
    {
        originUV += g_ViewData.jitterParams.zw;
        reflUV += g_ViewData.jitterParams.zw;
    }

    if (any(originUV <= 0.0f) || any(originUV >= 1.0f) || originNDC.z <= 0.0f || originNDC.z > 1.0f || reflNDC.z <= 0.0f)
    {
        return false;
    }

    float3 rayOrigin = float3(originUV * renderSize, originNDC.z);
    float3 reflPosSS = float3(reflUV * renderSize, reflNDC.z);
    float3 rayDir = reflPosSS - rayOrigin;
    if (dot(rayDir, rayDir) < 1e-12f)
    {
        return false;
    }

    float3 safeDir = float3(
        abs(rayDir.x) < 1e-8f ? (rayDir.x < 0.0f ? -1e-8f : 1e-8f) : rayDir.x,
        abs(rayDir.y) < 1e-8f ? (rayDir.y < 0.0f ? -1e-8f : 1e-8f) : rayDir.y,
        abs(rayDir.z) < 1e-8f ? (rayDir.z < 0.0f ? -1e-8f : 1e-8f) : rayDir.z);
    float3 rcpRayDir = rcp(safeDir);
    int2 rayStep = int2(rcpRayDir.x >= 0.0f ? 1 : 0, rcpRayDir.y >= 0.0f ? 1 : 0);
    float3 raySign = float3(rcpRayDir.x >= 0.0f ? 1.0f : -1.0f, rcpRayDir.y >= 0.0f ? 1.0f : -1.0f, rcpRayDir.z >= 0.0f ? 1.0f : -1.0f);

    float tMax;
    {
        const float halfTexel = 0.5f;
        float3 bounds;
        bounds.x = (rcpRayDir.x >= 0.0f) ? (renderSize.x - halfTexel) : halfTexel;
        bounds.y = (rcpRayDir.y >= 0.0f) ? (renderSize.y - halfTexel) : halfTexel;
        bounds.z = (rcpRayDir.z >= 0.0f) ? 1.0f : 1e-7f;
        float3 dist = bounds * rcpRayDir - (rayOrigin * rcpRayDir);
        tMax = min(dist.x, min(dist.y, dist.z));
    }

    if (tMax <= 0.0f)
    {
        return false;
    }

    // HDRP proportional linear-depth thickness formula
    float thickness = clamp(depthThickness, 0.005f, 0.5f);
    float thicknessScale = rcp(1.0f + thickness);
    float thicknessBias = -(n / max(f - n, 1e-4f)) * (thickness * thicknessScale);

    float t = 0.0f;
    if (stepOutOriginCell)
    {
        float2 dist = abs(0.5f * rcpRayDir.xy);
        t = min(dist.x, dist.y);
    }

    Texture2D<float> depthTex = GET_TEXTURE2D(depthTextureIndex);
    Texture2D<float2> hzbTex = GET_TEXTURE2D(hzbTextureIndex);

    // GhostEngine HZB mip 0 is half-res (2x2 full-res texels), so mipLevel 0 = full-res depthTex and mipLevel k >= 1 = hzbTex mip (k - 1).
    const float traceEps = 0.000488281f;
    const int maxMipLevel = min((int)hzbMipCount, 14);
    const int maxIterations = (int)max(maxSteps, 32u);
    const float3 negOriginOverDir = -(rayOrigin * rcpRayDir);
    const int2 maxRenderCoord = int2(renderSize) - 1;
    int mipLevel = 0;
    int iterCount = 0;
    bool hit = false;
    bool miss = false;
    float3 rayPos = rayOrigin;
    float lastTileZ = 0.0f;

    [loop]
    while (!(hit || miss) && (t <= tMax) && (iterCount < maxIterations))
    {
        rayPos = rayOrigin + t * rayDir;

        float2 sgnEdgeDist = round(rayPos.xy) - rayPos.xy;
        float2 satEdgeDist = clamp(raySign.xy * sgnEdgeDist + traceEps, 0.0f, traceEps);
        rayPos.xy += raySign.xy * satEdgeDist;

        if (any(rayPos.xy < 0.0f) || any(rayPos.xy >= renderSize))
        {
            miss = true;
            break;
        }

        int2 mipCoord = int2(rayPos.xy) >> mipLevel;
        float3 bounds;
        bounds.xy = float2((mipCoord + rayStep) << mipLevel);

        bool insideFloor = false;
        if (mipLevel == 0)
        {
            int2 pixCoord = min(mipCoord, maxRenderCoord);
            bounds.z = depthTex[pixCoord];
            float thicknessBase = bounds.z * thicknessScale + thicknessBias;
            insideFloor = (rayPos.z < bounds.z) && (rayPos.z >= thicknessBase);
        }
        else
        {
            int hzbMip = mipLevel - 1;
            int2 mipRes = max(int2(hzbBaseSize >> (uint)hzbMip), int2(1, 1));
            int2 clampedCoord = min(mipCoord, mipRes - 1);
            bounds.z = hzbTex.Load(int3(clampedCoord, hzbMip)).y;
        }

        lastTileZ = bounds.z;

        float3 dist = bounds * rcpRayDir + negOriginOverDir;
        float distWall = min(dist.x, dist.y);
        float distFloor = dist.z;

        bool belowFloor = rayPos.z < bounds.z;
        bool hitFloor = (t <= distFloor) && (distFloor <= distWall);

        hit = (mipLevel == 0) && (hitFloor || insideFloor);

        t = hitFloor ? distFloor : (((mipLevel != 0) && belowFloor) ? t : distWall);
        rayPos.z = bounds.z;

        // When !belowFloor and !hitFloor, ray is guaranteed in front of closest depth in this tile so mip+1 is safe even when rayTowardsEye
        mipLevel += (hitFloor || belowFloor) ? -1 : 1;
        mipLevel = clamp(mipLevel, 0, maxMipLevel);

        iterCount++;
    }

    miss = miss || (t > tMax) || (lastTileZ <= 0.0f);
    hit = hit && !miss;

    if (hit)
    {
        hitScreenUV = (floor(rayPos.xy) + 0.5f) * invRenderSize;
        if (any(hitScreenUV <= 0.0f) || any(hitScreenUV >= 1.0f))
        {
            return false;
        }

        hitDeviceZ = lastTileZ;
        hitPositionRWS = ReconstructRWSFromHzbUVZ(hitScreenUV, hitDeviceZ, float2(1.0f, 1.0f), n * f, f - n, n);
        rayLength = length(hitPositionRWS - positionRWS);
        if (rayLength > maxDistance)
        {
            return false;
        }

        float2 edgeDist = min(hitScreenUV, 1.0f - hitScreenUV);
        float edgeWeight = smoothstep(0.0f, max(edgeFade, 1e-3f), min(edgeDist.x, edgeDist.y));
        float distFade = 1.0f - smoothstep(maxDistance * 0.85f, maxDistance, rayLength);
        float backwardFade = smoothstep(-0.995f, -0.88f, viewRayDir.z);

        confidence = edgeWeight * distFade * backwardFade;
        return confidence > 0.0f;
    }

    return false;
}

#endif // GHOST_SCREEN_SPACE_TRACING_HLSL
