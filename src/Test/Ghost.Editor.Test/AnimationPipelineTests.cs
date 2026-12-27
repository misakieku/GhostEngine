using Ghost.AssetForge.Core.Bakers;
using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Core.Graphics;
using Ghost.Engine.Animation;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.InteropServices;

namespace Ghost.Editor.Test;

[TestClass]
public unsafe class AnimationPipelineTests
{
    [TestMethod]
    public void PackedQuaternion48_RoundTrip_PreservesRotationWithinTolerance()
    {
        var testQuats = new[]
        {
            quaternion.identity,
            quaternion.AxisAngle(new float3(1, 0, 0), math.radians(45.0f)),
            quaternion.AxisAngle(new float3(0, 1, 0), math.radians(120.0f)),
            quaternion.AxisAngle(new float3(0, 0, 1), math.radians(-165.0f)),
            quaternion.AxisAngle(math.normalize(new float3(1.0f, 2.0f, -3.0f)), math.radians(73.5f)),
            quaternion.AxisAngle(math.normalize(new float3(-0.4f, 0.7f, 0.2f)), math.radians(179.0f)),
        };

        for (var i = 0; i < testQuats.Length; i++)
        {
            var src = math.normalize(testQuats[i]);
            var packed = PackedQuaternion48.Pack(src);
            var dst = packed.Unpack();

            var dot = MathF.Abs(math.dot(src.value, dst.value));
            Assert.IsGreaterThan(0.99999f, dot, $"Quaternion {i} dot={dot} exceeded tolerance.");
        }
    }

    [TestMethod]
    public void AffineMatrix3x4_MatchesFloat4x4TransformAndMultiply()
    {
        var t1 = new float3(1.5f, -2.0f, 3.25f);
        var r1 = quaternion.AxisAngle(math.normalize(new float3(0.3f, 1.0f, -0.5f)), math.radians(55.0f));
        var s1 = new float3(1.2f, 0.8f, 1.5f);

        var t2 = new float3(-0.5f, 4.0f, 1.0f);
        var r2 = quaternion.AxisAngle(new float3(0.0f, 0.0f, 1.0f), math.radians(-30.0f));
        var s2 = new float3(2.0f, 1.0f, 0.5f);

        var a34 = AffineMatrix3x4.FromTRS(t1, r1, s1);
        var b34 = AffineMatrix3x4.FromTRS(t2, r2, s2);
        var c34 = AffineMatrix3x4.Multiply(in a34, in b34);

        var a44 = AffineMatrix3x4.ToFloat4x4(in a34);
        var b44 = AffineMatrix3x4.ToFloat4x4(in b34);
        var c44 = math.mul(a44, b44);

        var p = new float3(0.7f, -1.3f, 2.4f);
        var r34 = AffineMatrix3x4.TransformPoint(in c34, p);
        var r44 = math.mul(c44, new float4(p, 1.0f)).xyz;

        Assert.IsLessThan(1e-5f, math.length(r34 - r44), $"Point mismatch: {r34} vs {r44}");
    }

