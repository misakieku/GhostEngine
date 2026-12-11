using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Volumes;

public enum TonemapMode : uint
{
    /// <summary>
    /// No tone mapping is applied. The output color values are linear and may exceed the displayable range.
    /// </summary>
    None,
    /// <summary>
    /// Applies AgX tone mapping.
    /// </summary>
    AgX,
}

/// <summary>
/// Specifies how Depth of Field computes the Circle of Confusion.
/// </summary>
public enum DepthOfFieldMode : uint
{
    /// <summary>
    /// Computes physical CoC using the active camera's focal length, aperture, sensor size, and focus distance.
    /// </summary>
    PhysicalCamera = 0,
    /// <summary>
    /// Uses manual near and far focus distance ranges.
    /// </summary>
    Manual = 1,
}

/// <summary>
/// Volume component controlling Temporal Anti-Aliasing (TAA).
/// </summary>
[VolumeComponent]
public partial struct TaaSettings
{
    // FIX: Currently when enable taa, contact shadow jitter too much, so disable it by default. We need to fix contact shadow jitter in the future.
    /// <summary>
    /// Enables or disables Temporal Anti-Aliasing and subpixel projection jitter.
    /// </summary>
    [Hardcut]
    public bool? enabled;

    /// <summary>
    /// Scale multiplier for Halton subpixel camera jitter [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? jitterScale;

    /// <summary>
    /// Base blend weight for the current frame [0.01..0.5] (lower = more temporal accumulation).
    /// </summary>
    [Slider(0.01, 0.5)]
    public float? baseBlendFactor;

    /// <summary>
    /// Variance clipping gamma controlling anti-ghosting tightness [0.75..2.5].
    /// </summary>
    [Slider(0.75, 2.5)]
    public float? historyClampGamma;

    public static TaaSettings Default => new()
    {
        enabled = true,
        jitterScale = 1.0f,
        baseBlendFactor = 0.08f,
        historyClampGamma = 1.25f,
    };
}

/// <summary>
/// Volume component controlling FidelityFX Contrast Adaptive Sharpening (CAS).
/// </summary>
[VolumeComponent]
public partial struct SharpenSettings
{
    /// <summary>
    /// Enables or disables Contrast Adaptive Sharpening.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Sharpening strength [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? intensity;

    public static SharpenSettings Default => new()
    {
        enabled = true,
        intensity = 0.25f,
    };
}

/// <summary>
/// Volume component controlling Bokeh Depth of Field.
/// </summary>
[VolumeComponent]
public partial struct DepthOfFieldSettings
{
    /// <summary>
    /// Enables or disables Depth of Field.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Selects between physical camera lens parameters and manual near/far ranges.
    /// </summary>
    [Hardcut]
    public DepthOfFieldMode? mode;

    /// <summary>
    /// Focus distance in meters (overrides camera focus distance if positive in physical mode, or sets manual center).
    /// </summary>
    public float? focusDistance;

    /// <summary>
    /// Lens f-stop aperture override when greater than 0 in physical mode.
    /// </summary>
    [Slider(0.0, 22.0)]
    public float? aperture;

    /// <summary>
    /// Focal length override in millimeters when greater than 0 in physical mode.
    /// </summary>
    [Slider(0.0, 200.0)]
    public float? focalLength;

    /// <summary>
    /// Manual mode: start distance (m) of the near out-of-focus region.
    /// </summary>
    public float? nearStart;

    /// <summary>
    /// Manual mode: end distance (m) where near blur reaches zero.
    /// </summary>
    public float? nearEnd;

    /// <summary>
    /// Manual mode: start distance (m) where far blur begins.
    /// </summary>
    public float? farStart;

    /// <summary>
    /// Manual mode: end distance (m) where far blur reaches maximum CoC.
    /// </summary>
    public float? farEnd;

    /// <summary>
    /// Maximum bokeh blur radius in half-resolution pixels [2..24].
    /// </summary>
    [Slider(2.0, 24.0)]
    public float? maxBokehRadius;

    /// <summary>
    /// Sample ring/tap density for bokeh gather [8..32].
    /// </summary>
    [Hardcut]
    [Slider(8, 32)]
    public int? sampleCount;

