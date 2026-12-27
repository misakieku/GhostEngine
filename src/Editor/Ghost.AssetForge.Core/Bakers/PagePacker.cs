using Ghost.Core.Graphics;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

/// <summary>
/// Result of bundling meshlets into 128KB streaming pages.
/// </summary>
public struct PackedMeshPages : IDisposable
{
    public UnsafeList<Meshlet> reorderedMeshlets;
    public UnsafeList<PageDirectoryEntry> pageDirectory;
    public byte[][] pageBuffers;
    public float positionQuantStep;

    public void Dispose()
    {
        reorderedMeshlets.Dispose();
        pageDirectory.Dispose();
    }
}

/// <summary>
/// Bundles cluster meshlets, quantized local positions, compact attributes, and 18-bit micro-triangles into 128KB self-contained pages.
/// </summary>
public static unsafe class PagePacker
{
    private struct MeshletEncodingInfo
    {
        public uint minX;
        public uint minY;
        public uint minZ;
        public int bitsX;
        public int bitsY;
        public int bitsZ;
        public bool hasVertexColor;
        public int posByteSize;
        public int attrByteSize;
        public int triByteSize;

        public readonly int TotalBytes => posByteSize + attrByteSize + triByteSize;
    }

    public static PackedMeshPages PackPages(MeshletMeshData* meshletData, AABB meshBounds, int positionQuantBits, AllocationHandle handle)
    {
        var totalMeshletCount = meshletData->meshlets.Count;
        var groupCount = meshletData->groups.Count;
        var levelCount = meshletData->lodLevelCount;

        var clampedBits = Math.Clamp(positionQuantBits, 16, PackedVertex.MAX_POSITION_QUANT_BITS);
        var maxGrid = (1u << clampedBits) - 1u;
        var quantStep = PackedVertex.ComputePositionQuantStep(meshBounds.Min, meshBounds.Max, clampedBits);

        using var encodingInfos = new UnsafeArray<MeshletEncodingInfo>(Math.Max(1, totalMeshletCount), handle);
        PrecomputeMeshletEncodingInfos(meshletData, meshBounds.Min, quantStep, maxGrid, encodingInfos.AsSpan());

        var reorderedMeshlets = new UnsafeList<Meshlet>(totalMeshletCount, handle);
        var reorderedRefinedGroups = new UnsafeList<int>(totalMeshletCount, handle);
        try
        {
            var pageDirectory = new UnsafeList<PageDirectoryEntry>(16, handle);
        var pageBuffers = new List<byte[]>();
        var packedPageIndices = new List<PackedPageVertexIndex>();

        // Determine how many coarse LOD levels fit into Root Page 0 (128 KB)
        var hasSkinnedBones = (meshletData->meshFlags & MeshFlags.HasSkinnedBoneInfluences) != 0 && meshletData->meshletSkinnedBones.IsCreated;
        var rootLod = Math.Max(0, levelCount - 1);
        var rootEstimatedBytes = sizeof(PageHeader);
        for (var l = levelCount - 1; l >= 0; l--)
        {
            var lodBytes = 0;
            for (var g = 0; g < groupCount; g++)
            {
                if (meshletData->groups[g].lodLevel == (uint)l)
                {
                    lodBytes += EstimateGroupBytes(meshletData->groups[g], encodingInfos.AsReadOnly(), hasSkinnedBones);
                }
            }

            if (rootEstimatedBytes + lodBytes <= MeshletPageConstants.PAGE_SIZE)
            {
                rootEstimatedBytes += lodBytes;
                rootLod = l;
            }
            else
            {
                break;
            }
        }

        // Group indices segregated into Root groups and Bulk groups
        using var rootGroupIndices = new UnsafeList<int>(groupCount, handle);
        using var bulkGroupIndices = new UnsafeList<int>(groupCount, handle);

        // Populate root vs bulk groups
        for (var g = 0; g < groupCount; g++)
        {
            if (meshletData->groups[g].lodLevel >= (uint)rootLod)
            {
                rootGroupIndices.Add(g);
            }
            else
            {
                bulkGroupIndices.Add(g);
            }
        }

        // If no root groups found, fallback all groups to root
        if (rootGroupIndices.Count == 0)
        {
            for (var g = 0; g < groupCount; g++)
            {
                rootGroupIndices.Add(g);
            }
            bulkGroupIndices.Clear();
        }

        // Pack Page 0: Root Page (Pinned coarsest LOD)
        PackSinglePage(
            pageIndex: 0,
            isRootPage: true,
            groupIndices: rootGroupIndices.AsSpan(),
            predominantLod: (byte)rootLod,
            meshletData: meshletData,
            encodingInfos: encodingInfos.AsReadOnly(),
            boundsMin: meshBounds.Min,
            quantStep: quantStep,
            maxGrid: maxGrid,
            reorderedMeshlets: ref reorderedMeshlets,
            reorderedRefinedGroups: ref reorderedRefinedGroups,
            pageDirectory: ref pageDirectory,
            pageBuffers: pageBuffers,
            packedPageIndices: packedPageIndices,
            handle: handle);

        // Pack Bulk Pages 1..N (Streamable fine LODs sorted coarse-to-fine, spatially clustered via 3D Morton code)
        if (bulkGroupIndices.Count > 0)
        {
            SortBulkGroupsByLodAndMorton(meshletData, meshBounds, bulkGroupIndices.AsSpan(), handle);

            var currentGroupBatch = new List<int>();
            var currentBatchEstimatedBytes = sizeof(PageHeader);
            var batchLod = (byte)meshletData->groups[bulkGroupIndices[0]].lodLevel;
            var batchLodBytes = 0;

            for (var i = 0; i < bulkGroupIndices.Count; i++)
            {
                var gIdx = bulkGroupIndices[i];
                ref readonly var grp = ref meshletData->groups[gIdx];

                var groupBytes = EstimateGroupBytes(grp, encodingInfos.AsReadOnly(), hasSkinnedBones);
                var lodChanged = grp.lodLevel != batchLod;

                // Emit the page when full or when transitioning LOD levels after filling at least a quarter page
                if (currentGroupBatch.Count > 0 && ((currentBatchEstimatedBytes + groupBytes > MeshletPageConstants.PAGE_SIZE) || (lodChanged && currentBatchEstimatedBytes >= MeshletPageConstants.PAGE_SIZE / 4)))
                {
                    PackSinglePage(
                        pageIndex: (uint)pageDirectory.Count,
                        isRootPage: false,
                        groupIndices: CollectionsMarshal.AsSpan(currentGroupBatch),
                        predominantLod: batchLod,
                        meshletData: meshletData,
                        encodingInfos: encodingInfos.AsReadOnly(),
                        boundsMin: meshBounds.Min,
                        quantStep: quantStep,
                        maxGrid: maxGrid,
                        reorderedMeshlets: ref reorderedMeshlets,
                        reorderedRefinedGroups: ref reorderedRefinedGroups,
                        pageDirectory: ref pageDirectory,
                        pageBuffers: pageBuffers,
                        packedPageIndices: packedPageIndices,
                        handle: handle);

                    currentGroupBatch.Clear();
                    currentBatchEstimatedBytes = sizeof(PageHeader);
                    batchLod = (byte)grp.lodLevel;
                    batchLodBytes = 0;
                }

                currentGroupBatch.Add(gIdx);
                currentBatchEstimatedBytes += groupBytes;
                if (grp.lodLevel == batchLod)
                {
                    batchLodBytes += groupBytes;
                }
                else if (groupBytes > batchLodBytes)
                {
                    batchLod = (byte)grp.lodLevel;
                    batchLodBytes = groupBytes;
                }
            }

            if (currentGroupBatch.Count > 0)
            {
                PackSinglePage(
                    pageIndex: (uint)pageDirectory.Count,
                    isRootPage: false,
                    groupIndices: CollectionsMarshal.AsSpan(currentGroupBatch),
                    predominantLod: batchLod,
                    meshletData: meshletData,
                    encodingInfos: encodingInfos.AsReadOnly(),
                    boundsMin: meshBounds.Min,
                    quantStep: quantStep,
                    maxGrid: maxGrid,
                    reorderedMeshlets: ref reorderedMeshlets,
                    reorderedRefinedGroups: ref reorderedRefinedGroups,
                    pageDirectory: ref pageDirectory,
                    pageBuffers: pageBuffers,
                    packedPageIndices: packedPageIndices,
                    handle: handle);
            }
        }

        // Patch each meshlet's packed pageIndex (low 16b: owner, high 16b: refined child page or 0xFFFF) in both reorderedMeshlets and serialized page buffers.
        for (var p = 0; p < pageDirectory.Count; p++)
        {
            if ((uint)p >= Meshlet.INVALID_CHILD_PAGE_INDEX)
            {
                throw new InvalidOperationException($"Page index {p} exceeds 16-bit Meshlet packed limit ({Meshlet.INVALID_CHILD_PAGE_INDEX - 1u}).");
            }

            var dir = pageDirectory[p];
            var mlStart = (int)dir.meshletStartIndex;
            var mlCount = (int)dir.meshletCount;
            if (mlCount == 0)
            {
                continue;
            }

            var pageBuf = pageBuffers[p];
            fixed (byte* pBuf = pageBuf)
            {
                var magic = *(uint*)pBuf;
                uint meshletByteOffset;
                if (magic == PageHeader.MAGIC)
                {
                    meshletByteOffset = ((PageHeader*)pBuf)->meshletOffset;
                }
                else if (magic == DiskPageHeader.MAGIC)
                {
                    meshletByteOffset = ((DiskPageHeader*)pBuf)->meshletOffset;
                }
                else
                {
                    throw new InvalidOperationException($"Unexpected page magic 0x{magic:X8} in page {p}.");
                }

                var pDiskMeshlets = (Meshlet*)(pBuf + meshletByteOffset);
                for (var m = 0; m < mlCount; m++)
                {
                    var refinedGroup = reorderedRefinedGroups[mlStart + m];
                    var childPageIndex = (refinedGroup >= 0 && refinedGroup < groupCount)
                        ? meshletData->groups[refinedGroup].pageIndex
                        : Meshlet.INVALID_CHILD_PAGE_INDEX;

                    if (childPageIndex != Meshlet.INVALID_CHILD_PAGE_INDEX && childPageIndex >= Meshlet.INVALID_CHILD_PAGE_INDEX)
                    {
                        throw new InvalidOperationException($"Child page index {childPageIndex} exceeds 16-bit Meshlet packed limit ({Meshlet.INVALID_CHILD_PAGE_INDEX - 1u}).");
                    }

                    var packed = Meshlet.PackPageIndices((uint)p, childPageIndex);
                    reorderedMeshlets[mlStart + m].pageIndex = packed;
                    pDiskMeshlets[m].pageIndex = packed;
                }
            }
        }

            // Update meshletData->meshlets and meshletRefinedGroups with reordered meshlets
            meshletData->meshlets.Clear();
            meshletData->meshlets.AddRange(reorderedMeshlets.AsSpan());
            if (meshletData->meshletRefinedGroups.IsCreated)
            {
                meshletData->meshletRefinedGroups.Clear();
                meshletData->meshletRefinedGroups.AddRange(reorderedRefinedGroups.AsSpan());
            }

            return new PackedMeshPages
            {
                reorderedMeshlets = reorderedMeshlets,
                pageDirectory = pageDirectory,
                pageBuffers = pageBuffers.ToArray(),
                positionQuantStep = quantStep,
            };
        }
        finally
        {
            reorderedRefinedGroups.Dispose();
        }
    }

