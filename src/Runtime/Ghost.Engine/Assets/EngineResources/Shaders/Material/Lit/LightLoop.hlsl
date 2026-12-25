#ifndef GHOST_LIGHT_LOOP_HLSL
#define GHOST_LIGHT_LOOP_HLSL

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/SpaceTransforms.hlsl"
#include "EngineResources/Shaders/Lighting/LightGridCommon.hlsl"
#include "EngineResources/Shaders/Lighting/LightEvaluation.hlsl"
#include "EngineResources/Shaders/Lighting/ShadowSampling.hlsl"
#include "EngineResources/Shaders/Lighting/VolumetricFogCommon.hlsl"
#include "EngineResources/Shaders/Material/Lit/Lit.hlsl"
#include "EngineResources/Shaders/PostProcess/ExposureCommon.hlsl"
#include "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl"

struct FPTLLightGridPolicy
{
    ByteAddressBuffer tileLightList;
    uint tilesPerRow;

    static FPTLLightGridPolicy Create(ByteAddressBuffer tileLightListBuf, uint tilesPerRowVal)
    {
        FPTLLightGridPolicy policy;
        policy.tileLightList = tileLightListBuf;
        policy.tilesPerRow = tilesPerRowVal;
        return policy;
    }

    bool AllowContactShadows() { return true; }
    bool AllowStochasticRIS() { return true; }
    bool UseScreenSpaceDirectionalShadow() { return true; }

    ClusterLightGridEntry GetLightRange(ShadingContext ctx)
    {
        ClusterLightGridEntry range;
        uint tileIndex = ctx.tileCoord.y * tilesPerRow + ctx.tileCoord.x;
        range.offset = tileIndex;
        range.count = min(GetTileLightCount<DWORDS_PER_TILE>(tileLightList, tileIndex), MAX_LIGHTS_PER_TILE);
        return range;
    }

    bool TryGetLightIndex(ClusterLightGridEntry range, uint localOffset, out uint lightIndex)
    {
        TileLightFetchResult fetch = FetchTileLight<DWORDS_PER_TILE>(tileLightList, range.offset, localOffset);
        lightIndex = fetch.lightIndex;
        return fetch.valid;
    }
};

struct ClusteredLightGridPolicy
{
    ByteAddressBuffer clusterLightGrid;
    ByteAddressBuffer clusterLightIndexList;
    uint tilesPerRow;
    uint sliceCount;

    static ClusteredLightGridPolicy Create(ByteAddressBuffer gridBuf, ByteAddressBuffer indexBuf, uint tilesPerRowVal, uint sliceCountVal)
    {
        ClusteredLightGridPolicy policy;
        policy.clusterLightGrid = gridBuf;
        policy.clusterLightIndexList = indexBuf;
        policy.tilesPerRow = tilesPerRowVal;
        policy.sliceCount = sliceCountVal;
        return policy;
    }

    bool AllowContactShadows() { return false; }
    bool AllowStochasticRIS() { return false; }
    bool UseScreenSpaceDirectionalShadow() { return false; }

    ClusterLightGridEntry GetLightRange(ShadingContext ctx)
    {
        if (sliceCount == 0u || tilesPerRow == 0u)
        {
            ClusterLightGridEntry emptyRange;
            emptyRange.offset = 0u;
            emptyRange.count = 0u;
            return emptyRange;
        }

        uint sliceZ = DepthToClusterSlice(ctx.linearDepth, g_ViewData.nearClip, g_ViewData.farClip, sliceCount);
        uint clusterIndex = GetClusterIndex(ctx.tileCoord, sliceZ, tilesPerRow, sliceCount);
        return GetClusterLightGridEntry(clusterLightGrid, clusterIndex);
    }

    bool TryGetLightIndex(ClusterLightGridEntry range, uint localOffset, out uint lightIndex)
    {
        lightIndex = FetchClusterLightIndex(clusterLightIndexList, range.offset, localOffset);
        return true;
    }
};

