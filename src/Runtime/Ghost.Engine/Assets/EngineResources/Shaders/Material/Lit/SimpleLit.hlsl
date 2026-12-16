#ifndef GHOST_SIMPLELIT_HLSL
#define GHOST_SIMPLELIT_HLSL

#include "EngineResources/Shaders/Material/Lit/Lit.hlsl"
#include "EngineResources/Shaders/Lighting/SphericalHarmonics.hlsl"

struct BSDFData
{
    uint renderingLayerMask;
    float3 diffuseColor;
    float3 fresnel0;
    float ambientOcclusion;
    float specularOcclusion;
    float3 normalWS;
    float perceptualRoughness;
    float3 tangentWS;
    float roughnessT;
    float roughnessB;
    float3 emissive;
};

struct PreLightData
{
    float NdotV;
    float3 specularFGD;
    float3x3 orthoBasisViewNormal;
    float3x3 ltcTransformSpecular;
    float ssao;
};

struct SimpleLitDeferredLighting
{
    static const uint ShadingModelID = 1u;

    static SimpleLitDeferredLighting Create()
    {
        return (SimpleLitDeferredLighting)0;
    }

    BSDFData GetBSDFData(float3 positionRWS, float3 T, SurfaceData surface)
    {
        BSDFData bsdf = (BSDFData)0;
        bsdf.diffuseColor = surface.albedo * (1.0f - surface.metallic);
        bsdf.fresnel0 = lerp(float3(0.04f, 0.04f, 0.04f), surface.albedo, surface.metallic);
        bsdf.ambientOcclusion = surface.occlusion;
        bsdf.specularOcclusion = 1.0f;
        bsdf.normalWS = surface.normalWS;
        bsdf.perceptualRoughness = surface.roughness;
        bsdf.tangentWS = T;
        bsdf.emissive = surface.emissive;

        return bsdf;
    }

    PreLightData GetPreLightData(ShadingContext ctx, float3 V, inout BSDFData bsdf)
    {
        PreLightData data = (PreLightData)0;
        float rawNdotV = dot(bsdf.normalWS, V);
        data.NdotV = max(0.0f, rawNdotV);
        float clampedNdotV = max(data.NdotV, 0.0001f);
        float2 envBRDF = float2(0.0f, 0.0f);
        if (IS_VALID_TEXTURE(g_Properties.iblLutTextureSrv))
        {
            envBRDF = SampleTexture2DLevel<float4>(g_Properties.iblLutTextureSrv, LINEAR_CLAMP_SAMPLER, float2(data.NdotV, bsdf.perceptualRoughness), 0.0f).rg;
        }
        data.specularFGD = bsdf.fresnel0 * envBRDF.x + envBRDF.y;
        data.orthoBasisViewNormal = GetOrthoBasisViewNormal(V, bsdf.normalWS, rawNdotV);
#if defined(GHOST_PASS_DEFERREDLIGHTING) || defined(GHOST_PASS_TRANSPARENTFORWARD)
        data.ltcTransformSpecular = SampleLtcMatrix(bsdf.perceptualRoughness, clampedNdotV, LTC_MODEL_GGX, g_Properties.ltcLutTextureSrv);
#else
        data.ltcTransformSpecular = GetLtcIdentityMatrix();
#endif
#if defined(GHOST_PASS_DEFERREDLIGHTING)
        data.ssao = SampleScreenSpaceAO(g_Properties.ssaoTextureSrv, ctx.positionSS, bsdf.normalWS).w;
#else
        data.ssao = 1.0f;
#endif
        return data;
    }

    bool IsNonZeroBSDF(float3 V, float3 L, BSDFData bsdf)
    {
        float NdotL = dot(bsdf.normalWS, L);
        return NdotL > 0.0;
    }

    void ClampRoughness(inout BSDFData bsdf, float minRoughness)
    {
        bsdf.roughnessT = max(minRoughness, bsdf.roughnessT);
        bsdf.roughnessB = max(minRoughness, bsdf.roughnessB);
    }

