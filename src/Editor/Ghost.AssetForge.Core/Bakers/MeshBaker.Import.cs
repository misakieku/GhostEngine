using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Core.Graphics;
using Ghost.MeshOptimizer;
using Ghost.Ufbx;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Text;

namespace Ghost.AssetForge.Core.Bakers;

internal sealed class ParsedMesh : IDisposable
{
    public string Name { get; set; } = string.Empty;
    public UnsafeList<Vertex> vertices;
    public UnsafeList<SkinVertexWeights> skinWeights;
    public UnsafeList<uint> indices;
    public UnsafeArray<MaterialPartInfo> materialParts;
    public AABB boundingBox;
    public MeshFlags meshFlags;

    public void Dispose()
    {
        vertices.Dispose();
        skinWeights.Dispose();
        indices.Dispose();
        materialParts.Dispose();
    }
}

internal sealed unsafe class ParsedModelScene : IDisposable
{
    private DisposablePtr<ufbx_scene> _scenePtr;
    public ufbx_scene* Scene => _scenePtr.Get();
    public List<ParsedMesh> Meshes { get; }
    public Dictionary<IntPtr, int> MeshPointerToIndex { get; }
    public ParsedSkeleton? Skeleton { get; }
    public List<ParsedAnimationClip> AnimationClips { get; }

    public ParsedModelScene(DisposablePtr<ufbx_scene> scenePtr, List<ParsedMesh> meshes, Dictionary<IntPtr, int> meshPointerToIndex, ParsedSkeleton? skeleton = null, List<ParsedAnimationClip>? animationClips = null)
    {
        _scenePtr = scenePtr;
        Meshes = meshes;
        MeshPointerToIndex = meshPointerToIndex;
        Skeleton = skeleton;
        AnimationClips = animationClips ?? new List<ParsedAnimationClip>();
    }

    public void DisposeSceneOnly()
    {
        _scenePtr.Dispose();
    }

    public void Dispose()
    {
        for (var i = 0; i < Meshes.Count; i++)
        {
            Meshes[i].Dispose();
        }
        _scenePtr.Dispose();
    }
}

internal static unsafe partial class MeshProcessor
{
    private struct GeometryPart : IDisposable
    {
        public UnsafeList<Vertex> vertices;
        public UnsafeList<SkinVertexWeights> skinWeights;
        public UnsafeList<uint> indices;
        public int materialIndex;
        public bool missingNormals;
        public bool missingTangents;

