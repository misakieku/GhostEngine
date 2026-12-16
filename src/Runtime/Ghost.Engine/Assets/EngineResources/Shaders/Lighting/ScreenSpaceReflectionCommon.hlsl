#ifndef GHOST_SCREENSPACE_REFLECTION_COMMON_HLSL
#define GHOST_SCREENSPACE_REFLECTION_COMMON_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Utilities/Math.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/GBufferPacking.hlsl"

// Heitz 2018 GGX VNDF importance sampling (returns world-space microfacet half-vector H).
float3 SampleGGXVisibleNormalWS(float2 u, float3 V, float3 N, float alpha)
{
    float3 T, B;
    BuildOrthonormalBasis(N, T, B);

    // Transform V to local Z-up tangent space
    float3 Vh = normalize(float3(alpha * dot(V, T), alpha * dot(V, B), max(dot(V, N), 1e-4f)));

    // Orthonormal basis around Vh
    float lensq = Vh.x * Vh.x + Vh.y * Vh.y;
    float3 T1 = (lensq > 1e-7f) ? (float3(-Vh.y, Vh.x, 0.0f) * rsqrt(lensq)) : float3(1.0f, 0.0f, 0.0f);
    float3 T2 = cross(Vh, T1);

    // Sample point with polar coordinates (r, phi)
    float r = sqrt(saturate(u.x));
    float phi = TWO_PI * u.y;
    float s, c;
    sincos(phi, s, c);
    float t1 = r * c;
    float t2 = r * s;
    float k = 0.5f * (1.0f + Vh.z);
    t2 = (1.0f - k) * sqrt(max(0.0f, 1.0f - t1 * t1)) + k * t2;

    float3 Nh = t1 * T1 + t2 * T2 + sqrt(max(0.0f, 1.0f - t1 * t1 - t2 * t2)) * Vh;
    float3 localH = normalize(float3(alpha * Nh.x, alpha * Nh.y, max(0.0f, Nh.z)));

    return normalize(T * localH.x + B * localH.y + N * localH.z);
}

// Smith GGX Lambda helper for SSR VNDF weight.
float SsrLambdaGGX(float NdotX, float alpha)
{
    float cosTheta = max(NdotX, 1e-4f);
    float a2 = alpha * alpha;
    float tan2 = (1.0f - cosTheta * cosTheta) / (cosTheta * cosTheta);
    return 0.5f * (-1.0f + sqrt(1.0f + a2 * tan2));
}

// Energy-conserving weight = G2 / G1 = (1 + Lambda_V) / (1 + Lambda_V + Lambda_L) for VNDF sampling (HDRP convention).
float GetSsrVndfSampleWeight(float NdotV, float NdotL, float alpha)
{
    float lambdaVPlusOne = SsrLambdaGGX(NdotV, alpha) + 1.0f;
    float lambdaL = SsrLambdaGGX(NdotL, alpha);
    return saturate(lambdaVPlusOne / max(lambdaVPlusOne + lambdaL, 1e-5f));
}

float SsrLuminance(float3 rgb)
{
    return dot(rgb, float3(0.2126f, 0.7152f, 0.0722f));
}

float3 SsrTonemapKaris(float3 c)
{
    return c * rcp(1.0f + SsrLuminance(max(c, 0.0f)));
}

float3 SsrUntonemapKaris(float3 c)
{
    return c * rcp(max(1.0f - SsrLuminance(max(c, 0.0f)), 1e-4f));
}

#endif // GHOST_SCREENSPACE_REFLECTION_COMMON_HLSL
