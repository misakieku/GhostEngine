using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPUDecalData.hlsl")]
[Flags]
public enum GPUDecalFlags : uint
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
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GPUDecalData.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct GPUDecal
{
    public float3 positionWS;
    public float fadeFactor;

    public float3 boxHalfExtentsWS;
    public uint flags;

    // Rows of world-to-decal-local rotation/scale transform mapping (posRWS - decalPosRWS) into [-0.5, 0.5]^3.
    public float4 worldToLocalRow0; // xyz = row0, w = uvScale.x
    public float4 worldToLocalRow1; // xyz = row1, w = uvScale.y
    public float4 worldToLocalRow2; // xyz = row2, w = angleFadeScale

    public float3 projectionAxisWS; // unit vector pointing opposite projection direction (+Z local forward -> -axis)
    public float angleFadeOffset;

    public float4 baseColor; // linear rgb + opacity multiplier

    public float3 emissiveColor; // pre-multiplied by emissive intensity
    public float fadeDistanceSq;

    public float2 uvOffset;
    public float normalScale;
    public float roughnessScale;

    public float metallicScale;
    public float occlusionScale;
    public float spreadProgress;
    public float edgeSoftness;

    public float3 edgeEmissiveColor;
    public float edgeEmissiveWidth;

    public uint albedoTexSrv;
    public uint normalTexSrv;
    public uint ormTexSrv;
    public uint emissiveTexSrv;

    public uint renderingLayerMask;
    public uint flipbookPacked; // bits 0..7 cols, 8..15 rows, 16..31 frameIndex
    public int sortOrder;
    public uint _pad0;
}

public struct DecalRequest
{
    public ulong entityKey;
    public GPUDecal decal;
    public Handle<GPUTexture> albedoMap;
    public Handle<GPUTexture> normalMap;
    public Handle<GPUTexture> ormMap;
    public Handle<GPUTexture> emissiveMap;
}
