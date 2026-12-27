using Ghost.Core.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.InteropServices;

namespace Ghost.Core.Graphics;

[Flags]
public enum MeshFlags : byte
{
    None = 0,
    Skinned = 1 << 0,
    Skin16BitBones = 1 << 1,
    HasSkinnedBoneInfluences = 1 << 2,
}

/// <summary>
/// Per-meshlet or per-hierarchy-node unique influencing bone list for animation-free Bone-Union AABB culling.
/// Stores up to <see cref="MAX_BONES"/> sorted bone indices padded with <see cref="INVALID_BONE"/>.
/// <c>bone0 == INVALID_BONE</c> signals overflow (&gt;8 unique bones; fall back to instance animated AABB).
/// <c>bone1 == INVALID_BONE</c> (with valid <c>bone0</c>) is the rigid single-bone fast path.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 2, Size = 16)]
public struct SkinnedMeshletBones
{
    public const int MAX_BONES = 8;
    public const ushort INVALID_BONE = 0xFFFF;

    public ushort bone0;
    public ushort bone1;
    public ushort bone2;
    public ushort bone3;
    public ushort bone4;
    public ushort bone5;
    public ushort bone6;
    public ushort bone7;

    public static SkinnedMeshletBones Overflow => new()
    {
        bone0 = INVALID_BONE,
        bone1 = INVALID_BONE,
        bone2 = INVALID_BONE,
        bone3 = INVALID_BONE,
        bone4 = INVALID_BONE,
        bone5 = INVALID_BONE,
        bone6 = INVALID_BONE,
        bone7 = INVALID_BONE,
    };

    public readonly bool IsOverflow => bone0 == INVALID_BONE;
    public readonly bool IsRigidSingleBone => bone0 != INVALID_BONE && bone1 == INVALID_BONE;

    public static unsafe SkinnedMeshletBones FromSpan(ReadOnlySpan<ushort> bones)
    {
        if (bones.Length == 0 || bones.Length > MAX_BONES)
        {
            return Overflow;
        }

        var result = Overflow;
        var dst = &result.bone0;
        for (var i = 0; i < bones.Length; i++)
        {
            dst[i] = bones[i];
        }
        return result;
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 2, Size = 12)]
public struct SkinVertexWeights : IEquatable<SkinVertexWeights>
{
    public const int PACKED_8BIT_BYTES = 8;
    public const int PACKED_16BIT_BYTES = 12;
    public ushort bone0;
    public ushort bone1;
    public ushort bone2;
    public ushort bone3;
    public byte weight0;
    public byte weight1;
    public byte weight2;
    public byte weight3;

