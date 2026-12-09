using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Graphics.RHI;

public static class RootSignatureLayout
{
    public const int PUSH_CONSTANT_SLOT = 0;
    public const int VIEW_DATA_CBV_SLOT = 1;
    public const int FRAME_DATA_CBV_SLOT = 2;

    public const int PASS_PROPERTIES_CBV_SLOT = 3;

    public const int ROOT_PARAMETER_COUNT = 4;
}

[StructLayout(LayoutKind.Explicit, Size = 16)]
public struct PushConstantsData
{
    public const uint NUM_32BITS_VALUE = 16u / sizeof(uint);

    [FieldOffset(0)]
    public uint userData0;
    [FieldOffset(4)]
    public uint userData1;
    [FieldOffset(8)]
    public uint userData2;
    [FieldOffset(12)]
    public uint userData3;

    public readonly ReadOnlySpan<uint> AsUInts()
    {
        return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in userData0), (int)NUM_32BITS_VALUE);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct FrameData
{
    public uint sceneBuffer;
    public uint paletteOffsetBuffer;          // bindless index into PaletteOffsetBuffer
    public uint materialIndexBuffer;          // bindless index into MaterialIndexBuffer
    public uint materialBuffer;               // bindless index into Global MaterialPoolBuffer
    public uint punctualLightsBuffer;         // bindless index into GPUPunctualLight buffer
    public uint punctualLightCount;           // number of punctual lights gathered this frame
    public uint directionalLightBuffer;       // bindless index into GPUDirectionalLight buffer
    public uint directionalLightCount;        // number of directional lights gathered this frame
    public int primaryDirectionalLightIndex;  // index of primary shadow-casting directional light (-1 if none)
    public uint activeInstanceIndicesBuffer;  // bindless index into dense active instance indices buffer
    public uint pagePoolBuffer;               // bindless index into Global Page Pool (128KB slabs)
    public uint pageTableBuffer;              // bindless index into Global Page Table (pageID -> physicalSlot)
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct InstanceData
{
    public float4x4 localToWorld;
    public uint meshBuffer;
    public uint materialPaletteIndex;  // index into PaletteOffsetBuffer (from MaterialPaletteStore)
    public uint pad0;
    public uint pad1;
}

#if false
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Frustum
{
    [InlineArray(6)]
    public struct PlaneArray
    {
        private float4 _plane;
    }

    [InlineArray(8)]
    public struct CornerArray
    {
        private float4 _corner;
    }

    public PlaneArray planes;
    public CornerArray corners;

    private static void CalculateFrustumPlanes(float4x4 finalMatrix, ref PlaneArray outPlanes)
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
        outPlanes[planeFrustumLeft].xyz = new float3(leftNormalX, leftNormalY, leftNormalZ);
        outPlanes[planeFrustumLeft].w = leftDistance;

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
        outPlanes[planeFrustumRight].xyz = new float3(rightNormalX, rightNormalY, rightNormalZ);
        outPlanes[planeFrustumRight].w = rightDistance;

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
        outPlanes[planeFrustumBottom].xyz = new float3(bottomNormalX, bottomNormalY, bottomNormalZ);
        outPlanes[planeFrustumBottom].w = bottomDistance;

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
        outPlanes[planeFrustumTop].xyz = new float3(topNormalX, topNormalY, topNormalZ);
        outPlanes[planeFrustumTop].w = topDistance;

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
        outPlanes[planeFrustumNear].xyz = new float3(nearNormalX, nearNormalY, nearNormalZ);
        outPlanes[planeFrustumNear].w = nearDistance;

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
        outPlanes[planeFrustumFar].xyz = new float3(farNormalX, farNormalY, farNormalZ);
        outPlanes[planeFrustumFar].w = farDistance;
    }

    private static float3 IntersectFrustumPlanes(float4 p0, float4 p1, float4 p2)
    {
        var n0 = p0.xyz;
        var n1 = p1.xyz;
        var n2 = p2.xyz;

        var det = math.dot(math.cross(n0, n1), n2);
        return (math.cross(n2, n1) * p0.w + math.cross(n0, n2) * p1.w - math.cross(n0, n1) * p2.w) * (1.0f / det);
    }

    /// <summary>
    /// Creates a frustum from a view-projection matrix, camera position, and direction.
    /// </summary>
    /// <param name="vpMatrix">The view-projection matrix. </param>
    /// <param name="viewPos">The camera position. </param>
    /// <param name="viewDir">The camera direction. </param>
    /// <param name="nearClip">The near clip plane distance. </param>
    /// <param name="farClip">The far clip plane distance. </param>
    /// <returns>The created frustum. </returns>
    public static Frustum Create(float4x4 vpMatrix, float3 viewPos, float3 viewDir, float nearClip, float farClip)
    {
        var frustum = new Frustum();
        CalculateFrustumPlanes(vpMatrix, ref frustum.planes);

        viewDir = math.normalize(viewDir);
        var nearD = -math.dot(viewDir, viewPos) - nearClip;
        var farD = math.dot(viewDir, viewPos) + farClip;

        frustum.planes[4] = new float4(viewDir, nearD);
        frustum.planes[5] = new float4(-viewDir, farD);

        // Compute corners from the planes instead of projection matrix. Otherwise you get the same issue with near and far for oblique projection.
        frustum.corners[0] = new float4(IntersectFrustumPlanes(frustum.planes[0], frustum.planes[3], frustum.planes[4]), 0.0f);
        frustum.corners[1] = new float4(IntersectFrustumPlanes(frustum.planes[1], frustum.planes[3], frustum.planes[4]), 0.0f);
        frustum.corners[2] = new float4(IntersectFrustumPlanes(frustum.planes[0], frustum.planes[2], frustum.planes[4]), 0.0f);
        frustum.corners[3] = new float4(IntersectFrustumPlanes(frustum.planes[1], frustum.planes[2], frustum.planes[4]), 0.0f);
        frustum.corners[4] = new float4(IntersectFrustumPlanes(frustum.planes[0], frustum.planes[3], frustum.planes[5]), 0.0f);
        frustum.corners[5] = new float4(IntersectFrustumPlanes(frustum.planes[1], frustum.planes[3], frustum.planes[5]), 0.0f);
        frustum.corners[6] = new float4(IntersectFrustumPlanes(frustum.planes[0], frustum.planes[2], frustum.planes[5]), 0.0f);
        frustum.corners[7] = new float4(IntersectFrustumPlanes(frustum.planes[1], frustum.planes[2], frustum.planes[5]), 0.0f);

        return frustum;
    }

    /// <summary>
    /// Computes the tightest OBB enclosing the frustum aligned with its view axes.
    /// </summary>
    /// <returns>The computed OBB.</returns>
    public OBB GetOBB()
    {
        // Extract Forward axis from the near plane normal (planes[4])
        var forward = planes[4].xyz;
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

        return GetOBBInternal(rotation, right, up, forward);
    }

    /// <summary>
    /// Computes the OBB using a pre-existing camera rotation (skips axis extraction).
    /// </summary>
    /// <param name="rotation">The camera rotation quaternion.</param>
    /// <returns>The computed OBB.</returns>
    public OBB GetOBB(quaternion rotation)
    {
        var right = math.rotate(rotation, new float3(1f, 0f, 0f));
        var up = math.rotate(rotation, new float3(0f, 1f, 0f));
        var forward = math.rotate(rotation, new float3(0f, 0f, 1f));

        return GetOBBInternal(rotation, right, up, forward);
    }

    private OBB GetOBBInternal(quaternion rotation, float3 right, float3 up, float3 forward)
    {
        // Use corner[0] as an origin offset to preserve single-precision floating point accuracy
        var origin = corners[0].xyz;

        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);

        for (var i = 0; i < 8; i++)
        {
            var delta = corners[i].xyz - origin;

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
}
#endif

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ViewData
{
    public float4x4 viewMatrix;
    public float4x4 projectionMatrix;
    public float4x4 viewProjectionMatrix;
    public float4x4 preVPMatrix;
    public float4x4 invViewProjectionMatrix;
    public float3 cameraPosition;
    public float nearClip;
    public float3 cameraDirection;
    public float farClip;
    public float4 screenSize; // xy: size, zw: 1/size
    public float4 scaleBias;  // For dynamic resolution and relative mode texture. xy: scale, zw: offset
    public float4 jitterParams; // xy: current UV jitter, zw: previous UV jitter
    public uint frameIndex;
    public uint3 _viewDataPad;
    public float4 heightFogParams; // x: extinction, y: heightFalloff, z: baseHeight, w: maxDistance
    public Frustum frustum;
};

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MeshData
{
    public float3 worldBoundsMin;
    public uint globalPageTableOffset;
    public float3 worldBoundsMax;
    public uint pageCount;

    public uint rawBuffer;
    public uint meshletBufferOffset;
    public uint meshletVerticesBufferOffset;
    public uint meshletTrianglesBufferOffset;
    public uint meshletGroupBufferOffset;
    public uint meshletHierarchyBufferOffset;
    public uint meshletCount;
    public uint meshletGroupCount;
    public uint lodLevelCount;
    public uint materialSlotCount;     // number of material slots baked into this mesh's meshlets
    public float positionQuantStep;    // uniform object-space grid step for cluster-local quantized positions
};
