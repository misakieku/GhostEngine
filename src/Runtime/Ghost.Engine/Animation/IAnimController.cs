using Ghost.Core;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Animation;

/// <summary>
/// Code-first animation controller evaluated inside <c>AnimationEvaluateSystem</c>'s parallel worker jobs.
/// Implementations should read gameplay inputs via <see cref="AnimEvalContext.GetParam{T}"/> and write the
/// resulting base pose through <see cref="AnimEvalContext"/> without mutating shared managed state.
/// </summary>
public interface IAnimController
{
    void Evaluate(ref AnimEvalContext ctx);
}

/// <summary>
/// Per-entity stack-only evaluation context passed into <see cref="IAnimController.Evaluate"/>.
/// Provides zero-allocation clip sampling, 1D/2D blend spaces, layered/additive compositing,
/// inertialization requests, root motion output, and thread-safe notify emission.
/// </summary>
public unsafe ref struct AnimEvalContext
{
    private readonly AnimationService _service;
    private readonly AnimationAssetStore _assets;
    private readonly AnimationNotifyCollector _notifyCollector;
    private readonly Skeleton* _skeleton;
    private readonly AnimatorRuntimeSlot* _slot;
    private readonly int _threadIndex;

    public readonly Entity Entity;
    public readonly float DeltaTime;
    public readonly PoseView OutputPose;

    public readonly ref readonly Skeleton Skeleton => ref *_skeleton;

    internal AnimEvalContext(AnimationService service, AnimationAssetStore assets, AnimationNotifyCollector notifyCollector, Entity entity, float deltaTime, Skeleton* skeleton, AnimatorRuntimeSlot* slot, PoseView outputPose, int threadIndex)
    {
        _service = service;
        _assets = assets;
        _notifyCollector = notifyCollector;
        _skeleton = skeleton;
        _slot = slot;
        _threadIndex = threadIndex;
        Entity = entity;
        DeltaTime = deltaTime;
        OutputPose = outputPose;
    }

    public readonly T GetParam<T>(AnimParam<T> param, T defaultValue = default) where T : unmanaged
    {
        return _slot->GetParam(param, defaultValue);
    }

    public readonly void SetOutputRefPose()
    {
        AnimationPoseMath.CopyRefPose(in *_skeleton, OutputPose);
    }

    /// <summary>
    /// Samples <paramref name="clip"/> at <paramref name="time"/> into <see cref="OutputPose"/>, optionally emitting notifies.
    /// </summary>
    public readonly void EvaluateClip(Handle<AnimationClip> clip, float time, bool emitNotifies = false, float prevTime = 0.0f, bool looping = true)
    {
        EvaluateClip(clip, time, OutputPose, emitNotifies, prevTime, looping);
    }

    /// <summary>
    /// Samples <paramref name="clip"/> at <paramref name="time"/> into <paramref name="dst"/>, optionally emitting notifies.
    /// </summary>
    public readonly void EvaluateClip(Handle<AnimationClip> clip, float time, PoseView dst, bool emitNotifies = false, float prevTime = 0.0f, bool looping = true)
    {
        var clipRef = _assets.GetClipReference(clip);
        if (clipRef.IsFailure || !clipRef.Value.IsCreated)
        {
            AnimationPoseMath.CopyRefPose(in *_skeleton, dst);
            return;
        }

        ref readonly var c = ref clipRef.Value;
        c.SamplePose(in *_skeleton, time, dst.Translations, dst.Rotations, dst.Scales);
        if (emitNotifies)
        {
            c.EmitNotifiesInRange(Entity, prevTime, time, looping, _threadIndex, _notifyCollector);
        }
    }

    /// <summary>
    /// Evaluates a 1D phase-synchronized blend space into <see cref="OutputPose"/>.
    /// </summary>
    public readonly void EvaluateBlendSpace1D(Handle<BlendSpace1D> handle, float param, ref float normalizedPhase, bool emitNotifies = true)
    {
        EvaluateBlendSpace1D(handle, param, ref normalizedPhase, OutputPose, emitNotifies);
    }

    /// <summary>
    /// Evaluates a 1D phase-synchronized blend space into <paramref name="dst"/>.
    /// </summary>
    public readonly void EvaluateBlendSpace1D(Handle<BlendSpace1D> handle, float param, ref float normalizedPhase, PoseView dst, bool emitNotifies = true)
    {
        var bsRef = _service.GetBlendSpace1DReference(handle);
        if (bsRef.IsFailure || !bsRef.Value.IsCreated)
        {
            AnimationPoseMath.CopyRefPose(in *_skeleton, dst);
            return;
        }

        bsRef.Value.Evaluate(in *_skeleton, _assets, param, ref normalizedPhase, DeltaTime, dst, out var info);
        if (emitNotifies && info.dominantClip.IsValid)
        {
            var domRef = _assets.GetClipReference(info.dominantClip);
            if (domRef.IsSuccess && domRef.Value.IsCreated)
            {
                domRef.Value.EmitNotifiesInRange(Entity, info.prevDominantTime, info.currDominantTime, looping: true, _threadIndex, _notifyCollector);
            }
        }
    }

    /// <summary>
    /// Evaluates a 2D Delaunay-triangulated phase-synchronized blend space into <see cref="OutputPose"/>.
    /// </summary>
    public readonly void EvaluateBlendSpace2D(Handle<BlendSpace2D> handle, float2 param, ref float normalizedPhase, bool emitNotifies = true)
    {
        EvaluateBlendSpace2D(handle, param, ref normalizedPhase, OutputPose, emitNotifies);
    }

    /// <summary>
    /// Evaluates a 2D Delaunay-triangulated phase-synchronized blend space into <paramref name="dst"/>.
    /// </summary>
    public readonly void EvaluateBlendSpace2D(Handle<BlendSpace2D> handle, float2 param, ref float normalizedPhase, PoseView dst, bool emitNotifies = true)
    {
        var bsRef = _service.GetBlendSpace2DReference(handle);
        if (bsRef.IsFailure || !bsRef.Value.IsCreated)
        {
            AnimationPoseMath.CopyRefPose(in *_skeleton, dst);
            return;
        }

        bsRef.Value.Evaluate(in *_skeleton, _assets, param, ref normalizedPhase, DeltaTime, dst, out var info);
        if (emitNotifies && info.dominantClip.IsValid)
        {
            var domRef = _assets.GetClipReference(info.dominantClip);
            if (domRef.IsSuccess && domRef.Value.IsCreated)
            {
                domRef.Value.EmitNotifiesInRange(Entity, info.prevDominantTime, info.currDominantTime, looping: true, _threadIndex, _notifyCollector);
            }
        }
    }

    /// <summary>
    /// Blends <paramref name="layerPose"/> over <see cref="OutputPose"/> with an optional <see cref="BoneMask"/> and local or mesh-space rotation blending.
    /// </summary>
    public readonly void BlendLayer(ReadOnlyPoseView layerPose, float weight, Handle<BoneMask> mask = default, bool meshSpace = false)
    {
        var maskSpan = ResolveMaskSpan(mask);
        if (meshSpace)
        {
            AnimationPoseMath.BlendOverrideMeshSpace(in *_skeleton, OutputPose, layerPose, weight, maskSpan);
        }
        else
        {
            AnimationPoseMath.BlendOverride(OutputPose, layerPose, weight, maskSpan);
        }
    }

    /// <summary>
    /// Applies <paramref name="additivePose"/> minus <paramref name="referencePose"/> onto <see cref="OutputPose"/>.
    /// </summary>
    public readonly void BlendAdditive(ReadOnlyPoseView additivePose, ReadOnlyPoseView referencePose, float weight, Handle<BoneMask> mask = default)
    {
        var maskSpan = ResolveMaskSpan(mask);
        AnimationPoseMath.BlendAdditive(OutputPose, additivePose, referencePose, weight, maskSpan);
    }

    /// <summary>
    /// Triggers a smooth inertialized blend across a pose cut initiated by this controller.
    /// </summary>
    public readonly void RequestInertialization(float duration)
    {
        _slot->inertialization.Request(duration);
    }

    /// <summary>
    /// Emits a custom animation notify event from controller logic into the world's double-buffered notify queue.
    /// </summary>
    public readonly void EmitNotify(ulong nameHash, AnimNotifyPhase phase = AnimNotifyPhase.Instant, uint userData = 0u, float clipTime = 0.0f)
    {
        _notifyCollector.Emit(_threadIndex, new AnimationNotifyEvent
        {
            entity = Entity,
            nameHash = nameHash,
            clipTime = clipTime,
            userData = userData,
            phase = phase,
        });
    }

    /// <summary>
    /// Records a local-space root motion delta for this frame (published to the entity's <c>RootMotionDelta</c> component).
    /// </summary>
    public readonly void SetRootMotion(float3 deltaPosition, quaternion deltaRotation)
    {
        _slot->rootDeltaPosition = deltaPosition;
        _slot->rootDeltaRotation = deltaRotation;
        _slot->hasRootMotion = 1;
    }

    /// <summary>
    /// Solves analytical two-bone IK directly on <see cref="OutputPose"/> (e.g. hand reaching for a door/weapon/ledge).
    /// </summary>
    public readonly bool SolveTwoBoneIK(int rootBone, int midBone, int tipBone, float3 targetModelPos, float3 poleModelDir, float weight = 1.0f)
    {
        return AnimationIK.SolveTwoBoneIK(in *_skeleton, OutputPose, rootBone, midBone, tipBone, targetModelPos, poleModelDir, weight);
    }

    /// <summary>
    /// Solves multi-bone LookAt / AimOffset directly on <see cref="OutputPose"/>.
    /// </summary>
    public readonly void SolveLookAt(ReadOnlySpan<int> chainBones, ReadOnlySpan<float> chainWeights, float3 targetModelPos, float3 modelForwardAxis, float maxYawDeg = 75.0f, float maxPitchDeg = 45.0f, float weight = 1.0f, float smoothSpeed = 10.0f)
    {
        AnimationIK.SolveLookAt(
            in *_skeleton,
            OutputPose,
            chainBones,
            chainWeights,
            targetModelPos,
            modelForwardAxis,
            math.radians(maxYawDeg),
            math.radians(maxPitchDeg),
            weight,
            ref _slot->ikState.smoothedLookDirModel,
            ref _slot->ikState.lookAtInitialized,
            smoothSpeed,
            DeltaTime);
    }

    private readonly ReadOnlySpan<float> ResolveMaskSpan(Handle<BoneMask> mask)
    {
        if (mask.IsInvalid)
        {
            return ReadOnlySpan<float>.Empty;
        }
        var maskRef = _service.GetBoneMaskReference(mask);
        return maskRef.IsSuccess && maskRef.Value.IsCreated ? maskRef.Value.AsSpan() : ReadOnlySpan<float>.Empty;
    }
}
