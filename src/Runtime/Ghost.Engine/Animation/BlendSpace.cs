using Ghost.Core;
using Ghost.Core.Animation;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Animation;

/// <summary>
/// A single sample point inside a 1D blend space.
/// </summary>
public struct BlendSpaceSample1D
{
    public float position;
    public Handle<AnimationClip> clip;
    public float rateScale;
    public float syncPhaseOffset;

    public BlendSpaceSample1D(float position, Handle<AnimationClip> clip, float rateScale = 1.0f, float syncPhaseOffset = 0.0f)
    {
        this.position = position;
        this.clip = clip;
        this.rateScale = rateScale > 1e-4f ? rateScale : 1.0f;
        this.syncPhaseOffset = syncPhaseOffset;
    }
}

/// <summary>
/// A single sample point inside a 2D blend space.
/// </summary>
public struct BlendSpaceSample2D
{
    public float2 position;
    public Handle<AnimationClip> clip;
    public float rateScale;
    public float syncPhaseOffset;

    public BlendSpaceSample2D(float2 position, Handle<AnimationClip> clip, float rateScale = 1.0f, float syncPhaseOffset = 0.0f)
    {
        this.position = position;
        this.clip = clip;
        this.rateScale = rateScale > 1e-4f ? rateScale : 1.0f;
        this.syncPhaseOffset = syncPhaseOffset;
    }
}

/// <summary>
/// Runtime unmanaged wrapper for a baked <c>.gblend</c> asset (either 1D or 2D).
/// </summary>
public struct BlendSpaceAsset : IDisposable
{
    public BlendSpaceKind kind;
    public ulong paramXHash;
    public ulong paramYHash;
    public float minX;
    public float maxX;
    public float minY;
    public float maxY;
    public BlendSpace1D blendSpace1D;
    public BlendSpace2D blendSpace2D;

    public readonly bool IsCreated => kind == BlendSpaceKind.OneD ? blendSpace1D.IsCreated : (kind == BlendSpaceKind.TwoD && blendSpace2D.IsCreated);

    public readonly void Evaluate(in Skeleton skeleton, AnimationAssetStore assets, float2 param, ref float normalizedPhase, float deltaTime, PoseView outPose, out BlendSpaceEvalInfo info)
    {
        if (kind == BlendSpaceKind.OneD)
        {
            blendSpace1D.Evaluate(in skeleton, assets, param.x, ref normalizedPhase, deltaTime, outPose, out info);
        }
        else if (kind == BlendSpaceKind.TwoD)
        {
            blendSpace2D.Evaluate(in skeleton, assets, param, ref normalizedPhase, deltaTime, outPose, out info);
        }
        else
        {
            info = default;
            AnimationPoseMath.CopyRefPose(in skeleton, outPose);
        }
    }

    public void Dispose()
    {
        blendSpace1D.Dispose();
        blendSpace2D.Dispose();
        kind = 0;
    }
}

/// <summary>
/// Dominant clip timing information produced by evaluating a blend space (used for phase-synced notify emission).
/// </summary>
public struct BlendSpaceEvalInfo
{
    public Handle<AnimationClip> dominantClip;
    public float prevDominantTime;
    public float currDominantTime;
}

/// <summary>
/// Unmanaged 1D phase-synchronized animation blend space (e.g., Idle -> Walk -> Run driven by speed).
/// </summary>
public struct BlendSpace1D : IDisposable
{
    public UnsafeArray<BlendSpaceSample1D> samples;
    public int sampleCount;

    public readonly bool IsCreated => samples.IsCreated && sampleCount > 0;

    public static BlendSpace1D Create(ReadOnlySpan<BlendSpaceSample1D> sourceSamples, AllocationHandle allocationHandle = default)
    {
        if (sourceSamples.IsEmpty)
        {
            return default;
        }

        var alloc = allocationHandle.IsValid ? allocationHandle : AllocationHandle.Persistent;
        var arr = new UnsafeArray<BlendSpaceSample1D>(sourceSamples.Length, alloc);
        for (var i = 0; i < sourceSamples.Length; i++)
        {
            var s = sourceSamples[i];
            if (s.rateScale <= 1e-4f)
            {
                s.rateScale = 1.0f;
            }
            arr[i] = s;
        }

        // Insertion sort by parameter position (sample counts are typically 2..16).
        for (var i = 1; i < sourceSamples.Length; i++)
        {
            var key = arr[i];
            var j = i - 1;
            while (j >= 0 && arr[j].position > key.position)
            {
                arr[j + 1] = arr[j];
                j--;
            }
            arr[j + 1] = key;
        }

        return new BlendSpace1D { samples = arr, sampleCount = sourceSamples.Length };
    }

