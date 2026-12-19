using Ghost.Core;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Component representing a directional light source (Sun/Moon/Celestial body).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DirectionalLight : IComponentData
{
    /// <summary>
    /// Linear RGB light color.
    /// </summary>
    [Color]
    public float3 color;

    /// <summary>
    /// Illuminance in Lux (lm/m^2). Default sun daylight is ~100,000 lx.
    /// </summary>
    [Min(0.0)]
    public float intensity;

    /// <summary>
    /// Sun disk angular diameter in radians (e.g., ~0.53° for Sun ≈ 0.00925 rad).
    /// </summary>
    [Min(0.0)]
    public float sunDiskAngularDiameter;

    /// <summary>
    /// Dimmer for the overall lighting contribution of this light.
    /// </summary>
    public float lightingDimmer;

    /// <summary>
    /// Dimmer for the diffuse lighting contribution of this light.
    /// </summary>
    public float diffuseDimmer;

    /// <summary>
    /// Dimmer for the specular lighting contribution of this light.
    /// </summary>
    public float specularDimmer;

    /// <summary>
    /// Bitmask of rendering layers that this light affects. Only objects with matching rendering layers will be lit by this light.
    /// </summary>
    public RenderingLayerMask renderingLayerMask;

    /// <summary>
    /// Multiplier for atmospheric / volumetric fog god-rays and in-scattering.
    /// </summary>
    public float volumetricScattering;

    /// <summary>
    /// True if this light drives physical atmospheric Rayleigh/Mie sky scattering.
    /// </summary>
    public bool affectAtmosphere;

    /// <summary>
    /// Resolution of the shadow map tile in the shadow atlas (e.g. 256, 512). 0 means no shadow.
    /// </summary>
    public uint shadowResolution;

    /// <summary>
    /// Whether to use a dedicated rendering layer mask for shadow casting.
    /// </summary>
    public bool useShadowLayerMask;

    /// <summary>
    /// Bitmask of rendering layers that this light casts shadows on. Only objects with matching rendering layers will cast shadows from this light.
    /// </summary>
    /// <remarks>
    /// <see cref="DirectLightingMode.Stochastic"/> currently does not support shadow layer masks and will ignore this value.
    /// </remarks>
    public RenderingLayerMask shadowLayerMask;

    /// <summary>
    /// Normal bias for shadow mapping.
    /// </summary>
    public float normalBias;

    /// <summary>
    /// Depth bias for shadow mapping.
    /// </summary>
    public float depthBias;

    /// <summary>
    /// Dimmer for the shadow contribution of this light.
    /// </summary>
    public float shadowDimmer;

    /// <summary>
    /// The scale of the lod error when rendering the shadow.
    /// </summary>
    public float shadowLodErrorScale;

    /// <summary>
    /// Whether to use contact shadows for this light.
    /// </summary>
    public bool contactShadow;

    /// <summary>
    /// Number of blocker search samples used by directional PCSS shadows (1 to 64).
    /// </summary>
    public uint pcssBlockerSampleCount;

    /// <summary>
    /// Number of PCF filtering samples used by directional PCSS shadows (1 to 64).
    /// </summary>
    public uint pcssFilterSampleCount;

    /// <summary>
    /// Maximum world-space penumbra size in meters for directional PCSS shadows.
    /// </summary>
    [Min(0.0)]
    public float pcssMaxPenumbraSize;

    /// <summary>
    /// Maximum world-space sampling cone Z distance in meters for directional PCSS shadows.
    /// </summary>
    [Min(0.0)]
    public float pcssMaxSamplingDistance;

    /// <summary>
    /// Minimum filter radius in shadow map texels for directional PCSS shadows.
    /// </summary>
    [Min(0.0)]
    public float pcssMinFilterSizeTexels;

    public static DirectionalLight Default => new()
    {
        color = new float3(1.0f, 1.0f, 1.0f),
        intensity = 100_000.0f,
        sunDiskAngularDiameter = 0.00925f,
        lightingDimmer = 1.0f,
        diffuseDimmer = 1.0f,
        specularDimmer = 1.0f,
        renderingLayerMask = RenderingLayerMask.All,
        volumetricScattering = 1.0f,
        affectAtmosphere = true,
        shadowResolution = 0,
        shadowLayerMask = RenderingLayerMask.All,
        normalBias = 1.0f,
        depthBias = 0.75f,
        shadowDimmer = 1.0f,
        shadowLodErrorScale = 1.0f,
        contactShadow = false,
        pcssBlockerSampleCount = 24u,
        pcssFilterSampleCount = 16u,
        pcssMaxPenumbraSize = 0.56f,
        pcssMaxSamplingDistance = 0.5f,
        pcssMinFilterSizeTexels = 1.5f,
    };
}
