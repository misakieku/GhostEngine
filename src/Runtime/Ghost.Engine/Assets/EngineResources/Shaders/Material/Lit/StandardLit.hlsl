#ifndef GHOST_STANDARDLIT_HLSL
#define GHOST_STANDARDLIT_HLSL

#include "EngineResources/Shaders/Material/Lit/Lit.hlsl"
#include "EngineResources/Shaders/Material/Lit/BSDF.hlsl"
#include "EngineResources/Shaders/Lighting/SphericalHarmonics.hlsl"

struct BSDFData
{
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
    float clampedNdotV;
    // Populated lazily inside EvaluateIndirectLighting so these do not occupy VGPRs during the direct light loop.
    float energyCompensation;
    float2 envBRDF;
    float ssao;
    float3 bentNormalWS;
};

struct StandardLitDeferredLighting
{
    static const uint ShadingModelID = 2u;

    static StandardLitDeferredLighting Create()
    {
        return (StandardLitDeferredLighting)0;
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

        // Convert perceptual roughness to linear roughness for GGX: alpha = roughness^2
        float roughness = max(0.001f, surface.roughness * surface.roughness);
        bsdf.roughnessT = roughness;
        bsdf.roughnessB = roughness;
        bsdf.emissive = surface.emissive;

        return bsdf;
    }

    PreLightData GetPreLightData(ShadingContext ctx, float3 V, inout BSDFData bsdf)
    {
        PreLightData data = (PreLightData)0;
        data.NdotV = dot(bsdf.normalWS, V);
        data.clampedNdotV = ClampNdotV(data.NdotV);
        return data;
    }

    bool IsNonZeroBSDF(float3 V, float3 L, BSDFData bsdf)
    {
        float NdotL = dot(bsdf.normalWS, L);
        return NdotL > 0.0f;
    }

    void ClampRoughness(inout BSDFData bsdf, float minRoughness)
    {
        bsdf.roughnessT = max(minRoughness, bsdf.roughnessT);
        bsdf.roughnessB = max(minRoughness, bsdf.roughnessB);
    }

    DirectLighting EvaluateDirectLighting(BSDFData bsdf, PreLightData preLightData, float3 V, float3 L, float3 lightColor)
    {
        DirectLighting direct = (DirectLighting)0;

        float NdotL = dot(bsdf.normalWS, L);
        if (NdotL <= 0.0f)
        {
            return direct;
        }

        float clampedNdotL = saturate(NdotL);
        float3 H = normalize(L + V);
        float NdotH = saturate(dot(bsdf.normalWS, H));
        float LdotH = saturate(dot(L, H));
        float LdotV = dot(L, V);

        // Specular Term: Schlick Fresnel * Height-Correlated Smith-Joint GGX
        float partLambdaV = GetSmithJointGGXPartLambdaV(preLightData.clampedNdotV, bsdf.roughnessT);
        float3 F = F_Schlick(bsdf.fresnel0, LdotH);
        float DV = DV_SmithJointGGX(NdotH, clampedNdotL, preLightData.clampedNdotV, bsdf.roughnessT, partLambdaV);
        float3 specTerm = F * DV;

        // Diffuse Term: Disney Burley Diffuse
        float diffTerm = DisneyDiffuse(preLightData.clampedNdotV, clampedNdotL, LdotV, bsdf.perceptualRoughness);

        direct.diffuse = bsdf.diffuseColor * diffTerm * clampedNdotL * lightColor;
        direct.specular = specTerm * clampedNdotL * lightColor;

        return direct;
    }

