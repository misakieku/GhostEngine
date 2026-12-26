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
    public void SkinnedMeshletBounds_Packing_RoundTripsBoneAndFlags()
    {
        Assert.AreEqual(20, sizeof(SkinnedMeshletBounds));

        var sb = new SkinnedMeshletBounds
        {
            pbsCenter = new float3(1.25f, -0.5f, 2.0f),
            pbsExtendedRadius = 0.85f,
            packedBoneAndFlags = SkinnedMeshletBounds.PackBoneAndFlags(47, SkinnedMeshletCullClass.Vfc, isRigidSingleBone: true),
        };

        Assert.AreEqual((ushort)47, sb.PrincipalBoneIndex);
        Assert.AreEqual(SkinnedMeshletCullClass.Vfc, sb.CullClass);
        Assert.IsTrue(sb.IsRigidSingleBone);
    }

    [TestMethod]
    public void RodriguesRotationBounds_ConservativelyEnclosesFullArcAcrossAllAxes()
    {
        var cases = new (float3 v, float3 axis, float theta)[]
        {
            (new float3(1.0f, 0.0f, 0.0f), new float3(0.0f, 0.0f, 1.0f), MathF.PI),
            (new float3(0.7f, -1.2f, 0.5f), math.normalize(new float3(1.0f, 2.0f, -1.0f)), math.radians(145.0f)),
            (new float3(-0.3f, 0.9f, 1.4f), math.normalize(new float3(-0.5f, 0.2f, 0.8f)), math.radians(-120.0f)),
        };

        foreach (var (v, axis, theta) in cases)
        {
            MeshProcessor.ComputeRodriguesRotationBoundsForTesting(v, axis, theta, out var bMin, out var bMax);

            var sampledMin = new float3(float.MaxValue);
            var sampledMax = new float3(float.MinValue);
            const int SAMPLES = 1000;
            for (var s = 0; s <= SAMPLES; s++)
            {
                var a = theta * ((float)s / SAMPLES);
                var q = quaternion.AxisAngle(axis, a);
                var p = math.mul(new float3x3(q), v);
                sampledMin = math.min(sampledMin, p);
                sampledMax = math.max(sampledMax, p);

                Assert.IsTrue(p.x >= bMin.x - 1e-5f && p.x <= bMax.x + 1e-5f, $"X={p.x} outside [{bMin.x}, {bMax.x}]");
                Assert.IsTrue(p.y >= bMin.y - 1e-5f && p.y <= bMax.y + 1e-5f, $"Y={p.y} outside [{bMin.y}, {bMax.y}]");
                Assert.IsTrue(p.z >= bMin.z - 1e-5f && p.z <= bMax.z + 1e-5f, $"Z={p.z} outside [{bMin.z}, {bMax.z}]");
            }

            // Bounds should also be tight (matching true extrema within 1e-4)
            Assert.IsLessThan(1e-3f, math.length(bMin - sampledMin), $"Min not tight: {bMin} vs {sampledMin}");
            Assert.IsLessThan(1e-3f, math.length(bMax - sampledMax), $"Max not tight: {bMax} vs {sampledMax}");
        }
    }

    [TestMethod]
    public void BuildSkinnedMeshletBounds_MultiBoneAndRigid_AreConservativeAndPackIntoPage()
    {
        var boneNodes = new Ghost.Ufbx.ufbx_node*[2];
        var parents = new short[] { -1, 0 };
        var names = new[] { "Root", "Child" };
        var hashes = new[] { AnimationNameHash.Hash("Root"), AnimationNameHash.Hash("Child") };
        var refT = new[] { float3.zero, new float3(0.0f, 1.0f, 0.0f) };
        var refR = new[] { quaternion.identity, quaternion.identity };
        var refS = new[] { float3.one, float3.one };

        var m0Bind = AffineMatrix3x4.FromTRS(refT[0], refR[0], refS[0]);
        var m1Bind = AffineMatrix3x4.Multiply(in m0Bind, AffineMatrix3x4.FromTRS(refT[1], refR[1], refS[1]));
        var inv0 = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m0Bind)));
        var inv1 = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m1Bind)));
        var invBinds = new[] { inv0, inv1 };
        var retargetModes = new[] { TranslationRetargetMode.Animation, TranslationRetargetMode.Skeleton };
        var localBounds = new[]
        {
            new BoneLocalBounds { min = new float3(-1.0f), max = new float3(1.0f), hasVertices = 1u },
            new BoneLocalBounds { min = new float3(-1.0f), max = new float3(1.0f), hasVertices = 1u },
        };

        var parsedSkel = new ParsedSkeleton(
            boneNodes, parents, names, hashes, refT, refR, refS, invBinds, retargetModes, localBounds,
            Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), pelvisBoneIndex: 0, pelvisRestHeight: 1.0f);

        // Clip: Root rotates 0 -> 40 deg around Y, Child bends 0 -> 60 deg around Z over 3 frames.
        using var frameStream = new MemoryStream();
        var rootQuats = new[]
        {
            PackedQuaternion48.Pack(quaternion.identity),
            PackedQuaternion48.Pack(quaternion.AxisAngle(new float3(0, 1, 0), math.radians(20.0f))),
            PackedQuaternion48.Pack(quaternion.AxisAngle(new float3(0, 1, 0), math.radians(40.0f))),
        };
        var childQuats = new[]
        {
            PackedQuaternion48.Pack(quaternion.identity),
            PackedQuaternion48.Pack(quaternion.AxisAngle(new float3(0, 0, 1), math.radians(30.0f))),
            PackedQuaternion48.Pack(quaternion.AxisAngle(new float3(0, 0, 1), math.radians(60.0f))),
        };
        var rootOffset = 0u;
        frameStream.Write(MemoryMarshal.AsBytes(rootQuats.AsSpan()));
        var childOffset = (uint)frameStream.Position;
        frameStream.Write(MemoryMarshal.AsBytes(childQuats.AsSpan()));

        var parsedClip = new ParsedAnimationClip
        {
            Name = "Bend",
            Duration = 1.0f,
            SampleRate = 2.0f,
            FrameCount = 3,
            Flags = AnimationClipFlags.Looping,
            RootBoneIndex = 0,
            PelvisRestHeight = 1.0f,
            TrackHeaders = new[]
            {
                new AnimationTrackHeader { boneNameHash = hashes[0], targetBoneIndex = 0, flags = AnimationTrackFlags.RotationSampled, rotationOffset = rootOffset },
                new AnimationTrackHeader { boneNameHash = hashes[1], targetBoneIndex = 1, flags = AnimationTrackFlags.RotationSampled, rotationOffset = childOffset },
            },
            ConstantData = Array.Empty<byte>(),
            FrameData = frameStream.ToArray(),
        };

        using var skelStream = new MemoryStream();
        MeshBaker.WriteSkeletonContent(skelStream, parsedSkel);
        using var skel = Skeleton.LoadFromBytes(skelStream.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();

        using var clipStream = new MemoryStream();
        MeshBaker.WriteAnimationClipContent(clipStream, parsedClip, Guid.NewGuid());
        using var clip = AnimationClip.LoadFromBytes(clipStream.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();

        // Build a skinned quad spanning the joint (blended between bone 0 and bone 1).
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
            MeshProcessor.BuildSkinnedMeshletBounds(pData, parsedSkel, new[] { parsedClip }, settings, AllocationHandle.Persistent);

            Assert.AreNotEqual(MeshFlags.None, pData->meshFlags & MeshFlags.HasSkinnedBounds);
            Assert.IsTrue(pData->meshletSkinnedBounds.IsCreated);
            Assert.AreEqual(pData->meshlets.Count, pData->meshletSkinnedBounds.Count);

            var sb = pData->meshletSkinnedBounds[0];
            Assert.AreNotEqual(SkinnedMeshletCullClass.None, sb.CullClass);
            Assert.IsFalse(sb.IsRigidSingleBone);

            // Verify 100% conservatism across 50 sub-frame animation samples (including mid-interval Nlerp).
            Span<float3> lt = stackalloc float3[2];
            Span<quaternion> lr = stackalloc quaternion[2];
            Span<float3> ls = stackalloc float3[2];
            Span<float3x4> mm = stackalloc float3x4[2];
            Span<float3x4> sm = stackalloc float3x4[2];

            for (var s = 0; s <= 50; s++)
            {
                var t = clip.duration * ((float)s / 50.0f);
                clip.SamplePose(in skel, t, lt, lr, ls);
                AnimationClip.EvaluateSkinMatrices(in skel, lt, lr, ls, mm, sm, out _, out _);

                var pMat = sm[sb.PrincipalBoneIndex];
                var sphereCenter = AffineMatrix3x4.TransformPoint(in pMat, sb.pbsCenter);

                for (var v = 0; v < 4; v++)
                {
                    var vp = vertices[v].position;
                    var w = skinWeights[v];
                    var sp = AffineMatrix3x4.TransformPoint(in sm[w.bone0], vp) * (w.weight0 / 255.0f)
                           + AffineMatrix3x4.TransformPoint(in sm[w.bone1], vp) * (w.weight1 / 255.0f);
                    var dist = math.length(sp - sphereCenter);
                    Assert.IsLessThanOrEqualTo(sb.pbsExtendedRadius + 1e-4f, dist, $"Sample t={t:F2} v={v}: dist {dist} exceeded pbsExtendedRadius {sb.pbsExtendedRadius}.");
                }
            }

            // Verify PagePacker writes SkinnedMeshletBounds into the page and sets PageHeader.reserved.
            using var packed = PagePacker.PackPages(pData, new AABB(new float3(-1, 0, -1), new float3(1, 2, 1)), 21, AllocationHandle.Persistent);
            var pageBytes = packed.pageBuffers[0];
            fixed (byte* pPage = pageBytes)
            {
                var pHeader = (PageHeader*)pPage;
                Assert.IsGreaterThan(pHeader->triangleOffset, pHeader->reserved);
                var packedSb = *(SkinnedMeshletBounds*)(pPage + pHeader->reserved);
                Assert.AreEqual(sb.pbsCenter, packedSb.pbsCenter);
                Assert.AreEqual(sb.pbsExtendedRadius, packedSb.pbsExtendedRadius);
                Assert.AreEqual(sb.packedBoneAndFlags, packedSb.packedBoneAndFlags);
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
}
