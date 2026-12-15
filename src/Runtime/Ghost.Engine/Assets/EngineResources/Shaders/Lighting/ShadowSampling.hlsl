#ifndef GHOST_SHADOW_SAMPLING_HLSL
#define GHOST_SHADOW_SAMPLING_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Generated/GPULightData.hlsl"
#include "EngineResources/Shaders/Lighting/ScreenSpaceTracing.hlsl"

#if defined(COLORED_SHADOW)
typedef float3 ShadowType;
#else
typedef float ShadowType;
#endif

float SampleShadow_GetTriangleTexelArea(float triangleHeight)
{
    return triangleHeight - 0.5f;
}

void SampleShadow_GetTexelAreas_Tent_3x3(float offset, out float4 computedArea, out float4 computedAreaUncut)
{
    float offset01SquaredHalved = (offset + 0.5f) * (offset + 0.5f) * 0.5f;
    computedAreaUncut.x = computedArea.x = offset01SquaredHalved - offset;
    computedAreaUncut.w = computedArea.w = offset01SquaredHalved;

    computedAreaUncut.y = SampleShadow_GetTriangleTexelArea(1.5f - offset);
    float clampedOffsetLeft = min(offset, 0.0f);
    float areaOfSmallLeftTriangle = clampedOffsetLeft * clampedOffsetLeft;
    computedArea.y = computedAreaUncut.y - areaOfSmallLeftTriangle;

    computedAreaUncut.z = SampleShadow_GetTriangleTexelArea(1.5f + offset);
    float clampedOffsetRight = max(offset, 0.0f);
    float areaOfSmallRightTriangle = clampedOffsetRight * clampedOffsetRight;
    computedArea.z = computedAreaUncut.z - areaOfSmallRightTriangle;
}

void SampleShadow_GetTexelWeights_Tent_5x5(float offset, out float3 texelsWeightsA, out float3 texelsWeightsB)
{
    float4 computedArea_From3texelTriangle;
    float4 computedAreaUncut_From3texelTriangle;
    SampleShadow_GetTexelAreas_Tent_3x3(offset, computedArea_From3texelTriangle, computedAreaUncut_From3texelTriangle);

    // 0.16 is 1.0 / (triangle area = 6.25)
    texelsWeightsA.x = 0.16f * computedArea_From3texelTriangle.x;
    texelsWeightsA.y = 0.16f * computedAreaUncut_From3texelTriangle.y;
    texelsWeightsA.z = 0.16f * (computedArea_From3texelTriangle.y + 1.0f);
    texelsWeightsB.x = 0.16f * (computedArea_From3texelTriangle.z + 1.0f);
    texelsWeightsB.y = 0.16f * computedAreaUncut_From3texelTriangle.z;
    texelsWeightsB.z = 0.16f * computedArea_From3texelTriangle.w;
}

void SampleShadow_GetPCF5x5TapParams(float offset, float texelSize, out float3 fetchesWeights, out float3 fetchesOffsets)
{
    float3 texelsWeightsA, texelsWeightsB;
    SampleShadow_GetTexelWeights_Tent_5x5(offset, texelsWeightsA, texelsWeightsB);

    fetchesWeights = float3(texelsWeightsA.xz, texelsWeightsB.y) + float3(texelsWeightsA.y, texelsWeightsB.xz);
    fetchesOffsets = (float3(texelsWeightsA.y, texelsWeightsB.xz) / fetchesWeights + float3(-2.5f, -0.5f, 1.5f)) * texelSize;
}