template<typename T>
DirectLighting ShadeSurface_Punctual(ShadingContext ctx, BSDFData bsdf, T strategy, PreLightData preLightData, float3 V, GPUPunctualLight light, uint lightIndex, bool allowContactShadows, bool hasHeightFog)
{
    DirectLighting lighting = (DirectLighting)0;

    float3 lightPosRWS = TransformAbsoluteWorldToCameraRelative(light.positionWS.xyz);
    float3 lightToSurface = ctx.positionRWS - lightPosRWS;
    float3 unL = -lightToSurface;
    float distSq = dot(unL, unL);
    if (distSq >= light.range * light.range)
    {
        return lighting;
    }

    float distRcp = rsqrt(max(distSq, 1e-8f));
    float3 L = unL * distRcp;
    if (!strategy.IsNonZeroBSDF(V, L, bsdf))
    {
        return lighting;
    }

    uint lightType = light.lightTypeAndShadowSize & 0xFu;

    float4 distance = float4(distSq * distRcp, distSq, distRcp, dot(lightToSurface, light.directionWS));
    ModifyDistancesForFillLighting(distance, light.size.x);

    float factor = distSq * light.invRangeSq;
    float smoothFactor = saturate(1.0f - factor * factor);
    float distAtten = min(distance.z, 100.0f) * smoothFactor;
    float attenuation = distAtten * distAtten;
    if (lightType == GPULIGHT_TYPE_SPOT)
    {
        float cosAngle = dot(-L, light.directionWS);
        float spotAtten = saturate(cosAngle * light.spotAngleScale + light.spotAngleOffset);
        attenuation *= spotAtten * spotAtten;
    }

    if (attenuation <= 0.0f)
    {
        return lighting;
    }

    float fogTransmittance = hasHeightFog ? ComputeHeightFogSegmentTransmittance(TransformCameraRelativeToAbsoluteWorld(ctx.positionRWS), light.positionWS) : 1.0f;
    float3 lightColor = light.color * (attenuation * light.lightDimmer * fogTransmittance);

    if (light.shadowDimmer > 0.0f)
    {
        ShadowType shadow;
        float hitDist = 0.0f;
        uint contactShadow = allowContactShadows ? light.contactShadow : 0u;
        if (allowContactShadows && g_Properties.enableContactShadows != 0u && contactShadow != 0u
            && TraceScreenContactShadow(ctx.positionRWS, ctx.normalWS, ctx.positionSS, g_Properties.depthTextureIndex, L,
            min(distance.x, g_Properties.contactShadowDistance), g_Properties.contactShadowSteps, g_Properties.contactShadowNearThickness,
            g_Properties.contactShadowNearThicknessDistance, g_Properties.contactShadowRelativeThickness, g_Properties.contactShadowMaxThickness, hitDist))
        {
            shadow = (ShadowType)0.0f;
        }
        else
        {
            shadow = GetPunctualShadowAttenuation(ctx.positionRWS, bsdf.normalWS, L, distance, lightType,
                lightIndex, g_Properties.shadowIndicesBufferSrv, g_Properties.shadowViewsBufferSrv, g_Properties.shadowAtlasSrv);
        }

        lightColor *= lerp((ShadowType)1.0f, shadow, light.shadowDimmer);
    }

    strategy.ClampRoughness(bsdf, light.minRoughness);

    if (any(lightColor > 0.0f))
    {
        lighting = strategy.EvaluateDirectLighting(bsdf, preLightData, V, L, lightColor);
        lighting.diffuse *= light.diffuseDimmer;
        lighting.specular *= light.specularDimmer;
    }

    return lighting;
}

