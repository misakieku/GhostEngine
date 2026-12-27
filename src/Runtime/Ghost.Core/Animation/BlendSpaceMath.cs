using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Core.Animation;

/// <summary>
/// Triangle index triplet produced by 2D Bowyer-Watson Delaunay triangulation of blend space samples.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct BlendSpaceTriangle
{
    public int i0;
    public int i1;
    public int i2;
}

/// <summary>
/// Shared stateless 2D blend-space triangulation, barycentric lookup, and convex-hull edge projection math.
/// Consumed identically by both runtime <c>BlendSpace2D</c> and <c>Ghost.Studio</c> preview canvas.
/// </summary>
public static class BlendSpaceMath
{
    public static List<BlendSpaceTriangle> BuildDelaunayTriangles(ReadOnlySpan<float2> pts)
    {
        var result = new List<BlendSpaceTriangle>();
        var n = pts.Length;
        if (n < 3)
        {
            return result;
        }

        var minP = pts[0];
        var maxP = pts[0];
        for (var i = 1; i < n; i++)
        {
            minP = math.min(minP, pts[i]);
            maxP = math.max(maxP, pts[i]);
        }

        var d = maxP - minP;
        var deltaMax = MathF.Max(MathF.Max(d.x, d.y), 1.0f);
        var mid = (minP + maxP) * 0.5f;

        // Append 3 super-triangle vertices after the real sample vertices.
        var vertices = new float2[n + 3];
        for (var i = 0; i < n; i++)
        {
            vertices[i] = pts[i];
        }
        vertices[n] = new float2(mid.x - 20.0f * deltaMax, mid.y - deltaMax);
        vertices[n + 1] = new float2(mid.x, mid.y + 20.0f * deltaMax);
        vertices[n + 2] = new float2(mid.x + 20.0f * deltaMax, mid.y - deltaMax);

        var active = new List<BlendSpaceTriangle>(n * 2);
        active.Add(new BlendSpaceTriangle { i0 = n, i1 = n + 1, i2 = n + 2 });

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryComputeBarycentric(float2 p, float2 a, float2 b, float2 c, out float3 weights)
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

    public static int FindEnclosingTriangle(ReadOnlySpan<float2> points, ReadOnlySpan<BlendSpaceTriangle> triangles, float2 param, out float3 weights)
    {
        for (var t = 0; t < triangles.Length; t++)
        {
            var tri = triangles[t];
            if (TryComputeBarycentric(param, points[tri.i0], points[tri.i1], points[tri.i2], out weights))
            {
                return t;
            }
        }

        weights = default;
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TestEdgeProjection(float2 p, float2 a, float2 b, int aIdx, int bIdx, ref float bestDistSq, ref int outI0, ref int outI1, ref float3 outWeights)
    {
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

    public static void EvaluateWeights2D(ReadOnlySpan<float2> points, ReadOnlySpan<BlendSpaceTriangle> triangles, float2 param, out int i0, out int i1, out int i2, out float3 weights, out int enclosingTriangleIndex)
    {
        enclosingTriangleIndex = -1;
        var sampleCount = points.Length;
        if (sampleCount <= 1)
        {
            i0 = 0;
            i1 = 0;
            i2 = 0;
            weights = new float3(1.0f, 0.0f, 0.0f);
            return;
        }

        if (sampleCount == 2 || triangles.IsEmpty)
        {
            var bestDistSq = float.MaxValue;
            i0 = 0;
            i1 = 0;
            i2 = 0;
            weights = new float3(1.0f, 0.0f, 0.0f);
            for (var a = 0; a < sampleCount; a++)
            {
                for (var b = a + 1; b < sampleCount; b++)
                {
                    TestEdgeProjection(param, points[a], points[b], a, b, ref bestDistSq, ref i0, ref i1, ref weights);
                }
            }
            i2 = i0;
            return;
        }

        enclosingTriangleIndex = FindEnclosingTriangle(points, triangles, param, out weights);
        if (enclosingTriangleIndex >= 0)
        {
            var tri = triangles[enclosingTriangleIndex];
            i0 = tri.i0;
            i1 = tri.i1;
            i2 = tri.i2;
            return;
        }

        // Outside convex hull: project onto closest edge across all triangles.
        var bestEdgeDistSq = float.MaxValue;
        i0 = 0;
        i1 = 0;
        i2 = 0;
        weights = new float3(1.0f, 0.0f, 0.0f);
        for (var t = 0; t < triangles.Length; t++)
        {
            var tri = triangles[t];
            TestEdgeProjection(param, points[tri.i0], points[tri.i1], tri.i0, tri.i1, ref bestEdgeDistSq, ref i0, ref i1, ref weights);
            TestEdgeProjection(param, points[tri.i1], points[tri.i2], tri.i1, tri.i2, ref bestEdgeDistSq, ref i0, ref i1, ref weights);
            TestEdgeProjection(param, points[tri.i2], points[tri.i0], tri.i2, tri.i0, ref bestEdgeDistSq, ref i0, ref i1, ref weights);
        }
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
}
