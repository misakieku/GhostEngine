#ifndef GHOST_SHADOW_SAMPLING_HLSL
#define GHOST_SHADOW_SAMPLING_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Generated/GPULightData.hlsl"
#include "EngineResources/Shaders/Lighting/ScreenSpaceTracing.hlsl"
#include "EngineResources/Shaders/Utilities/Math.hlsl"
#include "EngineResources/Shaders/Utilities/Random.hlsl"

#if defined(COLORED_SHADOW)
typedef float3 ShadowType;
#else
typedef float ShadowType;
#endif

struct DirectionalPcssParams
{
    float4 params0; // x: tan(halfAngle), y: 1/tan(halfAngle), z: maxBlockerDistWorld, w: maxSamplingDistWorld
    float4 params1; // x: minFilterSizeTexels, y: 1/tan(minFilterHalfAngle), z: 1/tan(blockerSearchHalfAngle), w: 0.5 * clumpExponent
    uint blockerSampleCount;
    uint filterSampleCount;
    uint jitterFrameIndex;
    float2 pixelCoord;
};

#if defined(_SHADOW_SHADOWMAP_HIGH) || defined(_SHADOW_VIRTUALSHADOWMAP)
#define PCSS_DISK_SAMPLE_COUNT 64

static const float2 s_pcssFibonacciSpiralDir[PCSS_DISK_SAMPLE_COUNT] =
{
    float2(1.0f, 0.0f),
    float2(-0.737368878f, 0.675490294f),
    float2(0.087425725f, -0.996171041f),
    float2(0.608438861f, 0.793600751f),
    float2(-0.984713485f, -0.174181950f),
    float2(0.843755295f, -0.536728053f),
    float2(-0.259604305f, 0.965715074f),
    float2(-0.460907025f, -0.887448429f),
    float2(0.939321296f, 0.343038631f),
    float2(-0.924345556f, 0.381556408f),
    float2(0.423845995f, -0.905734273f),
    float2(0.299283864f, 0.954164120f),
    float2(-0.865211210f, -0.501407581f),
    float2(0.976675774f, -0.214719429f),
    float2(-0.575129429f, 0.818062430f),
    float2(-0.128510690f, -0.991708124f),
    float2(0.764648995f, 0.644446983f),
    float2(-0.999146054f, 0.041317826f),
    float2(0.708829414f, -0.705379941f),
    float2(-0.046191446f, 0.998932605f),
    float2(-0.640709145f, -0.767783688f),
    float2(0.991069413f, 0.133346988f),
    float2(-0.820858337f, 0.571131850f),
    float2(0.219481369f, -0.975616691f),
    float2(0.497180875f, 0.867646920f),
    float2(-0.952692777f, -0.303934980f),
    float2(0.907791134f, -0.419422529f),
    float2(-0.386061082f, 0.922473220f),
    float2(-0.338452279f, -0.940983557f),
    float2(0.885189437f, 0.465230760f),
    float2(-0.966970005f, 0.254890190f),
    float2(0.540837738f, -0.841126947f),
    float2(0.169376173f, 0.985551476f),
    float2(-0.790623175f, -0.612303026f),
    float2(0.996585674f, -0.082565086f),
    float2(-0.679079346f, 0.734064875f),
    float2(0.004878277f, -0.999988101f),
    float2(0.671885167f, 0.740655333f),
    float2(-0.995732701f, -0.092284283f),
    float2(0.796559442f, -0.604560217f),
    float2(-0.178983583f, 0.983852061f),
    float2(-0.532605594f, -0.846363563f),
    float2(0.964437162f, 0.264312242f),
    float2(-0.889686302f, 0.456572321f),
    float2(0.347616819f, -0.937636682f),
    float2(0.377042655f, 0.926195895f),
    float2(-0.903655857f, -0.428259375f),
    float2(0.955612756f, -0.294625626f),
    float2(-0.505622355f, 0.862754910f),
    float2(-0.209952379f, -0.977711613f),
    float2(0.815247055f, 0.579113321f),
    float2(-0.992323234f, 0.123671334f),
    float2(0.648169484f, -0.761496106f),
    float2(0.036443223f, 0.999335725f),
    float2(-0.701913682f, -0.712262019f),
    float2(0.998695385f, 0.051063966f),
    float2(-0.770900109f, 0.636956060f),
    float2(0.138180112f, -0.990407117f),
    float2(0.567120680f, 0.823634709f),
    float2(-0.974534392f, -0.224238086f),
    float2(0.870061982f, -0.492942337f),
    float2(-0.308578863f, 0.951198762f),
    float2(-0.414989082f, -0.909826391f),
    float2(0.920578930f, 0.390556569f)
};

