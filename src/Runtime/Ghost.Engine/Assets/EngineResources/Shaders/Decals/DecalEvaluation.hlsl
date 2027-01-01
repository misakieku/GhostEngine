#ifndef GHOST_DECAL_EVALUATION_HLSL
#define GHOST_DECAL_EVALUATION_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/SpaceTransforms.hlsl"
#include "EngineResources/Shaders/Lighting/LightGridCommon.hlsl"
#include "EngineResources/Shaders/Generated/GPUDecalData.hlsl"

bool TryProjectDecal(
    GPUDecal decal,
    float3 positionRWS,
    float3 vertexNormalWS,
    float3 ddxPosRWS,
    float3 ddyPosRWS,
    uint renderingLayerMask,
    out float2 decalUV,
    out float2 decalDdx,
    out float2 decalDdy,
    out float fadeWeight,
    out uint samplerId)
{
    decalUV = float2(0.0f, 0.0f);
    decalDdx = float2(0.0f, 0.0f);
    decalDdy = float2(0.0f, 0.0f);
    fadeWeight = 0.0f;
    samplerId = ANISO_CLAMP_SAMPLER;

    if ((decal.renderingLayerMask & renderingLayerMask) == 0u || decal.fadeFactor <= 0.0f)
    {
        return false;
    }

    float3 relPos = positionRWS - TransformAbsoluteWorldToCameraRelative(decal.positionWS);
    float3 localPos = float3(
        dot(decal.worldToLocalRow0.xyz, relPos),
        dot(decal.worldToLocalRow1.xyz, relPos),
        dot(decal.worldToLocalRow2.xyz, relPos));

    if (any(abs(localPos) > 0.5f))
    {
        return false;
    }

    float angleFade = saturate(dot(vertexNormalWS, decal.projectionAxisWS) * decal.worldToLocalRow2.w + decal.angleFadeOffset);
    fadeWeight = decal.fadeFactor * angleFade;
    if (fadeWeight <= 1e-4f)
    {
        return false;
    }

    float2 uvScale = float2(decal.worldToLocalRow0.w, decal.worldToLocalRow1.w);
    float2 baseUV = (localPos.xy + 0.5f) * uvScale + decal.uvOffset;
    float2 rawDdx = float2(dot(decal.worldToLocalRow0.xyz, ddxPosRWS), dot(decal.worldToLocalRow1.xyz, ddxPosRWS)) * uvScale;
    float2 rawDdy = float2(dot(decal.worldToLocalRow0.xyz, ddyPosRWS), dot(decal.worldToLocalRow1.xyz, ddyPosRWS)) * uvScale;

    if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_USEFLIPBOOK))
    {
        uint cols = max(decal.flipbookPacked & 0xFFu, 1u);
        uint rows = max((decal.flipbookPacked >> 8u) & 0xFFu, 1u);
        uint frame = (decal.flipbookPacked >> 16u) & 0xFFFFu;
        uint col = frame % cols;
        uint row = (frame / cols) % rows;
        float2 cellScale = float2(rcp((float)cols), rcp((float)rows));
        float2 cellOffset = float2((float)col, (float)row) * cellScale;
        decalUV = saturate(baseUV) * cellScale + cellOffset;
        decalDdx = rawDdx * cellScale;
        decalDdy = rawDdy * cellScale;
        samplerId = ANISO_CLAMP_SAMPLER;
    }
    else
    {
        decalUV = baseUV;
        decalDdx = rawDdx;
        decalDdy = rawDdy;
        samplerId = (any(uvScale > 1.001f) || any(uvScale < 0.999f)) ? ANISO_REPEAT_SAMPLER : ANISO_CLAMP_SAMPLER;
    }

    return true;
}

float EvaluateSpreadMask(GPUDecal decal, float spreadSample, out float edgeBand)
{
    float threshold = 1.0f - decal.spreadProgress;
    float softness = max(decal.edgeSoftness, 1e-4f);
    float maskAlpha = smoothstep(threshold, threshold + softness, spreadSample);

    edgeBand = 0.0f;
    if (decal.edgeEmissiveWidth > 0.0f && decal.spreadProgress > 0.0f && decal.spreadProgress < 1.0f)
    {
        float distFromEdge = abs(spreadSample - threshold);
        edgeBand = (1.0f - saturate(distFromEdge / decal.edgeEmissiveWidth)) * step(0.001f, maskAlpha);
    }

    return maskAlpha;
}