template<typename T>
DirectLighting ShadeSurface_Area(ShadingContext ctx, BSDFData bsdf, T strategy, PreLightData preLightData, float3 V, GPUPunctualLight light, uint lightIndex, bool allowContactShadows, bool hasHeightFog)
{
    DirectLighting lighting = (DirectLighting)0;

    float3 lightPosRWS = TransformAbsoluteWorldToCameraRelative(light.positionWS.xyz);
    bool isRectLight = (light.lightTypeAndShadowSize & 0xFu) == GPULIGHT_TYPE_RECTANGLE;
    if (isRectLight)
    {
        RectangularLightApplyBarnDoor(light, lightPosRWS, ctx.positionRWS);
    }

    float3 unL = lightPosRWS - ctx.positionRWS;
    float halfLength = light.size.x * 0.5f;
    float halfHeight = light.size.y * 0.5f;

    float intensity = PillowWindowing(unL, light.rightWS, light.upWS, halfLength, halfHeight, light.invRangeSq);
    if (isRectLight && dot(unL, light.directionWS) >= 0.0f)
    {
        intensity = 0.0f;
    }

    if (intensity <= 0.0f)
    {
        return lighting;
    }

    float fogTransmittance = hasHeightFog ? ComputeHeightFogSegmentTransmittance(TransformCameraRelativeToAbsoluteWorld(ctx.positionRWS), light.positionWS) : 1.0f;
    float3 lightColor = light.color * (intensity * light.lightDimmer * fogTransmittance);

    if (isRectLight && light.shadowDimmer > 0.0f)
    {
        ShadowType shadow;
        float hitDist = 0.0f;
        uint contactShadow = allowContactShadows ? light.contactShadow : 0u;
        float x = clamp(dot(-unL, light.rightWS), -halfLength, halfLength);
        float y = clamp(dot(-unL, light.upWS), -halfHeight, halfHeight);
        float3 closestOffset = unL + x * light.rightWS + y * light.upWS;
        float closestDist = length(closestOffset);
        float3 contactL = closestDist > 1e-5f ? (closestOffset / closestDist) : -light.directionWS;

        if (allowContactShadows && g_Properties.enableContactShadows != 0u && contactShadow != 0u
            && TraceScreenContactShadow(ctx.positionRWS, ctx.normalWS, ctx.positionSS, g_Properties.depthTextureIndex, contactL,
            min(closestDist, g_Properties.contactShadowDistance), g_Properties.contactShadowSteps, g_Properties.contactShadowNearThickness,
            g_Properties.contactShadowNearThicknessDistance, g_Properties.contactShadowRelativeThickness, g_Properties.contactShadowMaxThickness, hitDist))
        {
            shadow = (ShadowType)0.0f;
        }
        else
        {
            shadow = GetAreaShadowAttenuation(ctx.positionRWS, lightIndex, g_Properties.shadowIndicesBufferSrv, g_Properties.shadowViewsBufferSrv, g_Properties.evsmShadowAtlasSrv);
        }

        lightColor *= lerp((ShadowType)1.0f, shadow, light.shadowDimmer);
    }

    if (any(lightColor > 0.0f))
    {
        lighting = strategy.EvaluateAreaLighting(bsdf, preLightData, V, light, unL, lightColor, isRectLight, halfLength, halfHeight);
        lighting.diffuse *= light.diffuseDimmer;
        lighting.specular *= light.specularDimmer;
    }

    return lighting;
}