    [TestMethod]
    public void SkeletonAndClip_RoundTripAndPoseEvaluation_ComputesExactSkinMatricesAndRetargeting()
    {
        var boneNodes = new Ghost.Ufbx.ufbx_node*[2];
        var parents = new short[] { -1, 0 };
        var names = new[] { "Pelvis", "UpperArm" };
        var hashes = new[] { AnimationNameHash.Hash("Pelvis"), AnimationNameHash.Hash("UpperArm") };
        var refT = new[] { new float3(0.0f, 1.0f, 0.0f), new float3(0.0f, 0.5f, 0.0f) };
        var refR = new[] { quaternion.identity, quaternion.identity };
        var refS = new[] { float3.one, float3.one };

        var m0Bind = AffineMatrix3x4.FromTRS(refT[0], refR[0], refS[0]);
        var m1Bind = AffineMatrix3x4.Multiply(in m0Bind, AffineMatrix3x4.FromTRS(refT[1], refR[1], refS[1]));
        var inv0 = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m0Bind)));
        var inv1 = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m1Bind)));
        var invBinds = new[] { inv0, inv1 };

        var retargetModes = new[] { TranslationRetargetMode.AnimationScaled, TranslationRetargetMode.Skeleton };
        var localBounds = new[]
        {
            new BoneLocalBounds { min = new float3(-0.2f), max = new float3(0.2f), hasVertices = 1u },
            new BoneLocalBounds { min = new float3(-0.1f, 0.0f, -0.1f), max = new float3(0.1f, 0.4f, 0.1f), hasVertices = 1u },
        };

        var parsedSkel = new ParsedSkeleton(
            boneNodes, parents, names, hashes, refT, refR, refS, invBinds, retargetModes, localBounds,
            Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), pelvisBoneIndex: 0, pelvisRestHeight: 1.0f);

        using var skelStream = new MemoryStream();
        MeshBaker.WriteSkeletonContent(skelStream, parsedSkel);

        var skelResult = Skeleton.LoadFromBytes(skelStream.ToArray(), AllocationHandle.Persistent);
        Assert.IsTrue(skelResult.IsSuccess, skelResult.Message);
        using var skel = skelResult.Value;

        Assert.AreEqual(2, skel.boneCount);
        Assert.AreEqual(0, skel.FindBoneIndex("Pelvis"));
        Assert.AreEqual(1, skel.FindBoneIndex("UpperArm"));

        // Build a 2-frame clip: Pelvis translates +2 Y (constant), UpperArm rotates 0 -> 90 deg around Z
        using var constStream = new MemoryStream();
        var pelvisPos = new float3(0.0f, 2.0f, 0.0f);
        constStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref pelvisPos, 1)));

        using var frameStream = new MemoryStream();
        var q0 = PackedQuaternion48.Pack(quaternion.identity);
        var q1 = PackedQuaternion48.Pack(quaternion.AxisAngle(new float3(0, 0, 1), math.radians(90.0f)));
        frameStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref q0, 1)));
        frameStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref q1, 1)));

        // Give UpperArm a bogus translation to verify TranslationRetargetMode.Skeleton ignores it
        var bogusArmT = new float3(99.0f, 99.0f, 99.0f);
        var bogusOffset = (uint)constStream.Position;
        constStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref bogusArmT, 1)));

        var parsedClip = new ParsedAnimationClip
        {
            Name = "Wave",
            Duration = 1.0f,
            SampleRate = 1.0f,
            FrameCount = 2,
            Flags = AnimationClipFlags.Looping,
            RootBoneIndex = 0,
            PelvisRestHeight = 1.0f,
            TrackHeaders = new[]
            {
                new AnimationTrackHeader
                {
                    boneNameHash = hashes[0],
                    targetBoneIndex = 0,
                    flags = AnimationTrackFlags.TranslationConstant,
                    translationOffset = 0u,
                },
                new AnimationTrackHeader
                {
                    boneNameHash = hashes[1],
                    targetBoneIndex = 1,
                    flags = AnimationTrackFlags.TranslationConstant | AnimationTrackFlags.RotationSampled,
                    translationOffset = bogusOffset,
                    rotationOffset = 0u,
                },
            },
            ConstantData = constStream.ToArray(),
            FrameData = frameStream.ToArray(),
        };

        using var clipStream = new MemoryStream();
        MeshBaker.WriteAnimationClipContent(clipStream, parsedClip, Guid.NewGuid());

        var clipResult = AnimationClip.LoadFromBytes(clipStream.ToArray(), AllocationHandle.Persistent);
        Assert.IsTrue(clipResult.IsSuccess, clipResult.Message);
        using var clip = clipResult.Value;

        Span<float3> outT = stackalloc float3[2];
        Span<quaternion> outR = stackalloc quaternion[2];
        Span<float3> outS = stackalloc float3[2];
        clip.SamplePose(in skel, time: 0.5f, outT, outR, outS);

        // Pelvis translation applied; UpperArm translation preserved from skeleton bind pose
        Assert.IsLessThan(1e-5f, math.length(outT[0] - new float3(0.0f, 2.0f, 0.0f)));
        Assert.IsLessThan(1e-5f, math.length(outT[1] - refT[1]));

        var expectedHalfRot = quaternion.AxisAngle(new float3(0, 0, 1), math.radians(45.0f));
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(outR[1].value, expectedHalfRot.value)));

        Span<float3x4> modelMats = stackalloc float3x4[2];
        Span<float3x4> skinMats = stackalloc float3x4[2];
        AnimationClip.EvaluateSkinMatrices(in skel, outT, outR, outS, modelMats, skinMats, out var bMin, out var bMax);

        // Pelvis moved from Y=1 to Y=2, so bind point (0, 1, 0) should skin to (0, 2, 0)
        var skinnedPelvisOrigin = AffineMatrix3x4.TransformPoint(in skinMats[0], new float3(0.0f, 1.0f, 0.0f));
        Assert.IsLessThan(1e-4f, math.length(skinnedPelvisOrigin - new float3(0.0f, 2.0f, 0.0f)));
        Assert.IsTrue(bMax.y > 2.0f && bMin.y < 2.0f, $"Unexpected dynamic bounds [{bMin}, {bMax}].");
    }

    [TestMethod]
    [DataRow(MeshFlags.Skinned, 8)]
    [DataRow(MeshFlags.Skinned | MeshFlags.Skin16BitBones, 12)]
    public void PagePacker_SkinnedMesh_InterleavesWeightsAndDisablesDeduplication(MeshFlags flags, int expectedSkinBytes)
    {
        var use16Bit = (flags & MeshFlags.Skin16BitBones) != 0;
        var expectedSkin = new SkinVertexWeights
        {
            bone0 = (ushort)(use16Bit ? 300 : 12),
            bone1 = (ushort)(use16Bit ? 450 : 34),
            bone2 = (ushort)(use16Bit ? 512 : 56),
            bone3 = 0,
            weight0 = 155,
            weight1 = 75,
            weight2 = 25,
            weight3 = 0,
        };

        var vertices = new UnsafeList<Vertex>(3, AllocationHandle.Persistent);
        var skinWeights = new UnsafeList<SkinVertexWeights>(3, AllocationHandle.Persistent);
        var indices = new UnsafeList<uint>(3, AllocationHandle.Persistent);
        var parts = new UnsafeArray<MaterialPartInfo>(1, AllocationHandle.Persistent);

        try
        {
            vertices.Add(new Vertex { position = new float3(0, 0, 0), normal = new float3(0, 0, 1), uv = new float2(0, 0), color = new Color128(1, 1, 1, 1) });
            vertices.Add(new Vertex { position = new float3(1, 0, 0), normal = new float3(0, 0, 1), uv = new float2(1, 0), color = new Color128(1, 1, 1, 1) });
            vertices.Add(new Vertex { position = new float3(0, 1, 0), normal = new float3(0, 0, 1), uv = new float2(0, 1), color = new Color128(1, 1, 1, 1) });

            skinWeights.Add(expectedSkin);
            skinWeights.Add(expectedSkin);
            skinWeights.Add(expectedSkin);

            indices.Add(0);
            indices.Add(1);
            indices.Add(2);

            parts[0] = new MaterialPartInfo { materialIndex = 0, vertexStart = 0, vertexCount = 3, indexStart = 0, indexCount = 3 };

            var settings = new MeshBakeSettings();
            using var meshletDataPtr = MeshProcessor.BuildMeshlets(vertices.AsReadOnly(), indices.AsReadOnly(), parts.AsReadOnly(), settings, AllocationHandle.Persistent, skinWeights.AsReadOnly(), flags);
            var pData = meshletDataPtr.Get();
            MeshProcessor.BuildClusterLodHierarchy(pData, AllocationHandle.Persistent);

            using var packed = PagePacker.PackPages(pData, new AABB(new float3(0, 0, 0), new float3(1, 1, 0.1f)), 21, AllocationHandle.Persistent);
            Assert.IsGreaterThan(0, packed.pageDirectory.Count);
            Assert.AreEqual(PageFlags.None, packed.pageDirectory[0].flags);

            var pageBytes = packed.pageBuffers[0];
            fixed (byte* pPage = pageBytes)
            {
                var pHeader = (PageHeader*)pPage;
                Assert.AreEqual(PageHeader.MAGIC, pHeader->magic);

                var ml = *(Meshlet*)(pPage + pHeader->meshletOffset);
                var attrBase = ((ml.packedFormat >> 16) & 0x7FFFu) << 2;
                var hasColor = (ml.packedFormat & (1u << 15)) != 0u;
                var baseAttrBytes = hasColor ? 12 : 8;
                var attrStride = baseAttrBytes + expectedSkinBytes;

                var pSkin = (uint*)(pPage + attrBase + 1 * attrStride + baseAttrBytes);
                if (use16Bit)
                {
                    Assert.AreEqual(expectedSkin.bone0, (ushort)(pSkin[0] & 0xFFFFu));
                    Assert.AreEqual(expectedSkin.bone1, (ushort)(pSkin[0] >> 16));
                    Assert.AreEqual(expectedSkin.bone2, (ushort)(pSkin[1] & 0xFFFFu));
                    Assert.AreEqual(expectedSkin.PackWeights(), pSkin[2]);
                }
                else
                {
                    Assert.AreEqual(expectedSkin.PackBoneIndices8(), pSkin[0]);
                    Assert.AreEqual(expectedSkin.PackWeights(), pSkin[1]);
                }
            }
        }
        finally
        {
            vertices.Dispose();
            skinWeights.Dispose();
            indices.Dispose();
            parts.Dispose();
        }
    }

    [TestMethod]
    public void SkinnedMeshletBones_Packing_HandlesSingleMultiAndOverflow()
    {
        Assert.AreEqual(16, sizeof(SkinnedMeshletBones));

        var rigid = SkinnedMeshletBones.FromSpan(new ushort[] { 47 });
        Assert.IsTrue(rigid.IsRigidSingleBone);
        Assert.IsFalse(rigid.IsOverflow);
        Assert.AreEqual((ushort)47, rigid.bone0);
        Assert.AreEqual(SkinnedMeshletBones.INVALID_BONE, rigid.bone1);

        var multi = SkinnedMeshletBones.FromSpan(new ushort[] { 2, 5, 9 });
        Assert.IsFalse(multi.IsRigidSingleBone);
        Assert.IsFalse(multi.IsOverflow);
        Assert.AreEqual((ushort)2, multi.bone0);
        Assert.AreEqual((ushort)5, multi.bone1);
        Assert.AreEqual((ushort)9, multi.bone2);
        Assert.AreEqual(SkinnedMeshletBones.INVALID_BONE, multi.bone3);

        var overflow = SkinnedMeshletBones.FromSpan(new ushort[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 });
        Assert.IsTrue(overflow.IsOverflow);
        Assert.IsFalse(overflow.IsRigidSingleBone);
    }

    [TestMethod]
    public void BuildSkinnedBoneInfluences_IsAnimationFreeConservativeAndPacksIntoPage()
    {
        var vertices = new UnsafeList<Vertex>(4, AllocationHandle.Persistent);
        var skinWeights = new UnsafeList<SkinVertexWeights>(4, AllocationHandle.Persistent);
        var indices = new UnsafeList<uint>(6, AllocationHandle.Persistent);
        var parts = new UnsafeArray<MaterialPartInfo>(1, AllocationHandle.Persistent);

        try
        {
            vertices.Add(new Vertex { position = new float3(-0.2f, 0.8f, 0.0f), normal = new float3(0, 0, -1), uv = new float2(0, 0), color = new Color128(1, 1, 1, 1) });
            vertices.Add(new Vertex { position = new float3(-0.2f, 1.3f, 0.0f), normal = new float3(0, 0, -1), uv = new float2(0, 1), color = new Color128(1, 1, 1, 1) });
            vertices.Add(new Vertex { position = new float3(0.2f, 1.3f, 0.0f), normal = new float3(0, 0, -1), uv = new float2(1, 1), color = new Color128(1, 1, 1, 1) });
            vertices.Add(new Vertex { position = new float3(0.2f, 0.8f, 0.0f), normal = new float3(0, 0, -1), uv = new float2(1, 0), color = new Color128(1, 1, 1, 1) });

            skinWeights.Add(new SkinVertexWeights { bone0 = 0, bone1 = 1, weight0 = 200, weight1 = 55 });
            skinWeights.Add(new SkinVertexWeights { bone0 = 1, bone1 = 0, weight0 = 200, weight1 = 55 });
            skinWeights.Add(new SkinVertexWeights { bone0 = 1, bone1 = 0, weight0 = 200, weight1 = 55 });
            skinWeights.Add(new SkinVertexWeights { bone0 = 0, bone1 = 1, weight0 = 200, weight1 = 55 });

            indices.Add(0); indices.Add(1); indices.Add(2);
            indices.Add(0); indices.Add(2); indices.Add(3);
            parts[0] = new MaterialPartInfo { materialIndex = 0, vertexStart = 0, vertexCount = 4, indexStart = 0, indexCount = 6 };

            var settings = new MeshBakeSettings();
            using var meshletDataPtr = MeshProcessor.BuildMeshlets(vertices.AsReadOnly(), indices.AsReadOnly(), parts.AsReadOnly(), settings, AllocationHandle.Persistent, skinWeights.AsReadOnly(), MeshFlags.Skinned);
            var pData = meshletDataPtr.Get();
            MeshProcessor.BuildClusterLodHierarchy(pData, AllocationHandle.Persistent);
            MeshProcessor.BuildSkinnedBoneInfluences(pData, boneCount: 2, AllocationHandle.Persistent);

            Assert.AreNotEqual(MeshFlags.None, pData->meshFlags & MeshFlags.HasSkinnedBoneInfluences);
            Assert.IsTrue(pData->meshletSkinnedBones.IsCreated);
            Assert.AreEqual(pData->meshlets.Count, pData->meshletSkinnedBones.Count);
            Assert.IsTrue(pData->hierarchyNodeBones.IsCreated);
            Assert.AreEqual(pData->hierarchyNodes.Count, pData->hierarchyNodeBones.Count);

            var sb = pData->meshletSkinnedBones[0];
            Assert.IsFalse(sb.IsOverflow);
            Assert.IsFalse(sb.IsRigidSingleBone);
            Assert.AreEqual((ushort)0, sb.bone0);
            Assert.AreEqual((ushort)1, sb.bone1);
            Assert.AreEqual(SkinnedMeshletBones.INVALID_BONE, sb.bone2);

            var rootBones = pData->hierarchyNodeBones[0];
            Assert.AreEqual((ushort)0, rootBones.bone0);
            Assert.AreEqual((ushort)1, rootBones.bone1);

            // Verify 100% mathematical conservativeness of Bone-Union AABB across arbitrary/extreme poses (including detached ragdoll & non-uniform scale).
            var bindBox = pData->meshlets[0].boundingBox;
            var boxCenter = (bindBox.Min + bindBox.Max) * 0.5f;
            var boxExtent = (bindBox.Max - bindBox.Min) * 0.5f;
            var rng = new Random(1337);
            Span<float3x4> sm = stackalloc float3x4[2];
            for (var trial = 0; trial < 50; trial++)
            {
                for (var b = 0; b < 2; b++)
                {
                    var trans = new float3((float)(rng.NextDouble() * 10 - 5), (float)(rng.NextDouble() * 10 - 5), (float)(rng.NextDouble() * 10 - 5));
                    var rot = quaternion.EulerXYZ((float)(rng.NextDouble() * 6.28), (float)(rng.NextDouble() * 6.28), (float)(rng.NextDouble() * 6.28));
                    var scl = new float3((float)(0.2 + rng.NextDouble() * 2.5), (float)(0.2 + rng.NextDouble() * 2.5), (float)(0.2 + rng.NextDouble() * 2.5));
                    sm[b] = AffineMatrix3x4.FromTRS(trans, rot, scl);
                }

                var uMin = new float3(float.MaxValue);
                var uMax = new float3(float.MinValue);
                for (var b = 0; b < 2; b++)
                {
                    var bm = sm[b];
                    var c = AffineMatrix3x4.TransformPoint(in bm, boxCenter);
                    var d = math.abs(bm.c0) * boxExtent.x + math.abs(bm.c1) * boxExtent.y + math.abs(bm.c2) * boxExtent.z;
                    uMin = math.min(uMin, c - d);
                    uMax = math.max(uMax, c + d);
                }

                for (var v = 0; v < 4; v++)
                {
                    var vp = vertices[v].position;
                    var w = skinWeights[v];
                    var sp = AffineMatrix3x4.TransformPoint(in sm[w.bone0], vp) * (w.weight0 / 255.0f)
                           + AffineMatrix3x4.TransformPoint(in sm[w.bone1], vp) * (w.weight1 / 255.0f);
                    Assert.IsTrue(sp.x >= uMin.x - 1e-4f && sp.x <= uMax.x + 1e-4f, $"Trial {trial} v={v}: X out of Bone-Union AABB");
                    Assert.IsTrue(sp.y >= uMin.y - 1e-4f && sp.y <= uMax.y + 1e-4f, $"Trial {trial} v={v}: Y out of Bone-Union AABB");
                    Assert.IsTrue(sp.z >= uMin.z - 1e-4f && sp.z <= uMax.z + 1e-4f, $"Trial {trial} v={v}: Z out of Bone-Union AABB");
                }
            }

            // Verify PagePacker writes SkinnedMeshletBones into the page (raw PAGE or deduplicated DPAG).
            using var packed = PagePacker.PackPages(pData, new AABB(new float3(-1, 0, -1), new float3(1, 2, 1)), 21, AllocationHandle.Persistent);
            var rawPageBytes = packed.pageBuffers[0];
            var memPage = rawPageBytes;
            if ((packed.pageDirectory[0].flags & PageFlags.Deduplicated) != 0)
            {
                memPage = new byte[packed.pageDirectory[0].memoryPageSize];
                Assert.IsTrue(DiskPageCodec.TryDecodeToMemoryPage(rawPageBytes, default, memPage, out var written));
                Assert.AreEqual((int)packed.pageDirectory[0].memoryPageSize, written);
            }
            fixed (byte* pPage = memPage)
            {
                var pHeader = (PageHeader*)pPage;
                Assert.IsGreaterThan(pHeader->triangleOffset, pHeader->skinnedBonesOffset);
                var packedSb = *(SkinnedMeshletBones*)(pPage + pHeader->skinnedBonesOffset);
                Assert.AreEqual(sb.bone0, packedSb.bone0);
                Assert.AreEqual(sb.bone1, packedSb.bone1);
                Assert.AreEqual(sb.bone2, packedSb.bone2);
            }
        }
        finally
        {
            vertices.Dispose();
            skinWeights.Dispose();
            indices.Dispose();
            parts.Dispose();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SkinnedDiskPageCodec_DeduplicatesAndRoundTripsSkinWeightsAndBones(bool use16BitBones)
    {
        // Build a 16x16 skinned grid (multiple meshlets sharing boundary vertices) so DPAG deduplication activates.
        const int GRID = 16;
        var vertCount = (GRID + 1) * (GRID + 1);
        var triCount = GRID * GRID * 2;
        var vertices = new UnsafeList<Vertex>(vertCount, AllocationHandle.Persistent);
        var skinWeights = new UnsafeList<SkinVertexWeights>(vertCount, AllocationHandle.Persistent);
        var indices = new UnsafeList<uint>(triCount * 3, AllocationHandle.Persistent);
        var parts = new UnsafeArray<MaterialPartInfo>(1, AllocationHandle.Persistent);

        try
        {
            for (var y = 0; y <= GRID; y++)
            {
                for (var x = 0; x <= GRID; x++)
                {
                    vertices.Add(new Vertex
                    {
                        position = new float3(x * 0.1f, y * 0.1f, 0.0f),
                        normal = new float3(0, 0, 1),
                        uv = new float2((float)x / GRID, (float)y / GRID),
                        color = new Color128(1, 1, 1, 1),
                    });

                    var b0 = (ushort)(use16BitBones ? (300 + (y % 4)) : (y % 4));
                    var b1 = (ushort)(b0 + 1);
                    skinWeights.Add(new SkinVertexWeights { bone0 = b0, bone1 = b1, weight0 = 190, weight1 = 65 });
                }
            }

            for (var y = 0; y < GRID; y++)
            {
                for (var x = 0; x < GRID; x++)
                {
                    var v0 = (uint)(y * (GRID + 1) + x);
                    var v1 = v0 + 1u;
                    var v2 = v0 + (uint)(GRID + 1);
                    var v3 = v2 + 1u;
                    indices.Add(v0); indices.Add(v1); indices.Add(v2);
                    indices.Add(v1); indices.Add(v3); indices.Add(v2);
                }
            }

            parts[0] = new MaterialPartInfo { materialIndex = 0, vertexStart = 0, vertexCount = vertCount, indexStart = 0, indexCount = triCount * 3 };
            var flags = MeshFlags.Skinned | (use16BitBones ? MeshFlags.Skin16BitBones : MeshFlags.None);
            var settings = new MeshBakeSettings();

            using var meshletDataPtr = MeshProcessor.BuildMeshlets(vertices.AsReadOnly(), indices.AsReadOnly(), parts.AsReadOnly(), settings, AllocationHandle.Persistent, skinWeights.AsReadOnly(), flags);
            var pData = meshletDataPtr.Get();
            MeshProcessor.BuildClusterLodHierarchy(pData, AllocationHandle.Persistent);
            MeshProcessor.BuildSkinnedBoneInfluences(pData, boneCount: use16BitBones ? 400 : 8, AllocationHandle.Persistent);

            using var packed = PagePacker.PackPages(pData, new AABB(float3.zero, new float3(2, 2, 1)), 21, AllocationHandle.Persistent);
            var foundDeduped = false;
            var decodedPages = new byte[packed.pageBuffers.Length][];
            Span<uint> parentIdx = stackalloc uint[DiskPageCodec.MAX_PARENT_PAGES];

            for (var p = 0; p < packed.pageBuffers.Length; p++)
            {
                var dir = packed.pageDirectory[p];
                var diskBytes = packed.pageBuffers[p];
                if ((dir.flags & PageFlags.Deduplicated) != 0)
                {
                    foundDeduped = true;
                    Assert.IsTrue(DiskPageCodec.TryReadParentPageIndices(diskBytes, parentIdx, out var pCount));

                    var handles = new System.Runtime.InteropServices.GCHandle[pCount];
                    var parentPtrs = new nint[pCount];
                    try
                    {
                        for (var k = 0; k < pCount; k++)
                        {
                            handles[k] = System.Runtime.InteropServices.GCHandle.Alloc(decodedPages[parentIdx[k]], System.Runtime.InteropServices.GCHandleType.Pinned);
                            parentPtrs[k] = handles[k].AddrOfPinnedObject();
                        }

                        var mem = new byte[dir.memoryPageSize];
                        Assert.IsTrue(DiskPageCodec.TryDecodeToMemoryPage(diskBytes, parentPtrs, mem, out var written));
                        Assert.AreEqual((int)dir.memoryPageSize, written);
                        decodedPages[p] = mem;
                    }
                    finally
                    {
                        for (var k = 0; k < handles.Length; k++)
                        {
                            if (handles[k].IsAllocated) handles[k].Free();
                        }
                    }
                }
                else
                {
                    decodedPages[p] = diskBytes;
                }

                fixed (byte* pMem = decodedPages[p])
                {
                    var hdr = (PageHeader*)pMem;
                    Assert.AreEqual(PageHeader.MAGIC, hdr->magic);
                    Assert.AreNotEqual(0u, hdr->skinnedBonesOffset, "Decoded skinned memory page must preserve PageHeader.skinnedBonesOffset.");

                    var pMeshlets = (Meshlet*)(pMem + hdr->meshletOffset);
                    var pBones = (SkinnedMeshletBones*)(pMem + hdr->skinnedBonesOffset);
                    var skinBytes = use16BitBones ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES;
                    for (var m = 0; m < hdr->meshletCount; m++)
                    {
                        Assert.AreNotEqual(SkinnedMeshletBones.INVALID_BONE, pBones[m].bone0);
                        ref readonly var ml = ref pMeshlets[m];
                        var hasColor = (ml.packedFormat & (1u << 15)) != 0u;
                        var baseAttr = hasColor ? 12 : 8;
                        var stride = baseAttr + skinBytes;
                        var attrBase = ((ml.packedFormat >> 16) & 0x7FFFu) << 2;
                        for (var v = 0; v < ml.vertexCount; v++)
                        {
                            var pSkin = (uint*)(pMem + attrBase + v * stride + baseAttr);
                            var weightsPacked = use16BitBones ? pSkin[2] : pSkin[1];
                            Assert.AreEqual(190u, weightsPacked & 0xFFu);
                            Assert.AreEqual(65u, (weightsPacked >> 8) & 0xFFu);
                        }
                    }
                }
            }

            Assert.IsTrue(foundDeduped, "Multi-meshlet skinned grid should activate DPAG deduplication.");
        }
        finally
        {
            vertices.Dispose();
            skinWeights.Dispose();
            indices.Dispose();
            parts.Dispose();
        }
    }
}
