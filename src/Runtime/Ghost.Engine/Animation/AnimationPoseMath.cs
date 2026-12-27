using Ghost.Core.Animation;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Mutable stack-only view over a local-space TRS pose buffer.
/// </summary>
public readonly ref struct PoseView
{
    public readonly Span<float3> Translations;
    public readonly Span<quaternion> Rotations;
    public readonly Span<float3> Scales;

    public int BoneCount => Translations.Length;

    public PoseView(Span<float3> translations, Span<quaternion> rotations, Span<float3> scales)
    {
        Translations = translations;
        Rotations = rotations;
        Scales = scales;
    }

    public ReadOnlyPoseView AsReadOnly() => new(Translations, Rotations, Scales);
}

/// <summary>
/// Read-only stack-only view over a local-space TRS pose buffer.
/// </summary>
public readonly ref struct ReadOnlyPoseView
{
    public readonly ReadOnlySpan<float3> Translations;
    public readonly ReadOnlySpan<quaternion> Rotations;
    public readonly ReadOnlySpan<float3> Scales;

    public int BoneCount => Translations.Length;

    public ReadOnlyPoseView(ReadOnlySpan<float3> translations, ReadOnlySpan<quaternion> rotations, ReadOnlySpan<float3> scales)
    {
        Translations = translations;
        Rotations = rotations;
        Scales = scales;
    }
}