    public static DepthOfFieldSettings Default => new()
    {
        enabled = false,
        mode = DepthOfFieldMode.PhysicalCamera,
        focusDistance = 0.0f,
        aperture = 0.0f,
        focalLength = 0.0f,
        nearStart = 0.5f,
        nearEnd = 2.0f,
        farStart = 10.0f,
        farEnd = 40.0f,
        maxBokehRadius = 12.0f,
        sampleCount = 16,
    };
}

/// <summary>
/// Volume component controlling tile-based camera and per-object Motion Blur.
/// </summary>
[VolumeComponent]
public partial struct MotionBlurSettings
{
    /// <summary>
    /// Enables or disables Motion Blur.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Motion blur intensity multiplier [0..2].
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? intensity;

    /// <summary>
    /// Maximum blur velocity clamp in pixels [8..96].
    /// </summary>
    [Slider(8.0, 96.0)]
    public float? maxVelocityPixels;

    /// <summary>
    /// Number of gather samples along the velocity vector [5..19].
    /// </summary>
    [Hardcut]
    [Slider(5, 19)]
    public int? sampleCount;

    public static MotionBlurSettings Default => new()
    {
        enabled = false,
        intensity = 1.0f,
        maxVelocityPixels = 40.0f,
        sampleCount = 11,
    };
}

/// <summary>
/// Volume settings for bloom post-processing (threshold, intensity, scatter, tint, clamp, lens dirt).
/// </summary>
[VolumeComponent]
public partial struct BloomSettings
{
    /// <summary>
    /// Energy threshold above which pixels contribute to bloom. Null if not overridden.
    /// </summary>
    public float? threshold;

    /// <summary>
    /// Strength of the bloom effect. Null if not overridden.
    /// </summary>
    [Slider(0.0, 4.0)]
    public float? intensity;

    /// <summary>
    /// Extent of the bloom scatter across screen. Null if not overridden.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? scatter;

    /// <summary>
    /// Color tint applied to the bloom radiance. Null if not overridden.
    /// </summary>
    public float3? tint;

    /// <summary>
    /// Maximum brightness clamp to prevent fireflies. Hardcut property. Null if not overridden.
    /// </summary>
    [Hardcut]
    public float? clamp;

    /// <summary>
    /// Whether high-quality 13-tap filtering is enabled. Hardcut property. Null if not overridden.
    /// </summary>
    public bool? highQuality;

    /// <summary>
    /// Optional lens dirt texture modulated over bloom radiance.
    /// </summary>
    public Handle<GPUTexture>? dirtTexture;

    /// <summary>
    /// Intensity of the lens dirt mask.
    /// </summary>
    [Slider(0.0, 4.0)]
    public float? dirtIntensity;

    public static BloomSettings Default => new()
    {
        threshold = 0.9f,
        intensity = 1.0f,
        scatter = 0.7f,
        tint = new float3(1.0f, 1.0f, 1.0f),
        clamp = 65472.0f,
        highQuality = false,
        dirtTexture = Handle<GPUTexture>.Invalid,
        dirtIntensity = 0.0f,
    };
}

/// <summary>
/// Volume component controlling Screen-Space Lens Flare derived from bloom mip pyramids.
/// </summary>
[VolumeComponent]
public partial struct ScreenSpaceLensFlareSettings
{
    /// <summary>
    /// Enables or disables Screen-Space Lens Flare.
    /// </summary>
    public bool? enabled;

    /// <summary>
    /// Overall intensity multiplier of the lens flare effect.
    /// </summary>
    [Slider(0.0, 4.0)]
    public float? intensity;

    /// <summary>
    /// Brightness threshold above which bloom mip energy produces flares.
    /// </summary>
    public float? threshold;

    /// <summary>
    /// Global tint applied to screen-space lens flares.
    /// </summary>
    public float3? tint;

    /// <summary>
    /// Intensity of the primary inverted flare ghosts.
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? firstFlareIntensity;

    /// <summary>
    /// Intensity of secondary multi-ring flare ghosts.
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? secondaryFlareIntensity;

    /// <summary>
    /// Intensity of the circular lens halo.
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? haloIntensity;

    /// <summary>
    /// Scale of the circular lens halo.
    /// </summary>
    [Slider(0.2, 2.0)]
    public float? haloScale;

    /// <summary>
    /// Chromatic dispersion across flare samples [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? chromaticAberration;

    /// <summary>
    /// Intensity of directional anamorphic streaks [0..2].
    /// </summary>
    [Slider(0.0, 2.0)]
    public float? streakIntensity;