    public static SkinVertexWeights Default => new() { weight0 = 255 };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint PackBoneIndices8()
    {
        return (uint)(bone0 & 0xFFu) | ((uint)(bone1 & 0xFFu) << 8) | ((uint)(bone2 & 0xFFu) << 16) | ((uint)(bone3 & 0xFFu) << 24);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void PackBoneIndices16(out uint low01, out uint high23)
    {
        low01 = bone0 | ((uint)bone1 << 16);
        high23 = bone2 | ((uint)bone3 << 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint PackWeights()
    {
        return weight0 | ((uint)weight1 << 8) | ((uint)weight2 << 16) | ((uint)weight3 << 24);
    }

    public readonly bool Equals(SkinVertexWeights other)
    {
        return bone0 == other.bone0 && bone1 == other.bone1 && bone2 == other.bone2 && bone3 == other.bone3
            && weight0 == other.weight0 && weight1 == other.weight1 && weight2 == other.weight2 && weight3 == other.weight3;
    }

    public override readonly bool Equals(object? obj) => obj is SkinVertexWeights other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(bone0, bone1, bone2, bone3, PackWeights());
}

[StructLayout(LayoutKind.Sequential)]
public struct MaterialPartInfo
{
    public int materialIndex;
    public int vertexStart;
    public int vertexCount;
    public int indexStart;
    public int indexCount;
}

[StructLayout(LayoutKind.Sequential, Size = 96)]
public struct Meshlet
{
    public SphereBounds boundingSphere;         // 16 bytes
    public SphereBounds parentBoundingSphere;   // 16 bytes
    public AABB boundingBox;                    // 24 bytes
    public uint vertexOffset;                   // 4 bytes (byte offset from page start to quantized position bitstream)
    public uint triangleOffset;                 // 4 bytes (byte offset from page start to 18-bit packed triangle bitstream)
    public uint pageIndex;                      // 4 bytes (low 16b: owning pageIndex, high 16b: refined childPageIndex or 0xFFFF)
    public float clusterError;                  // 4 bytes (geometric error of this meshlet/cluster)
    public float parentError;                   // 4 bytes (geometric refinement error carried into runtime LOD tests)
    public byte vertexCount;                    // 1 byte (max 64)
    public byte triangleCount;                  // 1 byte (max 126)
    public byte localMaterialIndex;             // 1 byte (mesh-local material slot)
    public byte lodLevel;                       // 1 byte (this meshlet's LOD level)
    public float maxEdgeLength;                 // 4 bytes (maximum triangle edge length in object space)
    public uint packedQuantOrigin0;             // 4 bytes (qMin.x [21b] | qMin.y_low [11b])
    public uint packedQuantOrigin1;             // 4 bytes (qMin.y_high [10b] | qMin.z [21b])
    public uint packedFormat;                   // 4 bytes (bitsX [5b] | bitsY [5b] | bitsZ [5b] | hasColor [1b] | attrWordOffset [15b])

    public const uint PAGE_INDEX_MASK = 0xFFFFu;
    public const uint INVALID_CHILD_PAGE_INDEX = 0xFFFFu;

    public static uint PackPageIndices(uint ownerPageIndex, uint childPageIndex) => (ownerPageIndex & PAGE_INDEX_MASK) | ((childPageIndex & PAGE_INDEX_MASK) << 16);

    public readonly uint PageIndex => pageIndex & PAGE_INDEX_MASK;

    public readonly uint ChildPageIndex => (pageIndex >> 16) & PAGE_INDEX_MASK;
}

[StructLayout(LayoutKind.Sequential, Size = 64)]
public struct MeshletGroup
{
    public SphereBounds boundingSphere;         // 16 bytes
    public AABB boundingBox;                    // 24 bytes
    public float parentError;                   // 4 bytes
    public uint meshletStartIndex;              // 4 bytes (page-local meshlet index inside pageIndex)
    public uint meshletCount;                   // 4 bytes (number of meshlets in the group)
    public uint pageIndex;                      // 4 bytes (page owning this group)
    public uint lodLevel;                       // 4 bytes (group LOD level)
    private uint _reserved;                     // 4 bytes
}

[StructLayout(LayoutKind.Sequential, Size = 32)]
public struct MeshletHierarchyNode
{
    public SphereBounds bounds;
    public float error;
    public int groupIndex;
    public uint childOffset;
    public uint childCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct MeshletMeshData : IDisposable
{
    public UnsafeList<Meshlet> meshlets;
    public UnsafeList<int> meshletRefinedGroups;
    public UnsafeList<MeshletGroup> groups;
    public UnsafeList<MeshletHierarchyNode> hierarchyNodes;
    public UnsafeList<PackedVertex> meshletVertices;
    public UnsafeList<SkinVertexWeights> meshletSkinWeights;
    public UnsafeList<SkinnedMeshletBones> meshletSkinnedBones;
    public UnsafeList<SkinnedMeshletBones> hierarchyNodeBones;
    public UnsafeList<uint> meshletTriangles;
    public int meshletCount;
    public int meshletGroupCount;
    public int lodLevelCount;
    public int materialSlotCount;
    public MeshFlags meshFlags;

    public readonly MeshletMeshData Clone()
    {
        var newData = this;

        newData.meshlets = meshlets.Clone(AllocationHandle.Persistent);
        newData.meshletRefinedGroups = meshletRefinedGroups.IsCreated ? meshletRefinedGroups.Clone(AllocationHandle.Persistent) : default;
        newData.groups = groups.Clone(AllocationHandle.Persistent);
        newData.hierarchyNodes = hierarchyNodes.Clone(AllocationHandle.Persistent);
        newData.meshletVertices = meshletVertices.Clone(AllocationHandle.Persistent);
        newData.meshletSkinWeights = meshletSkinWeights.IsCreated ? meshletSkinWeights.Clone(AllocationHandle.Persistent) : default;
        newData.meshletSkinnedBones = meshletSkinnedBones.IsCreated ? meshletSkinnedBones.Clone(AllocationHandle.Persistent) : default;
        newData.hierarchyNodeBones = hierarchyNodeBones.IsCreated ? hierarchyNodeBones.Clone(AllocationHandle.Persistent) : default;
        newData.meshletTriangles = meshletTriangles.Clone(AllocationHandle.Persistent);

        return newData;
    }

    public void Dispose()
    {
        meshlets.Dispose();
        meshletRefinedGroups.Dispose();
        groups.Dispose();
        hierarchyNodes.Dispose();
        meshletVertices.Dispose();
        meshletSkinWeights.Dispose();
        meshletSkinnedBones.Dispose();
        hierarchyNodeBones.Dispose();
        meshletTriangles.Dispose();
    }
}

[StructLayout(LayoutKind.Sequential, Size = 256)]
public struct MeshContentHeader
{
    public const uint MAGIC = 0x48534D47; // GMSH
    public const uint VERSION = 10;

    public const byte METADATA_MASK_HIERARCHY = 1 << 0;
    public const byte METADATA_MASK_GROUP = 1 << 1;
    public const byte METADATA_MASK_HIERARCHY_BONES = 1 << 2;
    public const byte METADATA_MASK_RAYTRACING_PROXY = 1 << 3;

    public const byte RT_PROXY_FLAG_HAS_UV0 = 1 << 0;
    public const byte RT_PROXY_FLAG_HAS_MATERIAL_SLOTS = 1 << 1;
    public const byte RT_PROXY_FLAG_HAS_SKIN_WEIGHTS = 1 << 2;

    public uint magic;
    public uint version;

    public int meshletCount;
    public int meshletGroupCount;
    public int meshletHierarchyNodeCount;
    public int materialSlotCount;
    public int lodLevelCount;
    public int pageCount;
    public int rootPageCount;
    public int rootMeshletCount;

    public float3 boundsMin;
    public float3 boundsMax;
    public float3 boundingSphereCenter;
    public float boundingSphereRadius;

    public long hierarchyOffset;
    public long hierarchySize;
    public long groupOffset;
    public long groupSize;
    public long hierarchyBonesOffset;
    public long hierarchyBonesSize;
    public long pageDirectoryOffset;
    public long pageDirectorySize;
    public long rootPageOffset;
    public long rootPageSize;
    public long bulkPagesOffset;
    public long bulkPagesSize;
    public long materialPartOffset;
    public long materialPartSize;

    public long rayTracingProxyOffset;
    public long rayTracingProxySize;
    public int rayTracingProxyVertexCount;
    public int rayTracingProxyIndexCount;

    public long hierarchyUncompressedSize;
    public long groupUncompressedSize;
    public long hierarchyBonesUncompressedSize;
    public long rayTracingProxyUncompressedSize;
    public PageCompressionMethod metadataCompression;
    public byte metadataCompressionMask;
    public byte rayTracingProxyFlags;
    public MeshFlags meshFlags;
    public float positionQuantStep;
}

[StructLayout(LayoutKind.Sequential)]
public struct MeshContentMaterialPart
{
    public int materialIndex;
    public int indexStart;
    public int indexCount;
    public int vertexStart;
    public int vertexCount;
}
