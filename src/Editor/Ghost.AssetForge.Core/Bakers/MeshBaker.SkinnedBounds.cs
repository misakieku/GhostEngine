using Ghost.Core.Animation;
using Ghost.Core.Graphics;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

internal static unsafe partial class MeshProcessor
{
    private const float PBS_RADIUS_RATIO_THRESHOLD = 3.0f;
    private const float PBS_SMALL_RADIUS_FLOOR = 0.05f;

    private struct AabbBox
    {
        public float3 min;
        public float3 max;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static AabbBox FromPoint(float3 p) => new() { min = p, max = p };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static AabbBox Empty() => new() { min = new float3(float.MaxValue), max = new float3(float.MinValue) };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Encapsulate(float3 p)
        {
            min = math.min(min, p);
            max = math.max(max, p);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Encapsulate(in AabbBox other)
        {
            min = math.min(min, other.min);
            max = math.max(max, other.max);
        }

        public readonly bool IsPoint =>
            MathF.Abs(max.x - min.x) <= 1e-6f &&
            MathF.Abs(max.y - min.y) <= 1e-6f &&
            MathF.Abs(max.z - min.z) <= 1e-6f;
    }

    private sealed class DecodedClipFrames
    {
        public int FrameCount;
        public float3[] Translations = Array.Empty<float3>(); // [bone * FrameCount + frame]
        public quaternion[] Rotations = Array.Empty<quaternion>();
        public float3[] Scales = Array.Empty<float3>();
    }

    private struct BonePath
    {
        public int[] UpBones;   // child -> parent (excluding LCA)
        public int[] DownBones; // parent -> child (from child of LCA down to principalBone)
    }

    /// <summary>
    /// Computes conservative per-meshlet Principal Bone Space (PBS) bounding spheres
    /// following Unterguggenberger et al. (Pacific Graphics 2021) for frustum and HZB culling.
    /// </summary>
    public static void BuildSkinnedMeshletBounds(MeshletMeshData* meshletData, ParsedSkeleton skeleton, IReadOnlyList<ParsedAnimationClip> clips, MeshBakeSettings settings, AllocationHandle handle)
    {
        var meshletCount = meshletData->meshlets.Count;
        if (meshletCount <= 0 || !meshletData->meshletSkinWeights.IsCreated || skeleton.BoneCount <= 0)
        {
            return;
        }

        var boneCount = skeleton.BoneCount;
        var bindToWorld = new float3x4[boneCount];
        for (var b = 0; b < boneCount; b++)
        {
            bindToWorld[b] = InvertOrIdentity(in skeleton.InverseBindMatrices[b]);
        }

        // Decode non-empty clips matching runtime AnimationClip.SamplePose semantics.
        var decodedClips = new List<DecodedClipFrames>();
        if (clips != null)
        {
            for (var c = 0; c < clips.Count; c++)
            {
                var decoded = DecodeClipFrames(clips[c], skeleton);
                if (decoded != null)
                {
                    decodedClips.Add(decoded);
                }
            }
        }

        var results = new SkinnedMeshletBounds[meshletCount];
        var pMeshlets = (Meshlet*)meshletData->meshlets.GetUnsafePtr();
        var pVertices = (PackedVertex*)meshletData->meshletVertices.GetUnsafePtr();
        var pSkinWeights = (SkinVertexWeights*)meshletData->meshletSkinWeights.GetUnsafePtr();
        var tighten = settings.TightenSkinnedBounds;

        Parallel.For(0, meshletCount, m =>
        {
            results[m] = ComputeSingleMeshletSkinnedBounds(
                in pMeshlets[m],
                pVertices,
                pSkinWeights,
                skeleton,
                bindToWorld,
                decodedClips,
                tighten);
        });

        if (meshletData->meshletSkinnedBounds.IsCreated)
        {
            meshletData->meshletSkinnedBounds.Dispose();
        }

        meshletData->meshletSkinnedBounds = new UnsafeList<SkinnedMeshletBounds>(meshletCount, handle);
        meshletData->meshletSkinnedBounds.AddRange(results.AsSpan());
        meshletData->meshFlags |= MeshFlags.HasSkinnedBounds;
    }

