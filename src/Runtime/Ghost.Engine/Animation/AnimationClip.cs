using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Entities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Runtime unmanaged animation clip asset loaded from a baked .ganim payload.
/// </summary>
public unsafe struct AnimationClip : IDisposable
{
    public UnsafeArray<AnimationTrackHeader> tracks;
    public UnsafeArray<byte> constantData;
    public UnsafeArray<byte> frameData;
    public UnsafeArray<AnimationNotifyDef> notifies;

    public Guid skeletonGuid;
    public float duration;
    public float sampleRate;
    public int frameCount;
    public int trackCount;
    public int notifyCount;
    public AnimationClipFlags flags;
    public int rootBoneIndex;
    public int rootTrackIndex;
    public float pelvisRestHeight;

    public readonly bool IsCreated => frameCount > 0;

    public static Result<AnimationClip> LoadFromBytes(ReadOnlySpan<byte> data, AllocationHandle allocationHandle)
    {
        if (data.Length < sizeof(AnimationClipContentHeader))
        {
            return Result.Failure<AnimationClip>("AnimationClip payload is smaller than AnimationClipContentHeader.");
        }

        var header = MemoryMarshal.Read<AnimationClipContentHeader>(data);
        if (header.magic != AnimationClipContentHeader.MAGIC || header.version != AnimationClipContentHeader.VERSION)
        {
            return Result.Failure<AnimationClip>($"Unsupported animation clip format 0x{header.magic:X8} v{header.version}.");
        }

        if (header.frameCount <= 0 || header.trackCount < 0 || header.notifyCount < 0)
        {
            return Result.Failure<AnimationClip>("AnimationClip header has invalid counts.");
        }

        static bool ValidateSlice(long offset, long byteLen, int totalLen)
        {
            return offset >= 0 && byteLen >= 0 && offset <= totalLen && byteLen <= totalLen - offset;
        }

        var trackBytes = (long)header.trackCount * sizeof(AnimationTrackHeader);
        var notifyBytes = (long)header.notifyCount * sizeof(AnimationNotifyDef);
        if (!ValidateSlice(header.trackHeadersOffset, trackBytes, data.Length) ||
            !ValidateSlice(header.constantDataOffset, header.constantDataSize, data.Length) ||
            !ValidateSlice(header.frameDataOffset, header.frameDataSize, data.Length) ||
            !ValidateSlice(header.notifiesOffset, notifyBytes, data.Length))
        {
            return Result.Failure<AnimationClip>("AnimationClip payload contains out-of-range section offsets.");
        }

        var clip = new AnimationClip
        {
            tracks = header.trackCount > 0 ? new UnsafeArray<AnimationTrackHeader>(header.trackCount, allocationHandle) : default,
            constantData = header.constantDataSize > 0 ? new UnsafeArray<byte>((int)header.constantDataSize, allocationHandle) : default,
            frameData = header.frameDataSize > 0 ? new UnsafeArray<byte>((int)header.frameDataSize, allocationHandle) : default,
            notifies = header.notifyCount > 0 ? new UnsafeArray<AnimationNotifyDef>(header.notifyCount, allocationHandle) : default,
            skeletonGuid = header.skeletonGuid,
            duration = header.duration,
            sampleRate = header.sampleRate > 0.0f ? header.sampleRate : 30.0f,
            frameCount = header.frameCount,
            trackCount = header.trackCount,
            notifyCount = header.notifyCount,
            flags = header.flags,
            rootBoneIndex = header.rootBoneIndex,
            rootTrackIndex = -1,
            pelvisRestHeight = header.pelvisRestHeight > 1e-4f ? header.pelvisRestHeight : 1.0f,
        };

        if (header.trackCount > 0)
        {
            data.Slice((int)header.trackHeadersOffset, (int)trackBytes).CopyTo(MemoryMarshal.AsBytes(clip.tracks.AsSpan()));
            for (var i = 0; i < clip.trackCount; i++)
            {
                if (clip.tracks[i].targetBoneIndex == clip.rootBoneIndex)
                {
                    clip.rootTrackIndex = i;
                    break;
                }
            }
        }
        if (header.constantDataSize > 0)
        {
            data.Slice((int)header.constantDataOffset, (int)header.constantDataSize).CopyTo(clip.constantData.AsSpan());
        }
        if (header.frameDataSize > 0)
        {
            data.Slice((int)header.frameDataOffset, (int)header.frameDataSize).CopyTo(clip.frameData.AsSpan());
        }
        if (header.notifyCount > 0)
        {
            data.Slice((int)header.notifiesOffset, (int)notifyBytes).CopyTo(MemoryMarshal.AsBytes(clip.notifies.AsSpan()));
        }

        return Result.Success(clip);
    }

