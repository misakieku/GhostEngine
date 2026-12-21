using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPULightData.hlsl")]
public enum GPULightType
{
    Point,
    Spot,
    Rectangle,
    Tube,
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPULightData.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct GPUPunctualLight
{
    public float3 positionWS;
    public float range;

    public float3 color;
    public uint lightTypeAndShadowSize;  // bits 0..3: type (0=Point, 1=Spot), bits 4..31: shadow size

    public float3 directionWS;
    public float spotAngleScale;    // 1.0 / max(0.001, cosInner - cosOuter)

    public float3 rightWS;          // Area/Tube local X axis
    public uint contactShadow;

    public float3 upWS;             // Area local Y axis
    public uint renderingLayerMask;  // bitmask of rendering layers this light belongs to

    public float4 size;             // Used by area (X = length or width, Y = height, Z = CosBarnDoorAngle, W = BarnDoorLength) and punctual lights (X = radius)

    public float diffuseDimmer;
    public float specularDimmer;
    public float spotAngleOffset;   // -cosOuter * spotAngleScale
    public float invRangeSq;        // 1.0 / (range * range)

    public float lightDimmer;       // Light intensity scale;
    public float shadowDimmer;      // Shadow intensity scale;
    public float minRoughness;      // This is use to give a small "area" to punctual light, as if we have a light with a radius.
    public float fadeDistance;      // Distance at which the light starts fading out

    public float volumetricScattering;
    public float3 padding;
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPULightData.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct GPUDirectionalLight
{
    public float3 directionWS;
    public uint castShadows;

    public float3 color;
    public float angularDiameter;

    public float lightDimmer;       // Light intensity scale;
    public float shadowDimmer;      // Shadow intensity scale;
    public float diffuseDimmer;
    public float specularDimmer;

    public uint contactShadow;
    public uint renderingLayerMask;  // bitmask of rendering layers this light belongs to
    public float volumetricScattering;
    public float padding;
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPULightData.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct GPUShadowCullingData
{
    [GenerateAsHLSLType("float4", 6)]
    public Frustum planes;                  // Frustum planes for culling
    public float4 size;                     // x: shadow atlas size, y: atlas texel size, z: tile size, w: tile texel size
    public float4 lightPosRWSAndProj11;     // xyz: light position in RWS, w: proj11 (projectionMatrix[1][1])
    public float lodErrorThreshold;         // Coarse LOD error threshold for this shadow view
    public uint renderingLayerMask;         // bitmask of rendering layers this light belongs to
    public float2 padding;
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPULightData.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct GPUShadowSamplingData
{
    public float4x4 shadowViewProj;         // World to light clip space

    public float4 tileOffsetScale;          // xy: normalized atlas offset [0..1], zw: normalized atlas size [0..1]
    public float4 shadowProjection;         // x: proj.m00, y: proj.m11, z: proj.m22, w: proj.m23 (used for depth reconstruction in shader)
    public float4 size;                     // x: shadow atlas size, y: atlas texel size, z: tile size, w: tile texel size

    public float worldTexelSize;            // World space size of a texel in the shadow map
    public float normalBias;                // Normal bias for this shadow view
    public float slopeBias;                 // Slope based depth bias for this shadow view
    public float shadowFade;                // Distance fade attenuation [0..1]

    public float4 evsmParams;               // x: exponent * log2(e), y: lightLeakBias, z: varianceBias, w: blurPasses
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPULightData.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct GPUShadowViewData
{
    public GPUShadowCullingData cullingData;
    public GPUShadowSamplingData samplingData;
}

public struct ShadowData
{
    public float nearPlane;
    public float fadeDistance;
    public float lodErrorScale;
    public float normalBias;
    public float depthBias;
    public uint renderingLayerMask;
    public float2 areaSize;
    public float3 upWS;
    public float shadowConeAngle;
    public float evsmExponent;
    public float evsmLightLeakBias;
    public float evsmVarianceBias;
    public uint evsmBlurPasses;
}

public struct PunctualLightRequest
{
    public ulong entityKey;
    public GPUPunctualLight light;
    public ShadowData shadowData;
}

public struct DirectionalLightRequest
{
    public GPUDirectionalLight light;
    public ShadowData shadowData;
    public uint shadowSize;
    public uint pcssBlockerSampleCount;
    public uint pcssFilterSampleCount;
    public float pcssMaxPenumbraSize;
    public float pcssMaxSamplingDistance;
    public float pcssMinFilterSizeTexels;
}
