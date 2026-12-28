using Ghost.Core;
using Ghost.Engine.Animation;
using Ghost.Engine.Components;
using Ghost.Engine.Physics;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Utilities;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Systems;

internal sealed unsafe class AnimationEvaluateSystem : SystemBase
{
    private struct EvaluateChunkJob : IJobChunk
    {
        public World world;
        public AnimationService? animationService;
        public PhysicsService? physicsService;
        public AnimationNotifyCollector? notifyCollector;
        public AnimationAssetStore animationAssets;
        public GhostRenderPayload? payload;
        public UnsafeHashMap<Entity, float3> lookAtTargetPositions;
        public float3 cameraPosition;
        public float3 cameraForward;
        public float cameraProjY;
        public float animationCullingThreshold;
        public float3 worldGravity;
        public int frameIndex;
        public byte hasCamera;
        public float deltaTime;

        public void Execute(ChunkView chunk, ref readonly JobExecutionContext ctx)
        {
            var animators = chunk.GetComponentDataRW<Animator>();
            var animRefs = chunk.GetComponentDataRW<AnimatorRef>();
            var entities = chunk.GetEntities();
            var hasFootIK = chunk.HasComponent<AnimFootIK>();
            var footIKs = hasFootIK ? chunk.GetComponentDataRW<AnimFootIK>() : default;
            var hasLookAt = chunk.HasComponent<AnimLookAt>();
            var lookAts = hasLookAt ? chunk.GetComponentDataRW<AnimLookAt>() : default;
            var hasSignificance = chunk.HasComponent<AnimSignificance>();
            var significances = hasSignificance ? chunk.GetComponentDataRW<AnimSignificance>() : default;
            var hasLocalTransform = chunk.HasComponent<LocalTransform>();
            var localTransforms = hasLocalTransform ? chunk.GetComponentData<LocalTransform>() : default;
            var hasLocalToWorld = chunk.HasComponent<LocalToWorld>();
            var localToWorlds = hasLocalToWorld ? chunk.GetComponentData<LocalToWorld>() : default;
            var hasHierarchy = chunk.HasComponent<Hierarchy>();
            var hierarchies = hasHierarchy ? chunk.GetComponentData<Hierarchy>() : default;
            var threadIndex = ctx.ThreadIndex;

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref var animator = ref animators.GetElementUnsafe(i);
                ref var animRef = ref animRefs.GetElementUnsafe(i);
                var entity = entities.GetElementUnsafe(i);

                if (animator.skeleton.IsInvalid)
                {
                    continue;
                }

                var skelRef = animationAssets.GetSkeletonReference(animator.skeleton);
                if (skelRef.IsFailure || !skelRef.Value.IsCreated)
                {
                    continue;
                }

                ref var skeleton = ref skelRef.Value;
                var boneCount = Math.Min(skeleton.boneCount, (int)animRef.boneCount);
                if (boneCount <= 0)
                {
                    continue;
                }

                AnimatorRuntimeSlot* slot = null;
                if (animationService != null && animRef.runtimeSlotGeneration != 0)
                {
                    slot = animationService.GetSlotPointer(new Handle<AnimatorRuntimeSlot>(animRef.runtimeSlotId, animRef.runtimeSlotGeneration));
                    if (slot != null)
                    {
                        slot->hasRootMotion = 0;
                        slot->rootDeltaPosition = float3.zero;
                        slot->rootDeltaRotation = quaternion.identity;
                    }
                }

                var isPaused = (animator.flags & AnimatorFlags.Paused) != 0;
                var effectiveDt = !isPaused && deltaTime > 0.0f ? deltaTime : 0.0f;

                var hasSpringBones = slot != null && slot->springBones.IsCreated && slot->springBones.Count > 0;
                var controller = (animationService != null && slot != null && slot->controller.IsValid)
                    ? animationService.ResolveController(slot->controller)
                    : null;
                var postProcessor = (animationService != null && slot != null && slot->postProcessor.IsValid)
                    ? animationService.ResolvePostProcessor(slot->postProcessor)
                    : (controller as IAnimPostProcessor);
                var needsCullingCheck = hasCamera != 0 && animationCullingThreshold > 0.0f && cameraProjY > 0.0f && animRef.initialized != 0;
                var needsWorldMatrix = needsCullingCheck || hasSignificance || hasFootIK || hasLookAt || hasSpringBones || postProcessor != null;
                var entityWorld = needsWorldMatrix
                    ? ComputeEntityWorldMatrix(i, hasHierarchy, hierarchies, hasLocalTransform, localTransforms, hasLocalToWorld, localToWorlds)
                    : float4x4.identity;

                if (needsCullingCheck && IsCulledByScreenSize(in animRef, in entityWorld))
                {
                    continue;
                }

                var skipSecondary = false;
                if (hasSignificance && !EvaluateSignificance(entity, ref animRef, ref significances.GetElementUnsafe(i), in entityWorld, slot, effectiveDt, out skipSecondary))
                {
                    continue;
                }

                if (slot != null && slot->accumulatedSkippedDt > 0.0f)
                {
                    effectiveDt += slot->accumulatedSkippedDt;
                    slot->accumulatedSkippedDt = 0.0f;
                }

                using var scratchScope = AllocationManager.CreateStackScope();
                var scratchAlloc = scratchScope.AllocationHandle;
                using var localT = new UnsafeArray<float3>(boneCount, scratchAlloc);
                using var localR = new UnsafeArray<quaternion>(boneCount, scratchAlloc);
                using var localS = new UnsafeArray<float3>(boneCount, scratchAlloc);
                using var modelMats = new UnsafeArray<float3x4>(boneCount, scratchAlloc);
                using var skinMats = new UnsafeArray<float3x4>(boneCount, scratchAlloc);

                var basePose = new PoseView(localT.AsSpan(), localR.AsSpan(), localS.AsSpan());

                EvaluateBasePose(entity, ref animator, ref skeleton, controller, slot, basePose, scratchAlloc, effectiveDt, threadIndex);

                if (animationService != null && slot != null)
                {
                    CompositeActionSlots(entity, in skeleton, slot, basePose, effectiveDt, threadIndex);
                }

                if (slot != null && slot->inertialization.IsCreated)
                {
                    slot->inertialization.ApplyAndUpdate(basePose, effectiveDt);
                }

                var runBuiltInProcedural = !skipSecondary && slot != null && ((hasFootIK && physicsService != null) || hasLookAt || hasSpringBones);
                if (runBuiltInProcedural || (postProcessor != null && slot != null))
                {
                    EvaluateProceduralStage(
                        entity, ref skeleton, in entityWorld,
                        runBuiltInProcedural && hasFootIK, (runBuiltInProcedural && hasFootIK) ? (AnimFootIK*)Unsafe.AsPointer(ref footIKs.GetElementUnsafe(i)) : null,
                        runBuiltInProcedural && hasLookAt, (runBuiltInProcedural && hasLookAt) ? (AnimLookAt*)Unsafe.AsPointer(ref lookAts.GetElementUnsafe(i)) : null,
                        runBuiltInProcedural && hasSpringBones, postProcessor, slot, basePose, modelMats.AsSpan(), scratchAlloc, effectiveDt, threadIndex);
                }

                SubmitGpuSkinData(in skeleton, ref animRef, slot, localT.AsSpan(), localR.AsSpan(), localS.AsSpan(), modelMats.AsSpan(), skinMats.AsSpan(), boneCount);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float4x4 ComputeEntityWorldMatrix(int index, bool hasHierarchy, ReadOnlySpan<Hierarchy> hierarchies, bool hasLocalTransform, ReadOnlySpan<LocalTransform> localTransforms, bool hasLocalToWorld, ReadOnlySpan<LocalToWorld> localToWorlds)
        {
            var isRoot = !hasHierarchy || !hierarchies.GetElementUnsafe(index).parent.IsValid;
            if (isRoot && hasLocalTransform)
            {
                return localTransforms.GetElementUnsafe(index).ToMatrix();
            }
            if (hasLocalToWorld)
            {
                return localToWorlds.GetElementUnsafe(index).matrix;
            }
            if (hasLocalTransform)
            {
                return localTransforms.GetElementUnsafe(index).ToMatrix();
            }
            return float4x4.identity;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsCulledByScreenSize(in AnimatorRef animRef, in float4x4 entityWorld)
        {
            var centerLocal = (animRef.dynamicBoundsMin + animRef.dynamicBoundsMax) * 0.5f;
            var halfExtents = (animRef.dynamicBoundsMax - animRef.dynamicBoundsMin) * 0.5f;
            var dX = entityWorld.c0.xyz * halfExtents.x;
            var dY = entityWorld.c1.xyz * halfExtents.y;
            var dZ = entityWorld.c2.xyz * halfExtents.z;
            var worldRadius = math.sqrt(math.dot(dX, dX) + math.dot(dY, dY) + math.dot(dZ, dZ));
            var centerRWS = math.mul(entityWorld, new float4(centerLocal, 1.0f)).xyz - cameraPosition;
            var zView = math.dot(centerRWS, cameraForward);
            if (zView > worldRadius && math.length(centerRWS) > worldRadius)
            {
                var screenPercentage = (worldRadius * cameraProjY * 100.0f) / zView;
                return screenPercentage <= animationCullingThreshold;
            }
            return false;
        }

        private readonly bool EvaluateSignificance(Entity entity, ref AnimatorRef animRef, ref AnimSignificance sig, in float4x4 entityWorld, AnimatorRuntimeSlot* slot, float effectiveDt, out bool skipSecondary)
        {
            skipSecondary = false;
            if (hasCamera == 0 || animRef.initialized == 0)
            {
                return true;
            }

            var toEntity = entityWorld.c3.xyz - cameraPosition;
            var dist = math.length(toEntity);
            var isBehindCamera = dist > sig.fullRateDistance && math.dot(toEntity, cameraForward) < -0.25f * dist;

            byte stride;
            if (dist >= sig.maxDistance)
            {
                stride = sig.pauseBeyondMaxDistance != 0 ? (byte)0 : (byte)8;
            }
            else if (isBehindCamera || dist >= sig.quarterRateDistance)
            {
                stride = 4;
            }
            else if (dist >= sig.halfRateDistance)
            {
                stride = 2;
            }
            else
            {
                stride = 1;
            }

            sig.currentTickStride = stride;
            skipSecondary = sig.skipSecondaryWhenThrottled != 0 && stride != 1;
            sig.skipSecondaryPasses = skipSecondary ? (byte)1 : (byte)0;

            if (stride == 0)
            {
                return false;
            }

            if (stride > 1)
            {
                var phase = (int)(((uint)entity.ID + (uint)frameIndex) % stride);
                if (phase != 0)
                {
                    if (slot != null)
                    {
                        slot->accumulatedSkippedDt += effectiveDt;
                    }
                    return false;
                }
            }

            return true;
        }

        private readonly void EvaluateBasePose(Entity entity, ref Animator animator, ref Skeleton skeleton, IAnimController? controller, AnimatorRuntimeSlot* slot, PoseView basePose, AllocationHandle scratchAlloc, float effectiveDt, int threadIndex)
        {
            if (controller != null && animationService != null && notifyCollector != null && slot != null)
            {
                var skeletonPtr = (Skeleton*)Unsafe.AsPointer(ref skeleton);
                var evalCtx = new AnimEvalContext(animationService, animationAssets, notifyCollector, entity, effectiveDt * animator.speed, skeletonPtr, slot, basePose, scratchAlloc, threadIndex);
                controller.Evaluate(ref evalCtx);
            }
            else
            {
                EvaluateDirectClip(entity, ref animator, in skeleton, slot, basePose, effectiveDt, threadIndex);
            }
        }

        private readonly void EvaluateDirectClip(Entity entity, ref Animator animator, in Skeleton skeleton, AnimatorRuntimeSlot* slot, PoseView basePose, float effectiveDt, int threadIndex)
        {
            // Emit guaranteed End notifies for any duration notify left open on the previous clip when switching clips mid-window.
            if (slot != null && slot->hasLastClipTime != 0 && slot->lastClip.IsValid && slot->lastClip != animator.clip && notifyCollector != null)
            {
                var prevClipRef = animationAssets.GetClipReference(slot->lastClip);
                if (prevClipRef.IsSuccess && prevClipRef.Value.IsCreated)
                {
                    prevClipRef.Value.EmitActiveNotifyEnds(entity, slot->lastClip, slot->prevClipTime, threadIndex, notifyCollector);
                }
            }

            var prevTime = animator.time;
            if (effectiveDt > 0.0f)
            {
                animator.time += effectiveDt * animator.speed;
            }

            var hasClip = false;
            if (animator.clip.IsValid)
            {
                var clipRef = animationAssets.GetClipReference(animator.clip);
                if (clipRef.IsSuccess && clipRef.Value.IsCreated)
                {
                    ref readonly var clip = ref clipRef.Value;
                    var looping = (animator.flags & AnimatorFlags.Loop) != 0;
                    var isReverse = animator.speed < 0.0f;
                    if (clip.duration > 1e-6f)
                    {
                        if (looping)
                        {
                            animator.time %= clip.duration;
                            if (animator.time < 0.0f)
                            {
                                animator.time += clip.duration;
                            }
                        }
                        else
                        {
                            animator.time = Math.Clamp(animator.time, 0.0f, clip.duration);
                        }
                    }

                    if (slot != null && (slot->lastClip != animator.clip || slot->hasLastClipTime == 0))
                    {
                        prevTime = isReverse ? clip.duration : 0.0f;
                    }

                    clip.SamplePose(in skeleton, animator.time, basePose.Translations, basePose.Rotations, basePose.Scales);

                    if (notifyCollector != null)
                    {
                        clip.EmitNotifiesInRange(entity, prevTime, animator.time, looping, threadIndex, notifyCollector, animator.clip, reverse: isReverse);
                    }

                    if (slot != null && (animator.flags & AnimatorFlags.ApplyRootMotion) != 0)
                    {
                        AnimationPoseMath.ExtractRootMotion(in skeleton, in clip, prevTime, animator.time, looping, basePose, out var rmPos, out var rmRot);
                        slot->rootDeltaPosition = rmPos;
                        slot->rootDeltaRotation = rmRot;
                        slot->hasRootMotion = 1;
                    }

                    if (slot != null)
                    {
                        slot->lastClip = animator.clip;
                        slot->prevClipTime = animator.time;
                        slot->hasLastClipTime = 1;
                    }

                    hasClip = true;
                }
            }

            if (!hasClip)
            {
                if (slot != null)
                {
                    slot->lastClip = default;
                    slot->hasLastClipTime = 0;
                }
                AnimationPoseMath.CopyRefPose(in skeleton, basePose);
            }
        }

        private readonly void CompositeActionSlots(Entity entity, in Skeleton skeleton, AnimatorRuntimeSlot* slot, PoseView basePose, float effectiveDt, int threadIndex)
        {
            if (!slot->actionSlots.IsCreated || slot->actionSlotCount <= 0)
            {
                return;
            }

            var boneCount = basePose.BoneCount;
            using var scratchScope = AllocationManager.CreateStackScope();
            var scratchAlloc = scratchScope.AllocationHandle;
            using var tmpT = new UnsafeArray<float3>(boneCount, scratchAlloc);
            using var tmpR = new UnsafeArray<quaternion>(boneCount, scratchAlloc);
            using var tmpS = new UnsafeArray<float3>(boneCount, scratchAlloc);
            var actionPose = new PoseView(tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan());

            for (var layerIdx = 0; layerIdx < slot->actionSlotCount; layerIdx++)
            {
                ref var actionSlot = ref *AnimatorRuntimeSlot.GetActionSlotPtr(slot, (byte)layerIdx);

                // Flush guaranteed End notifies if this slot was stopped or preempted since last frame.
                if (actionSlot.ConsumePendingInterrupt(out var prevClip, out var prevInterruptTime) && notifyCollector != null)
                {
                    var prevRef = animationAssets.GetClipReference(prevClip);
                    if (prevRef.IsSuccess && prevRef.Value.IsCreated)
                    {
                        prevRef.Value.EmitActiveNotifyEnds(entity, prevClip, prevInterruptTime, threadIndex, notifyCollector);
                    }
                }

                if (!actionSlot.IsActive)
                {
                    continue;
                }

                var activeClipHandle = actionSlot.clip;
                var clipRef = animationAssets.GetClipReference(activeClipHandle);
                if (clipRef.IsFailure || !clipRef.Value.IsCreated)
                {
                    actionSlot.Reset();
                    continue;
                }

                ref readonly var clip = ref clipRef.Value;
                var looping = (actionSlot.flags & AnimActionFlags.Loop) != 0;
                var isReverse = actionSlot.speed < 0.0f;
                if (!actionSlot.Advance(effectiveDt, clip.duration, out var prevTime, out var currTime, out var endedEarly))
                {
                    if (notifyCollector != null && endedEarly)
                    {
                        clip.EmitNotifiesInRange(entity, prevTime, currTime, looping, threadIndex, notifyCollector, activeClipHandle, reverse: isReverse);
                        clip.EmitActiveNotifyEnds(entity, activeClipHandle, currTime, threadIndex, notifyCollector);
                    }
                    continue;
                }

                clip.SamplePose(in skeleton, currTime, actionPose.Translations, actionPose.Rotations, actionPose.Scales);

                if (notifyCollector != null)
                {
                    clip.EmitNotifiesInRange(entity, prevTime, currTime, looping, threadIndex, notifyCollector, activeClipHandle, reverse: isReverse);
                }

                var weight = actionSlot.currentWeight;
                if ((actionSlot.flags & AnimActionFlags.ApplyRootMotion) != 0)
                {
                    AnimationPoseMath.ExtractRootMotion(in skeleton, in clip, prevTime, currTime, looping, actionPose, out var rmPos, out var rmRot);
                    if (slot->hasRootMotion != 0)
                    {
                        slot->rootDeltaPosition = math.lerp(slot->rootDeltaPosition, rmPos, weight);
                        slot->rootDeltaRotation = AnimationPoseMath.NlerpShortest(slot->rootDeltaRotation, rmRot, weight);
                    }
                    else
                    {
                        slot->rootDeltaPosition = rmPos * weight;
                        slot->rootDeltaRotation = AnimationPoseMath.NlerpShortest(quaternion.identity, rmRot, weight);
                        slot->hasRootMotion = 1;
                    }
                }

                var maskSpan = ReadOnlySpan<float>.Empty;
                if (actionSlot.mask.IsValid && animationService != null)
                {
                    var maskRef = animationService.GetBoneMaskReference(actionSlot.mask);
                    if (maskRef.IsSuccess && maskRef.Value.IsCreated)
                    {
                        maskSpan = maskRef.Value.AsSpan();
                    }
                }

                if ((actionSlot.flags & AnimActionFlags.Additive) != 0)
                {
                    var refPose = new ReadOnlyPoseView(
                        skeleton.refTranslations.AsSpan().Slice(0, boneCount),
                        skeleton.refRotations.AsSpan().Slice(0, boneCount),
                        skeleton.refScales.AsSpan().Slice(0, boneCount));
                    AnimationPoseMath.BlendAdditive(basePose, actionPose.AsReadOnly(), refPose, weight, maskSpan);
                }
                else if ((actionSlot.flags & AnimActionFlags.MeshSpaceBlend) != 0)
                {
                    AnimationPoseMath.BlendOverrideMeshSpace(in skeleton, basePose, actionPose.AsReadOnly(), weight, maskSpan);
                }
                else
                {
                    AnimationPoseMath.BlendOverride(basePose, actionPose.AsReadOnly(), weight, maskSpan);
                }
            }
        }

        private readonly void EvaluateProceduralStage(
            Entity entity,
            ref Skeleton skeleton,
            in float4x4 entityWorld,
            bool hasFootIK,
            AnimFootIK* pFootIk,
            bool hasLookAt,
            AnimLookAt* pLookAt,
            bool hasSpringBones,
            IAnimPostProcessor? postProcessor,
            AnimatorRuntimeSlot* slot,
            PoseView basePose,
            Span<float3x4> modelMats,
            AllocationHandle scratchAlloc,
            float effectiveDt,
            int threadIndex)
        {
            var invEntityWorld = math.inverse(entityWorld);
            if (float.IsNaN(invEntityWorld.c0.x))
            {
                return;
            }

            // Compute model-space pose once and incrementally refresh only touched subtrees across Foot IK, LookAt, Spring Bones, and custom post-processors.
            using var modelRots = new UnsafeArray<quaternion>(basePose.BoneCount, scratchAlloc);
            AnimationIK.ComputeModelPose(in skeleton, basePose.AsReadOnly(), modelMats, modelRots.AsSpan());

            if (hasFootIK && pFootIk != null && physicsService != null)
            {
                AnimationIK.EvaluateFootIK(world, physicsService, entity, in skeleton, in entityWorld, in invEntityWorld, ref *pFootIk, ref slot->ikState, basePose, modelMats, modelRots.AsSpan(), effectiveDt);
            }

            if (hasLookAt && pLookAt != null)
            {
                EvaluateLookAtComponent(in skeleton, in invEntityWorld, ref *pLookAt, ref slot->ikState, basePose, modelMats, modelRots.AsSpan(), effectiveDt);
            }

            if (hasSpringBones)
            {
                for (var s = 0; s < slot->springBones.Count; s++)
                {
                    AnimationIK.StepSpringBoneCached(in skeleton, in entityWorld, in invEntityWorld, basePose, modelMats, modelRots.AsSpan(), ref slot->springBones[s], effectiveDt, worldGravity);
                }
            }

            if (postProcessor != null)
            {
                var skelPtr = (Skeleton*)Unsafe.AsPointer(ref skeleton);
                var postCtx = new AnimPostContext(notifyCollector, entity, effectiveDt, skelPtr, slot, basePose, modelMats, modelRots.AsSpan(), in entityWorld, in invEntityWorld, scratchAlloc, threadIndex);
                postProcessor.EvaluatePost(ref postCtx);
            }
        }

        private readonly void EvaluateLookAtComponent(in Skeleton skeleton, in float4x4 invEntityWorld, ref AnimLookAt lookAt, ref ProceduralIKRuntimeState state, PoseView basePose, Span<float3x4> modelMats, Span<quaternion> modelRots, float effectiveDt)
        {
            if (lookAt.weight <= 1e-4f)
            {
                return;
            }

            if (lookAt.bone0Index < 0 && lookAt.bone0Hash != 0ul) lookAt.bone0Index = (short)skeleton.FindBoneIndex(lookAt.bone0Hash);
            if (lookAt.bone1Index < 0 && lookAt.bone1Hash != 0ul) lookAt.bone1Index = (short)skeleton.FindBoneIndex(lookAt.bone1Hash);
            if (lookAt.bone2Index < 0 && lookAt.bone2Hash != 0ul) lookAt.bone2Index = (short)skeleton.FindBoneIndex(lookAt.bone2Hash);

            Span<int> bones = stackalloc int[3];
            Span<float> weights = stackalloc float[3];
            var count = 0;
            if (lookAt.bone0Index >= 0 && lookAt.bone0Weight > 1e-4f) { bones[count] = lookAt.bone0Index; weights[count] = lookAt.bone0Weight; count++; }
            if (lookAt.bone1Index >= 0 && lookAt.bone1Weight > 1e-4f) { bones[count] = lookAt.bone1Index; weights[count] = lookAt.bone1Weight; count++; }
            if (lookAt.bone2Index >= 0 && lookAt.bone2Weight > 1e-4f) { bones[count] = lookAt.bone2Index; weights[count] = lookAt.bone2Weight; count++; }
            if (count == 0)
            {
                return;
            }

            var targetWorld = lookAt.worldTarget;
            if (lookAt.targetEntity.IsValid && lookAtTargetPositions.IsCreated && lookAtTargetPositions.TryGetValue(lookAt.targetEntity, out var resolvedPos))
            {
                targetWorld = resolvedPos;
            }
            targetWorld += lookAt.targetOffset;

            var targetModel = math.mul(invEntityWorld, new float4(targetWorld, 1.0f)).xyz;
            AnimationIK.SolveLookAtCached(
                in skeleton,
                basePose,
                modelMats,
                modelRots,
                bones[..count],
                weights[..count],
                targetModel,
                lookAt.modelForwardAxis,
                lookAt.maxYawRad,
                lookAt.maxPitchRad,
                lookAt.weight,
                ref state.smoothedLookDirModel,
                ref state.lookAtInitialized,
                lookAt.smoothSpeed,
                effectiveDt,
                lookAt.fadeOutYawRad);
        }

        private readonly void SubmitGpuSkinData(in Skeleton skeleton, ref AnimatorRef animRef, AnimatorRuntimeSlot* slot, ReadOnlySpan<float3> localT, ReadOnlySpan<quaternion> localR, ReadOnlySpan<float3> localS, Span<float3x4> modelMats, Span<float3x4> skinMats, int boneCount)
        {
            AnimationClip.EvaluateSkinMatrices(in skeleton, localT, localR, localS, modelMats, skinMats, out var boundsMin, out var boundsMax);

            if (slot != null && slot->modelMatrices.IsCreated && slot->boneCount >= boneCount)
            {
                modelMats.CopyTo(slot->modelMatrices.AsSpan().Slice(0, boneCount));
                slot->hasModelMatrices = 1;
            }

            var isFirstFrame = animRef.initialized == 0;
            var prevParity = animRef.activeBufferParity;
            var currParity = isFirstFrame ? (byte)0 : (byte)(prevParity ^ 1);

            animRef.activeBufferParity = currParity;
            animRef.initialized = 1;
            animRef.dynamicBoundsMin = boundsMin;
            animRef.dynamicBoundsMax = boundsMax;

            if (payload != null && animRef.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE)
            {
                var currOffset = animRef.boneBaseOffset + (uint)(currParity * boneCount);
                var prevOffset = isFirstFrame ? currOffset : (animRef.boneBaseOffset + (uint)(prevParity * boneCount));
                var otherOffset = animRef.boneBaseOffset + (uint)((currParity ^ 1) * boneCount);

                var skinData = new SkinInstanceData
                {
                    currBonePaletteOffset = currOffset,
                    prevBonePaletteOffset = prevOffset,
                    dynamicBoundsMin = boundsMin,
                    boundsInflation = 0.0f,
                    dynamicBoundsMax = boundsMax,
                    flags = 0u,
                };

                payload.EnqueueSkinUpdate(animRef.skinInstanceIndex, in skinData, currOffset, skinMats, duplicateToSecondBuffer: isFirstFrame, secondBoneOffset: otherOffset);
            }
        }
    }

    private RenderEngine? _renderEngine;
    private AnimationService? _animationService;
    private PhysicsService? _physicsService;
    private AnimationAssetStore? _animationAssets;
    private Identifier<EntityQuery> _evalQueryID;
    private Identifier<EntityQuery> _lookAtQueryID;
    private Identifier<EntityQuery> _cameraQueryID;
    // TODO: Replace with ComponentLookup<LocalToWorld> / ComponentLookup<LocalTransform> once ECS auto-parallel RW tracking lands (see docs/specs/ecs_auto_parallel_scheduler_spec.md).
    private UnsafeHashMap<Entity, float3> _lookAtTargetPositions;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        if (systemAPI.World.HasService<RenderEngine>())
        {
            _renderEngine = systemAPI.World.GetService<RenderEngine>();
        }

        if (systemAPI.World.HasService<PhysicsService>())
        {
            _physicsService = systemAPI.World.GetService<PhysicsService>();
        }

        if (systemAPI.World.HasService<AnimationService>())
        {
            _animationService = systemAPI.World.GetService<AnimationService>();
            _animationAssets = _animationService.Assets;
        }
        else if (systemAPI.World.HasService<AssetManager>())
        {
            _animationAssets = systemAPI.World.GetService<AssetManager>().AnimationAssets;
        }

        _evalQueryID = QueryBuilder.New()
            .WithAll<Animator, AnimatorRef>()
            .Build(systemAPI.World);

        _lookAtQueryID = QueryBuilder.New()
            .WithAll<Animator, AnimatorRef, AnimLookAt>()
            .Build(systemAPI.World);

        _cameraQueryID = QueryBuilder.New()
            .WithAll<Camera, LocalToWorld>()
            .Build(systemAPI.World);

        _lookAtTargetPositions = new UnsafeHashMap<Entity, float3>(16, AllocationHandle.Persistent);

        RequireQueryForUpdate(_evalQueryID);
    }

