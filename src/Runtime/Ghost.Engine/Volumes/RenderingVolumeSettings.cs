using Ghost.Core;

namespace Ghost.Engine.Volumes;

/// <summary>
/// Volume settings for Adaptive Volumetric Blended Order-Independent Transparency (AVBOIT) depth warping and shading.
/// </summary>
[VolumeComponent]
public partial struct OitSettings : IVolumeComponent<OitSettings>
{
    /// <summary>
    /// Exponential-to-linear curve factor for OIT depth warp mapping in meters.
    /// </summary>
    [Slider(0.1, 10.0)]
    public float? linearizationFactor;

    /// <summary>
    /// Maximum view-space distance (in meters) mapped into the OIT depth warp volume.
    /// </summary>
    [Slider(1.0, 1000.0)]
    public float? farPlane;

    /// <summary>
    /// Normalized transmittance threshold below which transparent slabs trigger full-res early-Z depth priming.
    /// </summary>
    [Slider(0.0, 0.1)]
    public float? zeroTransmittanceThreshold;

    /// <summary>
    /// Sample bias (in physical slices) applied when evaluating transmittance along the depth volume.
    /// </summary>
    [Slider(-4.0, 0.0)]
    public float? sampleBias;

    public static OitSettings Default => new OitSettings
    {
        linearizationFactor = 4.0f,
        farPlane = 500.0f,
        zeroTransmittanceThreshold = 0.005f,
        sampleBias = -2.0f
    };
}