    private static DecodedClipFrames? DecodeClipFrames(ParsedAnimationClip clip, ParsedSkeleton skeleton)
    {
        if (clip.FrameCount <= 0 || clip.TrackHeaders.Length == 0)
        {
            return null;
        }

        var boneCount = skeleton.BoneCount;
        var frameCount = clip.FrameCount;
        var translations = new float3[boneCount * frameCount];
        var rotations = new quaternion[boneCount * frameCount];
        var scales = new float3[boneCount * frameCount];

        // Fill reference pose defaults for every bone and frame.
        for (var b = 0; b < boneCount; b++)
        {
            var row = b * frameCount;
            var rt = skeleton.RefTranslations[b];
            var rr = skeleton.RefRotations[b];
            var rs = skeleton.RefScales[b];
            for (var f = 0; f < frameCount; f++)
            {
                translations[row + f] = rt;
                rotations[row + f] = rr;
                scales[row + f] = rs;
            }
        }

        var constSpan = clip.ConstantData.AsSpan();
        var frameSpan = clip.FrameData.AsSpan();
        var pelvisScale = clip.PelvisRestHeight > 1e-4f ? (skeleton.PelvisRestHeight / clip.PelvisRestHeight) : 1.0f;

        for (var t = 0; t < clip.TrackHeaders.Length; t++)
        {
            ref readonly var tr = ref clip.TrackHeaders[t];
            var boneIdx = tr.targetBoneIndex;
            if ((uint)boneIdx >= (uint)boneCount || skeleton.NameHashes[boneIdx] != tr.boneNameHash)
            {
                boneIdx = -1;
                for (var b = 0; b < boneCount; b++)
                {
                    if (skeleton.NameHashes[b] == tr.boneNameHash)
                    {
                        boneIdx = b;
                        break;
                    }
                }
                if (boneIdx < 0)
                {
                    continue;
                }
            }

            var row = boneIdx * frameCount;
            var retargetMode = skeleton.RetargetModes[boneIdx];

            if (retargetMode != TranslationRetargetMode.Skeleton)
            {
                if ((tr.flags & AnimationTrackFlags.TranslationConstant) != 0 && (int)tr.translationOffset + 12 <= constSpan.Length)
                {
                    var val = MemoryMarshal.Read<float3>(constSpan.Slice((int)tr.translationOffset, 12));
                    if (retargetMode == TranslationRetargetMode.AnimationScaled)
                    {
                        val *= pelvisScale;
                    }
                    for (var f = 0; f < frameCount; f++)
                    {
                        translations[row + f] = val;
                    }
                }
                else if ((tr.flags & AnimationTrackFlags.TranslationSampled) != 0 && (int)tr.translationOffset + frameCount * 12 <= frameSpan.Length)
                {
                    for (var f = 0; f < frameCount; f++)
                    {
                        var val = MemoryMarshal.Read<float3>(frameSpan.Slice((int)tr.translationOffset + f * 12, 12));
                        if (retargetMode == TranslationRetargetMode.AnimationScaled)
                        {
                            val *= pelvisScale;
                        }
                        translations[row + f] = val;
                    }
                }
            }

            if ((tr.flags & AnimationTrackFlags.RotationConstant) != 0 && (int)tr.rotationOffset + 6 <= constSpan.Length)
            {
                var q = MemoryMarshal.Read<PackedQuaternion48>(constSpan.Slice((int)tr.rotationOffset, 6)).Unpack();
                for (var f = 0; f < frameCount; f++)
                {
                    rotations[row + f] = q;
                }
            }
            else if ((tr.flags & AnimationTrackFlags.RotationSampled) != 0 && (int)tr.rotationOffset + frameCount * 6 <= frameSpan.Length)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    rotations[row + f] = MemoryMarshal.Read<PackedQuaternion48>(frameSpan.Slice((int)tr.rotationOffset + f * 6, 6)).Unpack();
                }
            }

