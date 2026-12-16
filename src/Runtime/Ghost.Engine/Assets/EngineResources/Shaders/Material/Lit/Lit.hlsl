#ifndef GHOST_LIT_HLSL
#define GHOST_LIT_HLSL

#include "EngineResources/Shaders/MaterialPipeline/GBufferPacking.hlsl"
#include "EngineResources/Shaders/Lighting/LightEvaluation.hlsl"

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

#endif // GHOST_LIT_HLSL