    protected override void OnCleanup(scoped in SystemAPI systemAPI)
    {
        if (_lookAtTargetPositions.IsCreated)
        {
            _lookAtTargetPositions.Dispose();
        }
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        if (_animationAssets == null)
        {
            return;
        }

        // Select the primary active camera for URO distance/frustum throttling (prefer swapchain camera, then highest priority).
        var camPos = float3.zero;
        var camFwd = new float3(0.0f, 0.0f, 1.0f);
        var camProjY = 0.0f;
        byte hasCamera = 0;
        var bestIsSwapChain = false;
        var bestPriority = int.MinValue;
        ref var camQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_cameraQueryID);
        foreach (var chunk in camQuery.GetChunkIterator())
        {
            var cameras = chunk.GetComponentData<Camera>();
            var ltws = chunk.GetComponentData<LocalToWorld>();
            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var cam = ref cameras.GetElementUnsafe(i);
                var isSwapChain = cam.swapChainIndex >= 0;
                if (hasCamera == 0 || (isSwapChain && !bestIsSwapChain) || (isSwapChain == bestIsSwapChain && cam.priority > bestPriority))
                {
                    ref readonly var ltw = ref ltws.GetElementUnsafe(i);
                    camPos = ltw.matrix.c3.xyz;
                    var fwd = ltw.matrix.c2.xyz;
                    camFwd = math.lengthsq(fwd) > 1e-6f ? math.normalize(fwd) : new float3(0.0f, 0.0f, 1.0f);
                    camProjY = cam.sensorSize.y > 1e-5f ? (2.0f * cam.focalLength) / cam.sensorSize.y : 0.0f;
                    bestIsSwapChain = isSwapChain;
                    bestPriority = cam.priority;
                    hasCamera = 1;
                }
            }
        }

