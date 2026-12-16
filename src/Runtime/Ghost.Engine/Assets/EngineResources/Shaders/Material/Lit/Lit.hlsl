#ifndef GHOST_LIT_HLSL
#define GHOST_LIT_HLSL

#include "EngineResources/Shaders/MaterialPipeline/GBufferPacking.hlsl"
#include "EngineResources/Shaders/Lighting/LightEvaluation.hlsl"
#include "EngineResources/Shaders/Lighting/ScreenSpaceTracing.hlsl"
#include "EngineResources/Shaders/PostProcess/ExposureCommon.hlsl"

struct SurfaceData
{
    float3 albedo;
    float3 normalWS;
    float metallic;
    float roughness;
    float occlusion;
    float3 emissive;
};

struct ShadingContext
{
    uint renderingLayerMask;
    float3 positionRWS;
    float3 normalWS;
    float2 positionNDC;
    uint2 positionSS;
    uint2 tileCoord;
    float depth;
    float linearDepth;
};

struct DirectLighting
{
    float3 diffuse;
    float3 specular;
};

struct IndirectLighting
{
    float3 diffuse;
    float3 specularReflected;
    float3 specularTransmitted;
};

struct AggregateLighting
{
    DirectLighting direct;
    IndirectLighting indirect;
};

struct LightLoopOutput
{
    float3 diffuse;
    float3 specular;
};

void AccumulateDirectLighting(inout AggregateLighting total, DirectLighting direct)
{
    total.direct.diffuse += direct.diffuse;
    total.direct.specular += direct.specular;
}

void AccumulateIndirectLighting(inout AggregateLighting total, IndirectLighting indirect)
{
    total.indirect.diffuse += indirect.diffuse;
    total.indirect.specularReflected += indirect.specularReflected;
    total.indirect.specularTransmitted += indirect.specularTransmitted;
}

SurfaceData ExtractSurfaceData(GBufferOutputs gbuffer)
{
    SurfaceData surface = (SurfaceData)0;
    surface.albedo = gbuffer.GetBaseColor();
    surface.normalWS = gbuffer.GetNormal();
    surface.roughness = gbuffer.GetRoughness();
    surface.metallic = gbuffer.GetMetallic();
    surface.occlusion = gbuffer.GetOcclusion();
    surface.emissive = gbuffer.GetEmissive();
    return surface;
}

DirectLighting EvaluateAreaLTCBSDF(float3x3 orthoBasisViewNormal, float3x3 ltcTransformDiffuse, float3x3 ltcTransformSpecular, float3 diffuseColor, float3 specularFGD, GPUPunctualLight light, float3 unL, float3 lightColor, bool isRectLight, float halfLength, float halfHeight)
{
    DirectLighting lighting = (DirectLighting)0;

    float3 center = mul(orthoBasisViewNormal, unL);
    float3 right = mul(orthoBasisViewNormal, light.rightWS);
    float3 up = mul(orthoBasisViewNormal, light.upWS);

    float ltcDiff = EvaluateLTC_Area(isRectLight, center, right, up, halfLength, halfHeight, ltcTransformDiffuse);
    float ltcSpec = EvaluateLTC_Area(isRectLight, center, right, up, halfLength, halfHeight, ltcTransformSpecular);

    lighting.diffuse = diffuseColor * ltcDiff * lightColor;
    lighting.specular = specularFGD * ltcSpec * lightColor;
    return lighting;
}

// Samples packed (bentNormalWS.xyz, ao) from the screen-space AO texture; falls back to unoccluded surface normal when invalid.
float4 SampleScreenSpaceAO(TEXTURE2D ssaoTextureSrv, uint2 pixelCoord, float3 fallbackNormalWS)
{
    if (!IS_VALID_TEXTURE(ssaoTextureSrv))
    {
        return float4(fallbackNormalWS, 1.0f);
    }

    Texture2D<float4> ssaoTex = GET_TEXTURE2D(ssaoTextureSrv);
    float4 sampleVal = ssaoTex[pixelCoord];
    float3 bentNormalWS = (dot(sampleVal.xyz, sampleVal.xyz) > 1e-6f) ? normalize(sampleVal.xyz) : fallbackNormalWS;
    return float4(bentNormalWS, saturate(sampleVal.w));
}

// Jimenez 2016 multi-bounce ambient occlusion approximation using surface diffuse albedo.
float3 ComputeGTAOMultiBounce(float visibility, float3 albedo)
{
    float3 a = 2.0404f * albedo - 0.3324f;
    float3 b = -4.7951f * albedo + 0.6417f;
    float3 c = 2.7552f * albedo + 0.6903f;
    float v = saturate(visibility);
    return max(v, ((v * a + b) * v + c) * v);
}

// Lagarde / Frostbite specular occlusion from scalar ambient occlusion, NdotV, and roughness.
float GetSpecularOcclusionFromAmbientOcclusion(float NdotV, float ambientOcclusion, float roughness)
{
    return saturate(pow(saturate(NdotV) + ambientOcclusion, exp2(-16.0f * roughness - 1.0f)) - 1.0f + ambientOcclusion);
}