    /// <summary>
    /// Samples local-space TRS poses for all bones in <paramref name="skeleton"/> at the given clip time,
    /// applying UE5-style <see cref="TranslationRetargetMode"/> scaling when skeleton proportions differ.
    /// </summary>
    public readonly void SamplePose(in Skeleton skeleton, float time, Span<float3> outTranslations, Span<quaternion> outRotations, Span<float3> outScales)
    {
        var boneCount = skeleton.boneCount;
        skeleton.refTranslations.AsSpan().Slice(0, boneCount).CopyTo(outTranslations);
        skeleton.refRotations.AsSpan().Slice(0, boneCount).CopyTo(outRotations);
        skeleton.refScales.AsSpan().Slice(0, boneCount).CopyTo(outScales);

        if (trackCount == 0 || frameCount <= 0)
        {
            return;
        }

        var localTime = time;
        if (duration > 1e-6f)
        {
            if ((flags & AnimationClipFlags.Looping) != 0)
            {
                localTime %= duration;
                if (localTime < 0.0f)
                {
                    localTime += duration;
                }
            }
            else
            {
                localTime = Math.Clamp(localTime, 0.0f, duration);
            }
        }
        else
        {
            localTime = 0.0f;
        }

        var framePos = (frameCount > 1 && duration > 1e-6f) ? (localTime / duration) * (frameCount - 1) : 0.0f;
        var f0 = Math.Clamp((int)MathF.Floor(framePos), 0, frameCount - 1);
        var f1 = Math.Min(f0 + 1, frameCount - 1);
        var alpha = framePos - f0;

        var pConst = constantData.IsCreated ? (byte*)constantData.GetUnsafePtr() : null;
        var constLen = constantData.IsCreated ? constantData.Length : 0;
        var pFrame = frameData.IsCreated ? (byte*)frameData.GetUnsafePtr() : null;
        var frameLen = frameData.IsCreated ? frameData.Length : 0;
        var pelvisScale = pelvisRestHeight > 1e-4f ? (skeleton.pelvisRestHeight / pelvisRestHeight) : 1.0f;

        for (var i = 0; i < trackCount; i++)
        {
            ref readonly var tr = ref tracks[i];
            var boneIdx = tr.targetBoneIndex;
            if ((uint)boneIdx >= (uint)boneCount || skeleton.nameHashes[boneIdx] != tr.boneNameHash)
            {
                boneIdx = skeleton.FindBoneIndex(tr.boneNameHash);
                if (boneIdx < 0)
                {
                    continue;
                }
            }

            AnimationTrackCodec.SampleTrack(
                in tr, pConst, constLen, pFrame, frameLen, f0, f1, alpha,
                skeleton.retargetModes[boneIdx], pelvisScale,
                ref outTranslations[boneIdx], ref outRotations[boneIdx], ref outScales[boneIdx]);
        }
    }