        public void Dispose()
        {
            vertices.Dispose();
            skinWeights.Dispose();
            indices.Dispose();
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SkinnedVertexTemp
    {
        public Vertex vertex;
        public SkinVertexWeights skin;
    }

    private static SkinVertexWeights ExtractVertexSkinWeights(ufbx_skin_deformer* deformer, uint controlPointIndex, int[] clusterToBone)
    {
        if (deformer == null || controlPointIndex >= deformer->vertices.count)
        {
            return SkinVertexWeights.Default;
        }

        var sv = deformer->vertices.data[controlPointIndex];
        if (sv.num_weights == 0)
        {
            return SkinVertexWeights.Default;
        }

        Span<int> topBones = stackalloc int[4];
        Span<float> topWeights = stackalloc float[4];
        var count = 0;

        for (var i = 0u; i < sv.num_weights; i++)
        {
            var sw = deformer->weights.data[sv.weight_begin + i];
            if (sw.weight <= 1e-6f || sw.cluster_index >= (uint)clusterToBone.Length)
            {
                continue;
            }

            var boneIdx = clusterToBone[sw.cluster_index];
            if (boneIdx < 0)
            {
                continue;
            }

            // Merge duplicate bone entries if present
            var merged = false;
            for (var k = 0; k < count; k++)
            {
                if (topBones[k] == boneIdx)
                {
                    topWeights[k] += sw.weight;
                    merged = true;
                    break;
                }
            }
            if (merged)
            {
                continue;
            }

            if (count < 4)
            {
                topBones[count] = boneIdx;
                topWeights[count] = sw.weight;
                count++;
            }
            else
            {
                var minIdx = 0;
                for (var k = 1; k < 4; k++)
                {
                    if (topWeights[k] < topWeights[minIdx])
                    {
                        minIdx = k;
                    }
                }

                if (sw.weight > topWeights[minIdx])
                {
                    topBones[minIdx] = boneIdx;
                    topWeights[minIdx] = sw.weight;
                }
            }
        }

        if (count == 0)
        {
            return SkinVertexWeights.Default;
        }

        // Sort top influences by descending weight
        for (var a = 0; a < count - 1; a++)
        {
            for (var b = a + 1; b < count; b++)
            {
                if (topWeights[b] > topWeights[a])
                {
                    (topWeights[a], topWeights[b]) = (topWeights[b], topWeights[a]);
                    (topBones[a], topBones[b]) = (topBones[b], topBones[a]);
                }
            }
        }

        var sum = 0.0f;
        for (var k = 0; k < count; k++)
        {
            sum += topWeights[k];
        }

        if (sum <= 1e-6f)
        {
            return SkinVertexWeights.Default;
        }

        var invSum = 255.0f / sum;
        Span<int> qWeights = stackalloc int[4];
        var qSum = 0;
        for (var k = 0; k < count; k++)
        {
            qWeights[k] = Math.Clamp((int)MathF.Round(topWeights[k] * invSum), 0, 255);
            qSum += qWeights[k];
        }

        // Keep exact sum == 255 by adjusting the strongest bone weight
        qWeights[0] = Math.Clamp(qWeights[0] + (255 - qSum), 1, 255);

        return new SkinVertexWeights
        {
            bone0 = (ushort)topBones[0],
            bone1 = (ushort)(count > 1 ? topBones[1] : 0),
            bone2 = (ushort)(count > 2 ? topBones[2] : 0),
            bone3 = (ushort)(count > 3 ? topBones[3] : 0),
            weight0 = (byte)qWeights[0],
            weight1 = (byte)(count > 1 ? qWeights[1] : 0),
            weight2 = (byte)(count > 2 ? qWeights[2] : 0),
            weight3 = (byte)(count > 3 ? qWeights[3] : 0),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float4 ComputeTangentVector(float3 t, float3 n, float3 b)
    {
        var proj = n * math.dot(n, t);
        t = math.normalize(t - proj);
        var w = math.dot(math.cross(n, t), b) < 0.0f ? -1.0f : 1.0f;
        return new float4(t.xyz, w);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ufbx_coordinate_axis ToUfbxCoordinateAxis(CoordinateAxis axis)
    {
        return axis switch
        {
            CoordinateAxis.PositiveX => ufbx_coordinate_axis.UFBX_COORDINATE_AXIS_POSITIVE_X,
            CoordinateAxis.PositiveY => ufbx_coordinate_axis.UFBX_COORDINATE_AXIS_POSITIVE_Y,
            CoordinateAxis.PositiveZ => ufbx_coordinate_axis.UFBX_COORDINATE_AXIS_POSITIVE_Z,
            CoordinateAxis.NegativeX => ufbx_coordinate_axis.UFBX_COORDINATE_AXIS_NEGATIVE_X,
            CoordinateAxis.NegativeY => ufbx_coordinate_axis.UFBX_COORDINATE_AXIS_NEGATIVE_Y,
            CoordinateAxis.NegativeZ => ufbx_coordinate_axis.UFBX_COORDINATE_AXIS_NEGATIVE_Z,
            _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, null)
        };
    }

    public static void ComputeNormals(Span<Vertex> vertices, Span<uint> indices)
    {
        if (vertices.Length < 3 || indices.Length < 3)
        {
            return;
        }

        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i].normal = float3.zero;
        }

        for (var i = 0; i < indices.Length; i += 3)
        {
            var i0 = (int)indices[i];
            var i1 = (int)indices[i + 1];
            var i2 = (int)indices[i + 2];

            var p0 = vertices[i0].position;
            var p1 = vertices[i1].position;
            var p2 = vertices[i2].position;

            var e1 = p1 - p0;
            var e2 = p2 - p0;
            var faceNormal = math.cross(e1, e2);

            vertices[i0].normal += faceNormal;
            vertices[i1].normal += faceNormal;
            vertices[i2].normal += faceNormal;
        }

        for (var i = 0; i < vertices.Length; i++)
        {
            var n = vertices[i].normal;
            if (math.lengthsq(n) > 1e-24f)
            {
                vertices[i].normal = math.normalize(n);
            }
            else
            {
                vertices[i].normal = new float3(0, 1, 0);
            }
        }
    }

    public static void ComputeTangents(Span<Vertex> vertices, Span<uint> indices, AllocationHandle allocationHandle)
    {
        if (vertices.Length < 3 || indices.Length < 3)
        {
            return;
        }

        using var tan1 = new UnsafeArray<float3>(vertices.Length, allocationHandle, AllocationOption.Clear);
        using var tan2 = new UnsafeArray<float3>(vertices.Length, allocationHandle, AllocationOption.Clear);

        var pTan1 = (float3*)tan1.GetUnsafePtr();
        var pTan2 = (float3*)tan2.GetUnsafePtr();

        for (var i = 0; i < indices.Length; i += 3)
        {
            var i0 = (int)indices[i];
            var i1 = (int)indices[i + 1];
            var i2 = (int)indices[i + 2];

            var v0 = vertices[i0];
            var v1 = vertices[i1];
            var v2 = vertices[i2];

            var p0 = v0.position;
            var p1 = v1.position;
            var p2 = v2.position;

            var w0 = v0.uv;
            var w1 = v1.uv;
            var w2 = v2.uv;

            var x1 = p1.x - p0.x;
            var x2 = p2.x - p0.x;
            var y1 = p1.y - p0.y;
            var y2 = p2.y - p0.y;
            var z1 = p1.z - p0.z;
            var z2 = p2.z - p0.z;

            var s1 = w1.x - w0.x;
            var s2 = w2.x - w0.x;
            var t1 = w1.y - w0.y;
            var t2 = w2.y - w0.y;

            var r = (s1 * t2 - s2 * t1);
            var invR = MathF.Abs(r) > 1e-10f ? 1.0f / r : 0.0f;

            var sdir = new float3((t2 * x1 - t1 * x2) * invR, (t2 * y1 - t1 * y2) * invR, (t2 * z1 - t1 * z2) * invR);
            var tdir = new float3((s1 * x2 - s2 * x1) * invR, (s1 * y2 - s2 * y1) * invR, (s1 * z2 - s2 * z1) * invR);

            pTan1[i0] += sdir;
            pTan1[i1] += sdir;
            pTan1[i2] += sdir;

            pTan2[i0] += tdir;
            pTan2[i1] += tdir;
            pTan2[i2] += tdir;
        }

        for (var i = 0; i < vertices.Length; i++)
        {
            var n = vertices[i].normal;
            var t = pTan1[i];

            if (math.lengthsq(t) > 1e-10f)
            {
                var tangent = math.normalize(t - n * math.dot(n, t));
                var w = (math.dot(math.cross(n, t), pTan2[i]) < 0.0f) ? -1.0f : 1.0f;
                vertices[i].tangent = new float4(tangent.xyz, w);
            }
            else
            {
                // Continuous orthonormal basis from normal (Duff et al. 2017)
                var sign = n.z >= 0.0f ? 1.0f : -1.0f;
                var a = -1.0f / (sign + n.z);
                var b = n.x * n.y * a;
                var tangent = new float3(1.0f + sign * n.x * n.x * a, sign * b, -sign * n.x);
                vertices[i].tangent = new float4(tangent.xyz, 1.0f);
            }
        }
    }

    private static ParsedMesh? ParseMeshGeometry(ufbx_mesh* pMesh, ParsedSkeleton? skeleton, MeshBakeSettings settings, AllocationHandle allocationHandle)
    {
        if (pMesh->num_faces == 0)
        {
            return null;
        }

        ufbx_skin_deformer* skinDeformer = pMesh->skin_deformers.count > 0 && skeleton != null ? pMesh->skin_deformers.data[0] : null;
        var isSkinned = skinDeformer != null && skinDeformer->clusters.count > 0;
        int[]? clusterToBone = null;
        var geomToWorld = AffineMatrix3x4.Identity;
        var geomLinear3x3 = float3x3.identity;
        var geomNormalMat = float3x3.identity;
        var flipWinding = false;
        if (isSkinned)
        {
            clusterToBone = new int[(int)skinDeformer->clusters.count];
            for (var c = 0u; c < skinDeformer->clusters.count; c++)
            {
                var boneNode = skinDeformer->clusters.data[c]->bone_node;
                clusterToBone[c] = (boneNode != null && skeleton!.NodeToBoneIndex.TryGetValue((IntPtr)boneNode, out var bIdx)) ? bIdx : -1;
            }

            // Bake each skinned sub-mesh's bind-pose geometry_to_world into vertices so all sub-meshes share unified character bind space.
            geomToWorld = ToFloat3x4(in skinDeformer->clusters.data[0]->geometry_to_world);
            geomLinear3x3 = new float3x3(geomToWorld.c0, geomToWorld.c1, geomToWorld.c2);
            var det = math.determinant(geomLinear3x3);
            flipWinding = det < 0.0f;
            geomNormalMat = math.abs(det) > 1e-12f ? math.transpose(math.inverse(geomLinear3x3)) : float3x3.identity;
        }

        var numMaterials = pMesh->materials.count > 0 ? (int)pMesh->materials.count : 1;

        using var materialBuckets = new UnsafeArray<UnsafeList<Vertex>>(numMaterials, allocationHandle);
        using var skinBuckets = isSkinned ? new UnsafeArray<UnsafeList<SkinVertexWeights>>(numMaterials, allocationHandle) : default;
        using var missingNormalsBucket = new UnsafeArray<bool>(numMaterials, allocationHandle, AllocationOption.Clear);
        using var missingTangentsBucket = new UnsafeArray<bool>(numMaterials, allocationHandle, AllocationOption.Clear);

        for (var i = 0; i < numMaterials; i++)
        {
            materialBuckets[i] = new UnsafeList<Vertex>(10240, allocationHandle);
            if (isSkinned)
            {
                skinBuckets[i] = new UnsafeList<SkinVertexWeights>(10240, allocationHandle);
            }
        }

        var flipUVs = settings.FlipUVs;
        var maxScratchIndices = (int)(pMesh->max_face_triangles * 3u);
        using var triIndicesArray = new UnsafeArray<uint>(maxScratchIndices, allocationHandle);

        for (var j = 0u; j < pMesh->num_faces; j++)
        {
            var face = pMesh->faces.data[j];
            var materialIdx = pMesh->face_material.count > j ? pMesh->face_material.data[j] : 0;
            if (materialIdx >= numMaterials)
            {
                materialIdx = 0;
            }

            var numTris = UfbxApi.TriangulateFace(triIndicesArray.AsSpan(0, maxScratchIndices), pMesh, face);
            var totalIndices = numTris * 3;
            if (flipWinding)
            {
                for (var t = 0; t < totalIndices; t += 3)
                {
                    (triIndicesArray[t + 1], triIndicesArray[t + 2]) = (triIndicesArray[t + 2], triIndicesArray[t + 1]);
                }
            }

            for (var k = 0; k < totalIndices; k++)
            {
                var ufbxTopologyIndex = triIndicesArray[k];

                var posIdx = pMesh->vertex_position.indices.data[ufbxTopologyIndex];
                var normIdx = pMesh->vertex_normal.exists ? pMesh->vertex_normal.indices.data[ufbxTopologyIndex] : uint.MaxValue;
                var tanIdx = pMesh->vertex_tangent.exists ? pMesh->vertex_tangent.indices.data[ufbxTopologyIndex] : uint.MaxValue;
                var uvIdx = pMesh->vertex_uv.exists ? pMesh->vertex_uv.indices.data[ufbxTopologyIndex] : uint.MaxValue;
                var colIdx = pMesh->vertex_color.exists ? pMesh->vertex_color.indices.data[ufbxTopologyIndex] : uint.MaxValue;
                var btanIdx = pMesh->vertex_bitangent.exists ? pMesh->vertex_bitangent.indices.data[ufbxTopologyIndex] : uint.MaxValue;

                var position = pMesh->vertex_position.values.data[posIdx];
                var normal = normIdx != uint.MaxValue ? pMesh->vertex_normal.values.data[normIdx] : default;
                var uv = uvIdx != uint.MaxValue ? pMesh->vertex_uv.values.data[uvIdx] : default;
                var color = colIdx != uint.MaxValue ? pMesh->vertex_color.values.data[colIdx] : default;

                var pos3 = new float3(position.x, position.y, position.z);
                var norm3 = new float3(normal.x, normal.y, normal.z);
                if (isSkinned)
                {
                    pos3 = AffineMatrix3x4.TransformPoint(in geomToWorld, pos3);
                    if (normIdx != uint.MaxValue)
                    {
                        var tn = math.mul(geomNormalMat, norm3);
                        norm3 = math.lengthsq(tn) > 1e-12f ? math.normalize(tn) : new float3(0.0f, 1.0f, 0.0f);
                    }
                }

                var vertex = new Vertex
                {
                    position = pos3,
                    normal = norm3,
                    uv = new float2(uv.x, flipUVs ? 1.0f - uv.y : uv.y),
                    color = new Color128(color.x, color.y, color.z, color.w)
                };

                if (tanIdx != uint.MaxValue)
                {
                    var mt = pMesh->vertex_tangent.values.data[tanIdx];
                    var mb = btanIdx != uint.MaxValue ? pMesh->vertex_bitangent.values.data[btanIdx] : default;

                    var t = new float3(mt.x, mt.y, mt.z);
                    var n = vertex.normal;
                    var b = btanIdx != uint.MaxValue ? new float3(mb.x, mb.y, mb.z) : math.cross(n, t);
                    if (isSkinned)
                    {
                        t = math.mul(geomLinear3x3, t);
                        b = btanIdx != uint.MaxValue ? math.mul(geomLinear3x3, b) : math.cross(n, t);
                    }
                    vertex.tangent = ComputeTangentVector(t, n, b);
                }

                materialBuckets[materialIdx].Add(vertex);

                if (isSkinned)
                {
                    var ctrlIdx = pMesh->vertex_indices.data[ufbxTopologyIndex];
                    var skin = ExtractVertexSkinWeights(skinDeformer, ctrlIdx, clusterToBone!);
                    skinBuckets[materialIdx].Add(skin);

                    if (skin.weight0 > 0) skeleton!.ExpandBoneLocalBounds(skin.bone0, vertex.position);
                    if (skin.weight1 > 0) skeleton!.ExpandBoneLocalBounds(skin.bone1, vertex.position);
                    if (skin.weight2 > 0) skeleton!.ExpandBoneLocalBounds(skin.bone2, vertex.position);
                    if (skin.weight3 > 0) skeleton!.ExpandBoneLocalBounds(skin.bone3, vertex.position);
                }

                if (normIdx == uint.MaxValue)
                {
                    missingNormalsBucket[materialIdx] = true;
                }

                if (tanIdx == uint.MaxValue || btanIdx == uint.MaxValue)
                {
                    missingTangentsBucket[materialIdx] = true;
                }
            }
        }

        using var partResults = new UnsafeList<GeometryPart>(numMaterials, allocationHandle);

        for (var m = 0; m < numMaterials; m++)
        {
            ref var flatVertices = ref materialBuckets[m];
            if (flatVertices.Count == 0)
            {
                flatVertices.Dispose();
                if (isSkinned)
                {
                    skinBuckets[m].Dispose();
                }
                continue;
            }

            var numIndices = (uint)flatVertices.Count;
            using var remap = new UnsafeArray<uint>((int)numIndices, allocationHandle);

            UnsafeList<Vertex> partVertices;
            UnsafeList<SkinVertexWeights> partSkinWeights = default;
            var partIndices = new UnsafeList<uint>((int)numIndices, allocationHandle);
            partIndices.UnsafeSetCount((int)numIndices);

            if (!isSkinned)
            {
                var numUniqueVertices = (uint)MeshOptApi.GenerateVertexRemap(
                    (uint*)remap.GetUnsafePtr(),
                    null,
                    numIndices,
                    flatVertices.GetUnsafePtr(),
                    numIndices,
                    (nuint)sizeof(Vertex));

                partVertices = new UnsafeList<Vertex>((int)numUniqueVertices, allocationHandle);
                partVertices.UnsafeSetCount((int)numUniqueVertices);

                MeshOptApi.RemapIndexBuffer((uint*)partIndices.GetUnsafePtr(), null, numIndices, (uint*)remap.GetUnsafePtr());
                MeshOptApi.RemapVertexBuffer(partVertices.GetUnsafePtr(), flatVertices.GetUnsafePtr(), numIndices, (nuint)sizeof(Vertex), (uint*)remap.GetUnsafePtr());
                MeshOptApi.OptimizeVertexCache((uint*)partIndices.GetUnsafePtr(), (uint*)partIndices.GetUnsafePtr(), numIndices, numUniqueVertices);

                var finalVertexCount = MeshOptApi.OptimizeVertexFetch(
                    partVertices.GetUnsafePtr(),
                    (uint*)partIndices.GetUnsafePtr(),
                    numIndices,
                    partVertices.GetUnsafePtr(),
                    numUniqueVertices,
                    (nuint)sizeof(Vertex));

                partVertices.UnsafeSetCount((int)finalVertexCount);
            }
            else
            {
                ref var flatSkins = ref skinBuckets[m];
                using var flatCombined = new UnsafeArray<SkinnedVertexTemp>((int)numIndices, allocationHandle);
                for (var vi = 0; vi < (int)numIndices; vi++)
                {
                    flatCombined[vi] = new SkinnedVertexTemp { vertex = flatVertices[vi], skin = flatSkins[vi] };
                }

                var numUniqueVertices = (uint)MeshOptApi.GenerateVertexRemap(
                    (uint*)remap.GetUnsafePtr(),
                    null,
                    numIndices,
                    flatCombined.GetUnsafePtr(),
                    numIndices,
                    (nuint)sizeof(SkinnedVertexTemp));

                using var uniqueCombined = new UnsafeArray<SkinnedVertexTemp>((int)numUniqueVertices, allocationHandle);
                MeshOptApi.RemapIndexBuffer((uint*)partIndices.GetUnsafePtr(), null, numIndices, (uint*)remap.GetUnsafePtr());
                MeshOptApi.RemapVertexBuffer(uniqueCombined.GetUnsafePtr(), flatCombined.GetUnsafePtr(), numIndices, (nuint)sizeof(SkinnedVertexTemp), (uint*)remap.GetUnsafePtr());
                MeshOptApi.OptimizeVertexCache((uint*)partIndices.GetUnsafePtr(), (uint*)partIndices.GetUnsafePtr(), numIndices, numUniqueVertices);

                var finalVertexCount = (int)MeshOptApi.OptimizeVertexFetch(
                    uniqueCombined.GetUnsafePtr(),
                    (uint*)partIndices.GetUnsafePtr(),
                    numIndices,
                    uniqueCombined.GetUnsafePtr(),
                    numUniqueVertices,
                    (nuint)sizeof(SkinnedVertexTemp));

                partVertices = new UnsafeList<Vertex>(finalVertexCount, allocationHandle);
                partSkinWeights = new UnsafeList<SkinVertexWeights>(finalVertexCount, allocationHandle);
                partVertices.UnsafeSetCount(finalVertexCount);
                partSkinWeights.UnsafeSetCount(finalVertexCount);

                for (var vi = 0; vi < finalVertexCount; vi++)
                {
                    partVertices[vi] = uniqueCombined[vi].vertex;
                    partSkinWeights[vi] = uniqueCombined[vi].skin;
                }

                flatSkins.Dispose();
            }

            var part = new GeometryPart
            {
                vertices = partVertices,
                skinWeights = partSkinWeights,
                indices = partIndices,
                materialIndex = m,
                missingNormals = missingNormalsBucket[m],
                missingTangents = missingTangentsBucket[m]
            };

            partResults.Add(part);
            flatVertices.Dispose();
        }

        if (partResults.Count == 0)
        {
            return null;
        }

        var totalVertexCount = 0;
        var totalIndexCount = 0;
        for (var i = 0; i < partResults.Count; i++)
        {
            totalVertexCount += partResults[i].vertices.Count;
            totalIndexCount += partResults[i].indices.Count;
        }

        var mergedVertices = new UnsafeList<Vertex>(totalVertexCount, allocationHandle);
        var mergedSkinWeights = isSkinned ? new UnsafeList<SkinVertexWeights>(totalVertexCount, allocationHandle) : default;
        var mergedIndices = new UnsafeList<uint>(totalIndexCount, allocationHandle);
        var materialParts = new UnsafeArray<MaterialPartInfo>(partResults.Count, allocationHandle);

        var vertexOffset = 0;
        var indexOffset = 0;

        for (var i = 0; i < partResults.Count; i++)
        {
            ref var part = ref partResults[i];
            if (settings.NormalDataSource == VertexDataSource.Computed || (settings.NormalDataSource == VertexDataSource.ComputedIfMissing && part.missingNormals))
            {
                ComputeNormals(part.vertices.AsSpan(), part.indices.AsSpan());
            }

            if (settings.TangentDataSource == VertexDataSource.Computed || (settings.TangentDataSource == VertexDataSource.ComputedIfMissing && part.missingTangents))
            {
                ComputeTangents(part.vertices.AsSpan(), part.indices.AsSpan(), allocationHandle);
            }

            materialParts[i] = new MaterialPartInfo
            {
                materialIndex = part.materialIndex,
                vertexStart = vertexOffset,
                vertexCount = part.vertices.Count,
                indexStart = indexOffset,
                indexCount = part.indices.Count,
            };

            mergedVertices.AddRange(part.vertices.AsSpan());
            if (isSkinned)
            {
                mergedSkinWeights.AddRange(part.skinWeights.AsSpan());
            }

            for (var j = 0; j < part.indices.Count; j++)
            {
                mergedIndices.Add(part.indices[j] + (uint)vertexOffset);
            }

            vertexOffset += part.vertices.Count;
            indexOffset += part.indices.Count;

            part.Dispose();
        }

        var min = new float3(float.MaxValue);
        var max = new float3(float.MinValue);
        for (var i = 0; i < mergedVertices.Count; i++)
        {
            var p = mergedVertices[i].position;
            min = math.min(min, p);
            max = math.max(max, p);
        }

        var meshFlags = MeshFlags.None;
        if (isSkinned)
        {
            meshFlags |= MeshFlags.Skinned;
            if (skeleton!.BoneCount > 256)
            {
                meshFlags |= MeshFlags.Skin16BitBones;
            }
        }

        return new ParsedMesh
        {
            Name = pMesh->name.ToString(),
            vertices = mergedVertices,
            skinWeights = mergedSkinWeights,
            indices = mergedIndices,
            materialParts = materialParts,
            boundingBox = new AABB(min, max),
            meshFlags = meshFlags,
        };
    }

    public static Result<List<ParsedMesh>> ParseModel(string filePath, MeshBakeSettings settings, AllocationHandle allocationHandle)
    {
        var r = ParseModelScene(filePath, settings, allocationHandle);
        if (r.IsFailure)
        {
            return Result.Failure<List<ParsedMesh>>(r.Message);
        }

        var meshes = r.Value.Meshes;
        r.Value.DisposeSceneOnly();
        return Result.Success(meshes);
    }

    public static Result<ParsedModelScene> ParseModelScene(string filePath, MeshBakeSettings settings, AllocationHandle allocationHandle)
    {
        var error = new ufbx_error();
        var loadOpts = new ufbx_load_opts
        {
            load_external_files = true,
            ignore_missing_external_files = true,
            target_unit_meters = settings.UnitMeterScale,
            target_axes = ufbx_coordinate_axes.left_handed_y_up,
            handedness_conversion_axis = ufbx_mirror_axis.UFBX_MIRROR_AXIS_Z,
            space_conversion = ufbx_space_conversion.UFBX_SPACE_CONVERSION_MODIFY_GEOMETRY,
            geometry_transform_handling = ufbx_geometry_transform_handling.UFBX_GEOMETRY_TRANSFORM_HANDLING_MODIFY_GEOMETRY,
        };

        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".obj", StringComparison.OrdinalIgnoreCase))
        {
            loadOpts.obj_axes = new ufbx_coordinate_axes
            {
                right = ToUfbxCoordinateAxis(settings.ObjectRightAxis),
                up = ToUfbxCoordinateAxis(settings.ObjectUpAxis),
                front = ToUfbxCoordinateAxis(settings.ObjectForwardAxis)
            };
            loadOpts.obj_unit_meters = settings.UnitMeterScale;
            loadOpts.obj_search_mtl_by_filename = true;
        }

