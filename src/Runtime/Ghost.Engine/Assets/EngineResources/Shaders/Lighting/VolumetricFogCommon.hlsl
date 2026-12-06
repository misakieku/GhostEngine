#ifndef GHOST_VOLUMETRIC_FOG_COMMON_HLSL
#define GHOST_VOLUMETRIC_FOG_COMMON_HLSL

#include "EngineResources/Shaders/Common.hlsl"

#define VOLUMETRIC_FOG_PI 3.14159265359f

float FogSliceToViewZ(float sliceNorm, float nearClip, float farClip, float distribution)
{
    float safeNear = max(nearClip, 1e-4f);
    float safeFar = max(farClip, safeNear + 1e-2f);
    float t = pow(saturate(sliceNorm), max(distribution, 0.1f));
    return safeNear * exp2(t * log2(safeFar / safeNear));
}

float ViewZToFogSlice(float viewZ, float nearClip, float farClip, float distribution)
{
    float safeNear = max(nearClip, 1e-4f);
    float safeFar = max(farClip, safeNear + 1e-2f);
    float clampedZ = clamp(viewZ, safeNear, safeFar);
    float logRatio = log2(clampedZ / safeNear) / max(log2(safeFar / safeNear), 1e-5f);
    return pow(saturate(logRatio), rcp(max(distribution, 0.1f)));
}

float HenyeyGreensteinPhase(float cosTheta, float g)
{
    float clampedG = clamp(g, -0.95f, 0.95f);
    float g2 = clampedG * clampedG;
    float denom = max(1.0f + g2 - 2.0f * clampedG * cosTheta, 1e-4f);
    return (1.0f - g2) / (4.0f * VOLUMETRIC_FOG_PI * denom * sqrt(denom));
}

float4 SampleVolumetricFog(TEXTURE3D integratedFogSrv, float2 screenUV, float viewZ, float nearClip, float farClip, float distribution, float2 uvScale, uint sliceCount)
{
    if (!IS_VALID_TEXTURE(integratedFogSrv) || sliceCount == 0u)
    {
        return float4(0.0f, 0.0f, 0.0f, 1.0f);
    }

    float sliceNorm = ViewZToFogSlice(viewZ, nearClip, farClip, distribution);
    float3 uvw = float3(screenUV * uvScale, sliceNorm);

    Texture3D<float4> fogTex = GET_TEXTURE3D(integratedFogSrv);
    SamplerState samp = GET_SAMPLER(LINEAR_CLAMP_SAMPLER);
    float4 fog = fogTex.SampleLevel(samp, uvw, 0.0f);

    float nearFade = saturate(sliceNorm * float(sliceCount) * 2.0f);
    return lerp(float4(0.0f, 0.0f, 0.0f, 1.0f), fog, nearFade);
}

float4 SampleVolumetricFogFar(TEXTURE3D integratedFogSrv, float2 screenUV, float2 uvScale)
{
    if (!IS_VALID_TEXTURE(integratedFogSrv))
    {
        return float4(0.0f, 0.0f, 0.0f, 1.0f);
    }

    Texture3D<float4> fogTex = GET_TEXTURE3D(integratedFogSrv);
    SamplerState samp = GET_SAMPLER(LINEAR_CLAMP_SAMPLER);
    return fogTex.SampleLevel(samp, float3(screenUV * uvScale, 1.0f), 0.0f);
}

#endif // GHOST_VOLUMETRIC_FOG_COMMON_HLSL