float SampleShadow_PCF5x5(Texture2D<float> shadowAtlas, SamplerComparisonState samp, float4 tileOffsetScale, float2 atlasUV, float receiverDepth, float atlasSize, float texelSize)
{
    float2 tentCenterInTexelSpace = atlasUV * atlasSize;
    float2 centerOfFetchesInTexelSpace = floor(tentCenterInTexelSpace + 0.5f);
    float2 offsetFromTentCenterToCenterOfFetches = tentCenterInTexelSpace - centerOfFetchesInTexelSpace;

    float3 fetchesWeightsU, fetchesOffsetsU;
    SampleShadow_GetPCF5x5TapParams(offsetFromTentCenterToCenterOfFetches.x, texelSize, fetchesWeightsU, fetchesOffsetsU);

    float3 fetchesWeightsV, fetchesOffsetsV;
    SampleShadow_GetPCF5x5TapParams(offsetFromTentCenterToCenterOfFetches.y, texelSize, fetchesWeightsV, fetchesOffsetsV);

    float2 bilinearFetchOrigin = centerOfFetchesInTexelSpace * texelSize;
    float2 minFetchUV = tileOffsetScale.xy + 0.5f * texelSize;
    float2 maxFetchUV = tileOffsetScale.xy + tileOffsetScale.zw - 0.5f * texelSize;

    float shadow = 0.0f;
    [unroll]
    for (uint y = 0u; y < 3u; ++y)
    {
        float vCoord = bilinearFetchOrigin.y + fetchesOffsetsV[y];
        float wV = fetchesWeightsV[y];
        [unroll]
        for (uint x = 0u; x < 3u; ++x)
        {
            float2 sampleUV = clamp(float2(bilinearFetchOrigin.x + fetchesOffsetsU[x], vCoord), minFetchUV, maxFetchUV);
            shadow += shadowAtlas.SampleCmpLevelZero(samp, sampleUV, receiverDepth) * (fetchesWeightsU[x] * wV);
        }
    }

    return shadow;
}

float3 GetCubeFaceViewPos(float3 L, uint faceIdx)
{
    float3 v;
    switch (faceIdx)
    {
        case 0u: v = float3(-L.z, -L.y,  L.x); break; // +X
        case 1u: v = float3( L.z, -L.y, -L.x); break; // -X
        case 2u: v = float3( L.x,  L.z,  L.y); break; // +Y
        case 3u: v = float3( L.x, -L.z, -L.y); break; // -Y
        case 4u: v = float3( L.x, -L.y,  L.z); break; // +Z
        default: v = float3(-L.x, -L.y, -L.z); break; // -Z
    }

    return v;
}

uint GetCubeFaceID(float3 L)
{
    float3 absL = abs(L);
    uint faceIdx;
    if (absL.x > absL.y && absL.x > absL.z)
    {
        faceIdx = (L.x > 0.0f) ? 0u : 1u;
    }
    else if (absL.y > absL.z)
    {
        faceIdx = (L.y > 0.0f) ? 2u : 3u;
    }
    else
    {
        faceIdx = (L.z > 0.0f) ? 4u : 5u;
    }

    return faceIdx;
}

ShadowType SamplePunctualShadowView(float3 positionRWS, float3 N, float4 distance, float clampedSlope, uint shadowIndex,
    ByteAddressBuffer shadowViewsBuf, Texture2D<float> shadowAtlasTex)
{
    uint sampOffset = sizeof(GPUShadowViewData) * shadowIndex + sizeof(GPUShadowCullingData);
    GPUShadowSamplingData shadowSampling = shadowViewsBuf.Load<GPUShadowSamplingData>(sampOffset);

    float3 biasedPosRWS = positionRWS + N * (shadowSampling.normalBias * distance.x);
    float4 clipPos = mul(shadowSampling.shadowViewProj, float4(biasedPosRWS, 1.0f));
    if (clipPos.w <= 0.0001f)
    {
        return (ShadowType)1.0f;
    }

    float3 ndc = clipPos.xyz / clipPos.w;
    float2 uv = ndc.xy * float2(0.5f, -0.5f) + 0.5f;
    if (any(uv < 0.0f) || any(uv > 1.0f))
    {
        return (ShadowType)1.0f;
    }

    float4 tileOffsetScale = shadowSampling.tileOffsetScale;
    float2 atlasSize = shadowSampling.size.xy;

    float ndcDepthScale = abs(shadowSampling.shadowProjection.w) * distance.z * distance.z;
    float receiverDepth = ndc.z + (1.0f / 65536.0f) + (shadowSampling.slopeBias * clampedSlope * ndcDepthScale);

    uv = saturate(uv);
    float2 atlasUV = tileOffsetScale.xy + uv * tileOffsetScale.zw;
    float shadow = SampleShadow_PCF5x5(shadowAtlasTex, GET_SAMPLER(LINEAR_CLAMP_GE_SAMPLER), tileOffsetScale, atlasUV, receiverDepth, atlasSize.x, atlasSize.y);
    return (ShadowType)lerp(1.0f, shadow, shadowSampling.shadowFade);
}