    /// <summary>
    /// Samples local-space TRS for a single bone at <paramref name="time"/> (clamped to [0, duration] unless <paramref name="wrapTime"/> is true).
    /// </summary>
    public readonly void SampleSingleBone(in Skeleton skeleton, int boneIndex, float time, out float3 translation, out quaternion rotation, out float3 scale, bool wrapTime = false)
    {
        if ((uint)boneIndex >= (uint)skeleton.boneCount)
        {
            translation = float3.zero;
            rotation = quaternion.identity;
            scale = new float3(1.0f);
            return;
        }

        translation = skeleton.refTranslations[boneIndex];
        rotation = skeleton.refRotations[boneIndex];
        scale = skeleton.refScales[boneIndex];

        if (trackCount == 0 || frameCount <= 0)
        {
            return;
        }

        var targetHash = skeleton.nameHashes[boneIndex];
        var trackIdx = -1;
        if (boneIndex == rootBoneIndex && (uint)rootTrackIndex < (uint)trackCount && tracks[rootTrackIndex].boneNameHash == targetHash)
        {
            trackIdx = rootTrackIndex;
        }
        else
        {
            for (var i = 0; i < trackCount; i++)
            {
                ref readonly var tr = ref tracks[i];
                if ((tr.targetBoneIndex == boneIndex && tr.boneNameHash == targetHash) || tr.boneNameHash == targetHash)
                {
                    trackIdx = i;
                    break;
                }
            }
        }

        if (trackIdx < 0)
        {
            return;
        }

        var localTime = time;
        if (duration > 1e-6f)
        {
            if (wrapTime && (flags & AnimationClipFlags.Looping) != 0)
            {
                localTime %= duration;
                if (localTime < 0.0f)
                {
                    localTime += duration;
                }
            }
            else
            {
                localTime = Math.Clamp(localTime, 0.0f, duration);
            }
        }
        else
        {
            localTime = 0.0f;
        }

        var framePos = (frameCount > 1 && duration > 1e-6f) ? (localTime / duration) * (frameCount - 1) : 0.0f;
        var f0 = Math.Clamp((int)MathF.Floor(framePos), 0, frameCount - 1);
        var f1 = Math.Min(f0 + 1, frameCount - 1);
        var alpha = framePos - f0;

        var pConst = constantData.IsCreated ? (byte*)constantData.GetUnsafePtr() : null;
        var constLen = constantData.IsCreated ? constantData.Length : 0;
        var pFrame = frameData.IsCreated ? (byte*)frameData.GetUnsafePtr() : null;
        var frameLen = frameData.IsCreated ? frameData.Length : 0;
        var pelvisScale = pelvisRestHeight > 1e-4f ? (skeleton.pelvisRestHeight / pelvisRestHeight) : 1.0f;

        ref readonly var track = ref tracks[trackIdx];
        AnimationTrackCodec.SampleTrack(
            in track, pConst, constLen, pFrame, frameLen, f0, f1, alpha,
            skeleton.retargetModes[boneIndex], pelvisScale,
            ref translation, ref rotation, ref scale);
    }

    /// <summary>
    /// Emits instant and state-window animation notifies crossed between <paramref name="prevTime"/> and <paramref name="currTime"/>.
    /// Supports both forward and reverse playback (<paramref name="reverse"/>).
    /// </summary>
    internal readonly void EmitNotifiesInRange(Entity entity, float prevTime, float currTime, bool looping, int threadIndex, AnimationNotifyCollector collector, bool reverse = false)
    {
        if (notifyCount <= 0 || !notifies.IsCreated)
        {
            return;
        }

        if (reverse)
        {
            if (looping && currTime > prevTime && duration > 1e-6f)
            {
                EmitNotifiesSegmentReverse(entity, prevTime, 0.0f, includeStart: false, threadIndex, collector);
                EmitNotifiesSegmentReverse(entity, duration, currTime, includeStart: true, threadIndex, collector);
                return;
            }

            if (currTime < prevTime)
            {
                EmitNotifiesSegmentReverse(entity, prevTime, currTime, includeStart: prevTime >= duration - 1e-6f, threadIndex, collector);
            }
            return;
        }

        if (looping && currTime < prevTime && duration > 1e-6f)
        {
            EmitNotifiesSegment(entity, prevTime, duration, includeStart: false, threadIndex, collector);
            EmitNotifiesSegment(entity, 0.0f, currTime, includeStart: true, threadIndex, collector);
            return;
        }

        if (currTime > prevTime)
        {
            EmitNotifiesSegment(entity, prevTime, currTime, includeStart: prevTime <= 1e-6f, threadIndex, collector);
        }
    }

