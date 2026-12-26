using Ghost.Core;
using Ghost.Engine.Animation;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Utilities;

namespace Ghost.Engine.Systems;

internal sealed class AnimationCleanupSystem : SystemBase
{
    private RenderEngine? _renderEngine;
    private AnimationService? _animationService;
    private Identifier<EntityQuery> _cleanupQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        if (systemAPI.World.HasService<RenderEngine>())
        {
            _renderEngine = systemAPI.World.GetService<RenderEngine>();
        }
        if (systemAPI.World.HasService<AnimationService>())
        {
            _animationService = systemAPI.World.GetService<AnimationService>();
        }

        _cleanupQueryID = QueryBuilder.New()
            .WithAll<AnimatorRef>()
            .WithAbsent<Animator>()
            .Build(systemAPI.World);

        RequireQueryForUpdate(_cleanupQueryID);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var payload = _renderEngine != null ? (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex) : null;
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_cleanupQueryID);

        foreach (var chunk in query.GetChunkIterator())
        {
            var refs = chunk.GetComponentData<AnimatorRef>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var animRef = ref refs.GetElementUnsafe(i);
                var entity = entities.GetElementUnsafe(i);

                if (payload != null && animRef.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE)
                {
                    payload.ReleaseSkinInstance(animRef.skinInstanceIndex);
                }

                if (_animationService != null)
                {
                    var slotHandle = animRef.runtimeSlotGeneration != 0
                        ? new Handle<AnimatorRuntimeSlot>(animRef.runtimeSlotId, animRef.runtimeSlotGeneration)
                        : Handle<AnimatorRuntimeSlot>.Invalid;
                    _animationService.ReleaseEntitySlot(systemAPI.World, entity, slotHandle);
                }

                systemAPI.EntityCommandBuffer.RemoveComponent<AnimatorRef>(entity);
            }
        }
    }

    protected override void OnCleanup(scoped in SystemAPI systemAPI)
    {
        _animationService?.CleanupWorld(systemAPI.World);
    }
}
