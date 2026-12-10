using Ghost.Core;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Type of punctual (localized) light source.
/// </summary>
public enum PunctualLightType : byte
{
    Point = 0,
    Spot = 1
}

/// <summary>
/// Photometric unit used to author punctual light intensity.
/// </summary>
public enum PunctualLightUnit : byte
{
    Lumen = 0,
    Candela = 1,
    Ev100 = 2
}

/// <summary>
/// Component representing a localized punctual light source (Point or Spot).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PunctualLight : IComponentData
{
    /// <summary>
    /// Type of light (Point or Spot).
    /// </summary>
    public PunctualLightType type;

    /// <summary>
    /// Unit of <see cref="intensity"/>.
    /// </summary>
    public PunctualLightUnit unit;

    /// <summary>
    /// Linear RGB light color.
    /// </summary>
    [Color]
    public float3 color;

    /// <summary>
    /// Light intensity in the unit specified by <see cref="unit"/> (default Lumen).
    /// </summary>
    [Min(0.0)]
    public float intensity;

    /// <summary>
    /// Attenuation cutoff radius in meters.
    /// </summary>
    [Min(0.0)]
    public float range;

    /// <summary>
    /// Inner spot angle in radians (Spot light only).
    /// </summary>
    public float innerSpotAngle;

    /// <summary>
    /// Outer spot angle in radians (Spot light only).
    /// </summary>
    public float outerSpotAngle;

    /// <summary>
    /// Source radius in meters for specular GGX normalization and soft contact shadows.
    /// </summary>
    public float sourceRadius;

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
    /// Distance at which the light starts fading out.
    /// </summary>
    public float fadeDistance;

    /// <summary>
    /// Bitmask of rendering layers that this light affects. Only objects with matching rendering layers will be lit by this light.
    /// </summary>
    public RenderingLayerMask renderingLayerMask;

    /// <summary>
    /// Multiplier for volumetric fog scattering.
    /// </summary>
    public float volumetricScattering;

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
    /// Near plane distance for shadow mapping.
    /// </summary>
    public float nearPlane;

    /// <summary>
    /// Dimmer for the shadow contribution of this light.
    /// </summary>
    public float shadowDimmer;

    /// <summary>
    /// Distance at which the shadow starts fading out.
    /// </summary>
    public float shadowFadeDistance;

    /// <summary>
    /// The scale of the lod error when rendering the shadow.
    /// </summary>
    public float shadowLodErrorScale;

    /// <summary>
    /// Whether to use contact shadows for this light.
    /// </summary>
    public bool contactShadow;

    public static PunctualLight Default => CreatePoint(new float3(1.0f, 1.0f, 1.0f), 800.0f, 10.0f);

    public static PunctualLight CreatePoint(float3 color, float intensity, float range, uint shadowSize = 0, PunctualLightUnit unit = PunctualLightUnit.Lumen) => new()
    {
        type = PunctualLightType.Point,
        unit = unit,
        color = color,
        intensity = intensity,
        range = range,
        innerSpotAngle = 0.0f,
        outerSpotAngle = 0.0f,
        sourceRadius = 0.05f,
        nearPlane = 0.05f,
        fadeDistance = 1000.0f,
        volumetricScattering = 1.0f,
        shadowResolution = shadowSize,
        normalBias = 0.75f,
        depthBias = 0.5f,
        lightingDimmer = 1.0f,
        diffuseDimmer = 1.0f,
        specularDimmer = 1.0f,
        shadowDimmer = 1.0f,
        shadowFadeDistance = 1000.0f,
        shadowLodErrorScale = 1.0f,
        useShadowLayerMask = false,
        renderingLayerMask = RenderingLayerMask.All,
    };

    public static PunctualLight CreateSpot(float3 color, float intensity, float range, float innerAngleRad, float outerAngleRad, uint shadowSize = 0, PunctualLightUnit unit = PunctualLightUnit.Lumen) => new()
    {
        type = PunctualLightType.Spot,
        unit = unit,
        color = color,
        intensity = intensity,
        range = range,
        innerSpotAngle = innerAngleRad,
        outerSpotAngle = outerAngleRad,
        sourceRadius = 0.05f,
        nearPlane = 0.05f,
        fadeDistance = 1000.0f,
        volumetricScattering = 1.0f,
        shadowResolution = shadowSize,
        normalBias = 0.75f,
        depthBias = 0.5f,
        lightingDimmer = 1.0f,
        diffuseDimmer = 1.0f,
        specularDimmer = 1.0f,
        shadowDimmer = 1.0f,
        shadowFadeDistance = 1000.0f,
        shadowLodErrorScale = 1.0f,
        useShadowLayerMask = false,
        renderingLayerMask = RenderingLayerMask.All,
    };
}
