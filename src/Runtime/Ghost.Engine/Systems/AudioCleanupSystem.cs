using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Stops and releases active voices for entities whose <see cref="AudioSource"/> component was removed.
/// </summary>
public sealed class AudioCleanupSystem : SystemBase
{
    private AudioService _audioService = null!;
    private Identifier<EntityQuery> _orphanedQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _audioService = systemAPI.World.GetService<AudioService>();

        _orphanedQueryID = QueryBuilder.New()
            .WithAll<AudioSourceRef>()
            .WithAbsent<AudioSource>()
            .Build(systemAPI.World);
    }

    protected override bool ShouldUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_orphanedQueryID);
        return query.HasMatchingEntity();
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_orphanedQueryID);

        foreach (var chunk in query.GetChunkIterator())
        {
            var entities = chunk.GetEntities();
            var refs = chunk.GetComponentData<AudioSourceRef>();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                if (refs[i].stopOnDestroy != 0 && refs[i].voice.IsValid)
                {
                    _audioService.Stop(refs[i].voice);
                }

                systemAPI.EntityCommandBuffer.RemoveComponent<AudioSourceRef>(entities[i]);
            }
        }
    }
}