// Bent-normal cone-overlap specular occlusion combined with Lagarde AO fallback (Jimenez 2016 / UE5 style).
float GetSpecularOcclusionFromBentAO(float3 V, float3 bentNormalWS, float3 normalWS, float ambientOcclusion, float roughness)
{
    float NdotV = saturate(dot(normalWS, V));
    float lagardeSO = GetSpecularOcclusionFromAmbientOcclusion(NdotV, ambientOcclusion, roughness);

    float3 R = reflect(-V, normalWS);
    float coneCos = clamp(1.0f - ambientOcclusion, 0.0f, 1.0f);
    float halfConeAngle = acos(coneCos);
    float specConeAngle = max(roughness * roughness * HALF_PI, 0.05f);
    float distAngle = acos(clamp(dot(R, bentNormalWS), -1.0f, 1.0f));
    float coneOverlap = saturate(1.0f - (distAngle - halfConeAngle) / max(specConeAngle, 1e-4f));

    return max(lagardeSO, coneOverlap * saturate(ambientOcclusion * 2.0f));
}

// Modulates indirect diffuse and specular terms by evaluated diffuse/specular ambient occlusion.
void ApplyAmbientOcclusionToIndirectLighting(inout IndirectLighting indirect, float3 diffuseAO, float specularAO)
{
    indirect.diffuse *= diffuseAO;
    indirect.specularReflected *= specularAO;
}

// Samples denoised premultiplied screen-space reflection (rgb = unexposed radiance * conf, a = roughness-faded confidence).
float4 SampleScreenSpaceReflection(TEXTURE2D ssrTextureSrv, uint2 pixelCoord, float perceptualRoughness, float roughnessFadeStart, float maxRoughness)
{
    if (!IS_VALID_TEXTURE(ssrTextureSrv) || perceptualRoughness >= maxRoughness)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }

    Texture2D<float4> ssrTex = GET_TEXTURE2D(ssrTextureSrv);
    float4 ssrSample = ssrTex[pixelCoord];
    float roughnessFade = 1.0f - smoothstep(roughnessFadeStart, maxRoughness, perceptualRoughness);
    return float4(max(ssrSample.rgb, 0.0f), saturate(ssrSample.a)) * roughnessFade;
}

// Inline hierarchical HZB SSR trace for forward-rendered transparent surfaces against pre-OIT lit color pyramid.
float4 EvaluateTransparentScreenSpaceReflection(
    float3 positionRWS, float3 normalWS, float3 V, uint2 pixelCoord, float perceptualRoughness,
    TEXTURE2D litColorPyramidSrv, uint litColorPyramidMipCount,
    TEXTURE2D depthTextureIndex, TEXTURE2D hzbTextureIndex, uint hzbMipCount, uint2 hzbBaseSize, float2 hzbUvFactor,
    uint maxSteps, float maxDistance, float depthThickness, float roughnessFadeStart, float maxRoughness, float edgeFade, float preExposure)
{
    if (!IS_VALID_TEXTURE(litColorPyramidSrv) || !IS_VALID_TEXTURE(hzbTextureIndex) || perceptualRoughness >= maxRoughness)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }

    float3 rayDirWS = reflect(-V, normalWS);
    float2 hitScreenUV;
    float hitDeviceZ;
    float3 hitPosRWS;
    float rayLength;
    float confidence;

    bool bHit = TraceScreenSpaceReflectionHZB(
        positionRWS, normalWS, pixelCoord,
        depthTextureIndex, hzbTextureIndex, hzbMipCount, hzbBaseSize, hzbUvFactor,
        rayDirWS, maxDistance, maxSteps, depthThickness, edgeFade, false, false,
        hitScreenUV, hitDeviceZ, hitPosRWS, rayLength, confidence);

    if (!bHit)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }

    float3 hitColor;
    if (perceptualRoughness < 0.10f)
    {
        float2 snappedHitUV = (floor(hitScreenUV * g_ViewData.screenSize.xy) + 0.5f) * g_ViewData.screenSize.zw;
        hitColor = SampleTexture2DLevel<float4>(litColorPyramidSrv, POINT_CLAMP_SAMPLER, snappedHitUV, 0.0f).rgb;
    }
    else
    {
        float maxMip = max(float(litColorPyramidMipCount) - 1.0f, 0.0f);
        float mip = clamp((perceptualRoughness - 0.10f) * maxMip * saturate(0.35f + rayLength * 0.15f), 0.0f, maxMip);
        hitColor = SampleTexture2DLevel<float4>(litColorPyramidSrv, TRILINEAR_CLAMP_SAMPLER, hitScreenUV, mip).rgb;
    }
    hitColor = max(hitColor / max(preExposure, 1e-5f), 0.0f);

    float roughnessFade = 1.0f - smoothstep(roughnessFadeStart, maxRoughness, perceptualRoughness);
    float alpha = saturate(confidence) * roughnessFade;
    return float4(hitColor * alpha, alpha);
}

#endif // GHOST_LIT_HLSL
