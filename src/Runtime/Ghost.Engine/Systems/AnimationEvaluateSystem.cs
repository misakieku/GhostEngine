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
        public float3 cameraPosition;
        public float3 cameraForward;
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
                        slot->EnsureBoneCapacity(boneCount);
                        slot->hasRootMotion = 0;
                        slot->rootDeltaPosition = float3.zero;
                        slot->rootDeltaRotation = quaternion.identity;
                    }
                }

                var isPaused = (animator.flags & AnimatorFlags.Paused) != 0;
                var effectiveDt = !isPaused && deltaTime > 0.0f ? deltaTime : 0.0f;

                var needsWorldMatrix = hasSignificance || hasFootIK || hasLookAt || (slot != null && slot->springBones.IsCreated && slot->springBones.Count > 0);
                var entityWorld = float4x4.identity;
                if (needsWorldMatrix)
                {
                    var isRoot = !hasHierarchy || !hierarchies.GetElementUnsafe(i).parent.IsValid;
                    if (isRoot && hasLocalTransform)
                    {
                        entityWorld = localTransforms.GetElementUnsafe(i).ToMatrix();
                    }
                    else if (hasLocalToWorld)
                    {
                        entityWorld = localToWorlds.GetElementUnsafe(i).matrix;
                    }
                    else if (hasLocalTransform)
                    {
                        entityWorld = localTransforms.GetElementUnsafe(i).ToMatrix();
                    }
                }

                // Evaluate Significance / URO tick throttling (never skip frame 0 initialization).
                var skipSecondary = false;
                if (hasSignificance && hasCamera != 0 && animRef.initialized != 0)
                {
                    ref var sig = ref significances.GetElementUnsafe(i);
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
                        continue;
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
                            continue;
                        }
                    }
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

                // Evaluate base pose via code-first IAnimController or direct Animator.clip playback.
                var controller = (animationService != null && slot != null && slot->controller.IsValid)
                    ? animationService.ResolveController(slot->controller)
                    : null;

                if (controller != null && animationService != null && notifyCollector != null && slot != null)
                {
                    var skeletonPtr = (Skeleton*)Unsafe.AsPointer(ref skeleton);
                    var evalCtx = new AnimEvalContext(animationService, animationAssets, notifyCollector, entity, effectiveDt * animator.speed, skeletonPtr, slot, basePose, threadIndex);
                    controller.Evaluate(ref evalCtx);
                }
                else
                {
                    EvaluateDirectClip(entity, ref animator, in skeleton, slot, basePose, effectiveDt, threadIndex);
                }

                // Composite active montage-style action slots (FullBody -> UpperBody -> LowerBody -> Additive).
                if (animationService != null && slot != null)
                {
                    CompositeActionSlots(entity, in skeleton, slot, basePose, effectiveDt, threadIndex);
                }

                // Apply C2-continuous inertialization smoothing over any requested pose cut.
                if (slot != null && slot->inertialization.IsCreated)
                {
                    slot->inertialization.ApplyAndUpdate(basePose, effectiveDt);
                }

                // Procedural & IK post-processing stage (Foot IK -> LookAt -> Spring Bones), skipped automatically by URO at distance.
                if (!skipSecondary)
                {
                    if (hasFootIK && physicsService != null && slot != null)
                    {
                        ref var footIk = ref footIKs.GetElementUnsafe(i);
                        AnimationIK.EvaluateFootIK(world, physicsService, entity, in skeleton, in entityWorld, ref footIk, ref slot->ikState, basePose, effectiveDt);
                    }

                    if (hasLookAt && slot != null)
                    {
                        ref var lookAt = ref lookAts.GetElementUnsafe(i);
                        EvaluateLookAtComponent(in skeleton, in entityWorld, ref lookAt, ref slot->ikState, basePose, effectiveDt);
                    }

                    if (slot != null && slot->springBones.IsCreated && slot->springBones.Count > 0)
                    {
                        for (var s = 0; s < slot->springBones.Count; s++)
                        {
                            AnimationIK.StepSpringBone(in skeleton, in entityWorld, basePose, ref slot->springBones[s], effectiveDt);
                        }
                    }
                }

                AnimationClip.EvaluateSkinMatrices(in skeleton, localT.AsSpan(), localR.AsSpan(), localS.AsSpan(), modelMats.AsSpan(), skinMats.AsSpan(), out var boundsMin, out var boundsMax);

                if (slot != null && slot->modelMatrices.IsCreated && slot->boneCount >= boneCount)
                {
                    modelMats.AsSpan().CopyTo(slot->modelMatrices.AsSpan().Slice(0, boneCount));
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

                    payload.EnqueueSkinUpdate(animRef.skinInstanceIndex, in skinData, currOffset, skinMats.AsSpan(), duplicateToSecondBuffer: isFirstFrame, secondBoneOffset: otherOffset);
                }
            }
        }

        private readonly void EvaluateDirectClip(Entity entity, ref Animator animator, in Skeleton skeleton, AnimatorRuntimeSlot* slot, PoseView basePose, float effectiveDt, int threadIndex)
        {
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
                        prevTime = 0.0f;
                    }

                    clip.SamplePose(in skeleton, animator.time, basePose.Translations, basePose.Rotations, basePose.Scales);

                    if (notifyCollector != null)
                    {
                        clip.EmitNotifiesInRange(entity, prevTime, animator.time, looping, threadIndex, notifyCollector);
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
                AnimationPoseMath.CopyRefPose(in skeleton, basePose);
            }
        }

        private readonly void CompositeActionSlots(Entity entity, in Skeleton skeleton, AnimatorRuntimeSlot* slot, PoseView basePose, float effectiveDt, int threadIndex)
        {
            var boneCount = basePose.BoneCount;
            using var scratchScope = AllocationManager.CreateStackScope();
            var scratchAlloc = scratchScope.AllocationHandle;
            using var tmpT = new UnsafeArray<float3>(boneCount, scratchAlloc);
            using var tmpR = new UnsafeArray<quaternion>(boneCount, scratchAlloc);
            using var tmpS = new UnsafeArray<float3>(boneCount, scratchAlloc);
            var actionPose = new PoseView(tmpT.AsSpan(), tmpR.AsSpan(), tmpS.AsSpan());

            for (var layerIdx = 0; layerIdx < (int)AnimSlotLayer.Count; layerIdx++)
            {
                ref var actionSlot = ref *AnimatorRuntimeSlot.GetActionSlotPtr(slot, (AnimSlotLayer)layerIdx);
                if (!actionSlot.IsActive)
                {
                    continue;
                }

                var clipRef = animationAssets.GetClipReference(actionSlot.clip);
                if (clipRef.IsFailure || !clipRef.Value.IsCreated)
                {
                    actionSlot.Reset();
                    continue;
                }

                ref readonly var clip = ref clipRef.Value;
                if (!actionSlot.Advance(effectiveDt, clip.duration, out var prevTime, out var currTime))
                {
                    continue;
                }

                clip.SamplePose(in skeleton, currTime, actionPose.Translations, actionPose.Rotations, actionPose.Scales);

                var looping = (actionSlot.flags & AnimActionFlags.Loop) != 0;
                if (notifyCollector != null)
                {
                    clip.EmitNotifiesInRange(entity, prevTime, currTime, looping, threadIndex, notifyCollector);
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
        private readonly void EvaluateLookAtComponent(in Skeleton skeleton, in float4x4 entityWorld, ref AnimLookAt lookAt, ref ProceduralIKRuntimeState state, PoseView basePose, float effectiveDt)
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
            if (lookAt.targetEntity.IsValid)
            {
                var em = world.EntityManager;
                if (em.Exists(lookAt.targetEntity))
                {
                    if (em.HasComponent<LocalToWorld>(lookAt.targetEntity))
                    {
                        targetWorld = em.GetComponent<LocalToWorld>(lookAt.targetEntity).matrix.c3.xyz;
                    }
                    else if (em.HasComponent<LocalTransform>(lookAt.targetEntity))
                    {
                        targetWorld = em.GetComponent<LocalTransform>(lookAt.targetEntity).position;
                    }
                }
            }
            targetWorld += lookAt.targetOffset;

            var invEntityWorld = math.inverse(entityWorld);
            if (float.IsNaN(invEntityWorld.c0.x))
            {
                return;
            }

            var targetModel = math.mul(invEntityWorld, new float4(targetWorld, 1.0f)).xyz;
            AnimationIK.SolveLookAt(
                in skeleton,
                basePose,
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
                effectiveDt);
        }
    }

    private RenderEngine? _renderEngine;
    private AnimationService? _animationService;
    private PhysicsService? _physicsService;
    private AnimationAssetStore? _animationAssets;
    private Identifier<EntityQuery> _evalQueryID;
    private Identifier<EntityQuery> _cameraQueryID;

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

        _cameraQueryID = QueryBuilder.New()
            .WithAll<Camera, LocalToWorld>()
            .Build(systemAPI.World);

        RequireQueryForUpdate(_evalQueryID);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        if (_animationAssets == null)
        {
            return;
        }

        var camPos = float3.zero;
        var camFwd = new float3(0.0f, 0.0f, 1.0f);
        byte hasCamera = 0;
        ref var camQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_cameraQueryID);
        foreach (var chunk in camQuery.GetChunkIterator())
        {
            if (chunk.EntityCount > 0)
            {
                ref readonly var ltw = ref chunk.GetComponentData<LocalToWorld>().GetElementUnsafe(0);
                camPos = ltw.matrix.c3.xyz;
                var fwd = ltw.matrix.c2.xyz;
                camFwd = math.lengthsq(fwd) > 1e-6f ? math.normalize(fwd) : new float3(0.0f, 0.0f, 1.0f);
                hasCamera = 1;
                break;
            }
        }

        var payload = _renderEngine != null ? (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex) : null;
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_evalQueryID);

        var job = new EvaluateChunkJob
        {
            world = systemAPI.World,
            animationService = _animationService,
            physicsService = _physicsService,
            notifyCollector = _animationService?.GetOrCreateNotifyCollector(systemAPI.World),
            animationAssets = _animationAssets,
            payload = payload,
            cameraPosition = camPos,
            cameraForward = camFwd,
            frameIndex = systemAPI.Time.FrameIndex,
            hasCamera = hasCamera,
            deltaTime = systemAPI.Time.DeltaTime,
        };

        var jobHandle = query.ScheduleChunkParallel(job, 1, parentJob: systemAPI.SelfJobHandle);
        if (!systemAPI.SelfJobHandle.IsValid && jobHandle.IsValid)
        {
            systemAPI.World.JobScheduler.Wait(jobHandle);
        }
    }
}