        // Pre-resolve AnimLookAt.targetEntity world positions on the main thread so worker jobs never touch EntityManager.
        _lookAtTargetPositions.Clear();
        var em = systemAPI.World.EntityManager;
        ref var lookAtQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_lookAtQueryID);
        foreach (var chunk in lookAtQuery.GetChunkIterator())
        {
            var lookAts = chunk.GetComponentData<AnimLookAt>();
            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var target = lookAts.GetElementUnsafe(i).targetEntity;
                if (!target.IsValid || _lookAtTargetPositions.ContainsKey(target) || !em.Exists(target))
                {
                    continue;
                }

                if (em.HasComponent<LocalToWorld>(target))
                {
                    _lookAtTargetPositions[target] = em.GetComponent<LocalToWorld>(target).matrix.c3.xyz;
                }
                else if (em.HasComponent<LocalTransform>(target))
                {
                    _lookAtTargetPositions[target] = em.GetComponent<LocalTransform>(target).position;
                }
            }
        }

        // Flush deferred service commands and ensure runtime slot bone capacities on the main thread before parallel evaluation.
        _animationService?.FlushPendingCommands();
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_evalQueryID);
        if (_animationService != null)
        {
            foreach (var chunk in query.GetChunkIterator())
            {
                var animators = chunk.GetComponentData<Animator>();
                var animRefs = chunk.GetComponentData<AnimatorRef>();
                for (var i = 0; i < chunk.EntityCount; i++)
                {
                    ref readonly var animRef = ref animRefs.GetElementUnsafe(i);
                    if (animRef.runtimeSlotGeneration == 0)
                    {
                        continue;
                    }

                    var slot = _animationService.GetSlotPointer(new Handle<AnimatorRuntimeSlot>(animRef.runtimeSlotId, animRef.runtimeSlotGeneration));
                    if (slot != null && slot->boneCount != animRef.boneCount)
                    {
                        slot->EnsureBoneCapacity(animRef.boneCount);
                    }
                }
            }
        }

        var worldGravity = (_physicsService != null && _physicsService.HasWorld(systemAPI.World))
            ? _physicsService.GetGravity(systemAPI.World)
            : new float3(0.0f, -9.81f, 0.0f);

        var payload = _renderEngine != null ? (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex) : null;
        var animationCullingThreshold = (_renderEngine?.RenderPipeline as GhostRenderPipeline)?.Settings.AnimationCullingThreshold ?? 0.0f;

        var job = new EvaluateChunkJob
        {
            world = systemAPI.World,
            animationService = _animationService,
            physicsService = _physicsService,
            notifyCollector = _animationService?.GetOrCreateNotifyCollector(systemAPI.World),
            animationAssets = _animationAssets,
            payload = payload,
            lookAtTargetPositions = _lookAtTargetPositions,
            cameraPosition = camPos,
            cameraForward = camFwd,
            cameraProjY = camProjY,
            animationCullingThreshold = animationCullingThreshold,
            worldGravity = worldGravity,
            frameIndex = systemAPI.Time.FrameIndex,
            hasCamera = hasCamera,
            deltaTime = systemAPI.Time.DeltaTime,
        };

        _animationService?.BeginEvaluation();
        try
        {
            var jobHandle = query.ScheduleChunkParallel(job, 1, parentJob: systemAPI.SelfJobHandle);
            if (!systemAPI.SelfJobHandle.IsValid && jobHandle.IsValid)
            {
                systemAPI.World.JobScheduler.Wait(jobHandle);
            }
        }
        finally
        {
            _animationService?.EndEvaluation();
        }
    }
}
