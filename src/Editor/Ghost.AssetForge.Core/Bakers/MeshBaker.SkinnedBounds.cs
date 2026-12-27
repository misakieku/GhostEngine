using Ghost.Core.Graphics;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;

namespace Ghost.AssetForge.Core.Bakers;

internal static unsafe partial class MeshProcessor
{
    /// <summary>
    /// Extracts animation-free per-meshlet and per-hierarchy-node unique influencing bone sets
    /// for UE5-style Bone-Union AABB culling. Completely independent of animation clips.
    /// </summary>
    public static void BuildSkinnedBoneInfluences(MeshletMeshData* meshletData, int boneCount, AllocationHandle handle)
    {
        var meshletCount = meshletData->meshlets.Count;
        if (meshletCount <= 0 || !meshletData->meshletSkinWeights.IsCreated || boneCount <= 0)
        {
            return;
        }

        var meshletBones = new SkinnedMeshletBones[meshletCount];
        var pMeshlets = (Meshlet*)meshletData->meshlets.GetUnsafePtr();
        var pSkinWeights = (SkinVertexWeights*)meshletData->meshletSkinWeights.GetUnsafePtr();

        Parallel.For(0, meshletCount, m =>
        {
            meshletBones[m] = CollectMeshletBones(in pMeshlets[m], pSkinWeights, boneCount);
        });

        if (meshletData->meshletSkinnedBones.IsCreated)
        {
            meshletData->meshletSkinnedBones.Dispose();
        }

        meshletData->meshletSkinnedBones = new UnsafeList<SkinnedMeshletBones>(meshletCount, handle);
        meshletData->meshletSkinnedBones.AddRange(meshletBones.AsSpan());

        var nodeCount = meshletData->hierarchyNodes.Count;
        if (nodeCount > 0)
        {
            var nodeBones = new SkinnedMeshletBones[nodeCount];
            var visited = new byte[nodeCount]; // 0 = unvisited, 1 = visiting, 2 = done
            for (var n = 0; n < nodeCount; n++)
            {
                if (visited[n] == 0)
                {
                    ComputeHierarchyNodeBones(n, meshletData, meshletBones, nodeBones, visited);
                }
            }

            if (meshletData->hierarchyNodeBones.IsCreated)
            {
                meshletData->hierarchyNodeBones.Dispose();
            }

            meshletData->hierarchyNodeBones = new UnsafeList<SkinnedMeshletBones>(nodeCount, handle);
            meshletData->hierarchyNodeBones.AddRange(nodeBones.AsSpan());
        }

        meshletData->meshFlags |= MeshFlags.HasSkinnedBoneInfluences;
    }

    private static SkinnedMeshletBones CollectMeshletBones(in Meshlet meshlet, SkinVertexWeights* pSkinWeights, int boneCount)
    {
        var vCount = (int)meshlet.vertexCount;
        var vStart = (int)meshlet.vertexOffset;
        if (vCount <= 0)
        {
            return SkinnedMeshletBones.Overflow;
        }

        Span<ushort> uniqueBones = stackalloc ushort[SkinnedMeshletBones.MAX_BONES];
        var uniqueCount = 0;

        for (var v = 0; v < vCount; v++)
        {
            ref readonly var sw = ref pSkinWeights[vStart + v];
            if (sw.weight0 > 0 && sw.bone0 < boneCount && !TryInsertSortedBone(uniqueBones, ref uniqueCount, sw.bone0)) return SkinnedMeshletBones.Overflow;
            if (sw.weight1 > 0 && sw.bone1 < boneCount && !TryInsertSortedBone(uniqueBones, ref uniqueCount, sw.bone1)) return SkinnedMeshletBones.Overflow;
            if (sw.weight2 > 0 && sw.bone2 < boneCount && !TryInsertSortedBone(uniqueBones, ref uniqueCount, sw.bone2)) return SkinnedMeshletBones.Overflow;
            if (sw.weight3 > 0 && sw.bone3 < boneCount && !TryInsertSortedBone(uniqueBones, ref uniqueCount, sw.bone3)) return SkinnedMeshletBones.Overflow;
        }

        return SkinnedMeshletBones.FromSpan(uniqueBones.Slice(0, uniqueCount));
    }

    private static SkinnedMeshletBones ComputeHierarchyNodeBones(int nodeIndex, MeshletMeshData* meshletData, SkinnedMeshletBones[] meshletBones, SkinnedMeshletBones[] nodeBones, byte[] visited)
    {
        if (visited[nodeIndex] == 2)
        {
            return nodeBones[nodeIndex];
        }

        if (visited[nodeIndex] == 1)
        {
            return SkinnedMeshletBones.Overflow;
        }

        visited[nodeIndex] = 1;
        ref readonly var node = ref meshletData->hierarchyNodes[nodeIndex];

        Span<ushort> uniqueBones = stackalloc ushort[SkinnedMeshletBones.MAX_BONES];
        var uniqueCount = 0;
        var overflow = false;

        if (node.groupIndex >= 0 && node.groupIndex < meshletData->groups.Count)
        {
            ref readonly var grp = ref meshletData->groups[node.groupIndex];
            var start = (int)grp.meshletStartIndex;
            var end = Math.Min(meshletBones.Length, start + (int)grp.meshletCount);
            for (var m = start; m < end; m++)
            {
                if (!TryMergeBoneSet(uniqueBones, ref uniqueCount, in meshletBones[m]))
                {
                    overflow = true;
                    break;
                }
            }
        }
        else if (node.childCount > 0)
        {
            var start = (int)node.childOffset;
            var end = Math.Min(nodeBones.Length, start + (int)node.childCount);
            for (var c = start; c < end; c++)
            {
                var childBones = ComputeHierarchyNodeBones(c, meshletData, meshletBones, nodeBones, visited);
                if (!TryMergeBoneSet(uniqueBones, ref uniqueCount, in childBones))
                {
                    overflow = true;
                    break;
                }
            }
        }
        else
        {
            overflow = true;
        }

        var result = overflow ? SkinnedMeshletBones.Overflow : SkinnedMeshletBones.FromSpan(uniqueBones.Slice(0, uniqueCount));
        nodeBones[nodeIndex] = result;
        visited[nodeIndex] = 2;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryInsertSortedBone(Span<ushort> bones, ref int count, ushort bone)
    {
        if (bone == SkinnedMeshletBones.INVALID_BONE)
        {
            return false;
        }

        var pos = 0;
        while (pos < count)
        {
            var cur = bones[pos];
            if (cur == bone)
            {
                return true;
            }
            if (cur > bone)
            {
                break;
            }
            pos++;
        }

        if (count >= SkinnedMeshletBones.MAX_BONES)
        {
            return false;
        }

        for (var i = count; i > pos; i--)
        {
            bones[i] = bones[i - 1];
        }

        bones[pos] = bone;
        count++;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryMergeBoneSet(Span<ushort> dst, ref int dstCount, in SkinnedMeshletBones src)
    {
        if (src.IsOverflow)
        {
            return false;
        }

        fixed (ushort* pSrc = &src.bone0)
        {
            for (var i = 0; i < SkinnedMeshletBones.MAX_BONES; i++)
            {
                var b = pSrc[i];
                if (b == SkinnedMeshletBones.INVALID_BONE)
                {
                    break;
                }

                if (!TryInsertSortedBone(dst, ref dstCount, b))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
