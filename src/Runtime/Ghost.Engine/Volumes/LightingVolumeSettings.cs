using Ghost.Core;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Volumes;

public enum ShadowMode
{
    /// <summary>
    /// No shadows are rendered.
    /// </summary>
    None,
    /// <summary>
    /// Shadows are rendered using shadow maps.
    /// </summary>
    ShadowMap,
    /// <summary>
    /// Shadows are rendered using ray tracing.
    /// </summary>
    RayTraced,
    /// <summary>
    /// Shadows are rendered using virtual shadow maps.
    /// </summary>
    VirtualShadowMap,
}

[VolumeComponent]
public partial struct ShadowSettings
{
    /// <summary>
    /// Specifies the shadow rendering mode.
    /// </summary>
    public ShadowMode? shadowMode;

    /// <summary>
    /// Specifies the maximum distance at which shadows are rendered.
    /// </summary>
    public float? maxDistance;

    /// <summary>
    /// Specifies the number of cascades used for shadow mapping.
    /// </summary>
    [Hardcut]
    public int? cascadeCount;
    /// <summary>
    /// Specifies the split distances (percentages) for each cascade in shadow mapping.
    /// </summary>
    public float3? splits;
    /// <summary>
    /// Specifies the blend distances (percentages) for each cascade in shadow mapping.
    /// </summary>
    public float4? blends;

    /// <summary>
    /// Enables or disables colored transparent directional shadows.
    /// </summary>
    [Hardcut]
    public bool? enableColoredShadows;

    /// <summary>
    /// Specifies the maximum number of near cascades that render colored transparent shadows (1 to 4).
    /// </summary>
    [Hardcut]
    public int? coloredShadowMaxCascades;

    /// <summary>
    /// Resolution LOD bias applied during Virtual Shadow Map page marking.
    /// </summary>
    [Slider(-4.0, 4.0)]
    public float? vsmResolutionLodBias;

    /// <summary>
    /// CLOD geometric error multiplier for Virtual Shadow Map meshlet selection. Values below 1.0 force finer shadow LODs to prevent main-camera vs. VSM LOD mismatch self-shadowing.
    /// </summary>
    [Slider(0.1, 4.0)]
    public float? vsmLodErrorScale;

    /// <summary>
    /// Camera-pixel-scaled receiver normal bias multiplier for Virtual Shadow Maps.
    /// </summary>
    [Slider(0.0, 8.0)]
    public float? vsmNormalBiasScale;

    /// <summary>
    /// Length of the screen-space smart shadow bias ray (as a fraction of view depth) traced away from the normal-biased receiver before VSM lookup. Set 0 to disable.
    /// </summary>
    [Slider(0.0, 0.25)]
    public float? vsmScreenRayLength;

    /// <summary>
    /// Number of stochastic directional SMRT rays traced per pixel for Virtual Shadow Maps.
    /// </summary>
    [Slider(1, 16)]
    public uint? vsmSmrtRayCount;

    /// <summary>
    /// Number of quadratic depth march steps taken per SMRT ray.
    /// </summary>
    [Slider(2, 16)]
    public uint? vsmSmrtSamplesPerRay;

    /// <summary>
    /// Ray index after which wave-coherent all-hit early-out triggers in deep umbra regions (0 disables adaptive early-out).
    /// </summary>
    [Slider(0, 8)]
    public uint? vsmSmrtAdaptiveRayCount;

    /// <summary>
    /// SMRT ray length as a fraction of camera distance (matches UE5 r.Shadow.Virtual.SMRT.RayLengthScaleDirectional). Controls maximum penumbra span and contact stability.
    /// </summary>
    [Slider(0.05, 5.0)]
    public float? vsmSmrtRayLengthScale;

    /// <summary>
    /// Per-ray UV texel dither scale used to soften VSM shadow texel aliasing across clipmap levels (matches UE5 r.Shadow.Virtual.SMRT.TexelDitherScaleDirectional).
    /// </summary>
    [Slider(0.0, 4.0)]
    public float? vsmSmrtTexelDitherScale;

    /// <summary>
    /// Maximum depth slope (meters per unit ray time) used when extrapolating past foreground silhouettes to avoid SMRT fake hits (0.05m matches UE5's 5cm default).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? vsmSmrtExtrapolateSlope;

    /// <summary>
    /// Highest directional VSM clipmap level that tracks per-frame dynamic/animated casters. Coarser clipmaps treat dynamic/skinned casters as static and skip VSM skinning.
    /// </summary>
    [Hardcut]
    [Slider(0, 22)]
    public uint? vsmMaxDynamicClipmapLevel;

