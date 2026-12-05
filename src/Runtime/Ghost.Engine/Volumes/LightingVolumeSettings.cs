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

    public static ShadowSettings Default => new ShadowSettings
    {
        shadowMode = ShadowMode.ShadowMap,
        maxDistance = 400.0f,
        cascadeCount = 4,
        splits = new float3(0.1f, 0.3f, 0.6f),
        blends = new float4(0.1f, 0.2f, 0.3f, 0.4f),
        enableColoredShadows = true,
        coloredShadowMaxCascades = 2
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