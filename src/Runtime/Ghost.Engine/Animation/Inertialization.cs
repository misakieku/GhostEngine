using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Unmanaged per-animator inertialization state (Bollo 2018 / UE5 quintic Hermite decay).
/// Smoothly blends away pose discontinuities across arbitrary clip or controller transitions
/// without ever evaluating two source animations simultaneously.
/// </summary>
public struct InertializationBuffer : IDisposable
{
    public UnsafeArray<float3> prevT;
    public UnsafeArray<quaternion> prevR;
    public UnsafeArray<float3> prevS;

    public UnsafeArray<float3> velT;
    public UnsafeArray<float3> velAng;
    public UnsafeArray<float3> velS;

    public UnsafeArray<float3> offsetT;
    public UnsafeArray<float3> offsetAng;
    public UnsafeArray<float3> offsetS;

    public UnsafeArray<float3> offsetVelT;
    public UnsafeArray<float3> offsetVelAng;
    public UnsafeArray<float3> offsetVelS;

    public int boneCount;
    public float remainingDuration;
    public float totalDuration;
    public float pendingRequestDuration;
    public byte hasPrevPose;

    private const float MAX_LINEAR_VEL = 50.0f;
    private const float MAX_ANGULAR_VEL = 30.0f;

    public readonly bool IsCreated => prevT.IsCreated && boneCount > 0;
    public readonly bool IsActive => remainingDuration > 1e-5f;

    public void Allocate(int count, AllocationHandle allocationHandle = default)
    {
        if (IsCreated && boneCount == count)
        {
            return;
        }

        Dispose();
        if (count <= 0)
        {
            return;
        }

        var alloc = allocationHandle.IsValid ? allocationHandle : AllocationHandle.Persistent;
        prevT = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        prevR = new UnsafeArray<quaternion>(count, alloc, AllocationOption.Clear);
        prevS = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);