#if defined(COLORED_SHADOW)
ShadowType SampleDirectionalCascade(float3 positionRWS, float3 N, float clampedSlope, uint cascadeIdx,
    ByteAddressBuffer directionalShadowViewsBuf, Texture2D<float> shadowAtlasTex, SamplerComparisonState samp,
    TEXTURE2D transAtlasTexId, TEXTURE2D transDepthAtlasTexId, uint coloredShadowCascadeCount, float coloredShadowAtlasTexelSize)
#else
ShadowType SampleDirectionalCascade(float3 positionRWS, float3 N, float clampedSlope, uint cascadeIdx,
    ByteAddressBuffer directionalShadowViewsBuf, Texture2D<float> shadowAtlasTex, SamplerComparisonState samp)
#endif
{
    uint sampOffset = sizeof(GPUShadowViewData) * cascadeIdx + sizeof(GPUShadowCullingData);
    GPUShadowSamplingData shadowSampling = directionalShadowViewsBuf.Load<GPUShadowSamplingData>(sampOffset);

    float3 biasedPosRWS = positionRWS + N * shadowSampling.normalBias;
    float4 clipPos = mul(shadowSampling.shadowViewProj, float4(biasedPosRWS, 1.0f));
    float2 uv = clipPos.xy * float2(0.5f, -0.5f) + 0.5f;
    if (any(uv < 0.0f) || any(uv > 1.0f))
    {
        return (ShadowType)1.0f;
    }

    float4 tileOffsetScale = shadowSampling.tileOffsetScale;
    float2 atlasSize = shadowSampling.size.xy;
    float receiverDepth = clipPos.z + (1.0f / 65536.0f) + (shadowSampling.slopeBias * clampedSlope);

    float2 atlasUV = tileOffsetScale.xy + uv * tileOffsetScale.zw;
    float opaqueShadow = SampleShadow_PCF5x5(shadowAtlasTex, samp, tileOffsetScale, atlasUV, receiverDepth, atlasSize.x, atlasSize.y);
#if defined(COLORED_SHADOW)
    float3 result = float3(opaqueShadow, opaqueShadow, opaqueShadow);
    if (opaqueShadow > 0.0f && cascadeIdx < coloredShadowCascadeCount && IS_VALID_TEXTURE(transAtlasTexId) && IS_VALID_TEXTURE(transDepthAtlasTexId) && coloredShadowAtlasTexelSize > 0.0f)
    {
        // Depth-gate each half-res transmittance texel against unbiased receiver depth so transparent geometry behind or flush with an opaque edge cannot bleed forward.
        float4 transClipPos = mul(shadowSampling.shadowViewProj, float4(positionRWS, 1.0f));
        float2 transUv = transClipPos.xy * float2(0.5f, -0.5f) + 0.5f;
        if (all(transUv >= 0.0f) && all(transUv <= 1.0f))
        {
            float transAtlasRes = rcp(coloredShadowAtlasTexelSize);
            float2 transAtlasUV = tileOffsetScale.xy + transUv * tileOffsetScale.zw;
            float2 tileMinUV = tileOffsetScale.xy + 0.5f * coloredShadowAtlasTexelSize;
            float2 tileMaxUV = max(tileMinUV, tileOffsetScale.xy + tileOffsetScale.zw - 0.501f * coloredShadowAtlasTexelSize);
            float2 clampedAtlasUV = clamp(transAtlasUV, tileMinUV, tileMaxUV);
            float2 f = frac(clampedAtlasUV * transAtlasRes - 0.5f);

            Texture2D<float4> transAtlasTex = GET_TEXTURE2D(transAtlasTexId);
            Texture2D<float> transDepthTex = GET_TEXTURE2D(transDepthAtlasTexId);
            SamplerState pointSamp = GET_SAMPLER(POINT_CLAMP_SAMPLER);

            float depthThreshold = saturate(transClipPos.z) + (1.0f / 65536.0f) + abs(shadowSampling.slopeBias);
            float4 gateMask = select(transDepthTex.GatherRed(pointSamp, clampedAtlasUV) > depthThreshold, float4(1.0f, 1.0f, 1.0f, 1.0f), float4(0.0f, 0.0f, 0.0f, 0.0f));

            float4 extR4 = max(transAtlasTex.GatherRed(pointSamp, clampedAtlasUV), 0.0f) * gateMask;
            float4 extG4 = max(transAtlasTex.GatherGreen(pointSamp, clampedAtlasUV), 0.0f) * gateMask;
            float4 extB4 = max(transAtlasTex.GatherBlue(pointSamp, clampedAtlasUV), 0.0f) * gateMask;

            float3 tW = exp(-float3(extR4.w, extG4.w, extB4.w));
            float3 tZ = exp(-float3(extR4.z, extG4.z, extB4.z));
            float3 tX = exp(-float3(extR4.x, extG4.x, extB4.x));
            float3 tY = exp(-float3(extR4.y, extG4.y, extB4.y));

            float3 transTint = lerp(lerp(tW, tZ, f.x), lerp(tX, tY, f.x), f.y);
            result *= transTint;
        }
    }
    return result;
#else
    return opaqueShadow;
#endif
}