    public readonly void ComputeBracket(float param, out int i0, out int i1, out float alpha)
    {
        if (sampleCount <= 1)
        {
            i0 = 0;
            i1 = 0;
            alpha = 0.0f;
            return;
        }

        if (param <= samples[0].position)
        {
            i0 = 0;
            i1 = 0;
            alpha = 0.0f;
            return;
        }

        var last = sampleCount - 1;
        if (param >= samples[last].position)
        {
            i0 = last;
            i1 = last;
            alpha = 0.0f;
            return;
        }

        for (var i = 0; i < last; i++)
        {
            var p0 = samples[i].position;
            var p1 = samples[i + 1].position;
            if (param <= p1)
            {
                var span = p1 - p0;
                i0 = i;
                i1 = i + 1;
                alpha = span > 1e-6f ? Math.Clamp((param - p0) / span, 0.0f, 1.0f) : 0.0f;
                return;
            }
        }

        i0 = last;
        i1 = last;
        alpha = 0.0f;
    }

    /// <summary>
    /// Advances <paramref name="normalizedPhase"/> using the weighted clip duration and blends the bracketing samples into <paramref name="outPose"/>.
    /// </summary>
    public readonly void Evaluate(in Skeleton skeleton, AnimationAssetStore assets, float param, ref float normalizedPhase, float deltaTime, PoseView outPose, out BlendSpaceEvalInfo info)
    {
        info = default;
        if (!IsCreated)
        {
            AnimationPoseMath.CopyRefPose(in skeleton, outPose);
            return;
        }

        ComputeBracket(param, out var i0, out var i1, out var alpha);
        var s0 = samples[i0];
        var s1 = samples[i1];

        var r0 = assets.GetClipReference(s0.clip);
        var r1 = i1 != i0 ? assets.GetClipReference(s1.clip) : r0;

        var valid0 = r0.IsSuccess && r0.Value.IsCreated;
        var valid1 = r1.IsSuccess && r1.Value.IsCreated;

        if (!valid0 && !valid1)
        {
            AnimationPoseMath.CopyRefPose(in skeleton, outPose);
            return;
        }

        if (!valid0)
        {
            s0 = s1;
            r0 = r1;
            alpha = 0.0f;
            i1 = i0;
        }
        else if (!valid1)
        {
            alpha = 0.0f;
            i1 = i0;
        }

        ref readonly var c0 = ref r0.Value;
        var d0 = c0.duration > 1e-5f ? (c0.duration / s0.rateScale) : 1.0f;
        var d1 = d0;
        if (i1 != i0 && alpha > 1e-4f)
        {
            ref readonly var c1 = ref r1.Value;
            d1 = c1.duration > 1e-5f ? (c1.duration / s1.rateScale) : 1.0f;
        }

        var blendedDuration = math.lerp(d0, d1, alpha);
        var prevPhase = normalizedPhase;
        if (deltaTime > 0.0f && blendedDuration > 1e-5f)
        {
            normalizedPhase = (normalizedPhase + deltaTime / blendedDuration) % 1.0f;
            if (normalizedPhase < 0.0f)
            {
                normalizedPhase += 1.0f;
            }
        }

        var t0 = WrapPhase(normalizedPhase + s0.syncPhaseOffset) * c0.duration;
        c0.SamplePose(in skeleton, t0, outPose.Translations, outPose.Rotations, outPose.Scales);

        if (i1 != i0 && alpha > 1e-4f)
        {
            ref readonly var c1 = ref r1.Value;
            var boneCount = skeleton.boneCount;
            using var scratchScope = AllocationManager.CreateStackScope();
            var scratchAlloc = scratchScope.AllocationHandle;
            using var tmpT = new UnsafeArray<float3>(boneCount, scratchAlloc);
            using var tmpR = new UnsafeArray<quaternion>(boneCount, scratchAlloc);
            using var tmpS = new UnsafeArray<float3>(boneCount, scratchAlloc);

            var t1 = WrapPhase(normalizedPhase + s1.syncPhaseOffset) * c1.duration;
            c1.SamplePose(in skeleton, t1, tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan());
            AnimationPoseMath.BlendOverride(outPose, new ReadOnlyPoseView(tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan()), alpha);

            if (alpha >= 0.5f)
            {
                info = new BlendSpaceEvalInfo
                {
                    dominantClip = s1.clip,
                    prevDominantTime = WrapPhase(prevPhase + s1.syncPhaseOffset) * c1.duration,
                    currDominantTime = t1,
                };
                return;
            }
        }

        info = new BlendSpaceEvalInfo
        {
            dominantClip = s0.clip,
            prevDominantTime = WrapPhase(prevPhase + s0.syncPhaseOffset) * c0.duration,
            currDominantTime = t0,
        };
    }

