#ifndef GHOST_VOLUMETRIC_FOG_COMMON_HLSL
#define GHOST_VOLUMETRIC_FOG_COMMON_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Lighting/SphericalHarmonics.hlsl"
#include "EngineResources/Shaders/PostProcess/ExposureCommon.hlsl"

#define VOLUMETRIC_FOG_PI 3.14159265359f

float FogLogDistributionParam(float distribution)
{
    return clamp(0.5f / max(distribution, 0.25f), 0.01f, 2.0f);
}

float FogSliceToViewZ(float sliceNorm, float nearClip, float farClip, float distribution)
{
    float safeNear = max(nearClip, 1e-4f);
    float safeFar = max(farClip, safeNear + 1e-2f);
    float c = FogLogDistributionParam(distribution);
    float rangeTerm = c * (safeFar - safeNear) + 1.0f;
    return (exp2(saturate(sliceNorm) * log2(rangeTerm)) - 1.0f) / c + safeNear;
}

float ViewZToFogSlice(float viewZ, float nearClip, float farClip, float distribution)
{
    float safeNear = max(nearClip, 1e-4f);
    float safeFar = max(farClip, safeNear + 1e-2f);
    float c = FogLogDistributionParam(distribution);
    float clampedZ = clamp(viewZ, safeNear, safeFar);
    float rangeLog = max(log2(c * (safeFar - safeNear) + 1.0f), 1e-5f);
    return saturate(log2(c * (clampedZ - safeNear) + 1.0f) / rangeLog);
}

float HenyeyGreensteinPhase(float cosTheta, float g)
{
    float clampedG = clamp(g, -0.95f, 0.95f);
    float g2 = clampedG * clampedG;
    float denom = max(1.0f + g2 - 2.0f * clampedG * cosTheta, 1e-4f);
    return (1.0f - g2) / (4.0f * VOLUMETRIC_FOG_PI * denom * sqrt(denom));
}