    private readonly void EmitNotifiesSegmentReverse(Entity entity, float tFrom, float tTo, bool includeStart, int threadIndex, AnimationNotifyCollector collector)
    {
        for (var i = 0; i < notifyCount; i++)
        {
            ref readonly var n = ref notifies[i];
            if (n.duration <= 1e-6f)
            {
                var crossed = includeStart ? (n.time <= tFrom && n.time >= tTo) : (n.time < tFrom && n.time >= tTo);
                if (crossed)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = n.time,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Instant,
                    });
                }
            }
            else
            {
                var winStart = n.time;
                var winEnd = duration > 1e-6f ? Math.Min(duration, n.time + n.duration) : (n.time + n.duration);
                var wasInside = !includeStart && tFrom > winStart && tFrom <= winEnd;
                var isInside = tTo > winStart && tTo <= winEnd;

                if (!wasInside && isInside)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = tTo,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Begin,
                    });
                }
                else if (wasInside && isInside)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = tTo,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Tick,
                    });
                }
                else if (wasInside && !isInside)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = winStart,
                        userData = n.payload,
                        phase = AnimNotifyPhase.End,
                    });
                }
                else if (!wasInside && !isInside && tFrom >= winEnd && tTo <= winStart)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = winEnd,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Begin,
                    });
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = winStart,
                        userData = n.payload,
                        phase = AnimNotifyPhase.End,
                    });
                }
            }
        }
    }

    private readonly void EmitNotifiesSegment(Entity entity, float t0, float t1, bool includeStart, int threadIndex, AnimationNotifyCollector collector)
    {
        for (var i = 0; i < notifyCount; i++)
        {
            ref readonly var n = ref notifies[i];
            if (n.duration <= 1e-6f)
            {
                var crossed = includeStart ? (n.time >= t0 && n.time <= t1) : (n.time > t0 && n.time <= t1);
                if (crossed)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = n.time,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Instant,
                    });
                }
            }
            else
            {
                var winStart = n.time;
                var winEnd = duration > 1e-6f ? Math.Min(duration, n.time + n.duration) : (n.time + n.duration);
                var wasInside = !includeStart && t0 >= winStart && t0 < winEnd;
                var isInside = t1 >= winStart && t1 < winEnd;

                if (!wasInside && isInside)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = t1,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Begin,
                    });
                }
                else if (wasInside && isInside)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = t1,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Tick,
                    });
                }
                else if (wasInside && !isInside)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = winEnd,
                        userData = n.payload,
                        phase = AnimNotifyPhase.End,
                    });
                }
                else if (!wasInside && !isInside && t0 <= winStart && t1 >= winEnd)
                {
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = winStart,
                        userData = n.payload,
                        phase = AnimNotifyPhase.Begin,
                    });
                    collector.Emit(threadIndex, new AnimationNotifyEvent
                    {
                        entity = entity,
                        nameHash = n.eventId,
                        clipTime = winEnd,
                        userData = n.payload,
                        phase = AnimNotifyPhase.End,
                    });
                }
            }
        }
    }

    /// <summary>
    /// Evaluates model-space bone transforms, final GPU skinning matrices (model * inverseBind),
    /// and a conservative model-space AABB from per-bone local bounds.
    /// </summary>
    public static void EvaluateSkinMatrices(
        in Skeleton skeleton,
        ReadOnlySpan<float3> localTranslations,
        ReadOnlySpan<quaternion> localRotations,
        ReadOnlySpan<float3> localScales,
        Span<float3x4> outModelMatrices,
        Span<float3x4> outSkinMatrices,
        out float3 outBoundsMin,
        out float3 outBoundsMax)
    {
        var count = skeleton.boneCount;
        var bMin = new float3(float.MaxValue);
        var bMax = new float3(float.MinValue);
        var hasBounds = false;

        for (var i = 0; i < count; i++)
        {
            var localMat = AffineMatrix3x4.FromTRS(localTranslations[i], localRotations[i], localScales[i]);
            var parent = skeleton.parentIndices[i];
            var modelMat = (parent >= 0 && parent < i)
                ? AffineMatrix3x4.Multiply(in outModelMatrices[parent], in localMat)
                : localMat;

            outModelMatrices[i] = modelMat;
            outSkinMatrices[i] = AffineMatrix3x4.Multiply(in modelMat, in skeleton.inverseBindMatrices[i]);

            ref readonly var lb = ref skeleton.boneLocalBounds[i];
            if (lb.hasVertices != 0u)
            {
                var center = (lb.min + lb.max) * 0.5f;
                var half = (lb.max - lb.min) * 0.5f;
                var wCenter = AffineMatrix3x4.TransformPoint(in modelMat, center);
                var wExtent = math.abs(modelMat.c0) * half.x + math.abs(modelMat.c1) * half.y + math.abs(modelMat.c2) * half.z;
                bMin = math.min(bMin, wCenter - wExtent);
                bMax = math.max(bMax, wCenter + wExtent);
                hasBounds = true;
            }
        }

        if (!hasBounds)
        {
            outBoundsMin = new float3(-1.0f);
            outBoundsMax = new float3(1.0f);
        }
        else
        {
            outBoundsMin = bMin;
            outBoundsMax = bMax;
        }
    }

    public void Dispose()
    {
        tracks.Dispose();
        constantData.Dispose();
        frameData.Dispose();
        notifies.Dispose();
        frameCount = 0;
        trackCount = 0;
        notifyCount = 0;
        rootTrackIndex = -1;
    }
}