    internal static float WrapPhase(float phase)
    {
        var p = phase % 1.0f;
        return p < 0.0f ? p + 1.0f : p;
    }

    public void Dispose()
    {
        if (samples.IsCreated)
        {
            samples.Dispose();
        }
        sampleCount = 0;
    }
}

/// <summary>
/// Unmanaged 2D Delaunay-triangulated phase-synchronized animation blend space (e.g., directional strafing / aim grid).
/// </summary>
public struct BlendSpace2D : IDisposable
{
    public UnsafeArray<BlendSpaceSample2D> samples;
    public UnsafeArray<BlendSpaceTriangle> triangles;
    public int sampleCount;
    public int triangleCount;

    public readonly bool IsCreated => samples.IsCreated && sampleCount > 0;

    public static BlendSpace2D Create(ReadOnlySpan<BlendSpaceSample2D> sourceSamples, AllocationHandle allocationHandle = default)
    {
        if (sourceSamples.IsEmpty)
        {
            return default;
        }

        var alloc = allocationHandle.IsValid ? allocationHandle : AllocationHandle.Persistent;
        var count = sourceSamples.Length;
        var sampleArr = new UnsafeArray<BlendSpaceSample2D>(count, alloc);
        var pts = new float2[count];
        for (var i = 0; i < count; i++)
        {
            var s = sourceSamples[i];
            if (s.rateScale <= 1e-4f)
            {
                s.rateScale = 1.0f;
            }
            sampleArr[i] = s;
            pts[i] = s.position;
        }

        var tris = BlendSpaceMath.BuildDelaunayTriangles(pts);
        UnsafeArray<BlendSpaceTriangle> triArr = default;
        if (tris.Count > 0)
        {
            triArr = new UnsafeArray<BlendSpaceTriangle>(tris.Count, alloc);
            for (var i = 0; i < tris.Count; i++)
            {
                triArr[i] = tris[i];
            }
        }

        return new BlendSpace2D
        {
            samples = sampleArr,
            triangles = triArr,
            sampleCount = count,
            triangleCount = tris.Count,
        };
    }

    /// <summary>
    /// Computes up to 3 sample indices and normalized barycentric weights for <paramref name="param"/>,
    /// falling back to the closest triangle edge or sample vertex when outside the convex hull.
    /// </summary>
    public readonly void ComputeWeights(float2 param, out int i0, out int i1, out int i2, out float3 weights)
    {
        if (sampleCount <= 1)
        {
            i0 = 0;
            i1 = 0;
            i2 = 0;
            weights = new float3(1.0f, 0.0f, 0.0f);
            return;
        }

        using var scope = sampleCount > 64 ? AllocationManager.CreateStackScope() : default;
        using var heapPts = sampleCount > 64 ? new UnsafeArray<float2>(sampleCount, scope.AllocationHandle) : default;
        var pts = sampleCount <= 64 ? stackalloc float2[sampleCount] : heapPts.AsSpan();
        for (var i = 0; i < sampleCount; i++)
        {
            pts[i] = samples[i].position;
        }

        var triSpan = triangleCount > 0 && triangles.IsCreated ? (ReadOnlySpan<BlendSpaceTriangle>)triangles.AsSpan().Slice(0, triangleCount) : ReadOnlySpan<BlendSpaceTriangle>.Empty;
        BlendSpaceMath.EvaluateWeights2D(pts, triSpan, param, out i0, out i1, out i2, out weights, out _);
    }