float MultiOctaveHenyeyGreensteinPhase(float cosTheta, float g)
{
    float p0 = HenyeyGreensteinPhase(cosTheta, g);
    float p1 = HenyeyGreensteinPhase(cosTheta, g * 0.5f);
    float p2 = HenyeyGreensteinPhase(cosTheta, g * 0.25f);
    return (p0 + 0.5f * p1 + 0.25f * p2) / 1.75f;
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

float FogOneMinusExpOverX(float x)
{
    return (abs(x) < 1e-4f) ? (1.0f - 0.5f * x + (1.0f / 6.0f) * x * x) : ((1.0f - exp(-x)) / x);
}

float ComputeHeightFogSegmentOpticalDepth(float3 startPosWS, float3 endPosWS, float extinction, float heightFalloff, float baseHeight)
{
    if (extinction <= 1e-6f)
    {
        return 0.0f;
    }

    float falloff = max(heightFalloff, 0.0f);
    float segLen = length(endPosWS - startPosWS);
    if (segLen <= 1e-5f)
    {
        return 0.0f;
    }

    if (falloff <= 1e-6f)
    {
        return extinction * segLen;
    }

    float yMin = min(startPosWS.y, endPosWS.y);
    float yMax = max(startPosWS.y, endPosWS.y);
    float dy = yMax - yMin;

    float hMin = max(yMin - baseHeight, 0.0f);
    float hMax = max(yMax - baseHeight, 0.0f);

    if (dy <= 1e-5f)
    {
        float yMid = 0.5f * (yMin + yMax);
        return extinction * exp(-falloff * max(yMid - baseHeight, 0.0f)) * segLen;
    }

    float aboveSpan = hMax - hMin;
    float fracAbove = saturate(aboveSpan / dy);
    float belowLen = segLen * (1.0f - fracAbove);
    float aboveLen = segLen * fracAbove;

    float tauBelow = extinction * belowLen;
    float startDensity = extinction * exp(-falloff * hMin);
    float tauAbove = startDensity * aboveLen * FogOneMinusExpOverX(falloff * aboveSpan);
    return tauBelow + tauAbove;
}

float3 SampleAnalyticalFogSkyColor(float3 dirWS, float fragDist, TEXTURECUBE skyboxTextureSrv, uint skyboxMipCount, float4 skyboxTintAndIntensity, float2 skyboxRotationSinCos, BYTE_ADDRESS_BUFFER persistentViewStateBufferSrv, uint viewId)
{
    float3 skyColor = float3(0.0f, 0.0f, 0.0f);
    if (IS_VALID_TEXTURE(skyboxTextureSrv) && skyboxMipCount > 0u)
    {
        float maxMip = max(0.0f, float(skyboxMipCount) - 1.0f);
        float mipLevel = (1.0f - 0.5f * saturate(fragDist / 1000.0f)) * maxMip;
        float3 rotatedDir = RotateDirectionY(dirWS, skyboxRotationSinCos);
        skyColor = SampleTextureCubeLevel<float4>(skyboxTextureSrv, TRILINEAR_CLAMP_SAMPLER, rotatedDir, mipLevel).rgb;
        skyColor *= skyboxTintAndIntensity.rgb * skyboxTintAndIntensity.w;
    }
    else if (IS_VALID_BUFFER(persistentViewStateBufferSrv))
    {
        PackedSH9 sh = LoadViewSH9(persistentViewStateBufferSrv, viewId);
        skyColor = EvaluateSH9Irradiance(sh, dirWS);
    }

    float preExposure = GetViewPreExposure(persistentViewStateBufferSrv, viewId);
    return max(skyColor * preExposure, 0.0f);
}

float4 AppendAnalyticalHeightFogFallback(float4 voxelFog, float3 cameraPosWS, float3 dirWS, float volFogEndDist, float fragDist, float extinction, float heightFalloff, float baseHeight, float3 albedo, TEXTURECUBE skyboxTextureSrv, uint skyboxMipCount, float4 skyboxTintAndIntensity, float2 skyboxRotationSinCos, BYTE_ADDRESS_BUFFER persistentViewStateBufferSrv, uint viewId)
{
    if (fragDist <= volFogEndDist || extinction <= 1e-6f)
    {
        return voxelFog;
    }

    float3 startPosWS = cameraPosWS + dirWS * volFogEndDist;
    float3 endPosWS = cameraPosWS + dirWS * fragDist;
    float odFallback = ComputeHeightFogSegmentOpticalDepth(startPosWS, endPosWS, extinction, heightFalloff, baseHeight);
    float trFallback = exp(-odFallback);

    float3 skyColor = SampleAnalyticalFogSkyColor(dirWS, fragDist, skyboxTextureSrv, skyboxMipCount, skyboxTintAndIntensity, skyboxRotationSinCos, persistentViewStateBufferSrv, viewId);
    float trCamera = voxelFog.a;
    voxelFog.rgb += trCamera * skyColor * max(albedo, 0.0f) * (1.0f - trFallback);
    voxelFog.a = trCamera * trFallback;
    return voxelFog;
}

float ComputeHeightFogSegmentTransmittance(float3 startPosWS, float3 endPosWS)
{
    float4 params = g_ViewData.heightFogParams;
    if (params.x <= 1e-6f)
    {
        return 1.0f;
    }

    float od = ComputeHeightFogSegmentOpticalDepth(startPosWS, endPosWS, params.x, params.y, params.z);
    return exp(-od);
}

float ComputeHeightFogDirectionalTransmittance(float3 posWS, float3 lightDirToLight)
{
    float4 params = g_ViewData.heightFogParams;
    if (params.x <= 1e-6f)
    {
        return 1.0f;
    }

    float falloff = max(params.y, 0.0f);
    if (falloff <= 1e-4f)
    {
        return exp(-params.x * max(params.w, 1.0f));
    }

    float cosZenith = max(lightDirToLight.y, 0.001f);
    float homDist = max(params.z - posWS.y, 0.0f) / cosZenith;
    float expTerm = exp(-falloff * max(posWS.y - params.z, 0.0f)) / (falloff * cosZenith);
    float od = params.x * (homDist + expTerm);
    return exp(-od);
}

#endif // GHOST_VOLUMETRIC_FOG_COMMON_HLSL