    /// <summary>
    /// Length of directional streaks [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? streakLength;

    /// <summary>
    /// Orientation of streaks (0 = horizontal, 0.5 = vertical).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? streakOrientation;

    /// <summary>
    /// Screen-edge vignette attenuation on flares [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? vignetteIntensity;

    public static ScreenSpaceLensFlareSettings Default => new()
    {
        enabled = false,
        intensity = 1.0f,
        threshold = 1.5f,
        tint = new float3(1.0f, 1.0f, 1.0f),
        firstFlareIntensity = 1.0f,
        secondaryFlareIntensity = 0.8f,
        haloIntensity = 0.5f,
        haloScale = 0.85f,
        chromaticAberration = 0.35f,
        streakIntensity = 0.5f,
        streakLength = 0.6f,
        streakOrientation = 0.0f,
        vignetteIntensity = 0.75f,
    };
}

/// <summary>
/// Volume component controlling baked 3D LUT Color Grading.
/// </summary>
[VolumeComponent]
public partial struct ColorGradingSettings
{
    /// <summary>
    /// Enables or disables 3D LUT Color Grading. When disabled, analytical tone mapping is applied directly in UberPost.
    /// </summary>
    [Hardcut]
    public bool? enabled;

    /// <summary>
    /// White balance temperature shift [-100..100].
    /// </summary>
    [Slider(-100.0, 100.0)]
    public float? temperature;

    /// <summary>
    /// White balance green/magenta tint shift [-100..100].
    /// </summary>
    [Slider(-100.0, 100.0)]
    public float? tint;

    /// <summary>
    /// Post-exposure adjustment in EV stops applied before grading.
    /// </summary>
    [Slider(-5.0, 5.0)]
    public float? postExposure;

    /// <summary>
    /// Overall contrast [-100..100].
    /// </summary>
    [Slider(-100.0, 100.0)]
    public float? contrast;

    /// <summary>
    /// Linear RGB color filter tint multiplied into color.
    /// </summary>
    public float3? colorFilter;

    /// <summary>
    /// Hue shift in degrees [-180..180].
    /// </summary>
    [Slider(-180.0, 180.0)]
    public float? hueShift;

    /// <summary>
    /// Saturation adjustment [-100..100].
    /// </summary>
    [Slider(-100.0, 100.0)]
    public float? saturation;

    /// <summary>
    /// Lift color/offset trackball (RGB + W offset).
    /// </summary>
    public float4? lift;

    /// <summary>
    /// Gamma power trackball (RGB + W offset).
    /// </summary>
    public float4? gamma;

    /// <summary>
    /// Gain multiplier trackball (RGB + W offset).
    /// </summary>
    public float4? gain;

    /// <summary>
    /// Shadows tonal range tint/offset.
    /// </summary>
    public float4? shadows;

    /// <summary>
    /// Midtones tonal range tint/offset.
    /// </summary>
    public float4? midtones;

    /// <summary>
    /// Highlights tonal range tint/offset.
    /// </summary>
    public float4? highlights;

    /// <summary>
    /// Luminance threshold where shadows end.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? shadowsStart;

    /// <summary>
    /// Luminance threshold where shadows transition out.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? shadowsEnd;

    /// <summary>
    /// Luminance threshold where highlights begin.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? highlightsStart;

    /// <summary>
    /// Luminance threshold where highlights reach full weight.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? highlightsEnd;

    /// <summary>
    /// Red output channel mixer weights (RGB).
    /// </summary>
    public float3? channelMixerRed;

    /// <summary>
    /// Green output channel mixer weights (RGB).
    /// </summary>
    public float3? channelMixerGreen;

    /// <summary>
    /// Blue output channel mixer weights (RGB).
    /// </summary>
    public float3? channelMixerBlue;

    /// <summary>
    /// Split toning shadow tint (linear RGB).
    /// </summary>
    public float3? splitToningShadows;

    /// <summary>
    /// Split toning highlight tint (linear RGB).
    /// </summary>
    public float3? splitToningHighlights;

    /// <summary>
    /// Split toning balance between shadows and highlights [-100..100].
    /// </summary>
    [Slider(-100.0, 100.0)]
    public float? splitToningBalance;

    /// <summary>
    /// Optional 3D LUT texture blended on top of graded color.
    /// </summary>
    public Handle<GPUTexture>? userLut;