/// <summary>
/// Stateless pose blending, additive layering, mesh-space rotation blending, and root-motion extraction utilities.
/// </summary>
public static class AnimationPoseMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static quaternion NlerpShortest(quaternion a, quaternion b, float t) => AnimationMath.NlerpShortest(a, b, t);

    /// <summary>
    /// Copies reference bind-pose TRS from <paramref name="skeleton"/> into <paramref name="dst"/>.
    /// </summary>
    public static void CopyRefPose(in Skeleton skeleton, PoseView dst)
    {
        var n = Math.Min(skeleton.boneCount, dst.BoneCount);
        skeleton.refTranslations.AsSpan().Slice(0, n).CopyTo(dst.Translations);
        skeleton.refRotations.AsSpan().Slice(0, n).CopyTo(dst.Rotations);
        skeleton.refScales.AsSpan().Slice(0, n).CopyTo(dst.Scales);
    }

    /// <summary>
    /// Copies <paramref name="src"/> into <paramref name="dst"/>.
    /// </summary>
    public static void CopyPose(ReadOnlyPoseView src, PoseView dst)
    {
        var n = Math.Min(src.BoneCount, dst.BoneCount);
        src.Translations.Slice(0, n).CopyTo(dst.Translations);
        src.Rotations.Slice(0, n).CopyTo(dst.Rotations);
        src.Scales.Slice(0, n).CopyTo(dst.Scales);
    }

    /// <summary>
    /// Blends <paramref name="src"/> over <paramref name="dst"/> in local space using <paramref name="weight"/> and an optional per-bone mask.
    /// </summary>
    public static void BlendOverride(PoseView dst, ReadOnlyPoseView src, float weight, ReadOnlySpan<float> boneMask = default)
    {
        if (weight <= 1e-6f)
        {
            return;
        }

        var n = Math.Min(dst.BoneCount, src.BoneCount);
        var hasMask = !boneMask.IsEmpty;

        for (var i = 0; i < n; i++)
        {
            var w = hasMask ? (weight * (i < boneMask.Length ? boneMask[i] : 0.0f)) : weight;
            if (w <= 1e-6f)
            {
                continue;
            }

            if (w >= 1.0f - 1e-6f)
            {
                dst.Translations[i] = src.Translations[i];
                dst.Rotations[i] = src.Rotations[i];
                dst.Scales[i] = src.Scales[i];
            }
            else
            {
                dst.Translations[i] = math.lerp(dst.Translations[i], src.Translations[i], w);
                dst.Rotations[i] = NlerpShortest(dst.Rotations[i], src.Rotations[i], w);
                dst.Scales[i] = math.lerp(dst.Scales[i], src.Scales[i], w);
            }
        }
    }

    /// <summary>
    /// Blends <paramref name="src"/> over <paramref name="dst"/> using mesh-space rotation interpolation
    /// (prevents crooked upper-body aim/reloads when the lower spine is twisted).
    /// </summary>
    public static void BlendOverrideMeshSpace(in Skeleton skeleton, PoseView dst, ReadOnlyPoseView src, float weight, ReadOnlySpan<float> boneMask = default)
    {
        if (weight <= 1e-6f)
        {
            return;
        }

        var n = Math.Min(skeleton.boneCount, Math.Min(dst.BoneCount, src.BoneCount));
        var hasMask = !boneMask.IsEmpty;

        using var scratchScope = AllocationManager.CreateStackScope();
        var alloc = scratchScope.AllocationHandle;
        using var dstMeshRot = new UnsafeArray<quaternion>(n, alloc);
        using var srcMeshRot = new UnsafeArray<quaternion>(n, alloc);
        using var outMeshRot = new UnsafeArray<quaternion>(n, alloc);

        for (var i = 0; i < n; i++)
        {
            var p = skeleton.parentIndices[i];
            dstMeshRot[i] = (p >= 0 && p < i) ? math.mul(dstMeshRot[p], dst.Rotations[i]) : dst.Rotations[i];
            srcMeshRot[i] = (p >= 0 && p < i) ? math.mul(srcMeshRot[p], src.Rotations[i]) : src.Rotations[i];

            var w = hasMask ? (weight * (i < boneMask.Length ? boneMask[i] : 0.0f)) : weight;
            if (w <= 1e-6f)
            {
                outMeshRot[i] = (p >= 0 && p < i) ? math.mul(outMeshRot[p], dst.Rotations[i]) : dst.Rotations[i];
                continue;
            }

            if (w >= 1.0f - 1e-6f)
            {
                dst.Translations[i] = src.Translations[i];
                dst.Scales[i] = src.Scales[i];
                outMeshRot[i] = srcMeshRot[i];
            }
            else
            {
                dst.Translations[i] = math.lerp(dst.Translations[i], src.Translations[i], w);
                dst.Scales[i] = math.lerp(dst.Scales[i], src.Scales[i], w);
                outMeshRot[i] = NlerpShortest(dstMeshRot[i], srcMeshRot[i], w);
            }

            dst.Rotations[i] = (p >= 0 && p < i)
                ? math.normalize(math.mul(math.conjugate(outMeshRot[p]), outMeshRot[i]))
                : outMeshRot[i];
        }
    }

    /// <summary>
    /// Applies <paramref name="additivePose"/> as a delta relative to <paramref name="referencePose"/> on top of <paramref name="dst"/>.
    /// </summary>
    public static void BlendAdditive(PoseView dst, ReadOnlyPoseView additivePose, ReadOnlyPoseView referencePose, float weight, ReadOnlySpan<float> boneMask = default)
    {
        if (weight <= 1e-6f)
        {
            return;
        }

        var n = Math.Min(dst.BoneCount, Math.Min(additivePose.BoneCount, referencePose.BoneCount));
        var hasMask = !boneMask.IsEmpty;

        for (var i = 0; i < n; i++)
        {
            var w = hasMask ? (weight * (i < boneMask.Length ? boneMask[i] : 0.0f)) : weight;
            if (w <= 1e-6f)
            {
                continue;
            }

            var deltaT = additivePose.Translations[i] - referencePose.Translations[i];
            var deltaR = math.mul(additivePose.Rotations[i], math.conjugate(referencePose.Rotations[i]));
            var deltaS = additivePose.Scales[i] - referencePose.Scales[i];

            dst.Translations[i] += deltaT * w;
            var scaledDeltaR = NlerpShortest(quaternion.identity, deltaR, w);
            dst.Rotations[i] = math.normalize(math.mul(scaledDeltaR, dst.Rotations[i]));
            dst.Scales[i] += deltaS * w;
        }
    }

    /// <summary>
    /// Incrementally updates model-space matrices and rotations for <paramref name="rootBone"/> and its descendants only,
    /// exploiting topological bone order (<c>parent &lt; child</c>) to avoid full-skeleton FK recomputation.
    /// </summary>
    public static void RecomputeSubtreeModelPose(in Skeleton skeleton, ReadOnlyPoseView localPose, int rootBone, Span<float3x4> modelMatrices, Span<quaternion> modelRotations)
    {
        var count = Math.Min(skeleton.boneCount, Math.Min(localPose.BoneCount, Math.Min(modelMatrices.Length, modelRotations.Length)));
        if ((uint)rootBone >= (uint)count)
        {
            return;
        }

        using var dirtyScope = count > 256 ? AllocationManager.CreateStackScope() : default;
        using var dirtyHeap = count > 256 ? new UnsafeArray<byte>(count, dirtyScope.AllocationHandle, AllocationOption.Clear) : default;
        var dirty = count <= 256 ? stackalloc byte[count] : dirtyHeap.AsSpan();
        if (count <= 256)
        {
            dirty.Clear();
        }

        var rootLocal = AffineMatrix3x4.FromTRS(localPose.Translations[rootBone], localPose.Rotations[rootBone], localPose.Scales[rootBone]);
        var rootParent = skeleton.parentIndices[rootBone];
        if (rootParent >= 0 && rootParent < rootBone)
        {
            modelMatrices[rootBone] = AffineMatrix3x4.Multiply(in modelMatrices[rootParent], in rootLocal);
            modelRotations[rootBone] = math.normalize(math.mul(modelRotations[rootParent], localPose.Rotations[rootBone]));
        }
        else
        {
            modelMatrices[rootBone] = rootLocal;
            modelRotations[rootBone] = localPose.Rotations[rootBone];
        }
        dirty[rootBone] = 1;

        for (var i = rootBone + 1; i < count; i++)
        {
            var p = skeleton.parentIndices[i];
            if (p >= rootBone && p < i && dirty[p] != 0)
            {
                var localMat = AffineMatrix3x4.FromTRS(localPose.Translations[i], localPose.Rotations[i], localPose.Scales[i]);
                modelMatrices[i] = AffineMatrix3x4.Multiply(in modelMatrices[p], in localMat);
                modelRotations[i] = math.normalize(math.mul(modelRotations[p], localPose.Rotations[i]));
                dirty[i] = 1;
            }
        }
    }

    /// <summary>
    /// Computes the local-space root motion delta between <paramref name="prevTime"/> and <paramref name="currTime"/>
    /// (handling loop wrap-around cleanly) and zeroes the root bone's displacement on <paramref name="pose"/>.
    /// </summary>
    public static void ExtractRootMotion(in Skeleton skeleton, in AnimationClip clip, float prevTime, float currTime, bool looping, PoseView pose, out float3 deltaPosition, out quaternion deltaRotation)
    {
        var rootIdx = clip.rootBoneIndex >= 0 && clip.rootBoneIndex < skeleton.boneCount ? clip.rootBoneIndex : 0;
        if (rootIdx >= pose.BoneCount || clip.duration <= 1e-6f)
        {
            deltaPosition = float3.zero;
            deltaRotation = quaternion.identity;
            return;
        }

        clip.SampleSingleBone(in skeleton, rootIdx, prevTime, out var tPrev, out var rPrev, out _);
        clip.SampleSingleBone(in skeleton, rootIdx, currTime, out var tCurr, out var rCurr, out _);

        if (looping && currTime < prevTime)
        {
            clip.SampleSingleBone(in skeleton, rootIdx, clip.duration, out var tEnd, out var rEnd, out _);
            clip.SampleSingleBone(in skeleton, rootIdx, 0.0f, out var tStart, out var rStart, out _);

            var dp1 = tEnd - tPrev;
            var dp2 = tCurr - tStart;
            deltaPosition = dp1 + dp2;

            var dr1 = math.mul(rEnd, math.conjugate(rPrev));
            var dr2 = math.mul(rCurr, math.conjugate(rStart));
            deltaRotation = math.normalize(math.mul(dr2, dr1));
        }
        else
        {
            deltaPosition = tCurr - tPrev;
            deltaRotation = math.normalize(math.mul(rCurr, math.conjugate(rPrev)));
        }

        // When the root bone is the pelvis itself (e.g., Mixamo rigs with no separate ground root bone),
        // extract horizontal XZ locomotion while preserving pelvis Y bounce and hip pitch/roll/sway on the pose.
        if (rootIdx == skeleton.pelvisBoneIndex)
        {
            deltaPosition.y = 0.0f;
            deltaRotation = quaternion.identity;
            var p = pose.Translations[rootIdx];
            var refP = skeleton.refTranslations[rootIdx];
            pose.Translations[rootIdx] = new float3(refP.x, p.y, refP.z);
        }
        else
        {
            // Dedicated root bone: lock full root transform back to reference pose so the entity carries the motion without double-moving.
            pose.Translations[rootIdx] = skeleton.refTranslations[rootIdx];
            pose.Rotations[rootIdx] = skeleton.refRotations[rootIdx];
        }
    }

    /// <summary>
    /// Converts quaternion <paramref name="q"/> into a 3D rotation vector (<c>axis * angle</c> in radians, shortest hemisphere).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 QuatToRotationVector(quaternion q)
    {
        var v = q.value;
        if (v.w < 0.0f)
        {
            v = -v;
        }

        var sinHalfSq = math.lengthsq(v.xyz);
        if (sinHalfSq <= 1e-12f)
        {
            return 2.0f * v.xyz;
        }

        var sinHalf = MathF.Sqrt(sinHalfSq);
        var angle = 2.0f * MathF.Atan2(sinHalf, Math.Clamp(v.w, -1.0f, 1.0f));
        return v.xyz * (angle / sinHalf);
    }

    /// <summary>
    /// Converts a 3D rotation vector (<c>axis * angle</c> in radians) back to a unit quaternion.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static quaternion RotationVectorToQuat(float3 rotVec)
    {
        var angleSq = math.lengthsq(rotVec);
        if (angleSq <= 1e-12f)
        {
            return quaternion.identity;
        }

        var angle = MathF.Sqrt(angleSq);
        var half = angle * 0.5f;
        var axis = rotVec / angle;
        return new quaternion(axis.x * MathF.Sin(half), axis.y * MathF.Sin(half), axis.z * MathF.Sin(half), MathF.Cos(half));
    }
}