        using var str = new UnsafeArray<byte>(Encoding.UTF8.GetByteCount(filePath) + 1, allocationHandle);
        var count = Encoding.UTF8.GetBytes(filePath, str.AsSpan());
        str[count] = 0;

        var scene = new DisposablePtr<ufbx_scene>(ufbx_scene.LoadFile((sbyte*)str.GetUnsafePtr(), &loadOpts, &error));
        if (scene.Get() == null)
        {
            return Result.Failure<ParsedModelScene>(error.description.ToString());
        }

        var skeleton = ExtractSkeleton(scene.Get());
        var results = new List<ParsedMesh>();
        var meshPointerToIndex = new Dictionary<IntPtr, int>();

        for (var i = 0u; i < scene.Get()->meshes.count; i++)
        {
            var pMesh = scene.Get()->meshes.data[i];
            var parsed = ParseMeshGeometry(pMesh, skeleton, settings, allocationHandle);
            if (parsed != null)
            {
                meshPointerToIndex[(IntPtr)pMesh] = results.Count;
                results.Add(parsed);
            }
        }

        var animationClips = skeleton != null ? ExtractAnimationClips(scene.Get(), skeleton, settings) : new List<ParsedAnimationClip>();

        if (results.Count == 0 && animationClips.Count == 0)
        {
            scene.Dispose();
            return Result.Failure<ParsedModelScene>("No valid geometry or animation found in the model file.");
        }

        return Result.Success(new ParsedModelScene(scene, results, meshPointerToIndex, skeleton, animationClips));
    }
}