ShadowType GetPunctualShadowAttenuation(float3 positionRWS, float3 N, float3 L, float4 distance, uint lightType,
    uint lightIndex, BYTE_ADDRESS_BUFFER shadowIndicesBuffer, BYTE_ADDRESS_BUFFER shadowViewsBuffer, TEXTURE2D shadowAtlas)
{
    ShadowType shadow = (ShadowType)1.0f;
#if defined(_SHADOW_SHADOWMAP_LOW)
    int shadowIndex = -1;

    if (IS_VALID_BUFFER(shadowIndicesBuffer))
    {
        shadowIndex = LoadData<int>(shadowIndicesBuffer, lightIndex);
    }

    if (shadowIndex >= 0 && IS_VALID_TEXTURE(shadowAtlas) && IS_VALID_BUFFER(shadowViewsBuffer))
    {
        if (lightType == GPULIGHT_TYPE_POINT)
        {
            shadowIndex += GetCubeFaceID(-L);
        }

        float NdotL = saturate(dot(N, L));
        float slope = sqrt(saturate(1.0f - NdotL * NdotL)) / max(NdotL, 0.1f);
        float clampedSlope = min(slope, 2.0f);

        ByteAddressBuffer shadowViewsBuf = GET_BUFFER(shadowViewsBuffer);
        Texture2D<float> shadowAtlasTex = GET_TEXTURE2D(shadowAtlas);
        shadow = SamplePunctualShadowView(positionRWS, N, distance, clampedSlope, (uint)shadowIndex, shadowViewsBuf, shadowAtlasTex);
    }
#elif defined(_SHADOW_RAYTRACED)
#endif

    return shadow;
}

ShadowType GetPunctualShadowAttenuation(float3 positionRWS, float3 N, float3 L, float4 distance, GPUPunctualLight light,
    uint lightIndex, BYTE_ADDRESS_BUFFER shadowIndicesBuffer, BYTE_ADDRESS_BUFFER shadowViewsBuffer, TEXTURE2D shadowAtlas)
{
    return GetPunctualShadowAttenuation(positionRWS, N, L, distance, light.lightTypeAndShadowSize & 0xFu, lightIndex, shadowIndicesBuffer, shadowViewsBuffer, shadowAtlas);
}

float ShadowMoments_WarpDepth_PosOnlyBaseTwo(float depth, float exponent)
{
    depth = 2.0f * depth - 1.0f;
    return exp2(exponent * depth);
}