    private static void PrecomputeMeshletEncodingInfos(MeshletMeshData* meshletData, float3 boundsMin, float quantStep, uint maxGrid, Span<MeshletEncodingInfo> infos)
    {
        var isSkinned = (meshletData->meshFlags & MeshFlags.Skinned) != 0 && meshletData->meshletSkinWeights.IsCreated;
        var skinBytes = isSkinned ? (((meshletData->meshFlags & MeshFlags.Skin16BitBones) != 0) ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES) : 0;

        for (var m = 0; m < meshletData->meshlets.Count; m++)
        {
            ref readonly var ml = ref meshletData->meshlets[m];
            var minX = uint.MaxValue;
            var minY = uint.MaxValue;
            var minZ = uint.MaxValue;
            var maxX = 0u;
            var maxY = 0u;
            var maxZ = 0u;
            var hasColor = false;

            for (var v = 0; v < ml.vertexCount; v++)
            {
                ref readonly var vert = ref meshletData->meshletVertices[(int)ml.vertexOffset + v];
                PackedVertex.QuantizePosition(vert.position, boundsMin, quantStep, maxGrid, out var qx, out var qy, out var qz);
                if (qx < minX) minX = qx;
                if (qy < minY) minY = qy;
                if (qz < minZ) minZ = qz;
                if (qx > maxX) maxX = qx;
                if (qy > maxY) maxY = qy;
                if (qz > maxZ) maxZ = qz;

                if (vert.color.r != 255 || vert.color.g != 255 || vert.color.b != 255 || vert.color.a != 255)
                {
                    hasColor = true;
                }
            }

            if (ml.vertexCount == 0)
            {
                minX = 0;
                minY = 0;
                minZ = 0;
            }

            var bitsX = PackedVertex.BitWidth(maxX - minX);
            var bitsY = PackedVertex.BitWidth(maxY - minY);
            var bitsZ = PackedVertex.BitWidth(maxZ - minZ);
            var totalPosBits = ml.vertexCount * (bitsX + bitsY + bitsZ);
            var posWords = totalPosBits > 0 ? ((totalPosBits + 31) >> 5) : 0;
            var attrStride = (hasColor ? (sizeof(PackedAttribute) + sizeof(Color32)) : sizeof(PackedAttribute)) + skinBytes;
            var triBits = ml.triangleCount * 18;
            var triWords = triBits > 0 ? ((triBits + 31) >> 5) : 0;

            infos[m] = new MeshletEncodingInfo
            {
                minX = minX,
                minY = minY,
                minZ = minZ,
                bitsX = bitsX,
                bitsY = bitsY,
                bitsZ = bitsZ,
                hasVertexColor = hasColor,
                posByteSize = posWords * 4,
                attrByteSize = ml.vertexCount * attrStride,
                triByteSize = triWords * 4,
            };
        }
    }