float2 ComputePcssSpiralSampleClumped(uint sampleIndex, float sampleCountInv, float clumpExponent, out float sampleDistNorm)
{
    sampleDistNorm = pow(max((float)sampleIndex * sampleCountInv, 0.0f), clumpExponent);
    return s_pcssFibonacciSpiralDir[sampleIndex] * sampleDistNorm;
}

float2 ComputePcssSpiralSampleUniform(uint sampleIndex, float sampleCountInv, float sampleBias, out float sampleDistNorm)
{
    sampleDistNorm = sqrt((float)sampleIndex * sampleCountInv + sampleBias);
    return s_pcssFibonacciSpiralDir[sampleIndex] * sampleDistNorm;
}
#endif

#if defined(_SHADOW_SHADOWMAP_HIGH)
bool BlockerSearch_Directional(inout float averageBlocker, float filterSize, float3 posTCAtlas, float2 tileOffset, float2 tileScale, float2 minCoord, float2 maxCoord,
    float2 sampleJitter, Texture2D<float> shadowMap, SamplerState pointSampler, uint sampleCount, float radial2DepthScale, float minFilterRadius, float minFilterRadial2DepthScale, float blockerClumpSampleExponent)
{
    float sampleCountInv = rcp((float)sampleCount);
    averageBlocker = 0.0f;
    float sum = 0.0f;
    float totalSamples = 0.0f;

    for (uint i = 0u; i < sampleCount && i < PCSS_DISK_SAMPLE_COUNT; ++i)
    {
        float sampleDistNorm;
        float2 offset = ComputePcssSpiralSampleClumped(i, sampleCountInv, blockerClumpSampleExponent, sampleDistNorm);
        offset = float2(offset.x * sampleJitter.y + offset.y * sampleJitter.x, offset.x * -sampleJitter.x + offset.y * sampleJitter.y);
        offset *= filterSize * tileScale;

        float2 sampleCoord = posTCAtlas.xy + offset;
        float radialOffset = filterSize * sampleDistNorm;
        // Widen the cone up to the minimum filter radius to suppress self-shadowing on quantized depths.
        float zOffset = radialOffset * (radialOffset < minFilterRadius ? minFilterRadial2DepthScale : radial2DepthScale);
        float coordZ = posTCAtlas.z + zOffset;

        if (!(any(sampleCoord < minCoord) || any(sampleCoord > maxCoord)))
        {
            float blocker = shadowMap.SampleLevel(pointSampler, sampleCoord, 0.0f);
            if (blocker > coordZ)
            {
                sum += blocker;
                totalSamples += 1.0f;
            }
        }
    }

    if (totalSamples > 0.0f)
    {
        averageBlocker = sum / totalSamples;
        return true;
    }

    return false;
}

float PCSS_Directional(float3 posTCAtlas, float filterSize, float2 tileScale, float2 minCoord, float2 maxCoord, float2 sampleJitter,
    Texture2D<float> shadowMap, SamplerComparisonState compSampler, uint sampleCount, float radial2DepthScale, float maxPCSSOffset, float samplingFilterSize)
{
    float sampleCountInv = rcp((float)sampleCount);
    float sampleCountBias = 0.5f * sampleCountInv;
    float sum = 0.0f;
    float totalSamples = 0.0f;

    for (uint i = 0u; i < sampleCount && i < PCSS_DISK_SAMPLE_COUNT; ++i)
    {
        float sampleDistNorm;
        float2 offset = ComputePcssSpiralSampleUniform(i, sampleCountInv, sampleCountBias, sampleDistNorm);
        offset = float2(offset.x * sampleJitter.y + offset.y * sampleJitter.x, offset.x * -sampleJitter.x + offset.y * sampleJitter.y);
        offset *= samplingFilterSize * tileScale;

        float2 sampleCoord = posTCAtlas.xy + offset;
        float zOffset = filterSize * sampleDistNorm * radial2DepthScale;
        float coordZ = posTCAtlas.z + min(zOffset, maxPCSSOffset);

        if (!(any(sampleCoord < minCoord) || any(sampleCoord > maxCoord)))
        {
            sum += shadowMap.SampleCmpLevelZero(compSampler, sampleCoord, coordZ);
            totalSamples += 1.0f;
        }
    }

    return totalSamples > 0.0f ? (sum / totalSamples) : 1.0f;
}