float ShadowMoments_ChebyshevsInequality(float2 moments, float depth, float minVariance, float lightLeakBias)
{
    float variance = max(moments.y - (moments.x * moments.x), minVariance);
    float mD = depth - moments.x;
    float p = variance / (variance + mD * mD);

    p = saturate((p - lightLeakBias) / max(1.0f - lightLeakBias, 1e-5f));
    return max(p, depth <= moments.x ? 1.0f : 0.0f);
}

float SampleShadow_EVSM_1tap(Texture2D<float2> evsmAtlasTex, SamplerState samp, float4 tileOffsetScale, float2 atlasUV, float receiverDepth, float evsmAtlasTexelSize, float4 evsmParams)
{
    // Reversed-Z: convert device depth to [0, 1] linear-order depth where 0 = near, 1 = far
    float depth = 1.0f - receiverDepth;

    float2 minUV = tileOffsetScale.xy + 0.5f * evsmAtlasTexelSize;
    float2 maxUV = max(minUV, tileOffsetScale.xy + tileOffsetScale.zw - 0.5f * evsmAtlasTexelSize);
    float2 clampedUV = clamp(atlasUV, minUV, maxUV);

    float2 moments = evsmAtlasTex.SampleLevel(samp, clampedUV, 0.0f);
    float warpedDepth = ShadowMoments_WarpDepth_PosOnlyBaseTwo(depth, evsmParams.x);

    float depthScale = evsmParams.x * warpedDepth;
    float minVariance = depthScale * depthScale * evsmParams.z;

    return ShadowMoments_ChebyshevsInequality(moments, warpedDepth, minVariance, evsmParams.y);
}

ShadowType GetAreaShadowAttenuation(float3 positionRWS, uint lightIndex, BYTE_ADDRESS_BUFFER shadowIndicesBuffer, BYTE_ADDRESS_BUFFER shadowViewsBuffer, TEXTURE2D evsmShadowAtlas)
{
    ShadowType shadow = (ShadowType)1.0f;
#if defined(_SHADOW_SHADOWMAP_LOW)
    int shadowIndex = -1;
    if (IS_VALID_BUFFER(shadowIndicesBuffer))
    {
        shadowIndex = LoadData<int>(shadowIndicesBuffer, lightIndex);
    }

    if (shadowIndex >= 0 && IS_VALID_TEXTURE(evsmShadowAtlas) && IS_VALID_BUFFER(shadowViewsBuffer))
    {
        uint sampOffset = sizeof(GPUShadowViewData) * (uint)shadowIndex + sizeof(GPUShadowCullingData);
        ByteAddressBuffer shadowViewsBuf = GET_BUFFER(shadowViewsBuffer);
        GPUShadowSamplingData shadowSampling = shadowViewsBuf.Load<GPUShadowSamplingData>(sampOffset);

        float4 clipPos = mul(shadowSampling.shadowViewProj, float4(positionRWS, 1.0f));
        if (clipPos.w <= 0.0001f)
        {
            return shadow;
        }

        float3 ndc = clipPos.xyz / clipPos.w;
        float2 uv = ndc.xy * float2(0.5f, -0.5f) + 0.5f;
        if (any(uv < 0.0f) || any(uv > 1.0f))
        {
            return shadow;
        }

        float4 tileOffsetScale = shadowSampling.tileOffsetScale;
        float2 atlasUV = tileOffsetScale.xy + saturate(uv) * tileOffsetScale.zw;
        float evsmAtlasTexelSize = shadowSampling.size.y * 2.0f;

        Texture2D<float2> evsmAtlasTex = GET_TEXTURE2D(evsmShadowAtlas);
        float evsmShadow = SampleShadow_EVSM_1tap(evsmAtlasTex, GET_SAMPLER(LINEAR_CLAMP_SAMPLER), tileOffsetScale, atlasUV, ndc.z, evsmAtlasTexelSize, shadowSampling.evsmParams);
        shadow = (ShadowType)lerp(1.0f, evsmShadow, shadowSampling.shadowFade);
    }
#elif defined(_SHADOW_RAYTRACED)
#endif

    return shadow;
}