    /// <summary>
    /// Advances <paramref name="normalizedPhase"/> using the barycentric-weighted clip duration and blends active samples into <paramref name="outPose"/>.
    /// </summary>
    public readonly void Evaluate(in Skeleton skeleton, AnimationAssetStore assets, float2 param, ref float normalizedPhase, float deltaTime, PoseView outPose, out BlendSpaceEvalInfo info)
    {
        info = default;
        if (!IsCreated)
        {
            AnimationPoseMath.CopyRefPose(in skeleton, outPose);
            return;
        }

        ComputeWeights(param, out var i0, out var i1, out var i2, out var w);

        Span<int> indices = stackalloc int[3];
        indices[0] = i0;
        indices[1] = i1;
        indices[2] = i2;

        Span<float> rawW = stackalloc float[3];
        rawW[0] = w.x;
        rawW[1] = w.y;
        rawW[2] = w.z;

        // Deduplicate indices with matching clip + phase offset and drop invalid/zero-weight samples.
        var validCount = 0;
        Span<Handle<AnimationClip>> clipHandles = stackalloc Handle<AnimationClip>[3];
        Span<float> clipWeights = stackalloc float[3];
        Span<float> clipScaledDurations = stackalloc float[3];
        Span<float> clipRawDurations = stackalloc float[3];
        Span<float> clipPhaseOffsets = stackalloc float[3];

        var totalWeight = 0.0f;
        for (var k = 0; k < 3; k++)
        {
            if (rawW[k] <= 1e-4f)
            {
                continue;
            }

            var s = samples[indices[k]];
            var clipRef = assets.GetClipReference(s.clip);
            if (clipRef.IsFailure || !clipRef.Value.IsCreated)
            {
                continue;
            }

            var merged = false;
            for (var j = 0; j < validCount; j++)
            {
                if (clipHandles[j] == s.clip && MathF.Abs(clipPhaseOffsets[j] - s.syncPhaseOffset) <= 1e-5f)
                {
                    clipWeights[j] += rawW[k];
                    merged = true;
                    break;
                }
            }

            if (!merged)
            {
                var rawDur = clipRef.Value.duration > 1e-5f ? clipRef.Value.duration : 1.0f;
                clipHandles[validCount] = s.clip;
                clipWeights[validCount] = rawW[k];
                clipRawDurations[validCount] = rawDur;
                clipScaledDurations[validCount] = rawDur / s.rateScale;
                clipPhaseOffsets[validCount] = s.syncPhaseOffset;
                validCount++;
            }

            totalWeight += rawW[k];
        }

        if (validCount == 0 || totalWeight <= 1e-6f)
        {
            AnimationPoseMath.CopyRefPose(in skeleton, outPose);
            return;
        }

        var blendedDuration = 0.0f;
        var dominantIdx = 0;
        var bestWeight = -1.0f;
        for (var j = 0; j < validCount; j++)
        {
            clipWeights[j] /= totalWeight;
            blendedDuration += clipWeights[j] * clipScaledDurations[j];
            if (clipWeights[j] > bestWeight)
            {
                bestWeight = clipWeights[j];
                dominantIdx = j;
            }
        }

        var prevPhase = normalizedPhase;
        if (deltaTime > 0.0f && blendedDuration > 1e-5f)
        {
            normalizedPhase = (normalizedPhase + deltaTime / blendedDuration) % 1.0f;
            if (normalizedPhase < 0.0f)
            {
                normalizedPhase += 1.0f;
            }
        }

        var firstClip = assets.GetClipReference(clipHandles[0]);
        firstClip.Value.SamplePose(in skeleton, BlendSpace1D.WrapPhase(normalizedPhase + clipPhaseOffsets[0]) * clipRawDurations[0], outPose.Translations, outPose.Rotations, outPose.Scales);

        if (validCount > 1)
        {
            var boneCount = skeleton.boneCount;
            using var scratchScope = AllocationManager.CreateStackScope();
            var scratchAlloc = scratchScope.AllocationHandle;
            using var tmpT = new UnsafeArray<float3>(boneCount, scratchAlloc);
            using var tmpR = new UnsafeArray<quaternion>(boneCount, scratchAlloc);
            using var tmpS = new UnsafeArray<float3>(boneCount, scratchAlloc);

            var accWeight = clipWeights[0];
            for (var j = 1; j < validCount; j++)
            {
                var nextClip = assets.GetClipReference(clipHandles[j]);
                nextClip.Value.SamplePose(in skeleton, BlendSpace1D.WrapPhase(normalizedPhase + clipPhaseOffsets[j]) * clipRawDurations[j], tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan());
                accWeight += clipWeights[j];
                var blendAlpha = accWeight > 1e-6f ? (clipWeights[j] / accWeight) : 0.0f;
                AnimationPoseMath.BlendOverride(outPose, new ReadOnlyPoseView(tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan()), blendAlpha);
            }
        }

        info = new BlendSpaceEvalInfo
        {
            dominantClip = clipHandles[dominantIdx],
            prevDominantTime = BlendSpace1D.WrapPhase(prevPhase + clipPhaseOffsets[dominantIdx]) * clipRawDurations[dominantIdx],
            currDominantTime = BlendSpace1D.WrapPhase(normalizedPhase + clipPhaseOffsets[dominantIdx]) * clipRawDurations[dominantIdx],
        };
    }

    public void Dispose()
    {
        if (samples.IsCreated)
        {
            samples.Dispose();
        }
        if (triangles.IsCreated)
        {
            triangles.Dispose();
        }
        sampleCount = 0;
        triangleCount = 0;
    }
}