    DirectLighting EvaluateAreaLighting(BSDFData bsdf, PreLightData preLightData, float3 V, GPUPunctualLight light, float3 unL, float3 lightColor, bool isRectLight, float halfLength, float halfHeight)
    {
        float2 envBRDF = float2(0.0f, 0.0f);
        if (IS_VALID_TEXTURE(g_Properties.iblLutTextureSrv))
        {
            envBRDF = SampleTexture2DLevel<float4>(g_Properties.iblLutTextureSrv, LINEAR_CLAMP_SAMPLER, float2(preLightData.clampedNdotV, bsdf.perceptualRoughness), 0.0f).rg;
        }
        float3 specularFGD = bsdf.fresnel0 * envBRDF.x + envBRDF.y;
        float3x3 orthoBasisViewNormal = GetOrthoBasisViewNormal(V, bsdf.normalWS, preLightData.NdotV);
#if defined(GHOST_PASS_DEFERREDLIGHTING) || defined(GHOST_PASS_TRANSPARENTFORWARD)
        float3x3 ltcTransformDiffuse = SampleLtcMatrix(bsdf.perceptualRoughness, preLightData.clampedNdotV, LTC_MODEL_DISNEY_DIFFUSE, g_Properties.ltcLutTextureSrv);
        float3x3 ltcTransformSpecular = SampleLtcMatrix(bsdf.perceptualRoughness, preLightData.clampedNdotV, LTC_MODEL_GGX, g_Properties.ltcLutTextureSrv);
#else
        float3x3 ltcTransformDiffuse = GetLtcIdentityMatrix();
        float3x3 ltcTransformSpecular = GetLtcIdentityMatrix();
#endif
        return EvaluateAreaLTCBSDF(orthoBasisViewNormal, ltcTransformDiffuse, ltcTransformSpecular,
            bsdf.diffuseColor, specularFGD, light, unL, lightColor, isRectLight, halfLength, halfHeight);
    }

    IndirectLighting EvaluateIndirectLighting(ShadingContext ctx, BSDFData bsdf, inout PreLightData preLightData, float3 V)
    {
        IndirectLighting indirect = (IndirectLighting)0;

        float2 envBRDF = float2(0.0f, 0.0f);
        if (IS_VALID_TEXTURE(g_Properties.iblLutTextureSrv))
        {
            envBRDF = SampleTexture2DLevel<float4>(g_Properties.iblLutTextureSrv, LINEAR_CLAMP_SAMPLER, float2(preLightData.clampedNdotV, bsdf.perceptualRoughness), 0.0f).rg;
        }
        preLightData.envBRDF = envBRDF;
        float reflectivity = envBRDF.x + envBRDF.y;
        preLightData.energyCompensation = (1.0f / max(reflectivity, 0.001f)) - 1.0f;

#if defined(GHOST_PASS_DEFERREDLIGHTING)
        float4 ssaoSample = SampleScreenSpaceAO(g_Properties.ssaoTextureSrv, ctx.positionSS, bsdf.normalWS);
        preLightData.bentNormalWS = ssaoSample.xyz;
        preLightData.ssao = ssaoSample.w;
#else
        preLightData.bentNormalWS = bsdf.normalWS;
        preLightData.ssao = 1.0f;
#endif

        // Diffuse IBL via Spherical Harmonics L2 (using bent normal when available)
        if (IS_VALID_BUFFER(g_Properties.persistentViewStateBufferSrv))
        {
            float3 diffuseNormalWS = normalize(lerp(bsdf.normalWS, preLightData.bentNormalWS, saturate(1.0f - preLightData.ssao)));
            float3 diffuseIrradiance = EvaluateViewSH9Irradiance(g_Properties.persistentViewStateBufferSrv, g_Properties.viewId, diffuseNormalWS);
            indirect.diffuse = diffuseIrradiance * bsdf.diffuseColor;
        }

        // Specular IBL via GGX prefiltered cubemap + Split-Sum BRDF LUT
        bool hasSkybox = IS_VALID_TEXTURE(g_Properties.skyboxTextureSrv);
        bool hasSsr = false;
#if defined(GHOST_PASS_DEFERREDLIGHTING)
        hasSsr = IS_VALID_TEXTURE(g_Properties.ssrTextureSrv);
#elif defined(GHOST_PASS_TRANSPARENTFORWARD)
        hasSsr = (g_Properties.ssrEnableTransparent != 0u) && IS_VALID_TEXTURE(g_Properties.litColorPyramidSrv);
#endif
        if (hasSkybox || hasSsr)
        {
            float3 prefilteredSpec = float3(0.0f, 0.0f, 0.0f);
            if (hasSkybox)
            {
                float3 R = reflect(-V, bsdf.normalWS);
                float3 rotatedR = RotateDirectionY(R, g_Properties.skyboxRotationSinCos);

                float mip = bsdf.perceptualRoughness * max(0.0f, float(g_Properties.skyboxMipCount) - 1.0f);
                prefilteredSpec = SampleTextureCubeLevel<float4>(g_Properties.skyboxTextureSrv, TRILINEAR_CLAMP_SAMPLER, rotatedR, mip).rgb;
                prefilteredSpec *= g_Properties.skyboxTintAndIntensity.rgb * g_Properties.skyboxTintAndIntensity.w;
            }

#if defined(GHOST_PASS_DEFERREDLIGHTING)
            if (hasSsr)
            {
                float4 ssrSample = SampleScreenSpaceReflection(g_Properties.ssrTextureSrv, ctx.positionSS, bsdf.perceptualRoughness, g_Properties.ssrRoughnessFadeStart, g_Properties.ssrMaxRoughness);
                prefilteredSpec = prefilteredSpec * (1.0f - ssrSample.a) + ssrSample.rgb;
            }
#elif defined(GHOST_PASS_TRANSPARENTFORWARD)
            if (hasSsr)
            {
                float preExposure = GetViewPreExposure(g_Properties.persistentViewStateBufferSrv, g_Properties.viewId);
                float4 transSsr = EvaluateTransparentScreenSpaceReflection(
                    ctx.positionRWS, bsdf.normalWS, V, ctx.positionSS, bsdf.perceptualRoughness,
                    g_Properties.litColorPyramidSrv, g_Properties.litColorPyramidMipCount,
                    g_Properties.depthTextureIndex, g_Properties.hzbTextureSrv, g_Properties.hzbMipCount, g_Properties.hzbBaseSize, g_Properties.hzbUvFactor,
                    g_Properties.ssrMaxSteps, g_Properties.ssrMaxDistance, g_Properties.ssrDepthThickness,
                    g_Properties.ssrRoughnessFadeStart, g_Properties.ssrMaxRoughness, g_Properties.ssrEdgeFade, preExposure);
                prefilteredSpec = prefilteredSpec * (1.0f - transSsr.a) + transSsr.rgb;
            }
#endif

            float3 specularColor = prefilteredSpec * (bsdf.fresnel0 * envBRDF.x + envBRDF.y);
            indirect.specularReflected = specularColor;
        }

        return indirect;
    }

