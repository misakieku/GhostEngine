#ifndef GHOST_AREA_LIGHTING_HLSL
#define GHOST_AREA_LIGHTING_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Utilities/Math.hlsl"

#define LTC_LUT_SIZE 64
#define LTC_MODEL_GGX 0u
#define LTC_MODEL_DISNEY_DIFFUSE 1u

float3x3 GetLtcIdentityMatrix()
{
    return float3x3(
        1.0f, 0.0f, 0.0f,
        0.0f, 1.0f, 0.0f,
        0.0f, 0.0f, 1.0f);
}

float3x3 SampleLtcMatrix(float perceptualRoughness, float clampedNdotV, uint bsdfIndex, TEXTURE2D_ARRAY ltcTexId)
{
    if (!IS_VALID_TEXTURE(ltcTexId))
    {
        return GetLtcIdentityMatrix();
    }

    float2 uv = float2(perceptualRoughness, sqrt(saturate(1.0f - clampedNdotV))) * (float(LTC_LUT_SIZE - 1) / float(LTC_LUT_SIZE)) + (0.5f / float(LTC_LUT_SIZE));
    float4 t = SampleTextureArrayLevel<float4>(ltcTexId, LINEAR_CLAMP_SAMPLER, float3(uv, float(bsdfIndex)), 0.0f);

    return float3x3(
        t.x,  0.0f, t.y,
        0.0f, t.z,  0.0f,
        t.w,  0.0f, 1.0f);
}

float3x3 GetOrthoBasisViewNormal(float3 V, float3 N, float unclampedNdotV)
{
    float3x3 orthoBasisViewNormal;
    if (abs(1.0f - unclampedNdotV) <= FLT_EPSILON)
    {
        float3 upRef = abs(N.z) < 0.999f ? float3(0.0f, 0.0f, 1.0f) : float3(1.0f, 0.0f, 0.0f);
        float3 b0 = normalize(cross(upRef, N));
        float3 b1 = cross(N, b0);
        orthoBasisViewNormal = float3x3(b0, b1, N);
    }
    else
    {
        float3 b0 = normalize(V - N * unclampedNdotV);
        float3 b1 = cross(N, b0);
        orthoBasisViewNormal = float3x3(b0, b1, N);
    }
    return orthoBasisViewNormal;
}

float SmoothDistanceWindowing(float distSq, float invRangeSq)
{
    float factor = distSq * invRangeSq;
    float smoothFactor = saturate(1.0f - factor * factor);
    return smoothFactor * smoothFactor;
}

// Smoothly limits area/tube light influence to the swept pillow around the emitter.
// Convention: surface point is at origin (center = lightPosRWS - surfacePosRWS).
float PillowWindowing(float3 center, float3 xAxis, float3 yAxis, float halfLength, float halfHeight, float invRangeSq)
{
    float x = dot(center, xAxis);
    float dx = max(0.0f, abs(x) - halfLength);
    float y = dot(center, yAxis);
    float dy = max(0.0f, abs(y) - halfHeight);
    float r2 = dot(center, center);
    float z2 = max(0.0f, r2 - x * x - y * y);
    float d2 = z2 + dx * dx + dy * dy;

    return SmoothDistanceWindowing(d2, invRangeSq);
}

float3 ComputeEdgeFactor(float3 V1, float3 V2)
{
    float V1oV2 = dot(V1, V2);
    float3 V1xV2 = cross(V1, V2);
    float sqLen = saturate(1.0f - V1oV2 * V1oV2);
    float rcpLen = rsqrt(max(FLT_EPSILON, sqLen));

    float x = abs(V1oV2);
    float y = HALF_PI + x * (-0.99991f + x * (0.783393f + x * (-0.649178f + x * (0.510589f + x * (-0.326137f + x * (0.137528f + x * -0.0270813f))))));

    if (V1oV2 < 0.0f)
    {
        y = rcpLen * PI - y;
    }

    return V1xV2 * y;
}

float3 PolygonFormFactor(float4x3 L, float3 L4, uint n)
{
    L[0] = normalize(L[0]);
    L[1] = normalize(L[1]);
    L[2] = normalize(L[2]);

    switch (n)
    {
        case 3u:
            L[3] = L[0];
            break;
        case 4u:
            L[3] = normalize(L[3]);
            L4 = L[0];
            break;
        case 5u:
            L[3] = normalize(L[3]);
            L4 = normalize(L4);
            break;
    }

    float3 F = ComputeEdgeFactor(L[0], L[1]);
    F += ComputeEdgeFactor(L[1], L[2]);
    F += ComputeEdgeFactor(L[2], L[3]);
    if (n >= 4u)
    {
        F += ComputeEdgeFactor(L[3], L4);
    }
    if (n == 5u)
    {
        F += ComputeEdgeFactor(L4, L[0]);
    }

    return INV_TWO_PI * F;
}

float PolygonIrradianceFromVectorFormFactor(float3 F)
{
    float l = length(F);
    return max(0.0f, (l * l + F.z) / (l + 1.0f));
}

float PolygonIrradiance(float4x3 L, out float3 F)
{
    F = PolygonFormFactor(L, float3(0.0f, 0.0f, 1.0f), 4u);
    return PolygonIrradianceFromVectorFormFactor(F);
}

float I_diffuse_line(float3 C, float3 A, float hl)
{
    // Solve C.z + h * A.z = 0 to clip against the z = 0 horizon plane.
    float h = -C.z * rcp(A.z);

    float h2 = (A.z >= 0.0f) ? max(hl, h) : min(hl, h);
    float h1 = (A.z >= 0.0f) ? max(-hl, h) : min(-hl, h);

    float as = dot(A, A);
    float ar = rsqrt(max(as, FLT_EPSILON));
    float a = as * ar;
    float3 T = A * ar;

    float tc = dot(T, C);
    float3 P0 = C - tc * T;
    float ns = dot(P0, P0);

    float nr = rsqrt(max(ns, FLT_EPSILON));
    float n = ns * nr;
    float Nz = P0.z * nr;

    float t2 = tc + h2 * a;
    float t1 = tc + h1 * a;
    float s2 = ns + t2 * t2;
    float s1 = ns + t1 * t1;
    float mr = rsqrt(max(s1 * s2, FLT_EPSILON));
    float r2 = s1 * (mr * mr);
    float r1 = s2 * (mr * mr);

    float i12 = (Nz * t2 - (T.z * n)) * r2 - (Nz * t1 - (T.z * n)) * r1;
    float dt = clamp((ns + t1 * t2) * mr, -1.0f, 1.0f);
    float i3 = acos(dt) * (Nz * nr);

    return INV_PI * max(0.0f, i12 + i3);
}

float ComputeLineWidthFactor(float3x3 invM, float3 ortho, float orthoSq)
{
    float a = invM[0][0];
    float b = invM[0][2];
    float c = invM[1][1];
    float d = invM[2][0];

    float det = c * (a - b * d);
    float3 X = float3(
        c * (ortho.x - d * ortho.z),
        ortho.y * (a - b * d),
        c * (-b * ortho.x + a * ortho.z));

    return abs(det) * rsqrt(max(dot(X, X) * orthoSq, FLT_EPSILON)) * orthoSq;
}

#endif // GHOST_AREA_LIGHTING_HLSL
