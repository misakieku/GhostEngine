using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Core.Animation;

/// <summary>
/// Shared quaternion &amp; animation math primitives used across core, engine runtime, and bakers.
/// </summary>
public static class AnimationMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static quaternion NlerpShortest(quaternion a, quaternion b, float t)
    {
        var va = a.value;
        var vb = b.value;
        if (math.dot(va, vb) < 0.0f)
        {
            vb = -vb;
        }

        var v = math.lerp(va, vb, t);
        var lenSq = math.dot(v, v);
        return lenSq > 1e-12f ? new quaternion(v * math.rsqrt(lenSq)) : quaternion.identity;
    }
}

/// <summary>
/// Shared keyframe constant-track compression tolerances used consistently by FBX baking and offline retargeting.
/// </summary>
public readonly struct AnimationCompressionSettings
{
    public readonly float translationTolerance;
    public readonly float rotationTolerance;
    public readonly float scaleTolerance;

    public AnimationCompressionSettings(float translationTolerance, float rotationTolerance, float scaleTolerance)
    {
        this.translationTolerance = translationTolerance;
        this.rotationTolerance = rotationTolerance;
        this.scaleTolerance = scaleTolerance;
    }

    public static AnimationCompressionSettings Default => new(1e-5f, 1e-5f, 1e-5f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Vec3Close(float3 a, float3 b, float eps)
    {
        var d = a - b;
        return MathF.Abs(d.x) <= eps && MathF.Abs(d.y) <= eps && MathF.Abs(d.z) <= eps;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool QuatClose(quaternion a, quaternion b, float eps)
    {
        return MathF.Abs(math.dot(a.value, b.value)) >= (1.0f - eps);
    }

    public static bool IsConstantVec3(ReadOnlySpan<float3> samples, float eps)
    {
        if (samples.Length <= 1)
        {
            return true;
        }
        var first = samples[0];
        for (var i = 1; i < samples.Length; i++)
        {
            if (!Vec3Close(first, samples[i], eps))
            {
                return false;
            }
        }
        return true;
    }

    public static bool IsConstantQuat(ReadOnlySpan<quaternion> samples, float eps)
    {
        if (samples.Length <= 1)
        {
            return true;
        }
        var first = samples[0];
        for (var i = 1; i < samples.Length; i++)
        {
            if (!QuatClose(first, samples[i], eps))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Single-source-of-truth decoder for packed <c>.ganim</c> constant and sampled bone tracks
/// with full bounds validation and <see cref="TranslationRetargetMode"/> handling.
/// </summary>
public static unsafe class AnimationTrackCodec
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SampleTrack(
        in AnimationTrackHeader track,
        byte* pConst,
        int constLength,
        byte* pFrame,
        int frameLength,
        int f0,
        int f1,
        float alpha,
        TranslationRetargetMode retargetMode,
        float pelvisScale,
        ref float3 translation,
        ref quaternion rotation,
        ref float3 scale)
    {
        if (retargetMode != TranslationRetargetMode.Skeleton)
        {
            if ((track.flags & AnimationTrackFlags.TranslationConstant) != 0 && pConst != null && (long)track.translationOffset + sizeof(float3) <= constLength)
            {
                var tVal = Unsafe.ReadUnaligned<float3>(pConst + track.translationOffset);
                translation = retargetMode == TranslationRetargetMode.AnimationScaled ? (tVal * pelvisScale) : tVal;
            }
            else if ((track.flags & AnimationTrackFlags.TranslationSampled) != 0 && pFrame != null && (long)track.translationOffset + (long)(f1 + 1) * sizeof(float3) <= frameLength)
            {
                var basePtr = pFrame + track.translationOffset;
                var t0 = Unsafe.ReadUnaligned<float3>(basePtr + f0 * sizeof(float3));
                var tVal = (f0 == f1 || alpha <= 1e-6f) ? t0 : math.lerp(t0, Unsafe.ReadUnaligned<float3>(basePtr + f1 * sizeof(float3)), alpha);
                translation = retargetMode == TranslationRetargetMode.AnimationScaled ? (tVal * pelvisScale) : tVal;
            }
        }

        if ((track.flags & AnimationTrackFlags.RotationConstant) != 0 && pConst != null && (long)track.rotationOffset + sizeof(PackedQuaternion48) <= constLength)
        {
            rotation = Unsafe.ReadUnaligned<PackedQuaternion48>(pConst + track.rotationOffset).Unpack();
        }
        else if ((track.flags & AnimationTrackFlags.RotationSampled) != 0 && pFrame != null && (long)track.rotationOffset + (long)(f1 + 1) * sizeof(PackedQuaternion48) <= frameLength)
        {
            var basePtr = pFrame + track.rotationOffset;
            var q0 = Unsafe.ReadUnaligned<PackedQuaternion48>(basePtr + f0 * sizeof(PackedQuaternion48)).Unpack();
            rotation = (f0 == f1 || alpha <= 1e-6f) ? q0 : AnimationMath.NlerpShortest(q0, Unsafe.ReadUnaligned<PackedQuaternion48>(basePtr + f1 * sizeof(PackedQuaternion48)).Unpack(), alpha);
        }

        if ((track.flags & AnimationTrackFlags.ScaleConstant) != 0 && pConst != null && (long)track.scaleOffset + sizeof(float3) <= constLength)
        {
            scale = Unsafe.ReadUnaligned<float3>(pConst + track.scaleOffset);
        }
        else if ((track.flags & AnimationTrackFlags.ScaleSampled) != 0 && pFrame != null && (long)track.scaleOffset + (long)(f1 + 1) * sizeof(float3) <= frameLength)
        {
            var basePtr = pFrame + track.scaleOffset;
            var s0 = Unsafe.ReadUnaligned<float3>(basePtr + f0 * sizeof(float3));
            scale = (f0 == f1 || alpha <= 1e-6f) ? s0 : math.lerp(s0, Unsafe.ReadUnaligned<float3>(basePtr + f1 * sizeof(float3)), alpha);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SampleTrack(
        in AnimationTrackHeader track,
        ReadOnlySpan<byte> constData,
        ReadOnlySpan<byte> frameData,
        int f0,
        int f1,
        float alpha,
        TranslationRetargetMode retargetMode,
        float pelvisScale,
        ref float3 translation,
        ref quaternion rotation,
        ref float3 scale)
    {
        fixed (byte* pConst = constData)
        fixed (byte* pFrame = frameData)
        {
            SampleTrack(in track, pConst, constData.Length, pFrame, frameData.Length, f0, f1, alpha, retargetMode, pelvisScale, ref translation, ref rotation, ref scale);
        }
    }
}