float SampleShadow_PCSS_Directional(Texture2D<float> shadowAtlas, SamplerComparisonState compSampler, SamplerState pointSampler,
    float4 tileOffsetScale, float4 shadowSize, float4 shadowProjection, float2 atlasUV, float receiverDepth, DirectionalPcssParams pcssParams)
{
    float projZ = max(abs(shadowProjection.z), 1e-6f);
    // Multiply by 0.5 because shadowProjection.x maps world X to NDC [-1, 1] while tile offsets use UV [0, 1].
    float shadowMapDepth2RadialScale = max(0.5f * abs(shadowProjection.x) / projZ, 1e-6f);
    float depth2RadialScale = pcssParams.params0.x * shadowMapDepth2RadialScale;
    float maxSampleZDistance = pcssParams.params0.z * projZ;
    float maxPCSSOffset = pcssParams.params0.w * projZ;
    float minFilterRadius = shadowSize.w * pcssParams.params1.x;
    float minFilterRadial2DepthScale = pcssParams.params1.y / shadowMapDepth2RadialScale;
    float blockerRadial2DepthScale = pcssParams.params1.z / shadowMapDepth2RadialScale;
    float blockerClumpSampleExponent = pcssParams.params1.w;

    float sampleJitterAngle = InterleavedGradientNoise(pcssParams.pixelCoord, (int)pcssParams.jitterFrameIndex) * TWO_PI;
    float2 sampleJitter = float2(sin(sampleJitterAngle), cos(sampleJitterAngle));

    float2 halfTexel = 0.5f * shadowSize.y;
    float2 minCoord = tileOffsetScale.xy + halfTexel;
    float2 maxCoord = tileOffsetScale.xy + tileOffsetScale.zw - halfTexel;

    float3 posTCAtlas = float3(atlasUV, receiverDepth);
    float blockSearchFilterSize = max(min(1.0f - posTCAtlas.z, maxSampleZDistance) * depth2RadialScale, minFilterRadius);
    float blockerDepth = 0.0f;
    bool blockerFound = BlockerSearch_Directional(blockerDepth, blockSearchFilterSize, posTCAtlas, tileOffsetScale.xy, tileOffsetScale.zw, minCoord, maxCoord,
        sampleJitter, shadowAtlas, pointSampler, pcssParams.blockerSampleCount, blockerRadial2DepthScale, minFilterRadius, minFilterRadial2DepthScale, blockerClumpSampleExponent);

    // Extend the sampling cone only up to 90% of the blocker distance so samples do not miss the blocker.
    float blockerDistance = min(abs(blockerDepth - posTCAtlas.z) * 0.9f, maxSampleZDistance);
    float filterSize = blockerDistance * depth2RadialScale;
    float samplingFilterSize = max(filterSize, minFilterRadius);

    // Cap the cone offset at 25% of the blocker distance to avoid light leaking across jagged depths.
    maxPCSSOffset = min(maxPCSSOffset, blockerDistance * 0.25f);

    return blockerFound
        ? PCSS_Directional(posTCAtlas, filterSize, tileOffsetScale.zw, minCoord, maxCoord, sampleJitter, shadowAtlas, compSampler, pcssParams.filterSampleCount, minFilterRadial2DepthScale, maxPCSSOffset, samplingFilterSize)
        : 1.0f;
}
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

    float2 bilinearFetchOrigin = centerOfFetchesInTexelSpace * texelSize;
    float2 minFetchUV = tileOffsetScale.xy + 0.5f * texelSize;
    float2 maxFetchUV = tileOffsetScale.xy + tileOffsetScale.zw - 0.5f * texelSize;

    float3 fetchesWeightsV, fetchesOffsetsV;
    SampleShadow_GetPCF5x5TapParams(offsetFromTentCenterToCenterOfFetches.y, texelSize, fetchesWeightsV, fetchesOffsetsV);

    float shadow = 0.0f;
    [unroll]
    for (uint y = 0u; y < 3u; ++y)
    {
        float vCoord = clamp(bilinearFetchOrigin.y + fetchesOffsetsV[y], minFetchUV.y, maxFetchUV.y);
        float wV = fetchesWeightsV[y];

        // Recompute U tap parameters per row to avoid holding all 12 U/V weights and offsets live across every fetch.
        float3 fetchesWeightsU, fetchesOffsetsU;
        SampleShadow_GetPCF5x5TapParams(offsetFromTentCenterToCenterOfFetches.x, texelSize, fetchesWeightsU, fetchesOffsetsU);

        [unroll]
        for (uint x = 0u; x < 3u; ++x)
        {
            float uCoord = clamp(bilinearFetchOrigin.x + fetchesOffsetsU[x], minFetchUV.x, maxFetchUV.x);
            shadow += shadowAtlas.SampleCmpLevelZero(samp, float2(uCoord, vCoord), receiverDepth) * (fetchesWeightsU[x] * wV);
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
    TEXTURE2D transAtlasTexId, TEXTURE2D transDepthAtlasTexId, uint coloredShadowCascadeCount, float coloredShadowAtlasTexelSize, DirectionalPcssParams pcssParams)
#else
ShadowType SampleDirectionalCascade(float3 positionRWS, float3 N, float clampedSlope, uint cascadeIdx,
    ByteAddressBuffer directionalShadowViewsBuf, Texture2D<float> shadowAtlasTex, SamplerComparisonState samp, DirectionalPcssParams pcssParams)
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
#if defined(_SHADOW_SHADOWMAP_HIGH)
    float opaqueShadow = SampleShadow_PCSS_Directional(shadowAtlasTex, samp, GET_SAMPLER(POINT_CLAMP_SAMPLER),
        tileOffsetScale, shadowSampling.size, shadowSampling.shadowProjection, atlasUV, receiverDepth, pcssParams);
#else
    float opaqueShadow = SampleShadow_PCF5x5(shadowAtlasTex, samp, tileOffsetScale, atlasUV, receiverDepth, atlasSize.x, atlasSize.y);
#endif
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
#if defined(_SHADOW_SHADOWMAP_LOW) || defined(_SHADOW_SHADOWMAP_HIGH) || defined(_SHADOW_VIRTUALSHADOWMAP)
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
#if defined(_SHADOW_SHADOWMAP_LOW) || defined(_SHADOW_SHADOWMAP_HIGH) || defined(_SHADOW_VIRTUALSHADOWMAP)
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
    uint cascadeCount, float4 cascadeSplits, float4 cascadeBlends, float maxShadowDistance, float shadowFadeRange, DirectionalPcssParams pcssParams)
