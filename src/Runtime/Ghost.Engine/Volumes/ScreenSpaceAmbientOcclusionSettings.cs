using Ghost.Core;

namespace Ghost.Engine.Volumes;

/// <summary>
/// Volume settings for screen-space Visibility Bitmask GTAO (ambient occlusion and bent normals).
/// </summary>
[VolumeComponent]
public partial struct ScreenSpaceAmbientOcclusionSettings : IVolumeComponent<ScreenSpaceAmbientOcclusionSettings>
{
    /// <summary>
    /// Enables or disables screen-space ambient occlusion.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Runs the visibility bitmask horizon trace at half resolution before bilateral upsampling and temporal accumulation.
    /// </summary>
    public bool? halfResolution;

    /// <summary>
    /// Controls the strength of the screen-space ambient occlusion darkening.
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? intensity;

    /// <summary>
    /// World-space sampling radius in meters.
    /// </summary>
    [Slider(0.1, 10.0)]
    public float? radius;

    /// <summary>
    /// World-space surface thickness heuristic in meters used to prevent thin-object over-occlusion.
    /// </summary>
    [Slider(0.05, 2.0)]
    public float? thickness;

    /// <summary>
    /// Number of azimuthal horizon slices evaluated per pixel.
    /// </summary>
    [Slider(1, 6)]
    public int? sliceCount;

    /// <summary>
    /// Number of horizon march steps per slice direction (positive and negative).
    /// </summary>
    [Slider(2, 8)]
    public int? stepsPerSide;

    /// <summary>
    /// Applies Jimenez multi-bounce colored ambient occlusion approximation using surface diffuse albedo.
    /// </summary>
    public bool? multiBounce;

    /// <summary>
    /// Strength of bent-normal / ambient-occlusion specular occlusion on indirect specular IBL.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? specularOcclusionStrength;

    /// <summary>
    /// Exponential temporal accumulation factor across frames (0 disables temporal blending).
    /// </summary>
    [Slider(0.0, 0.95)]
    public float? temporalBlend;

    public static ScreenSpaceAmbientOcclusionSettings Default => new ScreenSpaceAmbientOcclusionSettings
    {
        enabled = true,
        halfResolution = true,
        intensity = 1.0f,
        radius = 1.5f,
        thickness = 0.35f,
        sliceCount = 3,
        stepsPerSide = 6,
        multiBounce = true,
        specularOcclusionStrength = 1.0f,
        temporalBlend = 0.85f
    };
}