    private struct BulkGroupSortKey : IComparable<BulkGroupSortKey>
    {
        public int groupIndex;
        public uint lodLevel;
        public uint morton3D;

        public readonly int CompareTo(BulkGroupSortKey other)
        {
            var lodCmp = other.lodLevel.CompareTo(lodLevel);
            if (lodCmp != 0)
            {
                return lodCmp;
            }

            var mortonCmp = morton3D.CompareTo(other.morton3D);
            return mortonCmp != 0 ? mortonCmp : groupIndex.CompareTo(other.groupIndex);
        }
    }

    private static void SortBulkGroupsByLodAndMorton(MeshletMeshData* meshletData, AABB meshBounds, Span<int> bulkGroupIndices, AllocationHandle handle)
    {
        var boundsSize = math.max(meshBounds.Max - meshBounds.Min, new float3(1e-5f));
        using var keys = new UnsafeArray<BulkGroupSortKey>(bulkGroupIndices.Length, handle);

        for (var i = 0; i < bulkGroupIndices.Length; i++)
        {
            var gIdx = bulkGroupIndices[i];
            ref readonly var grp = ref meshletData->groups[gIdx];
            keys[i] = new BulkGroupSortKey
            {
                groupIndex = gIdx,
                lodLevel = grp.lodLevel,
                morton3D = ComputeMortonCode3D(grp.boundingSphere.Center, meshBounds.Min, boundsSize),
            };
        }

        keys.AsSpan().Sort();
        for (var i = 0; i < bulkGroupIndices.Length; i++)
        {
            bulkGroupIndices[i] = keys[i].groupIndex;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ComputeMortonCode3D(float3 center, float3 boundsMin, float3 boundsSize)
    {
        var normalized = math.saturate((center - boundsMin) / boundsSize);
        var x = (uint)math.min(1023.0f, normalized.x * 1023.0f);
        var y = (uint)math.min(1023.0f, normalized.y * 1023.0f);
        var z = (uint)math.min(1023.0f, normalized.z * 1023.0f);
        return ExpandBits10(x) | (ExpandBits10(y) << 1) | (ExpandBits10(z) << 2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ExpandBits10(uint v)
    {
        v = (v * 0x00010001u) & 0xFF0000FFu;
        v = (v * 0x00000101u) & 0x0F00F00Fu;
        v = (v * 0x00000011u) & 0xC30C30C3u;
        v = (v * 0x00000005u) & 0x49249249u;
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EstimateGroupBytes(in MeshletGroup grp, ReadOnlyView<MeshletEncodingInfo> encodingInfos, bool hasSkinnedBones)
    {
        var bytes = (int)grp.meshletCount * (sizeof(Meshlet) + (hasSkinnedBones ? sizeof(SkinnedMeshletBones) : 0));
        for (var m = 0; m < (int)grp.meshletCount; m++)
        {
            bytes += encodingInfos[(int)grp.meshletStartIndex + m].TotalBytes;
        }
        return bytes;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBits(uint* pDst, int bitOffset, uint value, int bitCount)
    {
        if (bitCount <= 0)
        {
            return;
        }

        var wordIndex = bitOffset >> 5;
        var bitInWord = bitOffset & 31;
        var masked = value & ((1u << bitCount) - 1u);
        pDst[wordIndex] |= masked << bitInWord;
        if (bitInWord + bitCount > 32)
        {
            pDst[wordIndex + 1] |= masked >> (32 - bitInWord);
        }
    }

    private readonly struct DedupeVertexKey : IEquatable<DedupeVertexKey>
    {
        public readonly uint qPos0;
        public readonly uint qPos1;
        public readonly uint packedNormal;
        public readonly uint uv;
        public readonly uint color;
        public readonly uint skin0;
        public readonly uint skin1;
        public readonly uint skin2;

        public DedupeVertexKey(uint qx, uint qy, uint qz, uint packedNormal, uint uv, uint color, uint skin0 = 0u, uint skin1 = 0u, uint skin2 = 0u)
        {
            PackedVertex.PackQuantOrigin(qx, qy, qz, out qPos0, out qPos1);
            this.packedNormal = packedNormal;
            this.uv = uv;
            this.color = color;
            this.skin0 = skin0;
            this.skin1 = skin1;
            this.skin2 = skin2;
        }

        public bool Equals(DedupeVertexKey other)
        {
            return qPos0 == other.qPos0 &&
                   qPos1 == other.qPos1 &&
                   packedNormal == other.packedNormal &&
                   uv == other.uv &&
                   color == other.color &&
                   skin0 == other.skin0 &&
                   skin1 == other.skin1 &&
                   skin2 == other.skin2;
        }

        public override bool Equals(object? obj) => obj is DedupeVertexKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(qPos0, qPos1, packedNormal, uv, color, skin0, skin1, skin2);
    }

    private readonly struct ParentVertexLocation
    {
        public readonly ushort localMeshletIndex;
        public readonly byte localVertexIndex;

        public ParentVertexLocation(ushort localMeshletIndex, byte localVertexIndex)
        {
            this.localMeshletIndex = localMeshletIndex;
            this.localVertexIndex = localVertexIndex;
        }
    }

    private sealed class PackedPageVertexIndex
    {
        public uint pageIndex;
        public byte lodLevel;
        public bool isRootPage;
        public SphereBounds bounds;
        public Dictionary<DedupeVertexKey, ParentVertexLocation> vertices = new();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint PackColor32ToUint(Color32 color)
    {
        return color.r | ((uint)color.g << 8) | ((uint)color.b << 16) | ((uint)color.a << 24);
    }

    private static SphereBounds ComputePageBounds(MeshletMeshData* meshletData, ReadOnlySpan<int> groupIndices)
    {
        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);
        var hasAny = false;

        for (var i = 0; i < groupIndices.Length; i++)
        {
            ref readonly var grp = ref meshletData->groups[groupIndices[i]];
            min = math.min(min, grp.boundingBox.Min);
            max = math.max(max, grp.boundingBox.Max);
            hasAny = true;
        }

        if (!hasAny)
        {
            return new SphereBounds(float3.zero, 0.0f);
        }

        var center = (min + max) * 0.5f;
        var radius = math.length(max - center);
        return new SphereBounds(center, radius);
    }

    private static bool SpheresOverlap(in SphereBounds a, in SphereBounds b)
    {
        var distSq = math.lengthsq(a.Center - b.Center);
        var rSum = a.Radius + b.Radius;
        return distSq <= rSum * rSum;
    }

    private static byte[]? TryBuildDeduplicatedDiskPage(
        uint pageIndex,
        bool isRootPage,
        byte predominantLod,
        SphereBounds pageBounds,
        uint memoryPageSize,
        bool isSkinned,
        bool use16BitBones,
        bool hasSkinnedBones,
        uint memorySkinnedBonesOffset,
        MeshletMeshData* meshletData,
        ReadOnlySpan<int> pageOrigMeshletIndices,
        ReadOnlySpan<Meshlet> pageMeshlets,
        ReadOnlyView<MeshletEncodingInfo> encodingInfos,
        float3 boundsMin,
        float quantStep,
        uint maxGrid,
        List<PackedPageVertexIndex> packedPageIndices,
        out ushort parentPageCount,
        out PackedPageVertexIndex pageVertexIndex)
    {
        pageVertexIndex = new PackedPageVertexIndex
        {
            pageIndex = pageIndex,
            lodLevel = predominantLod,
            isRootPage = isRootPage,
            bounds = pageBounds,
        };

        var mlCount = pageOrigMeshletIndices.Length;
        var candidateParents = new List<PackedPageVertexIndex>();
        if (!isRootPage)
        {
            for (var p = 0; p < packedPageIndices.Count; p++)
            {
                var cand = packedPageIndices[p];
                if (cand.vertices.Count == 0)
                {
                    continue;
                }

                if ((cand.isRootPage || cand.lodLevel > predominantLod) && SpheresOverlap(in cand.bounds, in pageBounds))
                {
                    candidateParents.Add(cand);
                }
            }
        }

        var parentPageList = new List<uint>();
        var parentPageToDepIdx = new Dictionary<uint, uint>();

        var samePageMap = new Dictionary<DedupeVertexKey, uint>();
        var uniqueQx = new List<uint>();
        var uniqueQy = new List<uint>();
        var uniqueQz = new List<uint>();
        var uniqueNormals = new List<uint>();
        var uniqueUvs = new List<uint>();
        var uniqueColors = new List<uint>();
        var uniqueSkin0 = isSkinned ? new List<uint>() : null;
        var uniqueSkin1 = isSkinned ? new List<uint>() : null;
        var uniqueSkin2 = (isSkinned && use16BitBones) ? new List<uint>() : null;
        var samePageRefs = new List<ushort>();
        var parentRefs = new List<uint>();
        var meshletHeaders = new DiskMeshletHeader[mlCount];
        var ctrlWords = new List<uint>();
        var triBytesList = new List<byte>();

        var hasAnyColor = false;
        var totalVertexRefs = 0u;
        var pageMinX = uint.MaxValue;
        var pageMinY = uint.MaxValue;
        var pageMinZ = uint.MaxValue;
        var pageMaxX = 0u;
        var pageMaxY = 0u;
        var pageMaxZ = 0u;

        for (var m = 0; m < mlCount; m++)
        {
            var origIdx = pageOrigMeshletIndices[m];
            ref readonly var srcMl = ref meshletData->meshlets[origIdx];
            ref readonly var info = ref encodingInfos[origIdx];

            if (info.hasVertexColor)
            {
                hasAnyColor = true;
            }

            var ctrlWordCount = (srcMl.vertexCount * 2 + 31) >> 5;
            var ctrlByteOffset = (uint)(ctrlWords.Count * sizeof(uint));
            var ctrlStartWord = ctrlWords.Count;
            for (var w = 0; w < ctrlWordCount; w++)
            {
                ctrlWords.Add(0u);
            }

            meshletHeaders[m] = new DiskMeshletHeader
            {
                uniqueVertexStart = (uint)uniqueQx.Count,
                samePageRefStart = (uint)samePageRefs.Count,
                parentRefStart = (uint)parentRefs.Count,
                ctrlByteOffset = ctrlByteOffset,
            };

            for (var v = 0; v < srcMl.vertexCount; v++)
            {
                ref readonly var vert = ref meshletData->meshletVertices[(int)srcMl.vertexOffset + v];
                PackedVertex.QuantizePosition(vert.position, boundsMin, quantStep, maxGrid, out var qx, out var qy, out var qz);
                var uvBits = Unsafe.BitCast<half2, uint>(vert.uv);
                var colorBits = info.hasVertexColor ? PackColor32ToUint(vert.color) : 0xFFFFFFFFu;
                uint skin0 = 0u, skin1 = 0u, skin2 = 0u;
                if (isSkinned)
                {
                    ref readonly var skin = ref meshletData->meshletSkinWeights[(int)srcMl.vertexOffset + v];
                    if (use16BitBones)
                    {
                        skin.PackBoneIndices16(out skin0, out skin1);
                        skin2 = skin.PackWeights();
                    }
                    else
                    {
                        skin0 = skin.PackBoneIndices8();
                        skin1 = skin.PackWeights();
                    }
                }
                var key = new DedupeVertexKey(qx, qy, qz, vert.packedNormal, uvBits, colorBits, skin0, skin1, skin2);

                if (m < DiskPageCodec.MAX_LOCAL_MESHLETS && v < DiskPageCodec.MAX_LOCAL_VERTICES && !pageVertexIndex.vertices.ContainsKey(key))
                {
                    pageVertexIndex.vertices.Add(key, new ParentVertexLocation((ushort)m, (byte)v));
                }

                var code = DiskPageCodec.REF_CODE_NEW_UNIQUE;
                var matchedParent = false;

                for (var c = 0; c < candidateParents.Count; c++)
                {
                    var cand = candidateParents[c];
                    if (cand.vertices.TryGetValue(key, out var pLoc))
                    {
                        if (!parentPageToDepIdx.TryGetValue(cand.pageIndex, out var depIdx))
                        {
                            if (parentPageList.Count >= DiskPageCodec.MAX_PARENT_PAGES)
                            {
                                continue;
                            }

                            depIdx = (uint)parentPageList.Count;
                            parentPageList.Add(cand.pageIndex);
                            parentPageToDepIdx.Add(cand.pageIndex, depIdx);
                        }

                        parentRefs.Add(DiskPageCodec.PackParentRef(depIdx, pLoc.localMeshletIndex, pLoc.localVertexIndex));
                        code = DiskPageCodec.REF_CODE_PARENT_PAGE;
                        matchedParent = true;
                        break;
                    }
                }

                if (!matchedParent)
                {
                    if (samePageMap.TryGetValue(key, out var existingUnique) && existingUnique <= ushort.MaxValue)
                    {
                        samePageRefs.Add((ushort)existingUnique);
                        code = DiskPageCodec.REF_CODE_SAME_PAGE;
                    }
                    else
                    {
                        var newUnique = (uint)uniqueQx.Count;
                        samePageMap.TryAdd(key, newUnique);
                        uniqueQx.Add(qx);
                        uniqueQy.Add(qy);
                        uniqueQz.Add(qz);
                        uniqueNormals.Add(vert.packedNormal);
                        uniqueUvs.Add(uvBits);
                        uniqueColors.Add(colorBits);
                        if (isSkinned)
                        {
                            uniqueSkin0!.Add(skin0);
                            uniqueSkin1!.Add(skin1);
                            uniqueSkin2?.Add(skin2);
                        }

                        if (qx < pageMinX) pageMinX = qx;
                        if (qy < pageMinY) pageMinY = qy;
                        if (qz < pageMinZ) pageMinZ = qz;
                        if (qx > pageMaxX) pageMaxX = qx;
                        if (qy > pageMaxY) pageMaxY = qy;
                        if (qz > pageMaxZ) pageMaxZ = qz;

                        code = DiskPageCodec.REF_CODE_NEW_UNIQUE;
                    }
                }

                var wordIdx = ctrlStartWord + (v >> 4);
                ctrlWords[wordIdx] |= code << ((v & 15) * 2);
                totalVertexRefs++;
            }

            var triBits = srcMl.triangleCount * 18;
            var triWords = triBits > 0 ? ((triBits + 31) >> 5) : 0;
            if (triWords > 0)
            {
                var startByte = triBytesList.Count;
                for (var b = 0; b < triWords * 4; b++)
                {
                    triBytesList.Add(0);
                }

                fixed (byte* pTri = CollectionsMarshal.AsSpan(triBytesList))
                {
                    var pTriDst = (uint*)(pTri + startByte);
                    for (var t = 0; t < srcMl.triangleCount; t++)
                    {
                        var packedTri = meshletData->meshletTriangles[(int)srcMl.triangleOffset + t];
                        var i0 = packedTri & 0xFFu;
                        var i1 = (packedTri >> 8) & 0xFFu;
                        var i2 = (packedTri >> 16) & 0xFFu;
                        WriteBits(pTriDst, t * 18, i0 | (i1 << 6) | (i2 << 12), 18);
                    }
                }
            }
        }

        if (uniqueQx.Count == 0)
        {
            pageMinX = 0;
            pageMinY = 0;
            pageMinZ = 0;
        }

        var bytesX = DiskPageCodec.ByteWidth(pageMaxX - pageMinX);
        var bytesY = DiskPageCodec.ByteWidth(pageMaxY - pageMinY);
        var bytesZ = DiskPageCodec.ByteWidth(pageMaxZ - pageMinZ);
        var uniqueCount = uniqueQx.Count;

        var headerBytes = sizeof(DiskPageHeader);
        var meshletTableBytes = mlCount * sizeof(DiskMeshletHeader);
        var meshletDescOffset = DiskPageCodec.Align4(headerBytes + meshletTableBytes);
        var meshletDescBytes = mlCount * sizeof(Meshlet);
        var parentTableOffset = DiskPageCodec.Align4(meshletDescOffset + meshletDescBytes);
        var parentTableBytes = parentPageList.Count * sizeof(uint);
        var ctrlOffset = DiskPageCodec.Align4(parentTableOffset + parentTableBytes);
        var ctrlBytes = ctrlWords.Count * sizeof(uint);
        var samePageRefOffset = DiskPageCodec.Align4(ctrlOffset + ctrlBytes);
        var samePageRefBytes = DiskPageCodec.Align4(samePageRefs.Count * sizeof(ushort));
        var parentRefOffset = samePageRefOffset + samePageRefBytes;
        var parentRefBytes = parentRefs.Count * sizeof(uint);
        var uniquePosOffset = parentRefOffset + parentRefBytes;
        var dxBytes = DiskPageCodec.Align4(uniqueCount * bytesX);
        var dyBytes = DiskPageCodec.Align4(uniqueCount * bytesY);
        var dzBytes = DiskPageCodec.Align4(uniqueCount * bytesZ);
        var uniqueAttrOffset = uniquePosOffset + dxBytes + dyBytes + dzBytes;
        var uniqueAttrBytes = uniqueCount * (hasAnyColor ? 12 : 8);
        var uniqueSkinOffset = uniqueAttrOffset + uniqueAttrBytes;
        var skinBytesPerVert = isSkinned ? (use16BitBones ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES) : 0;
        var uniqueSkinBytes = uniqueCount * skinBytesPerVert;
        var triangleOffset = uniqueSkinOffset + uniqueSkinBytes;
        var diskSkinnedBonesOffset = DiskPageCodec.Align4(triangleOffset + triBytesList.Count);
        var diskSkinnedBonesBytes = hasSkinnedBones ? (mlCount * sizeof(SkinnedMeshletBones)) : 0;
        var totalDiskBytes = diskSkinnedBonesOffset + diskSkinnedBonesBytes;

        if (totalDiskBytes >= (int)memoryPageSize)
        {
            parentPageCount = 0;
            return null;
        }

        for (var m = 0; m < mlCount; m++)
        {
            meshletHeaders[m].ctrlByteOffset += (uint)ctrlOffset;
        }

        var diskBuffer = new byte[totalDiskBytes];
        fixed (byte* pDisk = diskBuffer)
        {
            var pHeader = (DiskPageHeader*)pDisk;
            pHeader->magic = DiskPageHeader.MAGIC;
            pHeader->meshletCount = (ushort)mlCount;
            pHeader->parentPageCount = (ushort)parentPageList.Count;
            pHeader->uniqueVertexCount = (uint)uniqueCount;
            pHeader->totalVertexRefCount = totalVertexRefs;
            pHeader->memoryPageSize = memoryPageSize;
            pHeader->pageMinX = pageMinX;
            pHeader->pageMinY = pageMinY;
            pHeader->pageMinZ = pageMinZ;
            pHeader->packedPosFormat = DiskPageCodec.PackPosFormat(bytesX, bytesY, bytesZ, hasAnyColor, isSkinned, use16BitBones, hasSkinnedBones);
            pHeader->parentTableOffset = (uint)parentTableOffset;
            pHeader->ctrlOffset = (uint)ctrlOffset;
            pHeader->samePageRefOffset = (uint)samePageRefOffset;
            pHeader->parentRefOffset = (uint)parentRefOffset;
            pHeader->uniquePosOffset = (uint)uniquePosOffset;
            pHeader->uniqueAttrOffset = (uint)uniqueAttrOffset;
            pHeader->triangleOffset = (uint)triangleOffset;
            pHeader->meshletOffset = (uint)meshletDescOffset;
            pHeader->uniqueSkinOffset = isSkinned ? (uint)uniqueSkinOffset : 0u;
            pHeader->diskSkinnedBonesOffset = (hasSkinnedBones && mlCount > 0) ? (uint)diskSkinnedBonesOffset : 0u;
            pHeader->memorySkinnedBonesOffset = hasSkinnedBones ? memorySkinnedBonesOffset : 0u;

            if (mlCount > 0)
            {
                MemoryMarshal.AsBytes(meshletHeaders.AsSpan()).CopyTo(new Span<byte>(pDisk + headerBytes, meshletTableBytes));
                MemoryMarshal.AsBytes(pageMeshlets).CopyTo(new Span<byte>(pDisk + meshletDescOffset, meshletDescBytes));
            }

            if (parentPageList.Count > 0)
            {
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(parentPageList)).CopyTo(new Span<byte>(pDisk + parentTableOffset, parentTableBytes));
            }

            if (ctrlBytes > 0)
            {
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(ctrlWords)).CopyTo(new Span<byte>(pDisk + ctrlOffset, ctrlBytes));
            }

            if (samePageRefs.Count > 0)
            {
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(samePageRefs)).CopyTo(new Span<byte>(pDisk + samePageRefOffset, samePageRefs.Count * sizeof(ushort)));
            }

            if (parentRefs.Count > 0)
            {
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(parentRefs)).CopyTo(new Span<byte>(pDisk + parentRefOffset, parentRefBytes));
            }

            var pDx = pDisk + uniquePosOffset;
            var pDy = pDx + dxBytes;
            var pDz = pDy + dyBytes;
            for (var i = 0; i < uniqueCount; i++)
            {
                DiskPageCodec.WritePackedDelta(pDx, i, bytesX, uniqueQx[i] - pageMinX);
                DiskPageCodec.WritePackedDelta(pDy, i, bytesY, uniqueQy[i] - pageMinY);
                DiskPageCodec.WritePackedDelta(pDz, i, bytesZ, uniqueQz[i] - pageMinZ);
            }

            if (uniqueCount > 0)
            {
                var pNormals = (uint*)(pDisk + uniqueAttrOffset);
                var pUvs = pNormals + uniqueCount;
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(uniqueNormals)).CopyTo(new Span<byte>(pNormals, uniqueCount * sizeof(uint)));
                MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(uniqueUvs)).CopyTo(new Span<byte>(pUvs, uniqueCount * sizeof(uint)));
                if (hasAnyColor)
                {
                    var pColors = pUvs + uniqueCount;
                    MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(uniqueColors)).CopyTo(new Span<byte>(pColors, uniqueCount * sizeof(uint)));
                }

                if (isSkinned)
                {
                    var pSkin0 = (uint*)(pDisk + uniqueSkinOffset);
                    var pSkin1 = pSkin0 + uniqueCount;
                    MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(uniqueSkin0!)).CopyTo(new Span<byte>(pSkin0, uniqueCount * sizeof(uint)));
                    MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(uniqueSkin1!)).CopyTo(new Span<byte>(pSkin1, uniqueCount * sizeof(uint)));
                    if (use16BitBones)
                    {
                        var pSkin2 = pSkin1 + uniqueCount;
                        MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(uniqueSkin2!)).CopyTo(new Span<byte>(pSkin2, uniqueCount * sizeof(uint)));
                    }
                }
            }

            if (triBytesList.Count > 0)
            {
                CollectionsMarshal.AsSpan(triBytesList).CopyTo(new Span<byte>(pDisk + triangleOffset, triBytesList.Count));
            }

            if (hasSkinnedBones && mlCount > 0)
            {
                var pSkinnedDst = (SkinnedMeshletBones*)(pDisk + diskSkinnedBonesOffset);
                for (var m = 0; m < mlCount; m++)
                {
                    pSkinnedDst[m] = meshletData->meshletSkinnedBones[pageOrigMeshletIndices[m]];
                }
            }
        }

        parentPageCount = (ushort)parentPageList.Count;
        return diskBuffer;
    }

    private static void PackSinglePage(uint pageIndex, bool isRootPage, ReadOnlySpan<int> groupIndices, byte predominantLod, MeshletMeshData* meshletData, ReadOnlyView<MeshletEncodingInfo> encodingInfos, float3 boundsMin, float quantStep, uint maxGrid, ref UnsafeList<Meshlet> reorderedMeshlets, ref UnsafeList<int> reorderedRefinedGroups, ref UnsafeList<PageDirectoryEntry> pageDirectory, List<byte[]> pageBuffers, List<PackedPageVertexIndex> packedPageIndices, AllocationHandle handle)
    {
        var pageMeshletGlobalStart = (uint)reorderedMeshlets.Count;

        using var pageMeshlets = new UnsafeList<Meshlet>(64, handle);
        using var pageOrigMeshletIndices = new UnsafeList<int>(64, handle);

        var totalPosBytes = 0u;
        var totalAttrBytes = 0u;
        var totalTriBytes = 0u;
        var totalVertexCount = 0u;
        var totalTriangleCount = 0u;

        for (var i = 0; i < groupIndices.Length; i++)
        {
            var gIdx = groupIndices[i];
            ref var grp = ref meshletData->groups[gIdx];

            var origMeshletStart = (int)grp.meshletStartIndex;
            var origMeshletCount = (int)grp.meshletCount;

            grp.pageIndex = pageIndex;
            grp.meshletStartIndex = (uint)pageMeshlets.Count;

            for (var m = 0; m < origMeshletCount; m++)
            {
                var origIdx = origMeshletStart + m;
                ref readonly var srcMl = ref meshletData->meshlets[origIdx];
                ref readonly var info = ref encodingInfos[origIdx];

                var dstMl = srcMl;
                dstMl.pageIndex = Meshlet.PackPageIndices(pageIndex, Meshlet.INVALID_CHILD_PAGE_INDEX);
                dstMl.vertexOffset = totalPosBytes;
                dstMl.triangleOffset = totalTriBytes;
                PackedVertex.PackQuantOrigin(info.minX, info.minY, info.minZ, out dstMl.packedQuantOrigin0, out dstMl.packedQuantOrigin1);
                dstMl.packedFormat = PackedVertex.PackMeshletFormat(info.bitsX, info.bitsY, info.bitsZ, info.hasVertexColor, totalAttrBytes);

                pageMeshlets.Add(dstMl);
                pageOrigMeshletIndices.Add(origIdx);

                totalPosBytes += (uint)info.posByteSize;
                totalAttrBytes += (uint)info.attrByteSize;
                totalTriBytes += (uint)info.triByteSize;
                totalVertexCount += srcMl.vertexCount;
                totalTriangleCount += srcMl.triangleCount;
            }
        }

        // Layout inside page (all sections 4-byte aligned):
        // [0 .. 32)                           : PageHeader (32 bytes; skinnedBonesOffset = 0 when static)
        // [32 .. posOffset)                   : Meshlet[pageMeshlets.Count] (96 bytes each)
        // [posOffset .. attrOffset)           : Quantized position bitstreams
        // [attrOffset .. triOffset)           : PackedAttribute (+ optional Color32 + optional skin weights) streams
        // [triOffset .. skinnedBonesOffset)   : 18-bit (6+6+6) triangle index bitstreams
        // [skinnedBonesOffset .. totalBytes)  : Optional SkinnedMeshletBones[pageMeshlets.Count] (16 bytes each)
        var hasSkinnedBones = (meshletData->meshFlags & MeshFlags.HasSkinnedBoneInfluences) != 0 && meshletData->meshletSkinnedBones.IsCreated;
        var headerSize = (uint)sizeof(PageHeader);
        var meshletOffset = headerSize;
        var meshletBytes = (uint)(pageMeshlets.Count * sizeof(Meshlet));
        var posOffset = meshletOffset + meshletBytes;
        var attrOffset = posOffset + totalPosBytes;
        var triOffset = attrOffset + totalAttrBytes;
        var skinnedBonesOffset = triOffset + totalTriBytes;
        var skinnedBonesBytes = hasSkinnedBones ? (uint)(pageMeshlets.Count * sizeof(SkinnedMeshletBones)) : 0u;
        var totalPayloadBytes = skinnedBonesOffset + skinnedBonesBytes;

        // Patch meshlets with final page-relative byte offsets
        for (var m = 0; m < pageMeshlets.Count; m++)
        {
            ref var ml = ref pageMeshlets[m];
            ref readonly var info = ref encodingInfos[pageOrigMeshletIndices[m]];
            var relAttrOffset = (ml.packedFormat >> 16) << 2;

            ml.vertexOffset = posOffset + ml.vertexOffset;
            ml.triangleOffset = triOffset + ml.triangleOffset;
            ml.packedFormat = PackedVertex.PackMeshletFormat(info.bitsX, info.bitsY, info.bitsZ, info.hasVertexColor, attrOffset + relAttrOffset);

            reorderedMeshlets.Add(ml);
            var origMlIdx = pageOrigMeshletIndices[m];
            var refinedGroup = meshletData->meshletRefinedGroups.IsCreated && origMlIdx < meshletData->meshletRefinedGroups.Count ? meshletData->meshletRefinedGroups[origMlIdx] : -1;
            reorderedRefinedGroups.Add(refinedGroup);
        }

        var pageBuffer = new byte[totalPayloadBytes];
        fixed (byte* pDst = pageBuffer)
        {
            var pHeader = (PageHeader*)pDst;
            pHeader->magic = PageHeader.MAGIC;
            pHeader->meshletCount = (ushort)pageMeshlets.Count;
            pHeader->vertexCount = (ushort)totalVertexCount;
            pHeader->triangleCount = totalTriangleCount;
            pHeader->meshletOffset = meshletOffset;
            pHeader->vertexOffset = posOffset;
            pHeader->triangleOffset = triOffset;
            pHeader->pageIndex = pageIndex;
            pHeader->skinnedBonesOffset = hasSkinnedBones ? skinnedBonesOffset : 0u;

            if (pageMeshlets.Count > 0)
            {
                MemoryMarshal.AsBytes(pageMeshlets.AsSpan()).CopyTo(new Span<byte>(pDst + meshletOffset, (int)meshletBytes));
            }

            if (hasSkinnedBones && pageMeshlets.Count > 0)
            {
                var pSkinnedDst = (SkinnedMeshletBones*)(pDst + skinnedBonesOffset);
                for (var m = 0; m < pageMeshlets.Count; m++)
                {
                    pSkinnedDst[m] = meshletData->meshletSkinnedBones[pageOrigMeshletIndices[m]];
                }
            }

            for (var m = 0; m < pageMeshlets.Count; m++)
            {
                var origIdx = pageOrigMeshletIndices[m];
                ref readonly var srcMl = ref meshletData->meshlets[origIdx];
                ref readonly var dstMl = ref pageMeshlets[m];
                ref readonly var info = ref encodingInfos[origIdx];

                var pPosDst = (uint*)(pDst + dstMl.vertexOffset);
                var attrByteOffset = (dstMl.packedFormat >> 16) << 2;
                var pAttrDst = pDst + attrByteOffset;
                var pTriDst = (uint*)(pDst + dstMl.triangleOffset);

                var totalPosBits = info.bitsX + info.bitsY + info.bitsZ;
                var isSkinned = (meshletData->meshFlags & MeshFlags.Skinned) != 0 && meshletData->meshletSkinWeights.IsCreated;
                var use16BitBones = (meshletData->meshFlags & MeshFlags.Skin16BitBones) != 0;
                var skinBytes = isSkinned ? (use16BitBones ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES) : 0;
                var baseAttrBytes = info.hasVertexColor ? (sizeof(PackedAttribute) + sizeof(Color32)) : sizeof(PackedAttribute);
                var attrStride = baseAttrBytes + skinBytes;

                for (var v = 0; v < srcMl.vertexCount; v++)
                {
                    ref readonly var vert = ref meshletData->meshletVertices[(int)srcMl.vertexOffset + v];

                    if (totalPosBits > 0)
                    {
                        PackedVertex.QuantizePosition(vert.position, boundsMin, quantStep, maxGrid, out var qx, out var qy, out var qz);
                        var baseBit = v * totalPosBits;
                        WriteBits(pPosDst, baseBit, qx - info.minX, info.bitsX);
                        WriteBits(pPosDst, baseBit + info.bitsX, qy - info.minY, info.bitsY);
                        WriteBits(pPosDst, baseBit + info.bitsX + info.bitsY, qz - info.minZ, info.bitsZ);
                    }

                    var pAttr = (PackedAttribute*)(pAttrDst + v * attrStride);
                    pAttr->packedNormal = vert.packedNormal;
                    pAttr->uv = vert.uv;
                    if (info.hasVertexColor)
                    {
                        *(Color32*)(pAttrDst + v * attrStride + sizeof(PackedAttribute)) = vert.color;
                    }

                    if (isSkinned)
                    {
                        ref readonly var skin = ref meshletData->meshletSkinWeights[(int)srcMl.vertexOffset + v];
                        var pSkin = (uint*)(pAttrDst + v * attrStride + baseAttrBytes);
                        if (use16BitBones)
                        {
                            skin.PackBoneIndices16(out var low01, out var high23);
                            pSkin[0] = low01;
                            pSkin[1] = high23;
                            pSkin[2] = skin.PackWeights();
                        }
                        else
                        {
                            pSkin[0] = skin.PackBoneIndices8();
                            pSkin[1] = skin.PackWeights();
                        }
                    }
                }

                for (var t = 0; t < srcMl.triangleCount; t++)
                {
                    var packedTri = meshletData->meshletTriangles[(int)srcMl.triangleOffset + t];
                    var i0 = packedTri & 0xFFu;
                    var i1 = (packedTri >> 8) & 0xFFu;
                    var i2 = (packedTri >> 16) & 0xFFu;
                    WriteBits(pTriDst, t * 18, i0 | (i1 << 6) | (i2 << 12), 18);
                }
            }
        }

        var isPageSkinned = (meshletData->meshFlags & MeshFlags.Skinned) != 0 && meshletData->meshletSkinWeights.IsCreated;
        var pageUse16BitBones = (meshletData->meshFlags & MeshFlags.Skin16BitBones) != 0;
        var pageBounds = ComputePageBounds(meshletData, groupIndices);
        var diskBuffer = TryBuildDeduplicatedDiskPage(
            pageIndex, isRootPage, predominantLod, pageBounds, totalPayloadBytes,
            isPageSkinned, pageUse16BitBones, hasSkinnedBones, hasSkinnedBones ? skinnedBonesOffset : 0u,
            meshletData, pageOrigMeshletIndices.AsSpan(), pageMeshlets.AsSpan(), encodingInfos, boundsMin, quantStep, maxGrid,
            packedPageIndices, out var parentPageCount, out var pageVertexIndex);
        packedPageIndices.Add(pageVertexIndex);

        var finalPayload = diskBuffer ?? pageBuffer;
        var flags = diskBuffer != null ? PageFlags.Deduplicated : PageFlags.None;

        var dirEntry = new PageDirectoryEntry
        {
            fileOffset = 0,
            compressedSize = (uint)finalPayload.Length,
            uncompressedSize = (uint)finalPayload.Length,
            meshletStartIndex = pageMeshletGlobalStart,
            meshletCount = (ushort)pageMeshlets.Count,
            lodLevel = predominantLod,
            isRootPage = (byte)(isRootPage ? 1 : 0),
            compressionMethod = PageCompressionMethod.None,
            flags = flags,
            parentPageCount = parentPageCount,
            memoryPageSize = totalPayloadBytes,
        };

        pageDirectory.Add(dirEntry);
        pageBuffers.Add(finalPayload);
    }
}
