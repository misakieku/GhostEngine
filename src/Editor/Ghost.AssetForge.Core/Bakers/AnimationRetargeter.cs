using Ghost.Core.Animation;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

/// <summary>
/// Stateless offline cross-rig animation retargeter using model-space rest-pose delta transfer.
/// Preserves animation intent across different bone names, different bind poses (e.g. T-pose vs A-pose),
/// different local bone axes, and different character heights/proportions, producing a native target <see cref="ParsedAnimationClip"/>
/// with zero runtime retargeting overhead.
/// </summary>
internal static unsafe class AnimationRetargeter
{
    private const float TRANSLATION_CONST_EPS_SQ = 1e-8f;
    private const float ROTATION_CONST_DOT_EPS = 0.9999995f;

    /// <summary>
    /// Retargets <paramref name="sourceClip"/> authored on <paramref name="sourceSkeleton"/> onto <paramref name="targetSkeleton"/>
    /// according to <paramref name="profile"/> (or auto-matched humanoid mappings if <paramref name="profile"/> is null).
    /// </summary>
    public static ParsedAnimationClip RetargetClip(ParsedSkeleton sourceSkeleton, ParsedAnimationClip sourceClip, ParsedSkeleton targetSkeleton, RetargetProfile? profile = null)
    {
        var activeProfile = profile ?? RetargetProfile.AutoMatchHumanoid(sourceSkeleton.BoneNames, targetSkeleton.BoneNames);

        var srcCount = sourceSkeleton.BoneCount;
        var tgtCount = targetSkeleton.BoneCount;
        var frameCount = Math.Max(1, sourceClip.FrameCount);

        // Build targetBone -> sourceBone index map from RetargetProfile.
        var tgtToSrc = new int[tgtCount];
        var tgtTransMode = new TranslationRetargetMode[tgtCount];
        Array.Fill(tgtToSrc, -1);
        for (var t = 0; t < tgtCount; t++)
        {
            tgtTransMode[t] = targetSkeleton.RetargetModes[t];
        }

        var srcNameToIdx = new Dictionary<string, int>(srcCount, StringComparer.OrdinalIgnoreCase);
        for (var s = 0; s < srcCount; s++)
        {
            srcNameToIdx.TryAdd(sourceSkeleton.BoneNames[s], s);
        }

        var tgtNameToIdx = new Dictionary<string, int>(tgtCount, StringComparer.OrdinalIgnoreCase);
        for (var t = 0; t < tgtCount; t++)
        {
            tgtNameToIdx.TryAdd(targetSkeleton.BoneNames[t], t);
        }

        for (var i = 0; i < activeProfile.BoneMappings.Count; i++)
        {
            var m = activeProfile.BoneMappings[i];
            if (srcNameToIdx.TryGetValue(m.SourceBone, out var sIdx) && tgtNameToIdx.TryGetValue(m.TargetBone, out var tIdx))
            {
                tgtToSrc[tIdx] = sIdx;
                if (m.TranslationModeOverride.HasValue)
                {
                    tgtTransMode[tIdx] = m.TranslationModeOverride.Value;
                }
            }
        }

        // Precompute bind-pose model-space rotations and translations for both skeletons.
        var srcBindModelRot = new quaternion[srcCount];
        var srcBindModelPos = new float3[srcCount];
        ComputeBindModelPose(sourceSkeleton, srcBindModelRot, srcBindModelPos);

        var tgtBindModelRot = new quaternion[tgtCount];
        var tgtBindModelPos = new float3[tgtCount];
        ComputeBindModelPose(targetSkeleton, tgtBindModelRot, tgtBindModelPos);

        var pelvisScale = activeProfile.ScalePelvisTranslation && sourceSkeleton.PelvisRestHeight > 1e-4f
            ? (targetSkeleton.PelvisRestHeight / sourceSkeleton.PelvisRestHeight)
            : 1.0f;

        // Evaluate all frames and collect per-target-bone local T/R samples.
        var outLocalT = new float3[tgtCount * frameCount];
        var outLocalR = new quaternion[tgtCount * frameCount];

        var srcSampleT = new float3[srcCount];
        var srcSampleR = new quaternion[srcCount];
        var srcSampleS = new float3[srcCount];
        var srcAnimModelRot = new quaternion[srcCount];
        var srcAnimModelPos = new float3[srcCount];
        var tgtAnimModelRot = new quaternion[tgtCount];

        for (var f = 0; f < frameCount; f++)
        {
            SampleParsedClipFrame(sourceSkeleton, sourceClip, f, srcSampleT, srcSampleR, srcSampleS);

            // Compute source animated model-space pose.
            for (var s = 0; s < srcCount; s++)
            {
                var p = sourceSkeleton.ParentIndices[s];
                if (p >= 0 && p < s)
                {
                    srcAnimModelRot[s] = math.normalize(math.mul(srcAnimModelRot[p], srcSampleR[s]));
                    srcAnimModelPos[s] = srcAnimModelPos[p] + math.mul(srcAnimModelRot[p], srcSampleT[s]);
                }
                else
                {
                    srcAnimModelRot[s] = srcSampleR[s];
                    srcAnimModelPos[s] = srcSampleT[s];
                }
            }

            // Transfer model-space rest-pose deltas onto target skeleton in topological order.
            for (var t = 0; t < tgtCount; t++)
            {
                var p = targetSkeleton.ParentIndices[t];
                var parentModelRot = (p >= 0 && p < t) ? tgtAnimModelRot[p] : quaternion.identity;
                var sIdx = tgtToSrc[t];

                quaternion localRot;
                float3 localTrans = targetSkeleton.RefTranslations[t];

                if (sIdx >= 0)
                {
                    // Model-space delta from source bind pose -> applied onto target bind pose.
                    var deltaModelRot = math.normalize(math.mul(srcAnimModelRot[sIdx], math.conjugate(srcBindModelRot[sIdx])));
                    var desiredTargetModelRot = math.normalize(math.mul(deltaModelRot, tgtBindModelRot[t]));
                    tgtAnimModelRot[t] = desiredTargetModelRot;
                    localRot = math.normalize(math.mul(math.conjugate(parentModelRot), desiredTargetModelRot));

                    var mode = tgtTransMode[t];
                    if (mode == TranslationRetargetMode.AnimationScaled || mode == TranslationRetargetMode.Animation)
                    {
                        var srcDelta = srcAnimModelPos[sIdx] - srcBindModelPos[sIdx];
                        var scale = mode == TranslationRetargetMode.AnimationScaled ? pelvisScale : 1.0f;
                        var worldDelta = srcDelta * scale;
                        localTrans = (p >= 0 && p < t)
                            ? targetSkeleton.RefTranslations[t] + math.mul(math.conjugate(parentModelRot), worldDelta)
                            : targetSkeleton.RefTranslations[t] + worldDelta;
                    }
                }
                else
                {
                    localRot = targetSkeleton.RefRotations[t];
                    tgtAnimModelRot[t] = math.normalize(math.mul(parentModelRot, localRot));
                }

                outLocalT[t * frameCount + f] = localTrans;
                outLocalR[t * frameCount + f] = localRot;
            }
        }

        // Pack retargeted tracks into standard compressed .ganim constant + frame streams.
        var trackHeaders = new List<AnimationTrackHeader>(tgtCount);
        using var constantStream = new MemoryStream(tgtCount * 32);
        using var frameStream = new MemoryStream(tgtCount * frameCount * 16);

        for (var t = 0; t < tgtCount; t++)
        {
            if (tgtToSrc[t] < 0)
            {
                continue;
            }

            var baseIdx = t * frameCount;
            var t0 = outLocalT[baseIdx];
            var r0 = outLocalR[baseIdx];
            var tConst = true;
            var rConst = true;

            for (var f = 1; f < frameCount; f++)
            {
                if (tConst && math.lengthsq(outLocalT[baseIdx + f] - t0) > TRANSLATION_CONST_EPS_SQ)
                {
                    tConst = false;
                }
                if (rConst && MathF.Abs(math.dot(outLocalR[baseIdx + f].value, r0.value)) < ROTATION_CONST_DOT_EPS)
                {
                    rConst = false;
                }
            }

            var trackFlags = AnimationTrackFlags.None;
            uint transOffset = 0u;
            uint rotOffset = 0u;

            var writeTrans = tgtTransMode[t] != TranslationRetargetMode.Skeleton;
            if (writeTrans)
            {
                if (tConst)
                {
                    if (math.lengthsq(t0 - targetSkeleton.RefTranslations[t]) > TRANSLATION_CONST_EPS_SQ)
                    {
                        trackFlags |= AnimationTrackFlags.TranslationConstant;
                        transOffset = (uint)constantStream.Position;
                        constantStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref t0, 1)));
                    }
                }
                else
                {
                    trackFlags |= AnimationTrackFlags.TranslationSampled;
                    transOffset = (uint)frameStream.Position;
                    for (var f = 0; f < frameCount; f++)
                    {
                        var v = outLocalT[baseIdx + f];
                        frameStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref v, 1)));
                    }
                }
            }

            if (rConst)
            {
                if (MathF.Abs(math.dot(r0.value, targetSkeleton.RefRotations[t].value)) < ROTATION_CONST_DOT_EPS)
                {
                    trackFlags |= AnimationTrackFlags.RotationConstant;
                    rotOffset = (uint)constantStream.Position;
                    var packed = PackedQuaternion48.Pack(r0);
                    constantStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref packed, 1)));
                }
            }
            else
            {
                trackFlags |= AnimationTrackFlags.RotationSampled;
                rotOffset = (uint)frameStream.Position;
                for (var f = 0; f < frameCount; f++)
                {
                    var packed = PackedQuaternion48.Pack(outLocalR[baseIdx + f]);
                    frameStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref packed, 1)));
                }
            }

            if (trackFlags != AnimationTrackFlags.None)
            {
                trackHeaders.Add(new AnimationTrackHeader
                {
                    boneNameHash = targetSkeleton.NameHashes[t],
                    targetBoneIndex = t,
                    flags = trackFlags,
                    translationOffset = transOffset,
                    rotationOffset = rotOffset,
                    scaleOffset = 0u,
                });
            }
        }

        return new ParsedAnimationClip
        {
            Name = sourceClip.Name,
            Duration = sourceClip.Duration,
            SampleRate = sourceClip.SampleRate,
            FrameCount = frameCount,
            Flags = sourceClip.Flags,
            RootBoneIndex = targetSkeleton.PelvisBoneIndex,
            PelvisRestHeight = targetSkeleton.PelvisRestHeight,
            TrackHeaders = trackHeaders.ToArray(),
            ConstantData = constantStream.ToArray(),
            FrameData = frameStream.ToArray(),
            Notifies = sourceClip.Notifies,
        };
    }

    private static void SampleParsedClipFrame(ParsedSkeleton skel, ParsedAnimationClip clip, int frameIdx, float3[] outT, quaternion[] outR, float3[] outS)
    {
        var n = skel.BoneCount;
        Array.Copy(skel.RefTranslations, outT, n);
        Array.Copy(skel.RefRotations, outR, n);
        Array.Copy(skel.RefScales, outS, n);

        var clampedFrame = Math.Clamp(frameIdx, 0, Math.Max(0, clip.FrameCount - 1));
        fixed (byte* pConst = clip.ConstantData)
        fixed (byte* pFrame = clip.FrameData)
        {
            for (var i = 0; i < clip.TrackHeaders.Length; i++)
            {
                ref readonly var tr = ref clip.TrackHeaders[i];
                var boneIdx = tr.targetBoneIndex;
                if ((uint)boneIdx >= (uint)n || skel.NameHashes[boneIdx] != tr.boneNameHash)
                {
                    boneIdx = -1;
                    for (var b = 0; b < n; b++)
                    {
                        if (skel.NameHashes[b] == tr.boneNameHash)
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

                if ((tr.flags & AnimationTrackFlags.TranslationConstant) != 0 && pConst != null)
                {
                    outT[boneIdx] = Unsafe.ReadUnaligned<float3>(pConst + tr.translationOffset);
                }
                else if ((tr.flags & AnimationTrackFlags.TranslationSampled) != 0 && pFrame != null)
                {
                    outT[boneIdx] = Unsafe.ReadUnaligned<float3>(pFrame + tr.translationOffset + clampedFrame * sizeof(float3));
                }

                if ((tr.flags & AnimationTrackFlags.RotationConstant) != 0 && pConst != null)
                {
                    outR[boneIdx] = Unsafe.ReadUnaligned<PackedQuaternion48>(pConst + tr.rotationOffset).Unpack();
                }
                else if ((tr.flags & AnimationTrackFlags.RotationSampled) != 0 && pFrame != null)
                {
                    outR[boneIdx] = Unsafe.ReadUnaligned<PackedQuaternion48>(pFrame + tr.rotationOffset + clampedFrame * sizeof(PackedQuaternion48)).Unpack();
                }

                if ((tr.flags & AnimationTrackFlags.ScaleConstant) != 0 && pConst != null)
                {
                    outS[boneIdx] = Unsafe.ReadUnaligned<float3>(pConst + tr.scaleOffset);
                }
                else if ((tr.flags & AnimationTrackFlags.ScaleSampled) != 0 && pFrame != null)
                {
                    outS[boneIdx] = Unsafe.ReadUnaligned<float3>(pFrame + tr.scaleOffset + clampedFrame * sizeof(float3));
                }
            }
        }
    }

    private static void ComputeBindModelPose(ParsedSkeleton skel, quaternion[] outRot, float3[] outPos)
    {
        for (var i = 0; i < skel.BoneCount; i++)
        {
            var p = skel.ParentIndices[i];
            if (p >= 0 && p < i)
            {
                outRot[i] = math.normalize(math.mul(outRot[p], skel.RefRotations[i]));
                outPos[i] = outPos[p] + math.mul(outRot[p], skel.RefTranslations[i]);
            }
            else
            {
                outRot[i] = skel.RefRotations[i];
                outPos[i] = skel.RefTranslations[i];
            }
        }
    }
}
