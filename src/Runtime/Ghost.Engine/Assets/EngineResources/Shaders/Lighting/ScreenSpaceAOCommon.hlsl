#ifndef GHOST_SCREENSPACE_AO_COMMON_HLSL
#define GHOST_SCREENSPACE_AO_COMMON_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Utilities/Math.hlsl"
#include "EngineResources/Shaders/Utilities/SpaceTransforms.hlsl"

// Exact discrete sum of cos((bit + 0.5) * PI / 32 - PI / 2) for bit in [0..31]
static const float GTAO_BITMASK_COS_NORM = 1.0f / 20.38001625f;

// Exact discrete sum of cos^2((bit + 0.5) * PI / 32 - PI / 2) for bit in [0..31]
static const float GTAO_BITMASK_BENT_NORM = 1.0f / 16.0f;

// Symmetric sector weights (cos, cos^2, cos*sin) for bits b=0..15 paired with 31-b
static const float3 kGtaoSectorWeights[16] =
{
    float3(0.04906767f, 0.00240764f, -0.04900857f),
    float3(0.14673047f, 0.02152983f, -0.14514234f),
    float3(0.24298018f, 0.05903937f, -0.23569837f),
    float3(0.33688985f, 0.11349477f, -0.31719664f),
    float3(0.42755509f, 0.18280336f, -0.38650523f),
    float3(0.51410274f, 0.26430163f, -0.44096063f),
    float3(0.59569930f, 0.35485766f, -0.47847017f),
    float3(0.67155895f, 0.45099143f, -0.49759236f),
    float3(0.74095113f, 0.54900857f, -0.49759236f),
    float3(0.80320753f, 0.64514234f, -0.47847017f),
    float3(0.85772861f, 0.73569837f, -0.44096063f),
    float3(0.90398929f, 0.81719664f, -0.38650523f),
    float3(0.94154407f, 0.88650523f, -0.31719664f),
    float3(0.97003125f, 0.94096063f, -0.23569837f),
    float3(0.98917651f, 0.97847017f, -0.14514234f),
    float3(0.99879546f, 0.99759236f, -0.04900857f)
};

// Reconstructs view-space position directly from linear view-space depth and UV, undoing TAA projection jitter.
float3 ReconstructViewPosFromLinearZ(float2 uv, float zView)
{
    float m00 = g_ViewData.projectionMatrix[0][0];
    float m11 = g_ViewData.projectionMatrix[1][1];
    float2 ndc = float2(uv.x * 2.0f - 1.0f, 1.0f - uv.y * 2.0f);
    ndc -= float2(g_ViewData.projectionMatrix[0][2], g_ViewData.projectionMatrix[1][2]);
    return float3((ndc.x / m00) * zView, (ndc.y / m11) * zView, zView);
}

// Reconstructs view-space position from screen UV and Reversed-Z device depth, undoing TAA projection jitter.
float3 ReconstructViewPosFromUV(float2 uv, float depth, out float zView)
{
    float n = g_ViewData.nearClip;
    float f = g_ViewData.farClip;
    zView = (n * f) / max((f - n) * depth + n, 1e-6f);
    return ReconstructViewPosFromLinearZ(uv, zView);
}

// Reconstructs view-space position from integer pixel coordinate and full render size.
float3 ReconstructViewPosFromPixel(uint2 pixelCoord, uint2 renderSize, float depth, out float zView)
{
    float2 uv = (float2(pixelCoord) + 0.5f) / float2(renderSize);
    return ReconstructViewPosFromUV(uv, depth, zView);
}

// Fast approximate acos returning [0, PI] for input in [-1, 1] (Jimenez 2016).
float FastAcos(float x)
{
    float absX = abs(x);
    float res = -0.156583f * absX + HALF_PI;
    res *= sqrt(saturate(1.0f - absX));
    return (x >= 0.0f) ? res : (PI - res);
}

