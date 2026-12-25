#ifndef GHOST_LIT_TEMPLATE_COMMON_HLSL
#define GHOST_LIT_TEMPLATE_COMMON_HLSL

// ============================================================
// GhostEngine LitTemplate - Common Definitions
// ============================================================

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/SpaceTransforms.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/GBufferPacking.hlsl"
#include "EngineResources/Shaders/MaterialContext.hlsl"
#include "EngineResources/Shaders/Material/Lit/Lit.hlsl"
#include "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl"

#if defined(GHOST_PASS_TRANSPARENTPREPASS) || defined(GHOST_PASS_TRANSPARENTFORWARD) || defined(GHOST_PASS_TRANSPARENTSHADOW) || defined(GHOST_PASS_TRANSPARENTPICKING) || defined(GHOST_PASS_TRANSPARENTDEPTHPOSTPASS)
struct TransparencyData
{
    float opacity;
    float3 transmittanceColor;
};
#endif

#if !defined(GHOST_PASS_DEFERREDLIGHTING) && !defined(GHOST_PASS_RISRESOLVESHADING)
$GHOST_PROPERTIES_STRUCT$
#endif

$GHOST_USER_HLSL$

// ============================================================
// Injection point fallbacks (suppressed when user overrides)
// ============================================================

#if defined(GHOST_PASS_VISIBILITY) || defined(GHOST_PASS_SHADOW) || defined(GHOST_PASS_VSMSHADOW)
#ifndef ALPHA_STRATEGY
#define ALPHA_STRATEGY DefaultAlphaStrategy
struct DefaultAlphaStrategy
{
    static DefaultAlphaStrategy Create()
    {
        return (DefaultAlphaStrategy) 0;
    }

    float GetAlphaCoverage(uint materialBufferIndex, float2 uv, bool writeFeedback = false)
    {
        return 1.0f;
    }
};
#endif
#endif

#if defined(GHOST_PASS_TRANSPARENTPREPASS) || defined(GHOST_PASS_TRANSPARENTFORWARD) || defined(GHOST_PASS_TRANSPARENTSHADOW) || defined(GHOST_PASS_TRANSPARENTPICKING) || defined(GHOST_PASS_TRANSPARENTDEPTHPOSTPASS)
#ifndef TRANSPARENCY_STRATEGY
#define TRANSPARENCY_STRATEGY DefaultTransparencyStrategy
struct DefaultTransparencyStrategy
{
    static DefaultTransparencyStrategy Create()
    {
        return (DefaultTransparencyStrategy)0;
    }

    TransparencyData GetTransparencyData(MaterialContext ctx, MaterialProperties props)
    {
        TransparencyData data;
        data.opacity = 1.0f;
        data.transmittanceColor = float3(1.0f, 1.0f, 1.0f);
        return data;
    }
};
#endif
#endif

#if defined(GHOST_PASS_DEFERREDTEXTURING) || defined(GHOST_PASS_TRANSPARENTFORWARD)
#ifndef DEFERREDTEXTURING_STRATEGY
#define DEFERREDTEXTURING_STRATEGY DefaultDeferredTexturingStrategy
struct DefaultDeferredTexturingStrategy
{
    static DefaultDeferredTexturingStrategy Create()
    {
        return (DefaultDeferredTexturingStrategy)0;
    }

    SurfaceData GetSurfaceData(MaterialContext ctx, MaterialProperties props)
    {
        SurfaceData surface = (SurfaceData) 0;
        surface.albedo = float3(0.73f, 0.73f, 0.73f);
        surface.normalWS = ctx.normalWS;
        surface.metallic = 0.0f;
        surface.roughness = 0.5f;
        surface.occlusion = 1.0f;
        surface.emissive = float3(0.0f, 0.0f, 0.0f);

        return surface;
    }
};
#endif
#endif

#if defined(GHOST_PASS_DEFERREDLIGHTING) || defined(GHOST_PASS_RISRESOLVESHADING) || defined(GHOST_PASS_TRANSPARENTFORWARD)
#ifndef DEFERREDLIGHTING_STRATEGY
#define DEFERREDLIGHTING_STRATEGY DefaultDeferredLightingStrategy
struct BSDFData
{
};

struct PreLightData
{
};

struct DefaultDeferredLightingStrategy
{
    static const uint ShadingModelID = 0u;

    static DefaultDeferredLightingStrategy Create()
    {
        return (DefaultDeferredLightingStrategy)0;
    }

    BSDFData GetBSDFData(float3 positionRWS, float3 T, SurfaceData surface)
    {
        return (BSDFData)0;
    }

    PreLightData GetPreLightData(ShadingContext ctx, float3 V, inout BSDFData bsdf)
    {
        return (PreLightData)0;
    }

    bool IsNonZeroBSDF(float3 V, float3 L, BSDFData bsdf)
    {
        return true;
    }

    void ClampRoughness(inout BSDFData bsdf, float minRoughness)
    {
    }

    DirectLighting EvaluateDirectLighting(BSDFData bsdf, PreLightData preLightData, float3 V, float3 L, float3 lightColor)
    {
        return (DirectLighting)0;
    }

    DirectLighting EvaluateAreaLighting(BSDFData bsdf, PreLightData preLightData, float3 V, GPUPunctualLight light, float3 unL, float3 lightColor, bool isRectLight, float halfLength, float halfHeight)
    {
        return (DirectLighting)0;
    }

    IndirectLighting EvaluateIndirectLighting(ShadingContext ctx, BSDFData bsdf, inout PreLightData preLightData, float3 V)
    {
        return (IndirectLighting)0;
    }

    LightLoopOutput PostEvaluateBSDF(ShadingContext ctx, AggregateLighting lighting, BSDFData bsdf, PreLightData preLightData, float3 V)
    {
        return (LightLoopOutput)0;
    }
};
#endif
#endif

#endif // GHOST_LIT_TEMPLATE_COMMON_HLSL