template<typename T, typename TLightGrid>
LightLoopOutput ExecuteLightLoop(ShadingContext ctx, BSDFData bsdf, T strategy, TLightGrid lightGrid, float3 V)
{
    AggregateLighting totalLighting = (AggregateLighting)0;
    PreLightData preLightData = strategy.GetPreLightData(ctx, V, bsdf);
    bool allowContactShadows = lightGrid.AllowContactShadows();
    bool hasHeightFog = g_ViewData.heightFogParams.x > 1e-6f;
    bool useStochasticRIS = false;
    
    // TODO: Direct lighting template? This if fine for now.
#if defined(_DIRECTLIGHTING_STOCHASTIC)
    if (lightGrid.AllowStochasticRIS())
    {
        useStochasticRIS = true;
        // Stochastic lighting (Directional & Punctual) evaluated via decoupled RIS pipeline
        if (IS_VALID_TEXTURE(g_Properties.risResolvedDiffuseSrv))
        {
            Texture2D<float4> risDiffTex = GET_TEXTURE2D(g_Properties.risResolvedDiffuseSrv);
            Texture2D<float4> risSpecTex = GET_TEXTURE2D(g_Properties.risResolvedSpecularSrv);

            DirectLighting lighting;
            lighting.diffuse = risDiffTex[ctx.positionSS].rgb * bsdf.diffuseColor;
            lighting.specular = risSpecTex[ctx.positionSS].rgb;

            AccumulateDirectLighting(totalLighting, lighting);
        }
    }
    else
#endif
    {
        // Directional Lights (Multiple, with single primary shadow caster)
        if (IS_VALID_BUFFER(g_FrameData.directionalLightBuffer) && g_FrameData.directionalLightCount > 0u)
        {
            for (uint dirIdx = 0u; dirIdx < g_FrameData.directionalLightCount; ++dirIdx)
            {
                GPUDirectionalLight dirLight = LoadData<GPUDirectionalLight>(g_FrameData.directionalLightBuffer, dirIdx);
                float3 L = normalize(-dirLight.directionWS);
                if (HAS_FLAG(dirLight.renderingLayerMask, ctx.renderingLayerMask) && dirLight.lightDimmer > 0.0f && any(dirLight.color > 0.0f) && strategy.IsNonZeroBSDF(V, L, bsdf))
                {
                    float fogTransmittance = hasHeightFog ? ComputeHeightFogDirectionalTransmittance(TransformCameraRelativeToAbsoluteWorld(ctx.positionRWS), L) : 1.0f;
                    float3 lightColor = dirLight.color * (dirLight.lightDimmer * fogTransmittance);
                    if ((int)dirIdx == g_FrameData.primaryDirectionalLightIndex && dirLight.castShadows != 0u && dirLight.shadowDimmer > 0.0f)
                    {
                        ShadowType shadow = (ShadowType)1.0f;
#if defined(GHOST_LIT_DEFERREDLIGHTING_TEMPLATE_HLSL)
                        if (IS_VALID_TEXTURE(g_Properties.screenSpaceDirectionalShadowSrv))
                        {
                            Texture2D<float4> ssShadowTex = GET_TEXTURE2D(g_Properties.screenSpaceDirectionalShadowSrv);
#if defined(COLORED_SHADOW)
                            shadow = ssShadowTex[ctx.positionSS].rgb;
#else
                            shadow = ssShadowTex[ctx.positionSS].r;
#endif
                        }
#else
                        float hitDist = 0.0f;
                        if (allowContactShadows && g_Properties.enableContactShadows != 0u && dirLight.contactShadow != 0u
                            && TraceScreenContactShadow(ctx.positionRWS, ctx.normalWS, ctx.positionSS, g_Properties.depthTextureIndex, L,
                            g_Properties.contactShadowDistance, g_Properties.contactShadowSteps, g_Properties.contactShadowNearThickness,
                            g_Properties.contactShadowNearThicknessDistance, g_Properties.contactShadowRelativeThickness, g_Properties.contactShadowMaxThickness, hitDist))
                        {
                            shadow = (ShadowType)0.0f;
                        }
                        else
                        {
                            DirectionalPcssParams pcssParams;
                            pcssParams.params0 = g_Properties.dirPcssParams0;
                            pcssParams.params1 = g_Properties.dirPcssParams1;
                            pcssParams.blockerSampleCount = g_Properties.pcssBlockerSampleCount;
                            pcssParams.filterSampleCount = g_Properties.pcssFilterSampleCount;
                            pcssParams.jitterFrameIndex = g_Properties.pcssJitterFrameIndex;
                            pcssParams.pixelCoord = float2(ctx.positionSS) + 0.5f;
#if defined(COLORED_SHADOW)
                            shadow = GetDirectionalShadowAttenuation(
                                ctx.positionRWS, bsdf.normalWS, L,
                                g_Properties.directionalShadowViewsBufferSrv, g_Properties.directionalShadowAtlasSrv,
                                g_Properties.directionalTransmittanceAtlasSrv, g_Properties.directionalTransmittanceDepthAtlasSrv,
                                g_Properties.coloredShadowCascadeCount, g_Properties.coloredShadowAtlasTexelSize,
                                g_Properties.cascadeCount, g_Properties.cascadeSplits, g_Properties.cascadeBlends, g_Properties.maxShadowDistance, g_Properties.shadowFadeRange, pcssParams);
#else
                            shadow = GetDirectionalShadowAttenuation(
                                ctx.positionRWS, bsdf.normalWS, L,
                                g_Properties.directionalShadowViewsBufferSrv, g_Properties.directionalShadowAtlasSrv,
                                g_Properties.cascadeCount, g_Properties.cascadeSplits, g_Properties.cascadeBlends, g_Properties.maxShadowDistance, g_Properties.shadowFadeRange, pcssParams);
#endif
                        }
#endif

                        lightColor *= lerp((ShadowType)1.0f, shadow, dirLight.shadowDimmer);
                    }

                    BSDFData dirBsdf = bsdf;
                    if (dirLight.angularDiameter > 0.0f)
                    {
                        float minAlpha = saturate(tan(dirLight.angularDiameter * 0.5f));
                        strategy.ClampRoughness(dirBsdf, minAlpha);
                    }

                    if (any(lightColor > 0.0f))
                    {
                        DirectLighting dirDirect = strategy.EvaluateDirectLighting(dirBsdf, preLightData, V, L, lightColor);
                        dirDirect.diffuse *= dirLight.diffuseDimmer;
                        dirDirect.specular *= dirLight.specularDimmer;
                        AccumulateDirectLighting(totalLighting, dirDirect);
                    }
                }
            }
        }

        // Punctual lights (Point / Spot) and Area lights (Rect / Tube) run in separate loops to keep LTC live ranges out of punctual shading and shadow sampling.
        if (IS_VALID_BUFFER(g_FrameData.punctualLightsBuffer))
        {
            ClusterLightGridEntry lightRange = lightGrid.GetLightRange(ctx);
            bool hasAreaLight = false;
            uint firstAreaOffset = 0u;

            for (uint lightOffset = 0u; lightOffset < lightRange.count; lightOffset++)
            {
                uint lightIndex = 0u;
                if (!lightGrid.TryGetLightIndex(lightRange, lightOffset, lightIndex))
                {
                    continue;
                }

                GPUPunctualLight light = LoadData<GPUPunctualLight>(g_FrameData.punctualLightsBuffer, lightIndex);
                if (!HAS_FLAG(light.renderingLayerMask, ctx.renderingLayerMask) || light.lightDimmer <= 0.0f || !any(light.color > 0.0f))
                {
                    continue;
                }

                uint lightType = light.lightTypeAndShadowSize & 0xFu;
                if (lightType >= GPULIGHT_TYPE_RECTANGLE)
                {
                    if (!hasAreaLight)
                    {
                        hasAreaLight = true;
                        firstAreaOffset = lightOffset;
                    }
                    continue;
                }

                DirectLighting lighting = ShadeSurface_Punctual<T>(ctx, bsdf, strategy, preLightData, V, light, lightIndex, allowContactShadows, hasHeightFog);
                AccumulateDirectLighting(totalLighting, lighting);
            }

            if (hasAreaLight)
            {
                for (uint lightOffset = firstAreaOffset; lightOffset < lightRange.count; lightOffset++)
                {
                    uint lightIndex = 0u;
                    if (!lightGrid.TryGetLightIndex(lightRange, lightOffset, lightIndex))
                    {
                        continue;
                    }

                    GPUPunctualLight light = LoadData<GPUPunctualLight>(g_FrameData.punctualLightsBuffer, lightIndex);
                    if (!HAS_FLAG(light.renderingLayerMask, ctx.renderingLayerMask) || light.lightDimmer <= 0.0f || !any(light.color > 0.0f))
                    {
                        continue;
                    }

                    uint lightType = light.lightTypeAndShadowSize & 0xFu;
                    if (lightType < GPULIGHT_TYPE_RECTANGLE)
                    {
                        continue;
                    }

                    DirectLighting lighting = ShadeSurface_Area<T>(ctx, bsdf, strategy, preLightData, V, light, lightIndex, allowContactShadows, hasHeightFog);
                    AccumulateDirectLighting(totalLighting, lighting);
                }
            }
        }
    }

    float preExposure = GetViewPreExposure(g_Properties.persistentViewStateBufferSrv, g_Properties.viewId);

    // Image-Based Lighting (also lazily populates envBRDF, energyCompensation, ssao, and bentNormalWS in preLightData).
    IndirectLighting ibl = strategy.EvaluateIndirectLighting(ctx, bsdf, preLightData, V);
    if (IS_VALID_TEXTURE(g_Properties.skyboxTextureSrv) || IS_VALID_BUFFER(g_Properties.persistentViewStateBufferSrv))
    {
        if (useStochasticRIS)
        {
            // RIS direct buffers are already pre-exposed in RisResolveShading
            ibl.diffuse *= preExposure;
            ibl.specularReflected *= preExposure;
            ibl.specularTransmitted *= preExposure;
        }
        AccumulateIndirectLighting(totalLighting, ibl);
    }

    if (useStochasticRIS)
    {
        bsdf.emissive *= preExposure;
    }

    LightLoopOutput output = strategy.PostEvaluateBSDF(ctx, totalLighting, bsdf, preLightData, V);

    if (!useStochasticRIS)
    {
        output.diffuse *= preExposure;
        output.specular *= preExposure;
    }

    return output;
}

#endif // GHOST_LIGHT_LOOP_HLSL

