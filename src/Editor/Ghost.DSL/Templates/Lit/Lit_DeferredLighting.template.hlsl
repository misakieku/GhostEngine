#ifndef GHOST_LIT_DEFERREDLIGHTING_TEMPLATE_HLSL
#define GHOST_LIT_DEFERREDLIGHTING_TEMPLATE_HLSL

#include "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl"

cbuffer PassProperties : register(b3, space0)
{
    DeferredLightingShaderProperties g_Properties;
};

#include "Lit/Lit_Common.template.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/ClassificationCommon.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/GBufferPacking.hlsl"
#include "EngineResources/Shaders/Material/Lit/LightLoop.hlsl"

[numthreads(CLASSIFICATION_TILE_SIZE, CLASSIFICATION_TILE_SIZE, 1)]
void CSMain(
    uint3 dispatchThreadId : SV_DispatchThreadID,
    uint3 groupID : SV_GroupID,
    uint3 groupThreadId : SV_GroupThreadID,
    uint groupIndex : SV_GroupIndex)
{
    // Shading model tile early-out via direct uniform load (avoids groupshared + barrier stall across all warps in the tile)
    uint tileIndex = groupID.y * g_Properties.tilesPerRow + groupID.x;
    if (IS_VALID_BUFFER(g_Properties.tileShadingModelMaskBufferIndex))
    {
        ByteAddressBuffer maskBuffer = GET_BUFFER(g_Properties.tileShadingModelMaskBufferIndex);
        uint tileMask = maskBuffer.Load(tileIndex * 4u);
        if ((tileMask & (1u << SHADING_MODEL_ID)) == 0u)
        {
            return;
        }
    }

    uint2 pixelCoord = groupID.xy * CLASSIFICATION_TILE_SIZE + groupThreadId.xy;
    if (pixelCoord.x >= (uint)g_ViewData.screenSize.x || pixelCoord.y >= (uint)g_ViewData.screenSize.y)
    {
        return;
    }

    // Sample Depth Buffer & Check Background
    Texture2D<float> depthTexture = GET_TEXTURE2D(g_Properties.depthTextureIndex);
    float depth = depthTexture[pixelCoord];
    if (depth <= 0.0f)
    {
        return;
    }

    // Check pixel shading model before fetching the remaining G-Buffer targets
    GBufferOutputs gbuffer = (GBufferOutputs)0;
    Texture2D<float4> gb2 = GET_TEXTURE2D(g_Properties.gbuffer2Srv);
    gbuffer.gbuffer2 = gb2[pixelCoord];

    uint pixelShadingModel = gbuffer.GetShadingModel();
    if (pixelShadingModel != 0u && pixelShadingModel != SHADING_MODEL_ID)
    {
        return;
    }

    // Read remaining G-Buffer targets except gbuffer3 (emissive is fetched after ExecuteLightLoop to shrink live ranges)
    Texture2D<float4> gb0 = GET_TEXTURE2D(g_Properties.gbuffer0Srv);
    Texture2D<float4> gb1 = GET_TEXTURE2D(g_Properties.gbuffer1Srv);
    Texture2D<uint> gb4 = GET_TEXTURE2D(g_Properties.gbuffer4Srv);
    gbuffer.gbuffer0 = gb0[pixelCoord];
    gbuffer.gbuffer1 = gb1[pixelCoord];
    gbuffer.gbuffer4 = gb4[pixelCoord];

    // Reconstruct World Position & View Vector
    float n = g_ViewData.nearClip;
    float f = g_ViewData.farClip;
    float zView = (n * f) / ((f - n) * depth + n);

    float m00 = g_ViewData.projectionMatrix[0][0];
    float m11 = g_ViewData.projectionMatrix[1][1];
    float2 ndc = float2(
        ((float(pixelCoord.x) + 0.5f) * g_ViewData.screenSize.z) * 2.0f - 1.0f,
        1.0f - ((float(pixelCoord.y) + 0.5f) * g_ViewData.screenSize.w) * 2.0f
    );
    float3 posVS = float3((ndc.x / m00) * zView, (ndc.y / m11) * zView, zView);
    float3 positionRWS = TransformViewToWorld(posVS);
    float3 V = GetWorldSpaceNormalizeViewDir(positionRWS);

    // Unpack Surface & BSDF Data
    SurfaceData surface = ExtractSurfaceData(gbuffer);

    DEFERREDLIGHTING_STRATEGY strategy = DEFERREDLIGHTING_STRATEGY::Create();
    BSDFData bsdf = strategy.GetBSDFData(positionRWS, gbuffer.GetTangent(surface.normalWS), surface);

    ShadingContext shadingCtx = (ShadingContext)0;
    shadingCtx.renderingLayerMask = gbuffer.GetRenderingLayerMask();
    shadingCtx.positionRWS = positionRWS;
    shadingCtx.normalWS = surface.normalWS;
    shadingCtx.positionNDC = ndc;
    shadingCtx.positionSS = pixelCoord;
    shadingCtx.tileCoord = groupID.xy;
    shadingCtx.depth = depth;
    shadingCtx.linearDepth = zView;

    // Execute Light Loop
    ByteAddressBuffer tileLightList = GET_BUFFER(g_Properties.tileLightListBufferIndex);
    FPTLLightGridPolicy lightGrid = FPTLLightGridPolicy::Create(tileLightList, g_Properties.tilesPerRow);
    LightLoopOutput light = ExecuteLightLoop<DEFERREDLIGHTING_STRATEGY, FPTLLightGridPolicy>(shadingCtx, bsdf, strategy, lightGrid, V);

    float3 finalColor = light.diffuse + light.specular;

    // Fetch emissive after the light loop so it does not stay live across direct/indirect lighting
    if (IS_VALID_TEXTURE(g_Properties.gbuffer3Srv))
    {
        Texture2D<float3> gb3 = GET_TEXTURE2D(g_Properties.gbuffer3Srv);
        float preExposure = GetViewPreExposure(g_Properties.persistentViewStateBufferSrv, g_Properties.viewId);
        finalColor += gb3[pixelCoord] * preExposure;
    }

    // Output to HDR Color Buffer
    RWTexture2D<float4> litColorTarget = GET_TEXTURE2D(g_Properties.litColorUav);
    litColorTarget[pixelCoord] = float4(finalColor, 1.0f);
}

#endif // GHOST_LIT_DEFERREDLIGHTING_TEMPLATE_HLSL

