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

    float contactDist = maxDistance;
    float clippedDist = contactDist;

    // Dynamic normal bias: small bias to lift the origin off the receiver surface
    float normalBias = 0.001f + 0.002f * (1.0f - saturate(NdotL));
    float3 rayOriginWS = positionRWS + normalWS * normalBias;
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

    // Exact starting depth from depth buffer at pixelCoord
    Texture2D<float> depthTex = GET_TEXTURE2D(depthTextureIndex);
    float startDepth = depthTex[pixelCoord];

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

            if (depthDiff > 0.0f)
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

float3 ReconstructRWSFromHzbUVZ(float2 hzbUV, float deviceZ, float2 invHzbUvFactor, float nf, float fMinusN, float n)
{
    float2 screenUV = hzbUV * invHzbUvFactor;
    float viewZ = nf * rcp(max(fMinusN * deviceZ + n, 1e-6f));
    float2 ndc = float2(screenUV.x * 2.0f - 1.0f, 1.0f - screenUV.y * 2.0f);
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

    // ApplyScreenSpaceRayBias: project half-texel corner onto normal to prevent point-filtered depth texels from sticking out of slopes/floors.
    float startViewZ = nf * rcp(fMinusN * centerDepth + n);
    float2 cornerNdc = float2(
        ((float(pixelCoord.x) + 1.0f) * g_ViewData.screenSize.z) * 2.0f - 1.0f,
        1.0f - ((float(pixelCoord.y) + 1.0f) * g_ViewData.screenSize.w) * 2.0f);
    float3 cornerVS = float3((cornerNdc.x / g_ViewData.projectionMatrix[0][0]) * startViewZ, (cornerNdc.y / g_ViewData.projectionMatrix[1][1]) * startViewZ, startViewZ);
    float3 cornerRWS = TransformViewToWorld(cornerVS);
    float texelNormalBias = abs(dot(cornerRWS - positionRWS, normalWS)) * 2.0f;
    float minNormalBias = 0.002f + 0.004f * (1.0f - NdotL);
    float3 rayOriginRWS = positionRWS + normalWS * max(texelNormalBias, minNormalBias);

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
            if (depthDiff > 0.0f)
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

#endif // GHOST_SCREEN_SPACE_TRACING_HLSL
