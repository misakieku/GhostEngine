using Ghost.Core;
using Ghost.Engine.Animation;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Utilities;

namespace Ghost.Engine.Systems;

[UpdateAfter<AnimationCleanupSystem>]
internal sealed class AnimationBuildSystem : SystemBase
{
    private RenderEngine? _renderEngine;
    private AnimationService? _animationService;
    private AnimationAssetStore? _animationAssets;
    private Identifier<EntityQuery> _buildQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        if (systemAPI.World.HasService<RenderEngine>())
        {
            _renderEngine = systemAPI.World.GetService<RenderEngine>();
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

        _buildQueryID = QueryBuilder.New()
            .WithAll<Animator>()
            .WithAbsent<AnimatorRef>()
            .Build(systemAPI.World);

        RequireQueryForUpdate(_buildQueryID);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        if (_animationAssets == null)
        {
            return;
        }

        var payload = _renderEngine != null ? (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex) : null;
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_buildQueryID);

        foreach (var chunk in query.GetChunkIterator())
        {
            var animators = chunk.GetComponentData<Animator>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var animator = ref animators.GetElementUnsafe(i);
                var entity = entities.GetElementUnsafe(i);

                if (animator.skeleton.IsInvalid)
                {
                    continue;
                }

                var skelRef = _animationAssets.GetSkeletonReference(animator.skeleton);
                if (skelRef.IsFailure || !skelRef.Value.IsCreated)
                {
                    continue;
                }

                var boneCount = skelRef.Value.boneCount;
                if (boneCount <= 0 || boneCount > ushort.MaxValue)
                {
                    Logger.Error($"Skeleton bone count {boneCount} on entity {entity.ID} is out of valid range [1, {ushort.MaxValue}].");
                    continue;
                }

                var skinInstanceIndex = GPUSkinManager.INVALID_SKIN_INSTANCE;
                var boneBaseOffset = 0u;
                if (payload != null && !payload.AllocateSkinInstance(boneCount, out skinInstanceIndex, out boneBaseOffset))
                {
                    continue;
                }

                var runtimeSlotId = -1;
                var runtimeSlotGen = 0;
                if (_animationService != null)
                {
                    var slotHandle = _animationService.BindEntitySlot(systemAPI.World, entity, boneCount);
                    runtimeSlotId = slotHandle.ID;
                    runtimeSlotGen = slotHandle.Generation;
                }

                systemAPI.EntityCommandBuffer.AddComponent(entity, new AnimatorRef
                {
                    skinInstanceIndex = skinInstanceIndex,
                    boneBaseOffset = boneBaseOffset,
                    runtimeSlotId = runtimeSlotId,
                    runtimeSlotGeneration = runtimeSlotGen,
                    boneCount = (ushort)boneCount,
                    activeBufferParity = 0,
                    initialized = 0,
                });
            }
        }
    }
}
