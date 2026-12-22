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
        var pageDirectory = new UnsafeList<PageDirectoryEntry>(16, handle);
        var pageBuffers = new List<byte[]>();
        var packedPageIndices = new List<PackedPageVertexIndex>();

        // Determine how many coarse LOD levels fit into Root Page 0 (128 KB)
        var rootLod = Math.Max(0, levelCount - 1);
        var rootEstimatedBytes = sizeof(PageHeader);
        for (var l = levelCount - 1; l >= 0; l--)
        {
            var lodBytes = 0;
            for (var g = 0; g < groupCount; g++)
            {
                if (meshletData->groups[g].lodLevel == (uint)l)
                {
                    lodBytes += EstimateGroupBytes(meshletData->groups[g], encodingInfos.AsReadOnly());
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

                var groupBytes = EstimateGroupBytes(grp, encodingInfos.AsReadOnly());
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
                    pageDirectory: ref pageDirectory,
                    pageBuffers: pageBuffers,
                    packedPageIndices: packedPageIndices,
                    handle: handle);
            }
        }

        // Compute child page span for each group:
        // Groups at LOD 0 have no finer LOD, so childPageIndex = uint.MaxValue, childPageCount = 0.
        // For groups at LOD L > 0, find all groups at LOD L - 1 whose bounding sphere intersects or overlaps this group.
        for (var g = 0; g < groupCount; g++)
        {
            ref var grp = ref meshletData->groups[g];
            if (grp.lodLevel == 0)
            {
                grp.childPageIndex = uint.MaxValue;
                grp.childPageCount = 0;
            }
            else
            {
                var finerLod = grp.lodLevel - 1;
                var reorderedStart = (int)pageDirectory[(int)grp.pageIndex].meshletStartIndex + (int)grp.meshletStartIndex;
                var grpMaterial = grp.meshletCount > 0 ? reorderedMeshlets[reorderedStart].localMaterialIndex : byte.MaxValue;
                var minChildPage = uint.MaxValue;
                var maxChildPage = 0u;

                // Match overlapping child groups from the same material part first so unrelated adjacent parts do not inflate childPageCount
                var found = grpMaterial != byte.MaxValue && TryFindIntersectingChildPageSpan(meshletData, pageDirectory.AsReadOnly(), reorderedMeshlets.AsReadOnly(), in grp, (uint)finerLod, grpMaterial, out minChildPage, out maxChildPage);
                if (!found)
                {
                    found = TryFindIntersectingChildPageSpan(meshletData, pageDirectory.AsReadOnly(), reorderedMeshlets.AsReadOnly(), in grp, (uint)finerLod, byte.MaxValue, out minChildPage, out maxChildPage);
                }

                if (!found)
                {
                    var minDistanceSq = float.MaxValue;
                    var bestChildPage = uint.MaxValue;

                    for (var p = 0; p < meshletData->groups.Count; p++)
                    {
                        ref readonly var cand = ref meshletData->groups[p];
                        if (cand.lodLevel == finerLod)
                        {
                            var d = math.lengthsq(cand.boundingSphere.Center - grp.boundingSphere.Center);
                            if (d < minDistanceSq)
                            {
                                minDistanceSq = d;
                                bestChildPage = cand.pageIndex;
                            }
                        }
                    }

                    minChildPage = bestChildPage;
                    maxChildPage = bestChildPage;
                }

                if (minChildPage != uint.MaxValue)
                {
                    grp.childPageIndex = minChildPage;
                    grp.childPageCount = (ushort)Math.Min(maxChildPage - minChildPage + 1u, ushort.MaxValue);
                }
                else
                {
                    grp.childPageIndex = uint.MaxValue;
                    grp.childPageCount = 0;
                }
            }
        }

        // Update meshletData->meshlets with reordered meshlets
        meshletData->meshlets.Clear();
        meshletData->meshlets.AddRange(reorderedMeshlets.AsSpan());

        return new PackedMeshPages
        {
            reorderedMeshlets = reorderedMeshlets,
            pageDirectory = pageDirectory,
            pageBuffers = pageBuffers.ToArray(),
            positionQuantStep = quantStep,
        };
    }

    private static void PrecomputeMeshletEncodingInfos(MeshletMeshData* meshletData, float3 boundsMin, float quantStep, uint maxGrid, Span<MeshletEncodingInfo> infos)
    {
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
            var attrStride = hasColor ? 12 : 8;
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

    private static bool TryFindIntersectingChildPageSpan(MeshletMeshData* meshletData, ReadOnlyView<PageDirectoryEntry> pageDirectory, ReadOnlyView<Meshlet> reorderedMeshlets, in MeshletGroup grp, uint finerLod, byte materialFilter, out uint minChildPage, out uint maxChildPage)
    {
        minChildPage = uint.MaxValue;
        maxChildPage = 0u;
        var found = false;
        var groupCount = meshletData->groups.Count;

        for (var p = 0; p < groupCount; p++)
        {
            ref readonly var cand = ref meshletData->groups[p];
            if (cand.lodLevel != finerLod)
            {
                continue;
            }

            if (materialFilter != byte.MaxValue && cand.meshletCount > 0)
            {
                var candGlobalStart = (int)pageDirectory[(int)cand.pageIndex].meshletStartIndex + (int)cand.meshletStartIndex;
                if (reorderedMeshlets[candGlobalStart].localMaterialIndex != materialFilter)
                {
                    continue;
                }
            }

            var distSq = math.lengthsq(cand.boundingSphere.Center - grp.boundingSphere.Center);
            var rSum = cand.boundingSphere.Radius + grp.boundingSphere.Radius;
            if (distSq <= rSum * rSum)
            {
                if (cand.pageIndex < minChildPage) minChildPage = cand.pageIndex;
                if (cand.pageIndex > maxChildPage) maxChildPage = cand.pageIndex;
                found = true;
            }
        }

        return found;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EstimateGroupBytes(in MeshletGroup grp, ReadOnlyView<MeshletEncodingInfo> encodingInfos)
    {
        var bytes = (int)grp.meshletCount * sizeof(Meshlet);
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

        public DedupeVertexKey(uint qx, uint qy, uint qz, uint packedNormal, uint uv, uint color)
        {
            PackedVertex.PackQuantOrigin(qx, qy, qz, out qPos0, out qPos1);
            this.packedNormal = packedNormal;
            this.uv = uv;
            this.color = color;
        }

        public bool Equals(DedupeVertexKey other)
        {
            return qPos0 == other.qPos0 &&
                   qPos1 == other.qPos1 &&
                   packedNormal == other.packedNormal &&
                   uv == other.uv &&
                   color == other.color;
        }

        public override bool Equals(object? obj) => obj is DedupeVertexKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(qPos0, qPos1, packedNormal, uv, color);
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
                var key = new DedupeVertexKey(qx, qy, qz, vert.packedNormal, uvBits, colorBits);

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
        var triangleOffset = uniqueAttrOffset + uniqueAttrBytes;
        var totalDiskBytes = triangleOffset + triBytesList.Count;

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
            pHeader->packedPosFormat = DiskPageCodec.PackPosFormat(bytesX, bytesY, bytesZ, hasAnyColor);
            pHeader->parentTableOffset = (uint)parentTableOffset;
            pHeader->ctrlOffset = (uint)ctrlOffset;
            pHeader->samePageRefOffset = (uint)samePageRefOffset;
            pHeader->parentRefOffset = (uint)parentRefOffset;
            pHeader->uniquePosOffset = (uint)uniquePosOffset;
            pHeader->uniqueAttrOffset = (uint)uniqueAttrOffset;
            pHeader->triangleOffset = (uint)triangleOffset;
            pHeader->meshletOffset = (uint)meshletDescOffset;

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
            }

            if (triBytesList.Count > 0)
            {
                CollectionsMarshal.AsSpan(triBytesList).CopyTo(new Span<byte>(pDisk + triangleOffset, triBytesList.Count));
            }
        }

        parentPageCount = (ushort)parentPageList.Count;
        return diskBuffer;
    }

    private static void PackSinglePage(uint pageIndex, bool isRootPage, ReadOnlySpan<int> groupIndices, byte predominantLod, MeshletMeshData* meshletData, ReadOnlyView<MeshletEncodingInfo> encodingInfos, float3 boundsMin, float quantStep, uint maxGrid, ref UnsafeList<Meshlet> reorderedMeshlets, ref UnsafeList<PageDirectoryEntry> pageDirectory, List<byte[]> pageBuffers, List<PackedPageVertexIndex> packedPageIndices, AllocationHandle handle)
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
                dstMl.pageIndex = pageIndex;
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
        // [0 .. 32)                        : PageHeader (32 bytes)
        // [32 .. posOffset)                : Meshlet[pageMeshlets.Count] (96 bytes each)
        // [posOffset .. attrOffset)        : Quantized position bitstreams
        // [attrOffset .. triOffset)        : PackedAttribute (+ optional Color32) streams
        // [triOffset .. totalPayloadBytes) : 18-bit (6+6+6) triangle index bitstreams
        var headerSize = (uint)sizeof(PageHeader);
        var meshletOffset = headerSize;
        var meshletBytes = (uint)(pageMeshlets.Count * sizeof(Meshlet));
        var posOffset = meshletOffset + meshletBytes;
        var attrOffset = posOffset + totalPosBytes;
        var triOffset = attrOffset + totalAttrBytes;
        var totalPayloadBytes = triOffset + totalTriBytes;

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
            pHeader->reserved = attrOffset;

            if (pageMeshlets.Count > 0)
            {
                MemoryMarshal.AsBytes(pageMeshlets.AsSpan()).CopyTo(new Span<byte>(pDst + meshletOffset, (int)meshletBytes));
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
                var attrStride = info.hasVertexColor ? 12 : 8;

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

        var pageBounds = ComputePageBounds(meshletData, groupIndices);
        var diskBuffer = TryBuildDeduplicatedDiskPage(
            pageIndex, isRootPage, predominantLod, pageBounds, totalPayloadBytes,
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
