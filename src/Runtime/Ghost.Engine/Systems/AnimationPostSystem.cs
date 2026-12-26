using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Engine.Animation;
using Ghost.Engine.Components;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Utilities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Post-evaluation animation synchronization pass: merges parallel notify buckets, publishes per-frame
/// <see cref="RootMotionDelta"/> components, and updates <see cref="BoneAttachment"/> transforms before <see cref="TransformSystemGroup"/>.
/// </summary>
[UpdateAfter<AnimationEvaluateSystem>]
internal sealed unsafe class AnimationPostSystem : SystemBase
{
    private AnimationService? _animationService;
    private Identifier<EntityQuery> _animatorQueryID;
    private Identifier<EntityQuery> _attachmentQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        if (systemAPI.World.HasService<AnimationService>())
        {
            _animationService = systemAPI.World.GetService<AnimationService>();
        }

        _animatorQueryID = QueryBuilder.New()
            .WithAll<Animator, AnimatorRef>()
            .Build(systemAPI.World);

        _attachmentQueryID = QueryBuilder.New()
            .WithAll<BoneAttachment, LocalTransform>()
            .Build(systemAPI.World);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        if (_animationService == null)
        {
            return;
        }

        _animationService.MergeAndSwapNotifies(systemAPI.World);
        PublishRootMotionDeltas(systemAPI);
        UpdateBoneAttachments(systemAPI);
    }

    private void PublishRootMotionDeltas(scoped in SystemUpdateAPI systemAPI)
    {
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_animatorQueryID);
        var entityMgr = systemAPI.World.EntityManager;

        foreach (var chunk in query.GetChunkIterator())
        {
            var animRefs = chunk.GetComponentData<AnimatorRef>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var animRef = ref animRefs.GetElementUnsafe(i);
                if (animRef.runtimeSlotGeneration == 0)
                {
                    continue;
                }

                var slot = _animationService!.GetSlotPointer(new Handle<AnimatorRuntimeSlot>(animRef.runtimeSlotId, animRef.runtimeSlotGeneration));
                if (slot == null)
                {
                    continue;
                }

                var entity = entities.GetElementUnsafe(i);
                var hasComp = entityMgr.HasComponent<RootMotionDelta>(entity);

                if (slot->hasRootMotion != 0)
                {
                    var delta = new RootMotionDelta
                    {
                        deltaPosition = slot->rootDeltaPosition,
                        deltaRotation = slot->rootDeltaRotation,
                        valid = 1,
                    };

                    if (hasComp)
                    {
                        entityMgr.GetComponent<RootMotionDelta>(entity) = delta;
                    }
                    else
                    {
                        systemAPI.EntityCommandBuffer.AddComponent(entity, delta);
                    }
                }
                else if (hasComp)
                {
                    entityMgr.GetComponent<RootMotionDelta>(entity) = RootMotionDelta.Identity;
                }
            }
        }
    }

    private void UpdateBoneAttachments(scoped in SystemUpdateAPI systemAPI)
    {
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_attachmentQueryID);
        var entityMgr = systemAPI.World.EntityManager;

        foreach (var chunk in query.GetChunkIterator())
        {
            var attachments = chunk.GetComponentDataRW<BoneAttachment>();
            var transforms = chunk.GetComponentDataRW<LocalTransform>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref var att = ref attachments.GetElementUnsafe(i);
                if (!entityMgr.Exists(att.target))
                {
                    continue;
                }

                if (!_animationService!.TryGetSocketModelTransform(systemAPI.World, att.target, att.socketOrBoneNameHash, ref att.cachedBoneIndex, out var socketModelMat))
                {
                    continue;
                }

                var localOffset = AffineMatrix3x4.FromTRS(att.localPosition, att.localRotation, att.localScale);
                var combinedModel = AffineMatrix3x4.Multiply(in socketModelMat, in localOffset);
                var combinedMat4 = AffineMatrix3x4.ToFloat4x4(in combinedModel);

                var entity = entities.GetElementUnsafe(i);
                var isDirectChildOfTarget = entityMgr.HasComponent<Hierarchy>(entity) && entityMgr.GetComponent<Hierarchy>(entity).parent == att.target;

                float4x4 finalLocalMat;
                if (isDirectChildOfTarget)
                {
                    // TransformSystemGroup will multiply by target's LocalToWorld right after AnimationSystemGroup.
                    finalLocalMat = combinedMat4;
                }
                else
                {
                    var targetWorld = ResolveTargetWorldMatrix(entityMgr, att.target);
                    finalLocalMat = math.mul(targetWorld, combinedMat4);
                }

                finalLocalMat.GetTRS(out var pos, out var rot, out var scale);
                ref var lt = ref transforms.GetElementUnsafe(i);
                lt.position = pos;
                lt.rotation = rot;
                lt.scale = scale;
            }
        }
    }

    private static float4x4 ResolveTargetWorldMatrix(EntityManager entityMgr, Entity target)
    {
        var isRoot = !entityMgr.HasComponent<Hierarchy>(target) || !entityMgr.GetComponent<Hierarchy>(target).parent.IsValid;
        if (isRoot && entityMgr.HasComponent<LocalTransform>(target))
        {
            return entityMgr.GetComponent<LocalTransform>(target).ToMatrix();
        }
        if (entityMgr.HasComponent<LocalToWorld>(target))
        {
            return entityMgr.GetComponent<LocalToWorld>(target).matrix;
        }
        if (entityMgr.HasComponent<LocalTransform>(target))
        {
            return entityMgr.GetComponent<LocalTransform>(target).ToMatrix();
        }
        return float4x4.identity;
    }
}
