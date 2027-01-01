using Ghost.Core;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Channel and feature flags for a <see cref="Decal"/> projector.
/// </summary>
[Flags]
public enum DecalFlags : uint
{
    None = 0u,
    AffectAlbedo = 1u << 0,
    AffectNormal = 1u << 1,
    AffectRoughness = 1u << 2,
    AffectMetallic = 1u << 3,
    AffectOcclusion = 1u << 4,
    AffectEmissive = 1u << 5,
    AffectTransparentOpacity = 1u << 6,
    UseSpreadMaskInOrmAlpha = 1u << 7,
    UseFlipbook = 1u << 8,
    DefaultChannels = AffectAlbedo | AffectNormal | AffectRoughness | AffectMetallic | AffectOcclusion,
}

/// <summary>
/// Component representing a clustered box-projected PBR decal.
/// Projects along the entity's local +Z axis onto surfaces inside <see cref="size"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Decal : IComponentData
{
    /// <summary>
    /// Full local-space projection box dimensions (width, height, depth) in meters.
    /// </summary>
    public float3 size;

    /// <summary>
    /// Rendering layer bitmask selecting which opaque and transparent surfaces receive this decal.
    /// </summary>
    public RenderingLayerMask renderingLayerMask;

    /// <summary>
    /// Deterministic blend order. Lower values are applied first; higher values draw on top.
    /// </summary>
    public int sortOrder;

    /// <summary>
    /// Enabled decal channels and animation flags.
    /// </summary>
    public DecalFlags flags;

    /// <summary>
    /// Overall opacity fade factor in [0, 1].
    /// </summary>
    [Slider(0.0, 1.0)]
    public float fadeFactor;

    /// <summary>
    /// Maximum camera distance at which this decal is drawn in meters.
    /// </summary>
    [Min(0.0)]
    public float drawDistance;

    /// <summary>
    /// Cosine of the incidence angle where fade begins (1 = head-on, 0 = grazing). Values <= <see cref="angleFadeEnd"/> disable angle fade.
    /// </summary>
    public float angleFadeStart;

    /// <summary>
    /// Cosine of the incidence angle where the decal reaches zero opacity.
    /// </summary>
    public float angleFadeEnd;

    /// <summary>
    /// Linear RGBA color tint and opacity multiplier.
    /// </summary>
    [Color]
    public float4 baseColor;

    /// <summary>
    /// Decal UV tiling scale.
    /// </summary>
    public float2 uvScale;

    /// <summary>
    /// Decal UV offset.
    /// </summary>
    public float2 uvOffset;

    /// <summary>
    /// Normal map strength multiplier.
    /// </summary>
    [Slider(0.0, 8.0)]
    public float normalScale;

    /// <summary>
    /// Roughness value (when no ORM map is bound) or multiplier on ORM green channel.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float roughnessScale;

    /// <summary>
    /// Metallic value (when no ORM map is bound) or multiplier on ORM blue channel.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float metallicScale;

    /// <summary>
    /// Ambient occlusion value (when no ORM map is bound) or multiplier on ORM red channel.
    /// </summary>
    [Slider(0.0, 1.0)]
    public float occlusionScale;

    /// <summary>
    /// Linear emissive color.
    /// </summary>
    [HDRColor]
    public float3 emissiveColor;

    /// <summary>
    /// Emissive intensity multiplier.
    /// </summary>
    [Min(0.0)]
    public float emissiveIntensity;

    /// <summary>
    /// Albedo texture (RGB color, A opacity).
    /// </summary>
    public Handle<GPUTexture> albedoMap;

    /// <summary>
    /// Tangent-space normal map (RG XY normal, optional B mask).
    /// </summary>
    public Handle<GPUTexture> normalMap;

    /// <summary>
    /// Packed ORM + spread mask texture (R=AO, G=Roughness, B=Metallic, A=Spread/Dissolve height mask).
    /// </summary>
    public Handle<GPUTexture> ormMap;

    /// <summary>
    /// Optional emissive texture (RGB).
    /// </summary>
    public Handle<GPUTexture> emissiveMap;

    /// <summary>
    /// Flipbook grid column count (used when <see cref="DecalFlags.UseFlipbook"/> is set).
    /// </summary>
    public uint flipbookCols;

    /// <summary>
    /// Flipbook grid row count (used when <see cref="DecalFlags.UseFlipbook"/> is set).
    /// </summary>
    public uint flipbookRows;

    /// <summary>
    /// Zero-based flipbook frame index (truncated to integer in shader).
    /// </summary>
    public float flipbookFrame;

    /// <summary>
    /// Spread/dissolve reveal progress in [0, 1] when <see cref="DecalFlags.UseSpreadMaskInOrmAlpha"/> is set (1 = fully revealed).
    /// </summary>
    [Slider(0.0, 1.0)]
    public float spreadProgress;

    /// <summary>
    /// Softness width of the spread/dissolve edge transition.
    /// </summary>
    [Min(0.0)]
    public float edgeSoftness;

    /// <summary>
    /// Optional HDR emissive color along the dissolving/spreading edge band.
    /// </summary>
    [HDRColor]
    public float3 edgeEmissiveColor;

    /// <summary>
    /// Width of the glowing edge band around the dissolve threshold (0 disables edge glow).
    /// </summary>
    [Min(0.0)]
    public float edgeEmissiveWidth;

    public static Decal Default => new()
    {
        size = new float3(1.0f, 1.0f, 1.0f),
        renderingLayerMask = RenderingLayerMask.All,
        sortOrder = 0,
        flags = DecalFlags.DefaultChannels,
        fadeFactor = 1.0f,
        drawDistance = 100.0f,
        angleFadeStart = 0.5f,
        angleFadeEnd = 0.087f,
        baseColor = new float4(1.0f, 1.0f, 1.0f, 1.0f),
        uvScale = new float2(1.0f, 1.0f),
        uvOffset = float2.zero,
        normalScale = 1.0f,
        roughnessScale = 1.0f,
        metallicScale = 0.0f,
        occlusionScale = 1.0f,
        emissiveColor = float3.zero,
        emissiveIntensity = 0.0f,
        albedoMap = Handle<GPUTexture>.Invalid,
        normalMap = Handle<GPUTexture>.Invalid,
        ormMap = Handle<GPUTexture>.Invalid,
        emissiveMap = Handle<GPUTexture>.Invalid,
        flipbookCols = 1u,
        flipbookRows = 1u,
        flipbookFrame = 0.0f,
        spreadProgress = 1.0f,
        edgeSoftness = 0.05f,
        edgeEmissiveColor = float3.zero,
        edgeEmissiveWidth = 0.0f,
    };
}