    /// <summary>
    /// Blend contribution of <see cref="userLut"/> [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? userLutContribution;

    public static ColorGradingSettings Default => new()
    {
        enabled = false,
        temperature = 0.0f,
        tint = 0.0f,
        postExposure = 0.0f,
        contrast = 0.0f,
        colorFilter = new float3(1.0f, 1.0f, 1.0f),
        hueShift = 0.0f,
        saturation = 0.0f,
        lift = new float4(1.0f, 1.0f, 1.0f, 0.0f),
        gamma = new float4(1.0f, 1.0f, 1.0f, 0.0f),
        gain = new float4(1.0f, 1.0f, 1.0f, 0.0f),
        shadows = new float4(1.0f, 1.0f, 1.0f, 0.0f),
        midtones = new float4(1.0f, 1.0f, 1.0f, 0.0f),
        highlights = new float4(1.0f, 1.0f, 1.0f, 0.0f),
        shadowsStart = 0.0f,
        shadowsEnd = 0.3f,
        highlightsStart = 0.55f,
        highlightsEnd = 1.0f,
        channelMixerRed = new float3(1.0f, 0.0f, 0.0f),
        channelMixerGreen = new float3(0.0f, 1.0f, 0.0f),
        channelMixerBlue = new float3(0.0f, 0.0f, 1.0f),
        splitToningShadows = new float3(0.5f, 0.5f, 0.5f),
        splitToningHighlights = new float3(0.5f, 0.5f, 0.5f),
        splitToningBalance = 0.0f,
        userLut = Handle<GPUTexture>.Invalid,
        userLutContribution = 0.0f,
    };
}

/// <summary>
/// Volume component controlling radial Chromatic Aberration.
/// </summary>
[VolumeComponent]
public partial struct ChromaticAberrationSettings
{
    /// <summary>
    /// Radial dispersion strength [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? intensity;

    /// <summary>
    /// Maximum spectral sample count [3..12].
    /// </summary>
    [Hardcut]
    [Slider(3, 12)]
    public int? maxSamples;

    public static ChromaticAberrationSettings Default => new()
    {
        intensity = 0.0f,
        maxSamples = 6,
    };
}

/// <summary>
/// Volume component controlling screen Vignette.
/// </summary>
[VolumeComponent]
public partial struct VignetteSettings
{
    /// <summary>
    /// Vignette darkening strength [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? intensity;

    /// <summary>
    /// Vignette edge color in display sRGB/linear.
    /// </summary>
    public float3? color;

    /// <summary>
    /// Normalized screen-space center of the vignette.
    /// </summary>
    public float2? center;

    /// <summary>
    /// Smoothness of the vignette falloff [0.01..1].
    /// </summary>
    [Slider(0.01, 1.0)]
    public float? smoothness;

    /// <summary>
    /// Roundness factor [0..1] (1 = circular, 0 = aspect-matched).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? roundness;

    /// <summary>
    /// When true, enforces circular aspect-corrected vignette.
    /// </summary>
    public bool? rounded;

    public static VignetteSettings Default => new()
    {
        intensity = 0.0f,
        color = new float3(0.0f, 0.0f, 0.0f),
        center = new float2(0.5f, 0.5f),
        smoothness = 0.35f,
        roundness = 1.0f,
        rounded = false,
    };
}

/// <summary>
/// Volume component controlling animated Film Grain.
/// </summary>
[VolumeComponent]
public partial struct FilmGrainSettings
{
    /// <summary>
    /// Film grain strength [0..1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? intensity;

    /// <summary>
    /// Luminance response attenuation [0..1] (higher reduces grain in bright regions).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float? response;

    /// <summary>
    /// Grain texel size multiplier [0.5..3.0].
    /// </summary>
    [Slider(0.5, 3.0)]
    public float? size;

    public static FilmGrainSettings Default => new()
    {
        intensity = 0.0f,
        response = 0.8f,
        size = 1.0f,
    };
}

[VolumeComponent]
public partial struct TonemapSettings : IVolumeComponent<TonemapSettings>
{
    /// <summary>
    /// The tone mapping mode to use.
    /// </summary>
    public TonemapMode? mode;

    /// <summary>
    /// Whether to use punchy tone mapping in AgX mode.
    /// </summary>
    public bool? punchy;

    public static TonemapSettings Default => new TonemapSettings
    {
        mode = TonemapMode.AgX,
        punchy = true,
    };
}