    LightLoopOutput PostEvaluateBSDF(ShadingContext ctx, AggregateLighting lighting, BSDFData bsdf, PreLightData preLightData, float3 V)
    {
        float diffuseAO = min(bsdf.ambientOcclusion, preLightData.ssao);
        float3 diffuseAOColor = diffuseAO.xxx;
        float specularAO = bsdf.specularOcclusion;

#if defined(GHOST_PASS_DEFERREDLIGHTING)
        if (g_Properties.aoMultiBounce != 0u)
        {
            diffuseAOColor = ComputeGTAOMultiBounce(diffuseAO, bsdf.diffuseColor);
        }

        float bentSpecAO = GetSpecularOcclusionFromBentAO(V, preLightData.bentNormalWS, bsdf.normalWS, diffuseAO, bsdf.perceptualRoughness);
        specularAO *= lerp(1.0f, bentSpecAO, g_Properties.aoSpecularOcclusionStrength);
#else
        specularAO *= GetSpecularOcclusionFromAmbientOcclusion(preLightData.clampedNdotV, bsdf.ambientOcclusion, bsdf.perceptualRoughness);
#endif

        ApplyAmbientOcclusionToIndirectLighting(lighting.indirect, diffuseAOColor, specularAO);

        LightLoopOutput output;
        output.diffuse = lighting.direct.diffuse + lighting.indirect.diffuse + bsdf.emissive;

        // Rescale total specular to account for multiple scattering energy compensation
        float3 totalSpecular = lighting.direct.specular + lighting.indirect.specularReflected;
        totalSpecular *= (1.0f + bsdf.fresnel0 * preLightData.energyCompensation);

        output.specular = totalSpecular;
        return output;
    }
};

#endif // GHOST_STANDARDLIT_HLSL