        velT = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        velAng = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        velS = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);

        offsetT = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        offsetAng = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        offsetS = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);

        offsetVelT = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        offsetVelAng = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);
        offsetVelS = new UnsafeArray<float3>(count, alloc, AllocationOption.Clear);

        boneCount = count;
        remainingDuration = 0.0f;
        totalDuration = 0.0f;
        pendingRequestDuration = 0.0f;
        hasPrevPose = 0;
    }

    /// <summary>
    /// Requests a smooth inertialized transition of <paramref name="duration"/> seconds starting on the next evaluation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Request(float duration)
    {
        if (duration <= 1e-4f)
        {
            return;
        }

        if (pendingRequestDuration <= 1e-4f || duration < pendingRequestDuration)
        {
            pendingRequestDuration = duration;
        }
    }

    /// <summary>
    /// Resets stored history so the next frame snaps cleanly without blending from stale poses.
    /// </summary>
    public void Reset()
    {
        remainingDuration = 0.0f;
        totalDuration = 0.0f;
        pendingRequestDuration = 0.0f;
        hasPrevPose = 0;
    }

    /// <summary>
    /// Applies any pending or active inertialization offset onto <paramref name="pose"/> in-place
    /// and updates the velocity history for future cuts.
    /// </summary>
    public void ApplyAndUpdate(PoseView pose, float deltaTime)
    {
        var n = Math.Min(boneCount, pose.BoneCount);
        if (n <= 0 || !IsCreated)
        {
            return;
        }

        if (hasPrevPose == 0)
        {
            for (var i = 0; i < n; i++)
            {
                prevT[i] = pose.Translations[i];
                prevR[i] = pose.Rotations[i];
                prevS[i] = pose.Scales[i];
                velT[i] = float3.zero;
                velAng[i] = float3.zero;
                velS[i] = float3.zero;
            }
            hasPrevPose = 1;
            pendingRequestDuration = 0.0f;
            remainingDuration = 0.0f;
            totalDuration = 0.0f;
            return;
        }

        if (pendingRequestDuration > 1e-4f)
        {
            for (var i = 0; i < n; i++)
            {
                offsetT[i] = prevT[i] - pose.Translations[i];
                offsetVelT[i] = velT[i];

                var deltaQ = math.mul(prevR[i], math.conjugate(pose.Rotations[i]));
                offsetAng[i] = AnimationPoseMath.QuatToRotationVector(deltaQ);
                offsetVelAng[i] = velAng[i];

                offsetS[i] = prevS[i] - pose.Scales[i];
                offsetVelS[i] = velS[i];
            }

            totalDuration = pendingRequestDuration;
            remainingDuration = pendingRequestDuration;
            pendingRequestDuration = 0.0f;
        }

        if (remainingDuration > 1e-5f)
        {
            var dt = Math.Max(0.0f, deltaTime);
            remainingDuration = Math.Max(0.0f, remainingDuration - dt);
            var elapsed = totalDuration - remainingDuration;

            if (remainingDuration > 1e-5f && elapsed < totalDuration)
            {
                for (var i = 0; i < n; i++)
                {
                    var decT = EvaluateQuintic3(offsetT[i], offsetVelT[i], elapsed, totalDuration);
                    var decAng = EvaluateQuintic3(offsetAng[i], offsetVelAng[i], elapsed, totalDuration);
                    var decS = EvaluateQuintic3(offsetS[i], offsetVelS[i], elapsed, totalDuration);

                    pose.Translations[i] += decT;
                    var offsetQ = AnimationPoseMath.RotationVectorToQuat(decAng);
                    pose.Rotations[i] = math.normalize(math.mul(offsetQ, pose.Rotations[i]));
                    pose.Scales[i] += decS;
                }
            }
            else
            {
                remainingDuration = 0.0f;
                totalDuration = 0.0f;
            }
        }

        var safeDt = deltaTime > 1e-4f ? deltaTime : 0.0f;
        var invDt = safeDt > 0.0f ? (1.0f / safeDt) : 0.0f;

        for (var i = 0; i < n; i++)
        {
            var curT = pose.Translations[i];
            var curR = pose.Rotations[i];
            var curS = pose.Scales[i];

            if (invDt > 0.0f)
            {
                velT[i] = ClampMagnitude((curT - prevT[i]) * invDt, MAX_LINEAR_VEL);
                var frameDeltaQ = math.mul(curR, math.conjugate(prevR[i]));
                velAng[i] = ClampMagnitude(AnimationPoseMath.QuatToRotationVector(frameDeltaQ) * invDt, MAX_ANGULAR_VEL);
                velS[i] = ClampMagnitude((curS - prevS[i]) * invDt, MAX_LINEAR_VEL);
            }
            else
            {
                velT[i] = float3.zero;
                velAng[i] = float3.zero;
                velS[i] = float3.zero;
            }

            prevT[i] = curT;
            prevR[i] = curR;
            prevS[i] = curS;
        }
    }

    /// <summary>
    /// Evaluates Bollo's C2-continuous quintic Hermite inertialization decay on a scalar offset with zero overshoot.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float EvaluateQuinticScalar(float x0, float v0, float t, float duration)
    {
        if (duration <= 1e-5f || t >= duration)
        {
            return 0.0f;
        }
        if (t <= 0.0f)
        {
            return x0;
        }

        var absX = MathF.Abs(x0);
        if (absX <= 1e-6f)
        {
            if (MathF.Abs(v0) <= 1e-6f)
            {
                return 0.0f;
            }
            var uZero = t / duration;
            var vnZero = v0 * duration;
            var aZero = -3.0f * vnZero;
            var bZero = 8.0f * vnZero;
            var cZero = -6.0f * vnZero;
            var u2 = uZero * uZero;
            return (((aZero * uZero + bZero) * uZero + cZero) * uZero) * u2 + vnZero * uZero;
        }

        var sign = x0 < 0.0f ? -1.0f : 1.0f;
        var m = absX;
        var v = v0 * sign;

        var t1 = v < -1e-6f ? MathF.Min(duration, -5.0f * m / v) : duration;
        if (t >= t1 || t1 <= 1e-5f)
        {
            return 0.0f;
        }

        var u = t / t1;
        var vn = v * t1;
        var an = MathF.Max(0.0f, -8.0f * vn - 20.0f * m);

        var a = -0.5f * (an + 6.0f * vn + 12.0f * m);
        var b = 0.5f * (3.0f * an + 16.0f * vn + 30.0f * m);
        var c = -0.5f * (3.0f * an + 12.0f * vn + 20.0f * m);

        var uSq = u * u;
        var val = (((a * u + b) * u + c) * u + 0.5f * an) * uSq + vn * u + m;
        return sign * val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float3 EvaluateQuintic3(float3 x0, float3 v0, float t, float duration)
    {
        return new float3(
            EvaluateQuinticScalar(x0.x, v0.x, t, duration),
            EvaluateQuinticScalar(x0.y, v0.y, t, duration),
            EvaluateQuinticScalar(x0.z, v0.z, t, duration));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float3 ClampMagnitude(float3 v, float maxLen)
    {
        var lenSq = math.lengthsq(v);
        if (lenSq > maxLen * maxLen)
        {
            return v * (maxLen * math.rsqrt(lenSq));
        }
        return v;
    }

    public void Dispose()
    {
        if (prevT.IsCreated) prevT.Dispose();
        if (prevR.IsCreated) prevR.Dispose();
        if (prevS.IsCreated) prevS.Dispose();
        if (velT.IsCreated) velT.Dispose();
        if (velAng.IsCreated) velAng.Dispose();
        if (velS.IsCreated) velS.Dispose();
        if (offsetT.IsCreated) offsetT.Dispose();
        if (offsetAng.IsCreated) offsetAng.Dispose();
        if (offsetS.IsCreated) offsetS.Dispose();
        if (offsetVelT.IsCreated) offsetVelT.Dispose();
        if (offsetVelAng.IsCreated) offsetVelAng.Dispose();
        if (offsetVelS.IsCreated) offsetVelS.Dispose();
        boneCount = 0;
        remainingDuration = 0.0f;
        totalDuration = 0.0f;
        pendingRequestDuration = 0.0f;
        hasPrevPose = 0;
    }
}