    DirectLighting EvaluateDirectLighting(BSDFData bsdf, PreLightData preLightData, float3 V, float3 L, float3 lightColor)
    {
        float NdotL = max(0.0f, dot(bsdf.normalWS, L));
        float3 H = normalize(L + V);
        float NdotH = max(0.0f, dot(bsdf.normalWS, H));
        float shininess = exp2(10.0f * (1.0f - bsdf.perceptualRoughness) + 1.0f);
        float spec = pow(NdotH, shininess) * ((shininess + 2.0f) / 8.0f);

        DirectLighting direct;

        direct.diffuse = bsdf.diffuseColor * NdotL * lightColor;
        direct.specular = float3(0.04f, 0.04f, 0.04f) * spec * NdotL * lightColor;
        return direct;
    }

    DirectLighting EvaluateAreaLighting(BSDFData bsdf, PreLightData preLightData, GPUPunctualLight light, float3 unL, float3 lightColor, bool isRectLight, float halfLength, float halfHeight)
    {
        return EvaluateAreaLTCBSDF(preLightData.orthoBasisViewNormal, GetLtcIdentityMatrix(), preLightData.ltcTransformSpecular,
            bsdf.diffuseColor, preLightData.specularFGD, light, unL, lightColor, isRectLight, halfLength, halfHeight);
    }

    IndirectLighting EvaluateIndirectLighting(ShadingContext ctx, BSDFData bsdf, PreLightData preLightData, float3 V)
    {
        IndirectLighting indirect = (IndirectLighting)0;

        // Diffuse IBL via Spherical Harmonics L2
        if (IS_VALID_BUFFER(g_Properties.persistentViewStateBufferSrv))
        {
            PackedSH9 sh = LoadViewSH9(g_Properties.persistentViewStateBufferSrv, g_Properties.viewId);
            float3 diffuseIrradiance = EvaluateSH9Irradiance(sh, bsdf.normalWS);
            indirect.diffuse = diffuseIrradiance * bsdf.diffuseColor;
        }

        // Specular IBL via GGX prefiltered cubemap + Split-Sum BRDF LUT
        if (IS_VALID_TEXTURE(g_Properties.skyboxTextureSrv))
        {
            float3 R = reflect(-V, bsdf.normalWS);
            float3 rotatedR = RotateDirectionY(R, g_Properties.skyboxRotationSinCos);

            float mip = bsdf.perceptualRoughness * max(0.0f, float(g_Properties.skyboxMipCount) - 1.0f);
            float3 prefilteredSpec = SampleTextureCubeLevel<float4>(g_Properties.skyboxTextureSrv, TRILINEAR_CLAMP_SAMPLER, rotatedR, mip).rgb;
            prefilteredSpec *= g_Properties.skyboxTintAndIntensity.rgb * g_Properties.skyboxTintAndIntensity.w;

            float2 envBRDF = float2(0.0f, 0.0f);
            if (IS_VALID_TEXTURE(g_Properties.iblLutTextureSrv))
            {
                // PBR.dds contains BRDF LUT in RG channels: x = scale, y = bias
                envBRDF = SampleTexture2DLevel<float4>(g_Properties.iblLutTextureSrv, LINEAR_CLAMP_SAMPLER, float2(preLightData.NdotV, bsdf.perceptualRoughness), 0.0f).rg;
            }

            float3 specularColor = prefilteredSpec * (bsdf.fresnel0 * envBRDF.x + envBRDF.y);
            indirect.specularReflected = specularColor;
        }

        return indirect;
    }

    LightLoopOutput PostEvaluateBSDF(ShadingContext ctx, AggregateLighting lighting, BSDFData bsdf, PreLightData preLightData, float3 V)
    {
        float diffuseAO = min(bsdf.ambientOcclusion, preLightData.ssao);
        float specularAO = bsdf.specularOcclusion;
#if defined(GHOST_PASS_DEFERREDLIGHTING)
        float scalarSpecAO = GetSpecularOcclusionFromAmbientOcclusion(preLightData.NdotV, diffuseAO, bsdf.perceptualRoughness);
        specularAO *= lerp(1.0f, scalarSpecAO, g_Properties.aoSpecularOcclusionStrength);
#endif
        ApplyAmbientOcclusionToIndirectLighting(lighting.indirect, diffuseAO.xxx, specularAO);

        LightLoopOutput output;
        output.diffuse = lighting.direct.diffuse + lighting.indirect.diffuse + bsdf.emissive;
        output.specular = lighting.direct.specular + lighting.indirect.specularReflected;
        return output;
    }
};

#endif // GHOST_SIMPLELIT_HLSL

