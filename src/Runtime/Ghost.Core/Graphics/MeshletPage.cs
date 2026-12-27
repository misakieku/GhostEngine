using System.Runtime.InteropServices;

namespace Ghost.Core.Graphics;

public static class MeshletPageConstants
{
    /// <summary>
    /// Fixed page size for meshlet streaming pages (128 KB).
    /// </summary>
    public const int PAGE_SIZE = 128 * 1024; // 131,072 bytes
    public const int MESHLET_PAGE_SHIFT = 10; // 10 bits local meshlet index (max 1024/page), 22 bits page index (max 4M pages/mesh)
    public const uint MESHLET_LOCAL_MASK = (1u << MESHLET_PAGE_SHIFT) - 1u;
    public const uint ROOT_PAGE_IN_MESH_BUFFER = 0xFFFFFFFEu; // Sentinel for Root Page 0 stored compactly in Mesh_Buffer
}

/// <summary>
/// Fixed-size header stored at the beginning of each 128KB meshlet page.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public struct PageHeader
{
    public const uint MAGIC = 0x50414745; // 'PAGE'
    public const uint SKINNED_BONES_OFFSET_BYTE = 28u;

    public uint magic;                  // 4 bytes
    public ushort meshletCount;         // 2 bytes
    public ushort vertexCount;          // 2 bytes
    public uint triangleCount;          // 4 bytes
    public uint meshletOffset;          // 4 bytes (byte offset from page start to Meshlet[])
    public uint vertexOffset;           // 4 bytes (byte offset from page start to quantized positions)
    public uint triangleOffset;         // 4 bytes (byte offset from page start to uint[] micro-triangles)
    public uint pageIndex;              // 4 bytes (logical page index within the asset)
    public uint skinnedBonesOffset;     // 4 bytes (byte offset to SkinnedMeshletBones[], or 0 when static)
}

/// <summary>
/// Compression algorithm applied to a meshlet page or static mesh metadata section on disk.
/// </summary>
public enum PageCompressionMethod : byte
{
    None = 0,
    Zstd = 1
}

/// <summary>
/// Flags describing the disk payload encoding of a meshlet page.
/// </summary>
[Flags]
public enum PageFlags : byte
{
    None = 0,
    Deduplicated = 1 << 0,
}

/// <summary>
/// Directory entry stored in .gmsh assets describing the location and payload size of each 128KB page.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public struct PageDirectoryEntry
{
    public ulong fileOffset;            // 8 bytes (byte offset within .gmsh file)
    public uint compressedSize;         // 4 bytes (size on disk)
    public uint uncompressedSize;       // 4 bytes (decompressed disk payload size in bytes, <= 131072)
    public uint meshletStartIndex;      // 4 bytes (first global meshlet index in this page)
    public ushort meshletCount;         // 2 bytes (number of meshlets in this page)
    public byte lodLevel;               // 1 byte (predominant LOD level)
    public byte isRootPage;             // 1 byte (1 if Root Page 0, 0 for bulk streaming pages)
    public PageCompressionMethod compressionMethod; // 1 byte
    public PageFlags flags;             // 1 byte
    public ushort parentPageCount;      // 2 bytes (number of parent page dependencies in DiskPageHeader)
    public uint memoryPageSize;         // 4 bytes (transcoded runtime memory page size in bytes, <= 131072)
}

/// <summary>
/// Header stored at the start of a deduplicated disk meshlet page.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 80)]
public struct DiskPageHeader
{
    public const uint MAGIC = 0x47415044; // 'DPAG'

    public uint magic;                  // 0
    public ushort meshletCount;         // 4
    public ushort parentPageCount;      // 6
    public uint uniqueVertexCount;      // 8
    public uint totalVertexRefCount;    // 12
    public uint memoryPageSize;         // 16
    public uint pageMinX;               // 20
    public uint pageMinY;               // 24
    public uint pageMinZ;               // 28
    public uint packedPosFormat;        // 32: bits 0..7 bytesX, 8..15 bytesY, 16..23 bytesZ, 24 hasAnyVertexColor, 25 isSkinned, 26 use16BitBones, 27 hasSkinnedBones
    public uint parentTableOffset;      // 36 (DiskMeshletHeader[] starts immediately after header at offset 80)
    public uint ctrlOffset;             // 40 (packed 2-bit control codes per vertex reference)
    public uint samePageRefOffset;      // 44 (ushort[] indices into unique vertices for code 01)
    public uint parentRefOffset;        // 48 (uint[] parent vertex refs for code 10)
    public uint uniquePosOffset;        // 52 (SoA byte-aligned dx[], dy[], dz[] delta arrays)
    public uint uniqueAttrOffset;       // 56 (SoA uint normals[], uint uvs[], optional uint colors[])
    public uint triangleOffset;         // 60 (concatenated per-meshlet 18-bit triangle bitstreams)
    public uint meshletOffset;          // 64 (embedded Meshlet[meshletCount] descriptors)
    public uint uniqueSkinOffset;       // 68 (SoA uint skin word arrays for unique vertices, or 0 when static)
    public uint diskSkinnedBonesOffset; // 72 (byte offset to SkinnedMeshletBones[meshletCount] in disk page, or 0)
    public uint memorySkinnedBonesOffset; // 76 (byte offset to SkinnedMeshletBones[meshletCount] in transcoded memory page, or 0)
}

/// <summary>
/// Per-meshlet directory entry inside a deduplicated disk meshlet page.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 16)]
public struct DiskMeshletHeader
{
    public uint uniqueVertexStart;
    public uint samePageRefStart;
    public uint parentRefStart;
    public uint ctrlByteOffset;
}