#if defined(COLORED_SHADOW)
ShadowType GetDirectionalShadowAttenuation(float3 positionRWS, float3 N, float3 L,
    BYTE_ADDRESS_BUFFER directionalShadowViewsBuffer, TEXTURE2D directionalShadowAtlas,
    TEXTURE2D directionalTransmittanceAtlas, TEXTURE2D directionalTransmittanceDepthAtlas, uint coloredShadowCascadeCount, float coloredShadowAtlasTexelSize,
    uint cascadeCount, float4 cascadeSplits, float4 cascadeBlends, float maxShadowDistance, float shadowFadeRange)
#else
ShadowType GetDirectionalShadowAttenuation(float3 positionRWS, float3 N, float3 L,
    BYTE_ADDRESS_BUFFER directionalShadowViewsBuffer, TEXTURE2D directionalShadowAtlas,
    uint cascadeCount, float4 cascadeSplits, float4 cascadeBlends, float maxShadowDistance, float shadowFadeRange)
#endif
{
    ShadowType shadow = (ShadowType)1.0f;
#if defined(_SHADOW_SHADOWMAP_LOW)
    if (!IS_VALID_TEXTURE(directionalShadowAtlas) || !IS_VALID_BUFFER(directionalShadowViewsBuffer) || cascadeCount == 0u)
    {
        return shadow;
    }

    float zView = dot(positionRWS, g_ViewData.cameraDirection);
    if (zView > maxShadowDistance || zView < 0.0f)
    {
        return shadow;
    }

    uint cascadeIdx = 0u;
    [unroll]
    for (uint c = 0u; c < 4u; ++c)
    {
        if (c < cascadeCount && zView > cascadeSplits[c])
        {
            cascadeIdx = c + 1u;
        }
    }

    if (cascadeIdx >= cascadeCount)
    {
        return shadow;
    }

    ByteAddressBuffer dirViewsBuf = GET_BUFFER(directionalShadowViewsBuffer);
    Texture2D<float> shadowAtlasTex = GET_TEXTURE2D(directionalShadowAtlas);
    SamplerComparisonState samp = GET_SAMPLER(LINEAR_CLAMP_GE_SAMPLER);

    float NdotL = saturate(dot(N, L));
    float slope = sqrt(saturate(1.0f - NdotL * NdotL)) / max(NdotL, 0.1f);
    float clampedSlope = min(slope, 2.0f);

#if defined(COLORED_SHADOW)
    shadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, cascadeIdx, dirViewsBuf, shadowAtlasTex, samp, directionalTransmittanceAtlas, directionalTransmittanceDepthAtlas, coloredShadowCascadeCount, coloredShadowAtlasTexelSize);
#else
    shadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, cascadeIdx, dirViewsBuf, shadowAtlasTex, samp);
#endif

    if (cascadeIdx + 1u < cascadeCount)
    {
        float splitDist = cascadeSplits[cascadeIdx];
        float blendFactor = cascadeBlends[cascadeIdx];
        float blendRange = splitDist * blendFactor;
        float blendStart = splitDist - blendRange;

        if (zView > blendStart && blendRange > 0.001f)
        {
            float alpha = saturate((zView - blendStart) / blendRange);
            uint nextCascade = cascadeIdx + 1u;
#if defined(COLORED_SHADOW)
            ShadowType nextShadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, nextCascade, dirViewsBuf, shadowAtlasTex, samp, directionalTransmittanceAtlas, directionalTransmittanceDepthAtlas, coloredShadowCascadeCount, coloredShadowAtlasTexelSize);
#else
            ShadowType nextShadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, nextCascade, dirViewsBuf, shadowAtlasTex, samp);
#endif
            shadow = lerp(shadow, nextShadow, alpha);
        }
    }

    if (shadowFadeRange > 0.001f)
    {
        float fadeStart = maxShadowDistance - shadowFadeRange;
        if (zView > fadeStart)
        {
            float fadeAlpha = saturate((zView - fadeStart) / shadowFadeRange);
            shadow = lerp(shadow, (ShadowType)1.0f, fadeAlpha);
        }
    }
#elif defined(_SHADOW_RAYTRACED)
#endif

    return shadow;
}

#endif // GHOST_SHADOW_SAMPLING_HLSL