#else
ShadowType GetDirectionalShadowAttenuation(float3 positionRWS, float3 N, float3 L,
    BYTE_ADDRESS_BUFFER directionalShadowViewsBuffer, TEXTURE2D directionalShadowAtlas,
    uint cascadeCount, float4 cascadeSplits, float4 cascadeBlends, float maxShadowDistance, float shadowFadeRange, DirectionalPcssParams pcssParams)
#endif
{
    ShadowType shadow = (ShadowType)1.0f;
#if defined(_SHADOW_SHADOWMAP_LOW) || defined(_SHADOW_SHADOWMAP_HIGH)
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
    shadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, cascadeIdx, dirViewsBuf, shadowAtlasTex, samp, directionalTransmittanceAtlas, directionalTransmittanceDepthAtlas, coloredShadowCascadeCount, coloredShadowAtlasTexelSize, pcssParams);
#else
    shadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, cascadeIdx, dirViewsBuf, shadowAtlasTex, samp, pcssParams);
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
            ShadowType nextShadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, nextCascade, dirViewsBuf, shadowAtlasTex, samp, directionalTransmittanceAtlas, directionalTransmittanceDepthAtlas, coloredShadowCascadeCount, coloredShadowAtlasTexelSize, pcssParams);
#else
            ShadowType nextShadow = SampleDirectionalCascade(positionRWS, N, clampedSlope, nextCascade, dirViewsBuf, shadowAtlasTex, samp, pcssParams);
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
#elif defined(_SHADOW_VIRTUALSHADOWMAP)
#endif

    return shadow;
}

#endif // GHOST_SHADOW_SAMPLING_HLSL
