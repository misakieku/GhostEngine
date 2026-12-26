using Ghost.Core;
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

    public BlendSpaceSample1D(float position, Handle<AnimationClip> clip, float rateScale = 1.0f)
    {
        this.position = position;
        this.clip = clip;
        this.rateScale = rateScale > 1e-4f ? rateScale : 1.0f;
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

    public BlendSpaceSample2D(float2 position, Handle<AnimationClip> clip, float rateScale = 1.0f)
    {
        this.position = position;
        this.clip = clip;
        this.rateScale = rateScale > 1e-4f ? rateScale : 1.0f;
    }
}

/// <summary>
/// Pre-triangulated triangle referencing three sample indices inside a <see cref="BlendSpace2D"/>.
/// </summary>
public struct BlendSpaceTriangle
{
    public int i0;
    public int i1;
    public int i2;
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

        var t0 = normalizedPhase * c0.duration;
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

            var t1 = normalizedPhase * c1.duration;
            c1.SamplePose(in skeleton, t1, tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan());
            AnimationPoseMath.BlendOverride(outPose, new ReadOnlyPoseView(tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan()), alpha);

            if (alpha >= 0.5f)
            {
                info = new BlendSpaceEvalInfo
                {
                    dominantClip = s1.clip,
                    prevDominantTime = prevPhase * c1.duration,
                    currDominantTime = t1,
                };
                return;
            }
        }

        info = new BlendSpaceEvalInfo
        {
            dominantClip = s0.clip,
            prevDominantTime = prevPhase * c0.duration,
            currDominantTime = t0,
        };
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
        for (var i = 0; i < count; i++)
        {
            var s = sourceSamples[i];
            if (s.rateScale <= 1e-4f)
            {
                s.rateScale = 1.0f;
            }
            sampleArr[i] = s;
        }

        var tris = BuildDelaunayTriangles(sourceSamples);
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

        if (sampleCount == 2 || triangleCount == 0)
        {
            ProjectOntoClosestSegmentOrPoint(param, out i0, out i1, out var w0, out var w1);
            i2 = i0;
            weights = new float3(w0, w1, 0.0f);
            return;
        }

        for (var t = 0; t < triangleCount; t++)
        {
            var tri = triangles[t];
            var a = samples[tri.i0].position;
            var b = samples[tri.i1].position;
            var c = samples[tri.i2].position;
            if (TryComputeBarycentric(param, a, b, c, out var w))
            {
                i0 = tri.i0;
                i1 = tri.i1;
                i2 = tri.i2;
                weights = w;
                return;
            }
        }

        // Outside convex hull: project onto the closest edge across all triangles.
        var bestDistSq = float.MaxValue;
        i0 = 0;
        i1 = 0;
        i2 = 0;
        weights = new float3(1.0f, 0.0f, 0.0f);

        for (var t = 0; t < triangleCount; t++)
        {
            var tri = triangles[t];
            TestEdge(param, tri.i0, tri.i1, ref bestDistSq, ref i0, ref i1, ref weights);
            TestEdge(param, tri.i1, tri.i2, ref bestDistSq, ref i0, ref i1, ref weights);
            TestEdge(param, tri.i2, tri.i0, ref bestDistSq, ref i0, ref i1, ref weights);
        }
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

        // Deduplicate indices and drop invalid/zero-weight samples.
        var validCount = 0;
        Span<Handle<AnimationClip>> clipHandles = stackalloc Handle<AnimationClip>[3];
        Span<float> clipWeights = stackalloc float[3];
        Span<float> clipScaledDurations = stackalloc float[3];
        Span<float> clipRawDurations = stackalloc float[3];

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
                if (clipHandles[j] == s.clip)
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
        firstClip.Value.SamplePose(in skeleton, normalizedPhase * clipRawDurations[0], outPose.Translations, outPose.Rotations, outPose.Scales);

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
                nextClip.Value.SamplePose(in skeleton, normalizedPhase * clipRawDurations[j], tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan());
                accWeight += clipWeights[j];
                var blendAlpha = accWeight > 1e-6f ? (clipWeights[j] / accWeight) : 0.0f;
                AnimationPoseMath.BlendOverride(outPose, new ReadOnlyPoseView(tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan()), blendAlpha);
            }
        }

        info = new BlendSpaceEvalInfo
        {
            dominantClip = clipHandles[dominantIdx],
            prevDominantTime = prevPhase * clipRawDurations[dominantIdx],
            currDominantTime = normalizedPhase * clipRawDurations[dominantIdx],
        };
    }

    private readonly void TestEdge(float2 p, int aIdx, int bIdx, ref float bestDistSq, ref int outI0, ref int outI1, ref float3 outWeights)
    {
        var a = samples[aIdx].position;
        var b = samples[bIdx].position;
        var ab = b - a;
        var abLenSq = math.lengthsq(ab);
        var t = abLenSq > 1e-10f ? Math.Clamp(math.dot(p - a, ab) / abLenSq, 0.0f, 1.0f) : 0.0f;
        var proj = a + ab * t;
        var dSq = math.lengthsq(p - proj);
        if (dSq < bestDistSq)
        {
            bestDistSq = dSq;
            outI0 = aIdx;
            outI1 = bIdx;
            outWeights = new float3(1.0f - t, t, 0.0f);
        }
    }

    private readonly void ProjectOntoClosestSegmentOrPoint(float2 p, out int i0, out int i1, out float w0, out float w1)
    {
        var bestDistSq = float.MaxValue;
        i0 = 0;
        i1 = 0;
        w0 = 1.0f;
        w1 = 0.0f;

        for (var a = 0; a < sampleCount; a++)
        {
            for (var b = a + 1; b < sampleCount; b++)
            {
                var pa = samples[a].position;
                var pb = samples[b].position;
                var ab = pb - pa;
                var abLenSq = math.lengthsq(ab);
                var t = abLenSq > 1e-10f ? Math.Clamp(math.dot(p - pa, ab) / abLenSq, 0.0f, 1.0f) : 0.0f;
                var proj = pa + ab * t;
                var dSq = math.lengthsq(p - proj);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    i0 = a;
                    i1 = b;
                    w0 = 1.0f - t;
                    w1 = t;
                }
            }
        }
    }

    private static bool TryComputeBarycentric(float2 p, float2 a, float2 b, float2 c, out float3 weights)
    {
        var v0 = b - a;
        var v1 = c - a;
        var v2 = p - a;
        var denom = v0.x * v1.y - v1.x * v0.y;
        if (MathF.Abs(denom) < 1e-8f)
        {
            weights = default;
            return false;
        }

        var invDenom = 1.0f / denom;
        var v = (v2.x * v1.y - v1.x * v2.y) * invDenom;
        var w = (v0.x * v2.y - v2.x * v0.y) * invDenom;
        var u = 1.0f - v - w;

        const float EPS = -1e-4f;
        if (u >= EPS && v >= EPS && w >= EPS)
        {
            u = MathF.Max(0.0f, u);
            v = MathF.Max(0.0f, v);
            w = MathF.Max(0.0f, w);
            var sum = u + v + w;
            weights = sum > 1e-6f ? new float3(u / sum, v / sum, w / sum) : new float3(1.0f, 0.0f, 0.0f);
            return true;
        }

        weights = default;
        return false;
    }

    private static List<BlendSpaceTriangle> BuildDelaunayTriangles(ReadOnlySpan<BlendSpaceSample2D> pts)
    {
        var result = new List<BlendSpaceTriangle>();
        var n = pts.Length;
        if (n < 3)
        {
            return result;
        }

        var minP = pts[0].position;
        var maxP = pts[0].position;
        for (var i = 1; i < n; i++)
        {
            minP = math.min(minP, pts[i].position);
            maxP = math.max(maxP, pts[i].position);
        }

        var d = maxP - minP;
        var deltaMax = MathF.Max(MathF.Max(d.x, d.y), 1.0f);
        var mid = (minP + maxP) * 0.5f;

        // Append 3 super-triangle vertices after the real sample vertices.
        var vertices = new float2[n + 3];
        for (var i = 0; i < n; i++)
        {
            vertices[i] = pts[i].position;
        }
        vertices[n] = new float2(mid.x - 20.0f * deltaMax, mid.y - deltaMax);
        vertices[n + 1] = new float2(mid.x, mid.y + 20.0f * deltaMax);
        vertices[n + 2] = new float2(mid.x + 20.0f * deltaMax, mid.y - deltaMax);

        var active = new List<BlendSpaceTriangle>(n * 2)
        {
            new() { i0 = n, i1 = n + 1, i2 = n + 2 }
        };

        var bad = new List<BlendSpaceTriangle>();
        var edges = new List<(int a, int b)>();

        for (var i = 0; i < n; i++)
        {
            var p = vertices[i];
            bad.Clear();
            edges.Clear();

            for (var t = active.Count - 1; t >= 0; t--)
            {
                var tri = active[t];
                if (IsPointInCircumcircle(p, vertices[tri.i0], vertices[tri.i1], vertices[tri.i2]))
                {
                    bad.Add(tri);
                    active.RemoveAt(t);
                }
            }

            for (var b = 0; b < bad.Count; b++)
            {
                var tri = bad[b];
                AddUniqueBoundaryEdge(edges, tri.i0, tri.i1);
                AddUniqueBoundaryEdge(edges, tri.i1, tri.i2);
                AddUniqueBoundaryEdge(edges, tri.i2, tri.i0);
            }

            for (var e = 0; e < edges.Count; e++)
            {
                var edge = edges[e];
                active.Add(new BlendSpaceTriangle { i0 = edge.a, i1 = edge.b, i2 = i });
            }
        }

        for (var t = 0; t < active.Count; t++)
        {
            var tri = active[t];
            if (tri.i0 >= n || tri.i1 >= n || tri.i2 >= n)
            {
                continue;
            }

            var a = vertices[tri.i0];
            var b = vertices[tri.i1];
            var c = vertices[tri.i2];
            var area2 = MathF.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
            if (area2 > 1e-6f)
            {
                result.Add(tri);
            }
        }

        return result;
    }

    private static void AddUniqueBoundaryEdge(List<(int a, int b)> edges, int u, int v)
    {
        for (var i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            if ((e.a == u && e.b == v) || (e.a == v && e.b == u))
            {
                edges.RemoveAt(i);
                return;
            }
        }
        edges.Add((u, v));
    }

    private static bool IsPointInCircumcircle(float2 p, float2 a, float2 b, float2 c)
    {
        // Orient triangle counter-clockwise so positive determinant means inside circumcircle.
        var orient = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
        if (orient < 0.0f)
        {
            (b, c) = (c, b);
        }

        double ax = a.x - p.x;
        double ay = a.y - p.y;
        double bx = b.x - p.x;
        double by = b.y - p.y;
        double cx = c.x - p.x;
        double cy = c.y - p.y;

        double det =
            (ax * ax + ay * ay) * (bx * cy - cx * by) -
            (bx * bx + by * by) * (ax * cy - cx * ay) +
            (cx * cx + cy * cy) * (ax * by - bx * ay);

        return det > 1e-9;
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
