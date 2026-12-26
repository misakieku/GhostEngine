using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Core.Graphics;

/// <summary>
/// Static alpha-mask configuration evaluated by inline ray tracing (RIS, Realtime GI, RT AO/reflections).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct RTAlphaMaskDesc : IEquatable<RTAlphaMaskDesc>
{
    public const uint CHANNEL_MASK = 0x3u;
    public const uint FLAG_POINT_SAMPLE = 1u << 2;
    public const uint FLAG_INVERT = 1u << 3;
    public const uint FLAG_CLAMP = 1u << 4;

    public uint textureSrv;
    public uint flagsAndChannel;
    public float cutoff;
    public uint _pad0;
    public float4 uvScaleOffset;

    public readonly bool IsValid => textureSrv != 0u;
    public readonly uint Channel => flagsAndChannel & CHANNEL_MASK;
    public readonly bool PointSample => (flagsAndChannel & FLAG_POINT_SAMPLE) != 0u;
    public readonly bool Invert => (flagsAndChannel & FLAG_INVERT) != 0u;
    public readonly bool Clamp => (flagsAndChannel & FLAG_CLAMP) != 0u;

    public static RTAlphaMaskDesc Create(uint textureSrv, float cutoff = 0.5f, int channel = 3, float4? uvScaleOffset = null, bool pointSample = false, bool invert = false, bool clamp = false)
    {
        var flags = (uint)Math.Clamp(channel, 0, 3);
        if (pointSample)
        {
            flags |= FLAG_POINT_SAMPLE;
        }

        if (invert)
        {
            flags |= FLAG_INVERT;
        }

        if (clamp)
        {
            flags |= FLAG_CLAMP;
        }

        return new RTAlphaMaskDesc
        {
            textureSrv = textureSrv,
            flagsAndChannel = flags,
            cutoff = cutoff,
            uvScaleOffset = uvScaleOffset ?? new float4(1.0f, 1.0f, 0.0f, 0.0f)
        };
    }

    public readonly bool Equals(RTAlphaMaskDesc other)
    {
        return textureSrv == other.textureSrv
            && flagsAndChannel == other.flagsAndChannel
            && cutoff == other.cutoff
            && uvScaleOffset.Equals(other.uvScaleOffset);
    }

    public override readonly bool Equals(object? obj) => obj is RTAlphaMaskDesc other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(textureSrv, flagsAndChannel, cutoff, uvScaleOffset);
}