// Alpha-only clustered decal check for OIT extinction prepass (boosts opacity for decals flagged AffectTransparentOpacity).
float EvaluateClusteredDecalOpacity(
    uint2 fullResPixelCoord,
    float3 positionRWS,
    float3 vertexNormalWS,
    float3 ddxPosRWS,
    float3 ddyPosRWS,
    uint renderingLayerMask,
    BYTE_ADDRESS_BUFFER clusterDecalGridId,
    BYTE_ADDRESS_BUFFER clusterDecalIndexListId,
    uint clusterTilesX,
    uint clusterSliceCount)
{
    if (g_FrameData.decalCount == 0u || !IS_VALID_BUFFER(g_FrameData.decalsBuffer)
        || !IS_VALID_BUFFER(clusterDecalGridId) || !IS_VALID_BUFFER(clusterDecalIndexListId))
    {
        return 0.0f;
    }

    float viewZ = max(dot(positionRWS, g_ViewData.cameraDirection), g_ViewData.nearClip);
    uint sliceZ = DepthToClusterSlice(viewZ, g_ViewData.nearClip, g_ViewData.farClip, clusterSliceCount);
    uint clusterIndex = GetClusterIndex(fullResPixelCoord / CLUSTER_TILE_SIZE, sliceZ, clusterTilesX, clusterSliceCount);

    ByteAddressBuffer decalGrid = GET_BUFFER(clusterDecalGridId);
    ClusterLightGridEntry entry = GetClusterLightGridEntry(decalGrid, clusterIndex);
    if (entry.count == 0u)
    {
        return 0.0f;
    }

    ByteAddressBuffer decalIndexList = GET_BUFFER(clusterDecalIndexListId);
    float maxOpacity = 0.0f;

    for (uint i = 0u; i < entry.count; i++)
    {
        uint decalIndex = FetchClusterLightIndex(decalIndexList, entry.offset, i);
        GPUDecal decal = LoadData<GPUDecal>(g_FrameData.decalsBuffer, decalIndex);
        if (!HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTTRANSPARENTOPACITY))
        {
            continue;
        }

        float2 decalUV, decalDdx, decalDdy;
        float fadeWeight;
        uint samplerId;
        if (!TryProjectDecal(decal, positionRWS, vertexNormalWS, ddxPosRWS, ddyPosRWS, renderingLayerMask, decalUV, decalDdx, decalDdy, fadeWeight, samplerId))
        {
            continue;
        }

        float alpha = decal.baseColor.a * fadeWeight;
        if (IS_VALID_TEXTURE(decal.albedoTexSrv))
        {
            alpha *= SampleVirtualTexture2DGrad<float4>(decal.albedoTexSrv, samplerId, decalUV, decalDdx, decalDdy, false).a;
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_USESPREADMASKINORMALPHA) && IS_VALID_TEXTURE(decal.ormTexSrv))
        {
            float spreadSample = SampleVirtualTexture2DGrad<float4>(decal.ormTexSrv, samplerId, decalUV, decalDdx, decalDdy, false).a;
            float unusedEdge;
            alpha *= EvaluateSpreadMask(decal, spreadSample, unusedEdge);
        }

        maxOpacity = max(maxOpacity, saturate(alpha));
    }

    return maxOpacity;
}