    public static ShadowSettings Default => new ShadowSettings
    {
        shadowMode = ShadowMode.ShadowMap,
        maxDistance = 400.0f,
        cascadeCount = 4,
        splits = new float3(0.1f, 0.3f, 0.6f),
        blends = new float4(0.1f, 0.2f, 0.3f, 0.4f),
        enableColoredShadows = true,
        coloredShadowMaxCascades = 2,
        vsmResolutionLodBias = 0.0f,
        vsmLodErrorScale = 0.5f,
        vsmNormalBiasScale = 1.5f,
        vsmScreenRayLength = 0.015f,
        vsmSmrtRayCount = 8u,
        vsmSmrtSamplesPerRay = 8u,
        vsmSmrtAdaptiveRayCount = 1u,
        vsmSmrtRayLengthScale = 1.5f,
        vsmSmrtTexelDitherScale = 2.0f,
        vsmSmrtExtrapolateSlope = 0.05f,
        vsmMaxDynamicClipmapLevel = 5u
    };
}

[VolumeComponent]
public partial struct ContactShadowSettings : IVolumeComponent<ContactShadowSettings>
{
    /// <summary>
    /// Specifies whether contact shadows are enabled.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Specifies the maximum world-space distance at which contact shadows are traced.
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? maxDistance;

    /// <summary>
    /// Specifies the base ray march step count (multiplied by 3 for HZB tracing).
    /// </summary>
    [Hardcut]
    [Slider(16, 512)]
    public int? steps;

    /// <summary>
    /// Specifies the surface thickness in meters near the ray origin to bridge close-range proxy BLAS gaps.
    /// </summary>
    [Slider(0.0, 0.25)]
    public float? nearThickness;

    /// <summary>
    /// Specifies the ray travel distance in meters over which thickness fades from near to depth-relative.
    /// </summary>
    [Slider(0.0, 0.5)]
    public float? nearThicknessDistance;

    /// <summary>
    /// Specifies the depth-relative thickness factor applied along the far portion of the contact ray.
    /// </summary>
    [Slider(0.001, 0.05)]
    public float? relativeThickness;

    /// <summary>
    /// Specifies the maximum thickness cap in meters for distant depth hits.
    /// </summary>
    [Slider(0.01, 0.5)]
    public float? maxThickness;

    public static ContactShadowSettings Default => new ContactShadowSettings
    {
        enabled = true,
        maxDistance = 0.5f,
        steps = 32,
        nearThickness = 0.04f,
        nearThicknessDistance = 0.10f,
        relativeThickness = 0.01f,
        maxThickness = 0.15f
    };
}

/// <summary>
/// Volume settings for voxel-based (froxel) volumetric fog.
/// </summary>
[VolumeComponent]
public partial struct VolumetricFogSettings : IVolumeComponent<VolumetricFogSettings>
{
    /// <summary>
    /// Enables or disables volumetric fog.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Maximum view-space distance (in meters) covered by the volumetric fog froxel grid.
    /// </summary>
    [Slider(10.0, 500.0)]
    public float? maxDistance;

    /// <summary>
    /// Exponent controlling depth slice distribution along the view frustum (1.0 is pure exponential).
    /// </summary>
    [Hardcut]
    [Slider(0.25, 4.0)]
    public float? depthDistribution;

    /// <summary>
    /// Single-scattering RGB albedo of the fog medium.
    /// </summary>
    public float3? albedo;

    /// <summary>
    /// Base extinction coefficient (density) in 1/meters at and below <see cref="baseHeight"/>.
    /// </summary>
    [Slider(0.0, 0.25)]
    public float? extinction;

    /// <summary>
    /// Henyey-Greenstein phase anisotropy factor (-0.9 back-scattering to +0.9 forward-scattering).
    /// </summary>
    [Slider(-0.9, 0.9)]
    public float? anisotropy;

    /// <summary>
    /// World-space Y height at which exponential height falloff begins.
    /// </summary>
    public float? baseHeight;

    /// <summary>
    /// Exponential height decay rate (1/meters) above <see cref="baseHeight"/>.
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? heightFalloff;

    /// <summary>
    /// Multiplier applied to sky irradiance ambient in-scattering in the fog.
    /// </summary>
    [Slider(0.0, 4.0)]
    public float? ambientIntensity;

    /// <summary>
    /// Factor controlling how strongly distant fog attenuates and scatters over the skybox (0 = none, 1 = full).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? skyFogFactor;

    /// <summary>
    /// Temporal reprojection blend factor for stabilizing voxel lighting across frames.
    /// </summary>
    [Slider(0.0, 0.98)]
    public float? temporalBlend;

    /// <summary>
    /// Intensity of screen-space multiple scattering blur driven by fog opacity (0 disables the pass).
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? multipleScatteringIntensity;

    public static VolumetricFogSettings Default => new VolumetricFogSettings
    {
        enabled = false,
        maxDistance = 150.0f,
        depthDistribution = 1.0f,
        albedo = new float3(0.85f, 0.88f, 0.92f),
        extinction = 0.005f,
        anisotropy = 0.5f,
        baseHeight = 0.0f,
        heightFalloff = 0.1f,
        ambientIntensity = 1.0f,
        skyFogFactor = 0.5f,
        temporalBlend = 0.9f,
        multipleScatteringIntensity = 0.0f
    };
}