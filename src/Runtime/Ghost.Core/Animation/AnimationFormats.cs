using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.Core.Animation;

/// <summary>
/// Affine math helpers for 3x4 bone matrices (<see cref="float3x4"/>: 4 column vectors, 48 bytes, matching DXC column-major layout).
/// </summary>
public static class AffineMatrix3x4
{
    public static readonly float3x4 Identity = new(
        new float3(1.0f, 0.0f, 0.0f),
        new float3(0.0f, 1.0f, 0.0f),
        new float3(0.0f, 0.0f, 1.0f),
        float3.zero);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3x4 FromFloat4x4(in float4x4 m)
    {
        return new float3x4(m.c0.xyz, m.c1.xyz, m.c2.xyz, m.c3.xyz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3x4 FromTRS(float3 translation, quaternion rotation, float3 scale)
    {
        var r = new float3x3(rotation);
        return new float3x4(r.c0 * scale.x, r.c1 * scale.y, r.c2 * scale.z, translation);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3x4 Multiply(in float3x4 a, in float3x4 b)
    {
        var c0 = a.c0 * b.c0.x + a.c1 * b.c0.y + a.c2 * b.c0.z;
        var c1 = a.c0 * b.c1.x + a.c1 * b.c1.y + a.c2 * b.c1.z;
        var c2 = a.c0 * b.c2.x + a.c1 * b.c2.y + a.c2 * b.c2.z;
        var c3 = a.c0 * b.c3.x + a.c1 * b.c3.y + a.c2 * b.c3.z + a.c3;
        return new float3x4(c0, c1, c2, c3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 TransformPoint(in float3x4 m, float3 p)
    {
        return m.c0 * p.x + m.c1 * p.y + m.c2 * p.z + m.c3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 TransformVector(in float3x4 m, float3 v)
    {
        return m.c0 * v.x + m.c1 * v.y + m.c2 * v.z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float4x4 ToFloat4x4(in float3x4 m)
    {
        return new float4x4(
            new float4(m.c0, 0.0f),
            new float4(m.c1, 0.0f),
            new float4(m.c2, 0.0f),
            new float4(m.c3, 1.0f));
    }
}

/// <summary>
/// Controls how bone translation tracks are applied when sharing clips across characters with different proportions (UE5-style).
/// </summary>
public enum TranslationRetargetMode : byte
{
    /// <summary>Use the target skeleton's bind-pose translation (preserves limb lengths).</summary>
    Skeleton = 0,
    /// <summary>Scale animation translation by target-to-source pelvis rest height ratio.</summary>
    AnimationScaled = 1,
    /// <summary>Use animation translation directly (root motion / animated props).</summary>
    Animation = 2,
}

/// <summary>
/// Per-bone conservative bind-pose AABB in bone local space, used for fast runtime dynamic bounds computation.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 32)]
public struct BoneLocalBounds
{
    public float3 min;
    public uint hasVertices;
    public float3 max;
    private uint _pad;
}

/// <summary>
/// Named attachment socket anchored to a skeleton bone.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 48)]
public struct SkeletonSocketDef
{
    public ulong nameHash;
    public float3 localPosition;
    public quaternion localRotation;
    public float3 localScale;
    public short boneIndex;
    private ushort _pad;
}

/// <summary>
/// Binary header for baked .gskel skeleton assets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 128)]
public struct SkeletonContentHeader
{
    public const uint MAGIC = 0x4C4B5347; // 'GSKL'
    public const uint VERSION = 1;

    public uint magic;
    public uint version;
    public int boneCount;
    public int socketCount;
    public uint flags;
    public int pelvisBoneIndex;
    public float pelvisRestHeight;
    private uint _reserved0;

    public long parentIndicesOffset;
    public long nameHashesOffset;
    public long refTranslationsOffset;
    public long refRotationsOffset;
    public long refScalesOffset;
    public long inverseBindMatricesOffset;
    public long retargetModesOffset;
    public long boneLocalBoundsOffset;
    public long socketsOffset;
    public long nameTableOffset;
    public long nameTableSize;
    private long _reserved1;
}

[Flags]
public enum AnimationClipFlags : uint
{
    None = 0,
    Looping = 1 << 0,
    Additive = 1 << 1,
    HasRootMotion = 1 << 2,
}

[Flags]
public enum AnimationTrackFlags : byte
{
    None = 0,
    TranslationConstant = 1 << 0,
    TranslationSampled = 1 << 1,
    RotationConstant = 1 << 2,
    RotationSampled = 1 << 3,
    ScaleConstant = 1 << 4,
    ScaleSampled = 1 << 5,
}

/// <summary>
/// Per-bone track descriptor inside a baked .ganim animation clip.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 32)]
public struct AnimationTrackHeader
{
    public ulong boneNameHash;
    public int targetBoneIndex;
    public AnimationTrackFlags flags;
    private byte _pad0;
    private ushort _pad1;
    public uint translationOffset;
    public uint rotationOffset;
    public uint scaleOffset;
    private uint _pad2;
}

/// <summary>
/// Frame-accurate animation event / notify stored inside a .ganim clip.
/// Supports both code-driven tags (<see cref="eventId"/> + <see cref="payload"/>) and data-driven references (<see cref="socketHash"/> + <see cref="assetGuid"/> + <see cref="param0"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 48)]
public struct AnimationNotifyDef
{
    public float time;
    public float duration;
    public ulong eventId;
    public ulong socketHash;
    public Guid assetGuid;
    public float param0;
    public uint payload;
}

/// <summary>
/// Binary header for baked .ganim animation clip assets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 128)]
public struct AnimationClipContentHeader
{
    public const uint MAGIC = 0x4D4E4147; // 'GANM'
    public const uint VERSION = 2;

    public uint magic;
    public uint version;
    public Guid skeletonGuid;
    public float duration;
    public float sampleRate;
    public int frameCount;
    public int trackCount;
    public int notifyCount;
    public AnimationClipFlags flags;
    public int rootBoneIndex;
    public float pelvisRestHeight;

    public long trackHeadersOffset;
    public long constantDataOffset;
    public long constantDataSize;
    public long frameDataOffset;
    public long frameDataSize;
    public long notifiesOffset;
    private long _reserved0;
    private long _reserved1;
}

public enum BlendSpaceKind : byte
{
    OneD = 1,
    TwoD = 2,
}

/// <summary>
/// Serialized sample entry inside a baked .gblend binary payload.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 32)]
public struct BlendSpaceSampleRecord
{
    public Guid clipGuid;
    public float x;
    public float y;
    public float rateScale;
    public float syncPhaseOffset;
}

/// <summary>
/// Binary header for baked .gblend animation blend-space assets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 64)]
public struct BlendSpaceContentHeader
{
    public const uint MAGIC = 0x444C4247; // 'GBLD'
    public const uint VERSION = 1;

    public uint magic;
    public uint version;
    public BlendSpaceKind kind;
    private byte _pad0;
    private ushort _pad1;
    public int sampleCount;
    public ulong paramXHash;
    public ulong paramYHash;
    public float minX;
    public float maxX;
    public float minY;
    public float maxY;
    public long samplesOffset;
    private long _reserved0;
}

/// <summary>
/// Smallest-three 48-bit (6-byte) quantized unit quaternion representation.
/// Layout: 2-bit dropped largest-component index + 3 x 15-bit signed normalized components (range [-1/sqrt(2), +1/sqrt(2)]).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 2, Size = 6)]
public struct PackedQuaternion48
{
    public ushort w0;
    public ushort w1;
    public ushort w2;

    private const float INV_SQRT2 = 0.7071067811865475244f;
    private const float SQRT2 = 1.4142135623730950488f;
    private const float QUANT_MAX = 32767.0f;
    private const float INV_QUANT_MAX = 1.0f / 32767.0f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PackedQuaternion48 Pack(quaternion q)
    {
        var v = q.value;
        var lenSq = math.dot(v, v);
        if (lenSq > 1e-12f)
        {
            v *= math.rsqrt(lenSq);
        }
        else
        {
            v = new float4(0.0f, 0.0f, 0.0f, 1.0f);
        }

        var ax = MathF.Abs(v.x);
        var ay = MathF.Abs(v.y);
        var az = MathF.Abs(v.z);
        var aw = MathF.Abs(v.w);

        uint largestIndex = 3u;
        var largestAbs = aw;
        if (ax > largestAbs) { largestAbs = ax; largestIndex = 0u; }
        if (ay > largestAbs) { largestAbs = ay; largestIndex = 1u; }
        if (az > largestAbs) { largestIndex = 2u; }

        var largestSign = largestIndex switch
        {
            0u => v.x < 0.0f ? -1.0f : 1.0f,
            1u => v.y < 0.0f ? -1.0f : 1.0f,
            2u => v.z < 0.0f ? -1.0f : 1.0f,
            _ => v.w < 0.0f ? -1.0f : 1.0f,
        };
        v *= largestSign;

        float c0, c1, c2;
        switch (largestIndex)
        {
            case 0u: c0 = v.y; c1 = v.z; c2 = v.w; break;
            case 1u: c0 = v.x; c1 = v.z; c2 = v.w; break;
            case 2u: c0 = v.x; c1 = v.y; c2 = v.w; break;
            default: c0 = v.x; c1 = v.y; c2 = v.z; break;
        }

        var q0 = QuantizeComponent(c0);
        var q1 = QuantizeComponent(c1);
        var q2 = QuantizeComponent(c2);

        // Pack: 2 bits largestIndex | 15 bits q0 | 15 bits q1 | 15 bits q2 (47 bits in 48 bits)
        var bits = (ulong)largestIndex | ((ulong)q0 << 2) | ((ulong)q1 << 17) | ((ulong)q2 << 32);
        return new PackedQuaternion48
        {
            w0 = (ushort)(bits & 0xFFFFu),
            w1 = (ushort)((bits >> 16) & 0xFFFFu),
            w2 = (ushort)((bits >> 32) & 0xFFFFu),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly quaternion Unpack()
    {
        var bits = (ulong)w0 | ((ulong)w1 << 16) | ((ulong)w2 << 32);
        var largestIndex = (uint)(bits & 0x3u);
        var q0 = (uint)((bits >> 2) & 0x7FFFu);
        var q1 = (uint)((bits >> 17) & 0x7FFFu);
        var q2 = (uint)((bits >> 32) & 0x7FFFu);

        var c0 = DequantizeComponent(q0);
        var c1 = DequantizeComponent(q1);
        var c2 = DequantizeComponent(q2);
        var rem = MathF.Sqrt(MathF.Max(0.0f, 1.0f - (c0 * c0 + c1 * c1 + c2 * c2)));

        return largestIndex switch
        {
            0u => new quaternion(rem, c0, c1, c2),
            1u => new quaternion(c0, rem, c1, c2),
            2u => new quaternion(c0, c1, rem, c2),
            _ => new quaternion(c0, c1, c2, rem),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint QuantizeComponent(float c)
    {
        var normalized = Math.Clamp((c * SQRT2) * 0.5f + 0.5f, 0.0f, 1.0f);
        return (uint)Math.Clamp((int)MathF.Round(normalized * QUANT_MAX), 0, 32767);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DequantizeComponent(uint q)
    {
        return (q * INV_QUANT_MAX * 2.0f - 1.0f) * INV_SQRT2;
    }
}

/// <summary>
/// Deterministic 64-bit FNV-1a hash helper for bone names, sockets, and animation notify/parameter identifiers.
/// </summary>
public static class AnimationNameHash
{
    private const ulong FNV_OFFSET_BASIS = 14695981039346656037ul;
    private const ulong FNV_PRIME = 1099511628211ul;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Hash(ReadOnlySpan<byte> utf8)
    {
        var hash = FNV_OFFSET_BASIS;
        for (var i = 0; i < utf8.Length; i++)
        {
            hash ^= utf8[i];
            hash *= FNV_PRIME;
        }
        return hash;
    }

    public static ulong Hash(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return 0ul;
        }

        var maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length);
        Span<byte> stackBuf = maxBytes <= 256 ? stackalloc byte[256] : new byte[maxBytes];
        var len = Encoding.UTF8.GetBytes(name, stackBuf);
        return Hash(stackBuf[..len]);
    }
}