#ifdef GHOST_LIT_HLSL
// Evaluates clustered PBR decals in linear space and blends them into SurfaceData (and optionally boosts transparent opacity).
void ApplyClusteredDecals(
    uint2 fullResPixelCoord,
    float3 positionRWS,
    float3 vertexNormalWS,
    float3 ddxPosRWS,
    float3 ddyPosRWS,
    uint renderingLayerMask,
    bool writeFeedback,
    BYTE_ADDRESS_BUFFER clusterDecalGridId,
    BYTE_ADDRESS_BUFFER clusterDecalIndexListId,
    uint clusterTilesX,
    uint clusterSliceCount,
    inout SurfaceData surface,
    inout float transparentOpacity)
{
    if (g_FrameData.decalCount == 0u || !IS_VALID_BUFFER(g_FrameData.decalsBuffer)
        || !IS_VALID_BUFFER(clusterDecalGridId) || !IS_VALID_BUFFER(clusterDecalIndexListId))
    {
        return;
    }

    float viewZ = max(dot(positionRWS, g_ViewData.cameraDirection), g_ViewData.nearClip);
    uint sliceZ = DepthToClusterSlice(viewZ, g_ViewData.nearClip, g_ViewData.farClip, clusterSliceCount);
    uint clusterIndex = GetClusterIndex(fullResPixelCoord / CLUSTER_TILE_SIZE, sliceZ, clusterTilesX, clusterSliceCount);

    ByteAddressBuffer decalGrid = GET_BUFFER(clusterDecalGridId);
    ClusterLightGridEntry entry = GetClusterLightGridEntry(decalGrid, clusterIndex);
    if (entry.count == 0u)
    {
        return;
    }

    ByteAddressBuffer decalIndexList = GET_BUFFER(clusterDecalIndexListId);

    for (uint i = 0u; i < entry.count; i++)
    {
        uint decalIndex = FetchClusterLightIndex(decalIndexList, entry.offset, i);
        GPUDecal decal = LoadData<GPUDecal>(g_FrameData.decalsBuffer, decalIndex);

        float2 decalUV, decalDdx, decalDdy;
        float fadeWeight;
        uint samplerId;
        if (!TryProjectDecal(decal, positionRWS, vertexNormalWS, ddxPosRWS, ddyPosRWS, renderingLayerMask, decalUV, decalDdx, decalDdy, fadeWeight, samplerId))
        {
            continue;
        }

        float4 albedoSample = decal.baseColor;
        if (IS_VALID_TEXTURE(decal.albedoTexSrv))
        {
            albedoSample *= SampleVirtualTexture2DGrad<float4>(decal.albedoTexSrv, samplerId, decalUV, decalDdx, decalDdy, writeFeedback);
        }

        float4 ormSample = float4(1.0f, 1.0f, 1.0f, 1.0f);
        bool hasOrm = IS_VALID_TEXTURE(decal.ormTexSrv);
        bool needsOrm = hasOrm && (
            HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTROUGHNESS)
            || HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTMETALLIC)
            || HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTOCCLUSION)
            || HAS_FLAG(decal.flags, GPUDECAL_FLAGS_USESPREADMASKINORMALPHA));
        if (needsOrm)
        {
            ormSample = SampleVirtualTexture2DGrad<float4>(decal.ormTexSrv, samplerId, decalUV, decalDdx, decalDdy, writeFeedback);
        }

        float spreadAlpha = 1.0f;
        float edgeBand = 0.0f;
        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_USESPREADMASKINORMALPHA) && hasOrm)
        {
            spreadAlpha = EvaluateSpreadMask(decal, ormSample.a, edgeBand);
        }

        float blend = saturate(albedoSample.a * fadeWeight * spreadAlpha);
        if (blend <= 1e-4f && edgeBand <= 1e-4f)
        {
            continue;
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTALBEDO))
        {
            surface.albedo = lerp(surface.albedo, albedoSample.rgb, blend);
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTTRANSPARENTOPACITY))
        {
            transparentOpacity = max(transparentOpacity, blend);
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTOCCLUSION))
        {
            surface.occlusion = lerp(surface.occlusion, ormSample.r * decal.occlusionScale, blend);
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTROUGHNESS))
        {
            surface.roughness = lerp(surface.roughness, ormSample.g * decal.roughnessScale, blend);
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTMETALLIC))
        {
            surface.metallic = lerp(surface.metallic, ormSample.b * decal.metallicScale, blend);
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTNORMAL) && IS_VALID_TEXTURE(decal.normalTexSrv))
        {
            float2 normalXY = SampleVirtualTexture2DGrad<float2>(decal.normalTexSrv, samplerId, decalUV, decalDdx, decalDdy, writeFeedback) * 2.0f - 1.0f;
            float normalZ = max(sqrt(saturate(1.0f - dot(normalXY, normalXY))), 1e-4f);
            float3 normalTS = normalize(float3(normalXY * decal.normalScale, normalZ));

            float3 decalT = normalize(decal.worldToLocalRow0.xyz);
            float3 decalB = normalize(decal.worldToLocalRow1.xyz);
            float3 decalN = decal.projectionAxisWS;
            float3 decalNormalWS = normalize(decalT * normalTS.x + decalB * normalTS.y + decalN * normalTS.z);
            surface.normalWS = normalize(lerp(surface.normalWS, decalNormalWS, blend));
        }

        if (HAS_FLAG(decal.flags, GPUDECAL_FLAGS_AFFECTEMISSIVE))
        {
            float3 emissiveSample = decal.emissiveColor;
            if (IS_VALID_TEXTURE(decal.emissiveTexSrv))
            {
                emissiveSample *= SampleVirtualTexture2DGrad<float3>(decal.emissiveTexSrv, samplerId, decalUV, decalDdx, decalDdy, writeFeedback);
            }
            surface.emissive += emissiveSample * blend;
        }

        if (edgeBand > 1e-4f)
        {
            surface.emissive += decal.edgeEmissiveColor * (edgeBand * fadeWeight);
        }
    }
}
#endif // GHOST_LIT_HLSL

#endif // GHOST_DECAL_EVALUATION_HLSL