            if ((tr.flags & AnimationTrackFlags.ScaleConstant) != 0 && (int)tr.scaleOffset + 12 <= constSpan.Length)
            {
                var s = MemoryMarshal.Read<float3>(constSpan.Slice((int)tr.scaleOffset, 12));
                for (var f = 0; f < frameCount; f++)
                {
                    scales[row + f] = s;
                }
            }
            else if ((tr.flags & AnimationTrackFlags.ScaleSampled) != 0 && (int)tr.scaleOffset + frameCount * 12 <= frameSpan.Length)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    scales[row + f] = MemoryMarshal.Read<float3>(frameSpan.Slice((int)tr.scaleOffset + f * 12, 12));
                }
            }
        }

        return new DecodedClipFrames
        {
            FrameCount = frameCount,
            Translations = translations,
            Rotations = rotations,
            Scales = scales,
        };
    }

    private static SkinnedMeshletBounds ComputeSingleMeshletSkinnedBounds(
        in Meshlet meshlet,
        PackedVertex* pVertices,
        SkinVertexWeights* pSkinWeights,
        ParsedSkeleton skeleton,
        float3x4[] bindToWorld,
        List<DecodedClipFrames> decodedClips,
        bool tighten)
    {
        var vCount = (int)meshlet.vertexCount;
        var vStart = (int)meshlet.vertexOffset;
        var boneCount = skeleton.BoneCount;

        if (vCount <= 0)
        {
            return new SkinnedMeshletBounds
            {
                pbsCenter = meshlet.boundingSphere.Center,
                pbsExtendedRadius = meshlet.boundingSphere.Radius,
                packedBoneAndFlags = SkinnedMeshletBounds.PackBoneAndFlags(0, SkinnedMeshletCullClass.None, false),
            };
        }

        // Select principal bone with maximum summed normalized vertex weight.
        var weightSums = boneCount <= 128 ? stackalloc float[boneCount] : new float[boneCount];
        weightSums.Clear();

        for (var v = 0; v < vCount; v++)
        {
            ref readonly var sw = ref pSkinWeights[vStart + v];
            if (sw.weight0 > 0 && sw.bone0 < boneCount) weightSums[sw.bone0] += sw.weight0;
            if (sw.weight1 > 0 && sw.bone1 < boneCount) weightSums[sw.bone1] += sw.weight1;
            if (sw.weight2 > 0 && sw.bone2 < boneCount) weightSums[sw.bone2] += sw.weight2;
            if (sw.weight3 > 0 && sw.bone3 < boneCount) weightSums[sw.bone3] += sw.weight3;
        }

        var principalBone = 0;
        var bestWeight = -1.0f;
        for (var b = 0; b < boneCount; b++)
        {
            if (weightSums[b] > bestWeight)
            {
                bestWeight = weightSums[b];
                principalBone = b;
            }
        }

        // Determine whether every vertex is rigidly bound 100% to principalBone.
        var isRigidSingleBone = true;
        for (var v = 0; v < vCount; v++)
        {
            ref readonly var sw = ref pSkinWeights[vStart + v];
            if (sw.bone0 != principalBone || sw.weight0 != 255 || sw.weight1 != 0 || sw.weight2 != 0 || sw.weight3 != 0)
            {
                isRigidSingleBone = false;
                break;
            }
        }

        Span<float3> bindVerts = stackalloc float3[vCount];
        for (var v = 0; v < vCount; v++)
        {
            bindVerts[v] = pVertices[vStart + v].position;
        }

        // Rigid single-bone meshlets never deform in PBS under any clip, blend, or IK.
        if (isRigidSingleBone)
        {
            var bindBox = AabbBox.Empty();
            for (var v = 0; v < vCount; v++)
            {
                bindBox.Encapsulate(bindVerts[v]);
            }

            var centerBind = (bindBox.min + bindBox.max) * 0.5f;
            var radiusBind = 0.0f;
            for (var v = 0; v < vCount; v++)
            {
                radiusBind = MathF.Max(radiusBind, math.length(bindVerts[v] - centerBind));
            }
            radiusBind += 1e-4f;

            return new SkinnedMeshletBounds
            {
                pbsCenter = centerBind,
                pbsExtendedRadius = radiusBind,
                packedBoneAndFlags = SkinnedMeshletBounds.PackBoneAndFlags((ushort)principalBone, SkinnedMeshletCullClass.Vfc, isRigidSingleBone: true),
            };
        }

        // Multi-bone meshlet with no linked clips: safe fallback to cullClass = None.
        if (decodedClips.Count == 0)
        {
            return new SkinnedMeshletBounds
            {
                pbsCenter = meshlet.boundingSphere.Center,
                pbsExtendedRadius = meshlet.boundingSphere.Radius,
                packedBoneAndFlags = SkinnedMeshletBounds.PackBoneAndFlags((ushort)principalBone, SkinnedMeshletCullClass.None, isRigidSingleBone: false),
            };
        }

        // Collect unique influencing bones for this meshlet and precompute skeleton graph paths to principalBone.
        var usedBonePaths = new Dictionary<int, BonePath>(8);
        for (var v = 0; v < vCount; v++)
        {
            ref readonly var sw = ref pSkinWeights[vStart + v];
            RegisterBonePath(sw.bone0, sw.weight0, principalBone, skeleton.ParentIndices, usedBonePaths);
            RegisterBonePath(sw.bone1, sw.weight1, principalBone, skeleton.ParentIndices, usedBonePaths);
            RegisterBonePath(sw.bone2, sw.weight2, principalBone, skeleton.ParentIndices, usedBonePaths);
            RegisterBonePath(sw.bone3, sw.weight3, principalBone, skeleton.ParentIndices, usedBonePaths);
        }

        ref readonly var bindP = ref bindToWorld[principalBone];

        // Evaluate keyframe intervals across all clips (union is conservative for clip blending).
        var pbsTotalBox = EvaluateClipsForMeshlet(vStart, vCount, principalBone, bindVerts, pSkinWeights, skeleton, decodedClips, usedBonePaths, subdivisions: 1);
        ComputeSphereFromPbsBox(in pbsTotalBox, in bindP, bindVerts, out var centerBindExt, out var radiusExt, out var radiusBindRef);

        // Optional shipping-build tightening: adaptively subdivide keyframe intervals when distortion exceeds sr.
        if (tighten && radiusExt > PBS_SMALL_RADIUS_FLOOR && (radiusExt / radiusBindRef) > PBS_RADIUS_RATIO_THRESHOLD)
        {
            pbsTotalBox = EvaluateClipsForMeshlet(vStart, vCount, principalBone, bindVerts, pSkinWeights, skeleton, decodedClips, usedBonePaths, subdivisions: 4);
            ComputeSphereFromPbsBox(in pbsTotalBox, in bindP, bindVerts, out centerBindExt, out radiusExt, out radiusBindRef);
        }

        var cullClass = (radiusExt > PBS_SMALL_RADIUS_FLOOR && (radiusExt / radiusBindRef) > PBS_RADIUS_RATIO_THRESHOLD)
            ? SkinnedMeshletCullClass.None
            : SkinnedMeshletCullClass.Vfc;

        return new SkinnedMeshletBounds
        {
            pbsCenter = centerBindExt,
            pbsExtendedRadius = radiusExt,
            packedBoneAndFlags = SkinnedMeshletBounds.PackBoneAndFlags((ushort)principalBone, cullClass, isRigidSingleBone: false),
        };
    }

    private static void ComputeSphereFromPbsBox(in AabbBox pbsBox, in float3x4 bindToWorldP, ReadOnlySpan<float3> bindVerts, out float3 outCenterBind, out float outRadiusExt, out float outRadiusBind)
    {
        Span<float3> corners = stackalloc float3[8];
        var bindBox = AabbBox.Empty();
        for (var c = 0; c < 8; c++)
        {
            var cornerPbs = new float3(
                (c & 1) != 0 ? pbsBox.max.x : pbsBox.min.x,
                (c & 2) != 0 ? pbsBox.max.y : pbsBox.min.y,
                (c & 4) != 0 ? pbsBox.max.z : pbsBox.min.z);
            var cornerBind = AffineMatrix3x4.TransformPoint(in bindToWorldP, cornerPbs);
            corners[c] = cornerBind;
            bindBox.Encapsulate(cornerBind);
        }

        outCenterBind = (bindBox.min + bindBox.max) * 0.5f;
        var rExt = 0.0f;
        for (var c = 0; c < 8; c++)
        {
            rExt = MathF.Max(rExt, math.length(corners[c] - outCenterBind));
        }
        outRadiusExt = rExt + 1e-4f;

        var origBox = AabbBox.Empty();
        for (var v = 0; v < bindVerts.Length; v++)
        {
            origBox.Encapsulate(bindVerts[v]);
        }
        var origCenter = (origBox.min + origBox.max) * 0.5f;
        var rOrig = 0.0f;
        for (var v = 0; v < bindVerts.Length; v++)
        {
            rOrig = MathF.Max(rOrig, math.length(bindVerts[v] - origCenter));
        }
        outRadiusBind = MathF.Max(rOrig, 1e-4f);
    }

    private static AabbBox EvaluateClipsForMeshlet(
        int vStart,
        int vCount,
        int principalBone,
        ReadOnlySpan<float3> bindVerts,
        SkinVertexWeights* pSkinWeights,
        ParsedSkeleton skeleton,
        List<DecodedClipFrames> decodedClips,
        Dictionary<int, BonePath> usedBonePaths,
        int subdivisions)
    {
        var pbsTotalBox = AabbBox.Empty();
        var boneCount = skeleton.BoneCount;

        for (var c = 0; c < decodedClips.Count; c++)
        {
            var clip = decodedClips[c];
            var fc = clip.FrameCount;
            var intervalCount = Math.Max(1, fc - 1);

            for (var f = 0; f < intervalCount; f++)
            {
                var f0 = f;
                var f1 = fc > 1 ? (f + 1) : 0;

                for (var sub = 0; sub < subdivisions; sub++)
                {
                    var u0 = (float)sub / subdivisions;
                    var u1 = (float)(sub + 1) / subdivisions;

                    for (var v = 0; v < vCount; v++)
                    {
                        ref readonly var sw = ref pSkinWeights[vStart + v];
                        var vp = bindVerts[v];
                        var accumMin = float3.zero;
                        var accumMax = float3.zero;

                        AccumulateBoneInfluence(vp, sw.bone0, sw.weight0, principalBone, boneCount, skeleton, clip, f0, f1, u0, u1, usedBonePaths, ref accumMin, ref accumMax);
                        AccumulateBoneInfluence(vp, sw.bone1, sw.weight1, principalBone, boneCount, skeleton, clip, f0, f1, u0, u1, usedBonePaths, ref accumMin, ref accumMax);
                        AccumulateBoneInfluence(vp, sw.bone2, sw.weight2, principalBone, boneCount, skeleton, clip, f0, f1, u0, u1, usedBonePaths, ref accumMin, ref accumMax);
                        AccumulateBoneInfluence(vp, sw.bone3, sw.weight3, principalBone, boneCount, skeleton, clip, f0, f1, u0, u1, usedBonePaths, ref accumMin, ref accumMax);

                        pbsTotalBox.min = math.min(pbsTotalBox.min, accumMin);
                        pbsTotalBox.max = math.max(pbsTotalBox.max, accumMax);
                    }
                }
            }
        }

        return pbsTotalBox;
    }

    private static void AccumulateBoneInfluence(
        float3 bindVertexPos,
        ushort boneIdx,
        byte weightByte,
        int principalBone,
        int boneCount,
        ParsedSkeleton skeleton,
        DecodedClipFrames clip,
        int f0,
        int f1,
        float u0,
        float u1,
        Dictionary<int, BonePath> usedBonePaths,
        ref float3 accumMin,
        ref float3 accumMax)
    {
        if (weightByte == 0 || boneIdx >= boneCount)
        {
            return;
        }

        var w = weightByte * (1.0f / 255.0f);
        var pLocal = AffineMatrix3x4.TransformPoint(in skeleton.InverseBindMatrices[boneIdx], bindVertexPos);

        if (boneIdx == principalBone)
        {
            accumMin += pLocal * w;
            accumMax += pLocal * w;
            return;
        }

        var box = AabbBox.FromPoint(pLocal);
        var path = usedBonePaths[boneIdx];
        var fc = clip.FrameCount;

        // Traverse child -> parent (apply S, then R, then T).
        for (var i = 0; i < path.UpBones.Length; i++)
        {
            var b = path.UpBones[i];
            GetIntervalTRS(clip, b, fc, f0, f1, u0, u1, out var t0, out var t1, out var r0, out var r1, out var s0, out var s1);

            ApplyScaleInterval(ref box, s0, s1);
            ApplyRotationInterval(ref box, r0, r1);
            ApplyTranslationInterval(ref box, t0, t1);
        }

        // Traverse parent -> child (apply T^-1, then R^-1, then S^-1).
        for (var i = 0; i < path.DownBones.Length; i++)
        {
            var b = path.DownBones[i];
            GetIntervalTRS(clip, b, fc, f0, f1, u0, u1, out var t0, out var t1, out var r0, out var r1, out var s0, out var s1);

            ApplyTranslationInterval(ref box, -t0, -t1);
            ApplyRotationInterval(ref box, math.conjugate(r0), math.conjugate(r1));
            ApplyInverseScaleInterval(ref box, s0, s1);
        }

        accumMin += box.min * w;
        accumMax += box.max * w;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetIntervalTRS(
        DecodedClipFrames clip,
        int boneIdx,
        int frameCount,
        int f0,
        int f1,
        float u0,
        float u1,
        out float3 t0,
        out float3 t1,
        out quaternion r0,
        out quaternion r1,
        out float3 s0,
        out float3 s1)
    {
        var row = boneIdx * frameCount;
        var ta = clip.Translations[row + f0];
        var tb = clip.Translations[row + f1];
        var ra = clip.Rotations[row + f0];
        var rb = clip.Rotations[row + f1];
        var sa = clip.Scales[row + f0];
        var sb = clip.Scales[row + f1];

        if (u0 <= 0.0f && u1 >= 1.0f)
        {
            t0 = ta;
            t1 = tb;
            r0 = ra;
            r1 = rb;
            s0 = sa;
            s1 = sb;
        }
        else
        {
            t0 = math.lerp(ta, tb, u0);
            t1 = math.lerp(ta, tb, u1);
            r0 = NlerpShortest(ra, rb, u0);
            r1 = NlerpShortest(ra, rb, u1);
            s0 = math.lerp(sa, sb, u0);
            s1 = math.lerp(sa, sb, u1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static quaternion NlerpShortest(quaternion a, quaternion b, float t)
    {
        var va = a.value;
        var vb = b.value;
        if (math.dot(va, vb) < 0.0f)
        {
            vb = -vb;
        }
        var v = math.lerp(va, vb, t);
        var lenSq = math.dot(v, v);
        return lenSq > 1e-12f ? new quaternion(v * math.rsqrt(lenSq)) : quaternion.identity;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyTranslationInterval(ref AabbBox box, float3 t0, float3 t1)
    {
        box.min += math.min(t0, t1);
        box.max += math.max(t0, t1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyScaleInterval(ref AabbBox box, float3 s0, float3 s1)
    {
        var sMin = math.min(s0, s1);
        var sMax = math.max(s0, s1);

        var x0 = box.min.x * sMin.x;
        var x1 = box.min.x * sMax.x;
        var x2 = box.max.x * sMin.x;
        var x3 = box.max.x * sMax.x;

        var y0 = box.min.y * sMin.y;
        var y1 = box.min.y * sMax.y;
        var y2 = box.max.y * sMin.y;
        var y3 = box.max.y * sMax.y;

        var z0 = box.min.z * sMin.z;
        var z1 = box.min.z * sMax.z;
        var z2 = box.max.z * sMin.z;
        var z3 = box.max.z * sMax.z;

        box.min = new float3(
            MathF.Min(MathF.Min(x0, x1), MathF.Min(x2, x3)),
            MathF.Min(MathF.Min(y0, y1), MathF.Min(y2, y3)),
            MathF.Min(MathF.Min(z0, z1), MathF.Min(z2, z3)));
        box.max = new float3(
            MathF.Max(MathF.Max(x0, x1), MathF.Max(x2, x3)),
            MathF.Max(MathF.Max(y0, y1), MathF.Max(y2, y3)),
            MathF.Max(MathF.Max(z0, z1), MathF.Max(z2, z3)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyInverseScaleInterval(ref AabbBox box, float3 s0, float3 s1)
    {
        var inv0 = new float3(
            MathF.Abs(s0.x) > 1e-6f ? 1.0f / s0.x : 1.0f,
            MathF.Abs(s0.y) > 1e-6f ? 1.0f / s0.y : 1.0f,
            MathF.Abs(s0.z) > 1e-6f ? 1.0f / s0.z : 1.0f);
        var inv1 = new float3(
            MathF.Abs(s1.x) > 1e-6f ? 1.0f / s1.x : 1.0f,
            MathF.Abs(s1.y) > 1e-6f ? 1.0f / s1.y : 1.0f,
            MathF.Abs(s1.z) > 1e-6f ? 1.0f / s1.z : 1.0f);
        ApplyScaleInterval(ref box, inv0, inv1);
    }

    /// <summary>
    /// Conservatively rotates <paramref name="box"/> over the shortest quaternion arc from <paramref name="r0"/> to <paramref name="r1"/>
    /// using Rodrigues derivative extrema (Unterguggenberger et al., Eq. 3-4).
    /// </summary>
    private static void ApplyRotationInterval(ref AabbBox box, quaternion r0, quaternion r1)
    {
        if (math.dot(r0.value, r1.value) < 0.0f)
        {
            r1 = new quaternion(-r1.value);
        }

        var qDelta = math.mul(r1, math.conjugate(r0));
        if (qDelta.value.w < 0.0f)
        {
            qDelta = new quaternion(-qDelta.value);
        }

        var xyz = qDelta.value.xyz;
        var sinHalfSq = math.lengthsq(xyz);
        var hasDelta = sinHalfSq > 1e-12f;
        var axis = float3.zero;
        var theta = 0.0f;
        if (hasDelta)
        {
            var sinHalf = MathF.Sqrt(sinHalfSq);
            axis = xyz / sinHalf;
            theta = 2.0f * MathF.Atan2(sinHalf, Math.Clamp(qDelta.value.w, -1.0f, 1.0f));
            hasDelta = MathF.Abs(theta) > 1e-5f;
        }

        var r0Mat = new float3x3(r0);
        var result = AabbBox.Empty();

        if (box.IsPoint)
        {
            var p0 = math.mul(r0Mat, box.min);
            if (!hasDelta)
            {
                result.Encapsulate(p0);
            }
            else
            {
                ExpandBoxByRodriguesRotation(ref result, p0, axis, theta);
            }
        }
        else
        {
            for (var c = 0; c < 8; c++)
            {
                var corner = new float3(
                    (c & 1) != 0 ? box.max.x : box.min.x,
                    (c & 2) != 0 ? box.max.y : box.min.y,
                    (c & 4) != 0 ? box.max.z : box.min.z);
                var p0 = math.mul(r0Mat, corner);
                if (!hasDelta)
                {
                    result.Encapsulate(p0);
                }
                else
                {
                    ExpandBoxByRodriguesRotation(ref result, p0, axis, theta);
                }
            }
        }

        box = result;
    }

    private static void ExpandBoxByRodriguesRotation(ref AabbBox outBox, float3 v, float3 n, float theta)
    {
        var lo = MathF.Min(0.0f, theta);
        var hi = MathF.Max(0.0f, theta);

        var nDotV = math.dot(n, v);
        var parallel = n * nDotV;
        var perp = v - parallel;
        var crossNV = math.cross(n, v);

        outBox.Encapsulate(v);
        outBox.Encapsulate(parallel + perp * MathF.Cos(theta) + crossNV * MathF.Sin(theta));

        EvaluateComponentExtrema(ref outBox, parallel, perp, crossNV, perp.x, crossNV.x, lo, hi);
        EvaluateComponentExtrema(ref outBox, parallel, perp, crossNV, perp.y, crossNV.y, lo, hi);
        EvaluateComponentExtrema(ref outBox, parallel, perp, crossNV, perp.z, crossNV.z, lo, hi);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EvaluateComponentExtrema(ref AabbBox outBox, float3 parallel, float3 perp, float3 crossNV, float a, float b, float lo, float hi)
    {
        if (MathF.Abs(a) <= 1e-12f && MathF.Abs(b) <= 1e-12f)
        {
            return;
        }

        var baseAngle = MathF.Atan2(b, a);
        TryAngle(ref outBox, parallel, perp, crossNV, baseAngle - MathF.PI, lo, hi);
        TryAngle(ref outBox, parallel, perp, crossNV, baseAngle, lo, hi);
        TryAngle(ref outBox, parallel, perp, crossNV, baseAngle + MathF.PI, lo, hi);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryAngle(ref AabbBox outBox, float3 parallel, float3 perp, float3 crossNV, float angle, float lo, float hi)
    {
        if (angle > lo && angle < hi)
        {
            outBox.Encapsulate(parallel + perp * MathF.Cos(angle) + crossNV * MathF.Sin(angle));
        }
    }

    private static void RegisterBonePath(ushort boneIdx, byte weight, int principalBone, short[] parentIndices, Dictionary<int, BonePath> cache)
    {
        if (weight == 0 || boneIdx == principalBone || boneIdx >= parentIndices.Length || cache.ContainsKey(boneIdx))
        {
            return;
        }

        var a = (int)boneIdx;
        var b = principalBone;
        var upList = new List<int>(8);
        var downList = new List<int>(8);

        while (a != b)
        {
            if (a > b)
            {
                upList.Add(a);
                a = parentIndices[a];
                if (a < 0)
                {
                    break;
                }
            }
            else
            {
                downList.Add(b);
                b = parentIndices[b];
                if (b < 0)
                {
                    break;
                }
            }
        }

        if (a != b)
        {
            while (a >= 0)
            {
                upList.Add(a);
                a = parentIndices[a];
            }
            while (b >= 0)
            {
                downList.Add(b);
                b = parentIndices[b];
            }
        }

        downList.Reverse();
        cache[boneIdx] = new BonePath
        {
            UpBones = upList.ToArray(),
            DownBones = downList.ToArray(),
        };
    }

    internal static void ComputeRodriguesRotationBoundsForTesting(float3 v, float3 axis, float theta, out float3 outMin, out float3 outMax)
    {
        var box = AabbBox.Empty();
        ExpandBoxByRodriguesRotation(ref box, v, math.normalize(axis), theta);
        outMin = box.min;
        outMax = box.max;
    }
}