// Fast approximate atan2(y, x) returning [-PI, PI] without hitting the SFU atan2 pipeline.
float FastAtan2(float y, float x)
{
    float lenSq = x * x + y * y;
    if (lenSq <= 1e-12f)
    {
        return 0.0f;
    }

    float angle = FastAcos(clamp(x * rsqrt(lenSq), -1.0f, 1.0f));
    return (y >= 0.0f) ? angle : -angle;
}

// Updates a 32-bit visibility bitmask covering [thetaN - PI/2, thetaN + PI/2] for one occluder sample.
uint UpdateVisibilityBitmask(uint bitmask, float3 deltaFrontVS, float3 viewDirVS, float3 tangentVS, float thetaN, float side, float radius, float thickness)
{
    float distSq = dot(deltaFrontVS, deltaFrontVS);
    float radiusSq = radius * radius;
    if (distSq <= 1e-6f || distSq >= radiusSq)
    {
        return bitmask;
    }

    float falloff = saturate(1.0f - distSq / radiusSq);
    float3 deltaBackVS = deltaFrontVS - viewDirVS * thickness;

    float frontProjV = dot(deltaFrontVS, viewDirVS);
    float frontProjT = dot(deltaFrontVS, tangentVS);
    float frontAngle = FastAtan2(frontProjT, frontProjV);

    float backProjV = dot(deltaBackVS, viewDirVS);
    float backAngle = FastAtan2(frontProjT, backProjV);

    float minAngle = min(frontAngle, backAngle);
    float maxAngle = max(frontAngle, backAngle);

    // Smoothly shrink sector toward the slice horizon as distance approaches radius
    float horizonLimit = thetaN + side * HALF_PI;
    minAngle = lerp(horizonLimit, minAngle, falloff);
    maxAngle = lerp(horizonLimit, maxAngle, falloff);

    float lo = min(minAngle, maxAngle);
    float hi = max(minAngle, maxAngle);

    float hemMin = thetaN - HALF_PI;
    float u0 = saturate((lo - hemMin) * INV_PI);
    float u1 = saturate((hi - hemMin) * INV_PI);
    if (u1 <= u0)
    {
        return bitmask;
    }

    uint b0 = min((uint)floor(u0 * 32.0f), 31u);
    uint b1 = min((uint)ceil(u1 * 32.0f), 32u);
    uint span = (b1 > b0) ? (b1 - b0) : 0u;
    if (span == 0u)
    {
        return bitmask;
    }

    uint sectorMask = (span >= 32u) ? 0xFFFFFFFFu : (((1u << span) - 1u) << b0);
    return bitmask | sectorMask;
}

// Integrates cosine-weighted visibility and slice-plane bent normal from a 32-bit occluder mask using compile-time symmetric weights.
void IntegrateVisibilityBitmask(uint occluderMask, float3 projNormalN, float3 sliceTangentN, out float sliceVisibility, out float3 sliceBentNormalVS)
{
    uint unoccluded = ~occluderMask;
    if (unoccluded == 0u)
    {
        sliceVisibility = 0.0f;
        sliceBentNormalVS = float3(0.0f, 0.0f, 0.0f);
        return;
    }

    if (unoccluded == 0xFFFFFFFFu)
    {
        sliceVisibility = 1.0f;
        sliceBentNormalVS = projNormalN;
        return;
    }

    float visSum = 0.0f;
    float weightN = 0.0f;
    float weightT = 0.0f;

    [unroll]
    for (uint b = 0u; b < 16u; ++b)
    {
        float wLo = ((unoccluded & (1u << b)) != 0u) ? 1.0f : 0.0f;
        float wHi = ((unoccluded & (1u << (31u - b))) != 0u) ? 1.0f : 0.0f;
        float wSum = wLo + wHi;
        float3 k = kGtaoSectorWeights[b];

        visSum += wSum * k.x;
        weightN += wSum * k.y;
        weightT += (wLo - wHi) * k.z;
    }

    sliceVisibility = saturate(visSum * GTAO_BITMASK_COS_NORM);
    sliceBentNormalVS = (projNormalN * weightN + sliceTangentN * weightT) * GTAO_BITMASK_BENT_NORM;
}

#endif // GHOST_SCREENSPACE_AO_COMMON_HLSL
