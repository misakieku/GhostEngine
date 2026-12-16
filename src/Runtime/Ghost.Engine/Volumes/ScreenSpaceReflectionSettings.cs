using Ghost.Core;

namespace Ghost.Engine.Volumes;

/// <summary>
/// Volume settings for stochastic HZB screen-space reflections (SSR).
/// </summary>
[VolumeComponent]
public partial struct ScreenSpaceReflectionSettings : IVolumeComponent<ScreenSpaceReflectionSettings>
{
    /// <summary>
    /// Enables or disables screen-space reflections.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Traces SSR rays at half resolution before spatial reuse and full-resolution temporal resolve.
    /// </summary>
    public bool? halfResolution;

    /// <summary>
    /// Maximum perceptual roughness above which SSR fades out completely to environment IBL.
    /// </summary>
    [Slider(0.05, 1.0)]
    public float? maxRoughness;

    /// <summary>
    /// Perceptual roughness at which SSR begins fading smoothly toward environment IBL.
    /// </summary>
    [Slider(0.05, 0.95)]
    public float? roughnessFadeStart;

    /// <summary>
    /// Maximum hierarchical HZB ray march steps per reflection ray.
    /// </summary>
    [Slider(16, 128)]
    public int? maxSteps;

    /// <summary>
    /// Maximum world-space ray travel distance in meters.
    /// </summary>
    [Slider(5.0, 200.0)]
    public float? maxDistance;

    /// <summary>
    /// Proportional depth-buffer thickness tolerance for HZB intersection validation (HDRP convention, 0.01 - 0.5).
    /// </summary>
    [Slider(0.01, 0.5)]
    public float? depthThickness;

    /// <summary>
    /// Exponential temporal accumulation factor for opaque SSR.
    /// </summary>
    [Slider(0.0, 0.95)]
    public float? temporalBlend;

    /// <summary>
    /// GGX importance-sampling tail bias (0 = unbiased full lobe, higher trims grazing tail noise).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? brdfBias;

    /// <summary>
    /// Screen-edge UV fade margin in normalized UV units.
    /// </summary>
    [Slider(0.01, 0.3)]
    public float? edgeFade;

    /// <summary>
    /// Enables inline HZB SSR inside the forward transparent OIT pass.
    /// </summary>
    public bool? enableTransparentSSR;

    public static ScreenSpaceReflectionSettings Default => new ScreenSpaceReflectionSettings
    {
        enabled = true,
        halfResolution = true,
        maxRoughness = 0.65f,
        roughnessFadeStart = 0.45f,
        maxSteps = 48,
        maxDistance = 60.0f,
        depthThickness = 0.05f,
        temporalBlend = 0.90f,
        brdfBias = 0.85f,
        edgeFade = 0.08f,
        enableTransparentSSR = true
    };
}
