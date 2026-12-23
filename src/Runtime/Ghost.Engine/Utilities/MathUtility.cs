using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Utilities;

public static class MathUtility
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool MatrixEquals(in float4x4 a, in float4x4 b)
    {
        return math.all(a.c0 == b.c0) && math.all(a.c1 == b.c1) && math.all(a.c2 == b.c2) && math.all(a.c3 == b.c3);
    }

    extension(float4x4 matrix)
    {
        /// <summary>
        /// Creates a transformation matrix from position, rotation, and scale vectors.
        /// </summary>
        /// <param name="position">Defines the translation component of the transformation matrix.</param>
        /// <param name="rotation">Specifies the orientation of the object in 3D space.</param>
        /// <param name="scale">Determines the size of the object along each axis.</param>
        /// <returns>Returns a transformation matrix that combines the specified position, rotation, and scale.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float4x4 TRS(float3 position, quaternion rotation, float3 scale)
        {
            var R = new float3x3(rotation);
            return new float4x4(
                    // Row 0: Right.x, Up.x, Forward.x, Pos.x
                    R[0][0] * scale.x, R[1][0] * scale.y, R[2][0] * scale.z, position.x,
                    // Row 1: Right.y, Up.y, Forward.y, Pos.y
                    R[0][1] * scale.x, R[1][1] * scale.y, R[2][1] * scale.z, position.y,
                    // Row 2: Right.z, Up.z, Forward.z, Pos.z
                    R[0][2] * scale.x, R[1][2] * scale.y, R[2][2] * scale.z, position.z,
                    // Row 3: 0, 0, 0, 1
                    0f, 0f, 0f, 1f
                );
        }

        /// <summary>
        /// Gets the translation, rotation, and scale components from a transformation matrix.
        /// </summary>
        /// <param name="position">The position component extracted from the matrix.</param>
        /// <param name="rotation">The rotation component extracted from the matrix as a quaternion.</param>
        /// <param name="scale">The scale component extracted from the matrix.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetTRS(out float3 position, out quaternion rotation, out float3 scale)
        {
            position = matrix.c3.xyz;

            var scaleX = math.length(matrix.c0.xyz);
            var scaleY = math.length(matrix.c1.xyz);
            var scaleZ = math.length(matrix.c2.xyz);
            scale = new float3(scaleX, scaleY, scaleZ);

            var col0 = scaleX > 1e-6f ? matrix.c0.xyz / scaleX : new float3(1.0f, 0.0f, 0.0f);
            var col1 = scaleY > 1e-6f ? matrix.c1.xyz / scaleY : new float3(0.0f, 1.0f, 0.0f);
            var col2 = scaleZ > 1e-6f ? matrix.c2.xyz / scaleZ : new float3(0.0f, 0.0f, 1.0f);

            var rotationMatrix = new float3x3(col0, col1, col2);
            rotation = new quaternion(rotationMatrix);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float3 GetTranslation()
        {
            return matrix.c3.xyz;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float3 GetScale()
        {
            var scaleX = math.length(matrix.c0.xyz);
            var scaleY = math.length(matrix.c1.xyz);
            var scaleZ = math.length(matrix.c2.xyz);
            return new float3(scaleX, scaleY, scaleZ);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public quaternion GetRotation()
        {
            var scale = matrix.GetScale();
            var rotationMatrix = new float3x3(matrix.c0.xyz / scale.x, matrix.c1.xyz / scale.y, matrix.c2.xyz / scale.z);
            return new quaternion(rotationMatrix);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AABB TransformAABB(in AABB localBounds, in float4x4 matrix)
    {
        var center = (localBounds.Min + localBounds.Max) * 0.5f;
        var extents = (localBounds.Max - localBounds.Min) * 0.5f;

        var worldCenter = math.mul(matrix, new float4(center, 1.0f)).xyz;
        var worldExtents = new float3(
            math.abs(matrix.c0.x) * extents.x + math.abs(matrix.c1.x) * extents.y + math.abs(matrix.c2.x) * extents.z,
            math.abs(matrix.c0.y) * extents.x + math.abs(matrix.c1.y) * extents.y + math.abs(matrix.c2.y) * extents.z,
            math.abs(matrix.c0.z) * extents.x + math.abs(matrix.c1.z) * extents.y + math.abs(matrix.c2.z) * extents.z
        );

        return new AABB(worldCenter - worldExtents, worldCenter + worldExtents);
    }

    private static void CalculateFrustumPlanes(float4x4 finalMatrix, Span<Plane> outPlanes)
    {
        const int planeFrustumLeft = 0;
        const int planeFrustumRight = 1;
        const int planeFrustumBottom = 2;
        const int planeFrustumTop = 3;
        const int planeFrustumNear = 4;
        const int planeFrustumFar = 5;

        float4 tmpVec = default;
        float4 otherVec = default;

        tmpVec[0] = finalMatrix[0][3];
        tmpVec[1] = finalMatrix[1][3];
        tmpVec[2] = finalMatrix[2][3];
        tmpVec[3] = finalMatrix[3][3];

        otherVec[0] = finalMatrix[0][0];
        otherVec[1] = finalMatrix[1][0];
        otherVec[2] = finalMatrix[2][0];
        otherVec[3] = finalMatrix[3][0];

        // left & right
        var leftNormalX = otherVec[0] + tmpVec[0];
        var leftNormalY = otherVec[1] + tmpVec[1];
        var leftNormalZ = otherVec[2] + tmpVec[2];
        var leftDistance = otherVec[3] + tmpVec[3];
        var leftDot = leftNormalX * leftNormalX + leftNormalY * leftNormalY + leftNormalZ * leftNormalZ;
        var leftMagnitude = math.sqrt(leftDot);
        var leftInvMagnitude = 1.0f / leftMagnitude;
        leftNormalX *= leftInvMagnitude;
        leftNormalY *= leftInvMagnitude;
        leftNormalZ *= leftInvMagnitude;
        leftDistance *= leftInvMagnitude;
        outPlanes[planeFrustumLeft].Normal = new float3(leftNormalX, leftNormalY, leftNormalZ);
        outPlanes[planeFrustumLeft].Distance = leftDistance;

        var rightNormalX = -otherVec[0] + tmpVec[0];
        var rightNormalY = -otherVec[1] + tmpVec[1];
        var rightNormalZ = -otherVec[2] + tmpVec[2];
        var rightDistance = -otherVec[3] + tmpVec[3];
        var rightDot = rightNormalX * rightNormalX + rightNormalY * rightNormalY + rightNormalZ * rightNormalZ;
        var rightMagnitude = math.sqrt(rightDot);
        var rightInvMagnitude = 1.0f / rightMagnitude;
        rightNormalX *= rightInvMagnitude;
        rightNormalY *= rightInvMagnitude;
        rightNormalZ *= rightInvMagnitude;
        rightDistance *= rightInvMagnitude;
        outPlanes[planeFrustumRight].Normal = new float3(rightNormalX, rightNormalY, rightNormalZ);
        outPlanes[planeFrustumRight].Distance = rightDistance;

        // bottom & top
        otherVec[0] = finalMatrix[0][1];
        otherVec[1] = finalMatrix[1][1];
        otherVec[2] = finalMatrix[2][1];
        otherVec[3] = finalMatrix[3][1];

        var bottomNormalX = otherVec[0] + tmpVec[0];
        var bottomNormalY = otherVec[1] + tmpVec[1];
        var bottomNormalZ = otherVec[2] + tmpVec[2];
        var bottomDistance = otherVec[3] + tmpVec[3];
        var bottomDot = bottomNormalX * bottomNormalX + bottomNormalY * bottomNormalY + bottomNormalZ * bottomNormalZ;
        var bottomMagnitude = math.sqrt(bottomDot);
        var bottomInvMagnitude = 1.0f / bottomMagnitude;
        bottomNormalX *= bottomInvMagnitude;
        bottomNormalY *= bottomInvMagnitude;
        bottomNormalZ *= bottomInvMagnitude;
        bottomDistance *= bottomInvMagnitude;
        outPlanes[planeFrustumBottom].Normal = new float3(bottomNormalX, bottomNormalY, bottomNormalZ);
        outPlanes[planeFrustumBottom].Distance = bottomDistance;

        var topNormalX = -otherVec[0] + tmpVec[0];
        var topNormalY = -otherVec[1] + tmpVec[1];
        var topNormalZ = -otherVec[2] + tmpVec[2];
        var topDistance = -otherVec[3] + tmpVec[3];
        var topDot = topNormalX * topNormalX + topNormalY * topNormalY + topNormalZ * topNormalZ;
        var topMagnitude = math.sqrt(topDot);
        var topInvMagnitude = 1.0f / topMagnitude;
        topNormalX *= topInvMagnitude;
        topNormalY *= topInvMagnitude;
        topNormalZ *= topInvMagnitude;
        topDistance *= topInvMagnitude;
        outPlanes[planeFrustumTop].Normal = new float3(topNormalX, topNormalY, topNormalZ);
        outPlanes[planeFrustumTop].Distance = topDistance;

        // near & far
        otherVec[0] = finalMatrix[0][2];
        otherVec[1] = finalMatrix[1][2];
        otherVec[2] = finalMatrix[2][2];
        otherVec[3] = finalMatrix[3][2];

        var nearNormalX = otherVec[0] + tmpVec[0];
        var nearNormalY = otherVec[1] + tmpVec[1];
        var nearNormalZ = otherVec[2] + tmpVec[2];
        var nearDistance = otherVec[3] + tmpVec[3];
        var nearDot = nearNormalX * nearNormalX + nearNormalY * nearNormalY + nearNormalZ * nearNormalZ;
        var nearMagnitude = math.sqrt(nearDot);
        var nearInvMagnitude = 1.0f / nearMagnitude;
        nearNormalX *= nearInvMagnitude;
        nearNormalY *= nearInvMagnitude;
        nearNormalZ *= nearInvMagnitude;
        nearDistance *= nearInvMagnitude;
        outPlanes[planeFrustumNear].Normal = new float3(nearNormalX, nearNormalY, nearNormalZ);
        outPlanes[planeFrustumNear].Distance = nearDistance;

        var farNormalX = -otherVec[0] + tmpVec[0];
        var farNormalY = -otherVec[1] + tmpVec[1];
        var farNormalZ = -otherVec[2] + tmpVec[2];
        var farDistance = -otherVec[3] + tmpVec[3];
        var farDot = farNormalX * farNormalX + farNormalY * farNormalY + farNormalZ * farNormalZ;
        var farMagnitude = math.sqrt(farDot);
        var farInvMagnitude = 1.0f / farMagnitude;
        farNormalX *= farInvMagnitude;
        farNormalY *= farInvMagnitude;
        farNormalZ *= farInvMagnitude;
        farDistance *= farInvMagnitude;
        outPlanes[planeFrustumFar].Normal = new float3(farNormalX, farNormalY, farNormalZ);
        outPlanes[planeFrustumFar].Distance = farDistance;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float3 IntersectFrustumPlanes(float4 p0, float4 p1, float4 p2)
    {
        var n0 = p0.xyz;
        var n1 = p1.xyz;
        var n2 = p2.xyz;

        var det = math.dot(math.cross(n0, n1), n2);
        return (math.cross(n2, n1) * p0.w + math.cross(n0, n2) * p1.w - math.cross(n0, n1) * p2.w) * (1.0f / det);
    }

    private static OBB GetOBBInternal(quaternion rotation, float3 right, float3 up, float3 forward, ReadOnlySpan<float3> corners)
    {
        // Use corner[0] as an origin offset to preserve single-precision floating point accuracy
        var origin = corners[0];

        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);

        for (var i = 0; i < 8; i++)
        {
            var delta = corners[i] - origin;

            // Project onto the orthonormal axes
            var localPos = new float3(
                math.dot(delta, right),
                math.dot(delta, up),
                math.dot(delta, forward)
            );

            min = math.min(min, localPos);
            max = math.max(max, localPos);
        }

        var localCenter = (min + max) * 0.5f;

        // Half-extents convention (distance from center to each face along axes)
        var extents = (max - min) * 0.5f;

        // Reconstruct world-space center
        var worldCenter = origin + (right * localCenter.x) + (up * localCenter.y) + (forward * localCenter.z);

        return new OBB(rotation, worldCenter, extents);
    }

    public static OBB GetOBB(this in Frustum frustum)
    {
        var corners = (Span<float3>)stackalloc float3[8];

        corners[0] = IntersectFrustumPlanes(frustum[0], frustum[3], frustum[4]);
        corners[1] = IntersectFrustumPlanes(frustum[1], frustum[3], frustum[4]);
        corners[2] = IntersectFrustumPlanes(frustum[0], frustum[2], frustum[4]);
        corners[3] = IntersectFrustumPlanes(frustum[1], frustum[2], frustum[4]);
        corners[4] = IntersectFrustumPlanes(frustum[0], frustum[3], frustum[5]);
        corners[5] = IntersectFrustumPlanes(frustum[1], frustum[3], frustum[5]);
        corners[6] = IntersectFrustumPlanes(frustum[0], frustum[2], frustum[5]);
        corners[7] = IntersectFrustumPlanes(frustum[1], frustum[2], frustum[5]);

        var forward = frustum[4].Normal;
        if (math.lengthsq(forward) < 1e-6f)
        {
            // Fallback if planes are uninitialized: vector from near center to far center
            var nearCenter = (corners[0].xyz + corners[1].xyz + corners[2].xyz + corners[3].xyz) * 0.25f;
            var farCenter = (corners[4].xyz + corners[5].xyz + corners[6].xyz + corners[7].xyz) * 0.25f;
            forward = math.normalize(farCenter - nearCenter);
        }
        else
        {
            forward = math.normalize(forward);
        }

        // Extract Right axis across the near plane (corners[0] is Top-Left, corners[1] is Top-Right)
        var right = corners[1].xyz - corners[0].xyz;
        if (math.lengthsq(right) < 1e-6f)
        {
            right = (corners[3].xyz - corners[2].xyz) + (corners[5].xyz - corners[4].xyz);
        }
        right = math.normalize(right);

        // Orthonormalize basis (X = Right, Y = Up, Z = Forward)
        var up = math.normalize(math.cross(forward, right));
        right = math.cross(up, forward); // Enforce exact perpendicularity

        var rotation = new quaternion(new float3x3(right, up, forward));

        return GetOBBInternal(rotation, right, up, forward, corners);
    }

    public static OBB GetOBB(this in Frustum frustum, quaternion rotation)
    {
        var corners = (Span<float3>)stackalloc float3[8];

        corners[0] = IntersectFrustumPlanes(frustum[0], frustum[3], frustum[4]);
        corners[1] = IntersectFrustumPlanes(frustum[1], frustum[3], frustum[4]);
        corners[2] = IntersectFrustumPlanes(frustum[0], frustum[2], frustum[4]);
        corners[3] = IntersectFrustumPlanes(frustum[1], frustum[2], frustum[4]);
        corners[4] = IntersectFrustumPlanes(frustum[0], frustum[3], frustum[5]);
        corners[5] = IntersectFrustumPlanes(frustum[1], frustum[3], frustum[5]);
        corners[6] = IntersectFrustumPlanes(frustum[0], frustum[2], frustum[5]);
        corners[7] = IntersectFrustumPlanes(frustum[1], frustum[2], frustum[5]);

        var right = math.rotate(rotation, new float3(1f, 0f, 0f));
        var up = math.rotate(rotation, new float3(0f, 1f, 0f));
        var forward = math.rotate(rotation, new float3(0f, 0f, 1f));

        return GetOBBInternal(rotation, right, up, forward, corners);
    }

    extension(Frustum)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Frustum Create(float4x4 vpMatrix, float3 viewPos, [AllowCopy] float3 viewDir, float nearClip, float farClip)
        {
            var frustum = new Frustum();
            CalculateFrustumPlanes(vpMatrix, MemoryMarshal.CreateSpan(ref Unsafe.As<Frustum, Plane>(ref frustum), 6));

            viewDir = math.normalize(viewDir);
            var nearD = -math.dot(viewDir, viewPos) - nearClip;
            var farD = math.dot(viewDir, viewPos) + farClip;

            frustum[4] = new Plane(viewDir, nearD);
            frustum[5] = new Plane(-viewDir, farD);
            return frustum;
        }
    }
}
