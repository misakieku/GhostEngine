using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.Physics;
using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Destroys runtime physics bodies and character controllers whose authoring components were removed or whose entities were destroyed.
/// </summary>
public sealed class PhysicsCleanupSystem : SystemBase
{
    private PhysicsService _physicsService = null!;
    private Identifier<EntityQuery> _bodyCleanupQueryID;
    private Identifier<EntityQuery> _characterCleanupQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _physicsService = systemAPI.World.GetService<PhysicsService>();

        _bodyCleanupQueryID = QueryBuilder.New()
            .WithAll<PhysicsBodyRef>()
            .WithAbsent<PhysicsCollider>()
            .Build(systemAPI.World);

        _characterCleanupQueryID = QueryBuilder.New()
            .WithAll<PhysicsCharacterRef>()
            .WithAbsent<CharacterController>()
            .Build(systemAPI.World);
    }

    protected override bool ShouldUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var bodyQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_bodyCleanupQueryID);
        if (bodyQuery.HasMatchingEntity())
        {
            return true;
        }

        ref var charQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_characterCleanupQueryID);
        return charQuery.HasMatchingEntity();
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var bodyQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_bodyCleanupQueryID);
        foreach (var chunk in bodyQuery.GetChunkIterator())
        {
            var bodyRefs = chunk.GetComponentData<PhysicsBodyRef>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                if (bodyRefs[i].IsValid)
                {
                    _physicsService.DestroyBody(systemAPI.World, bodyRefs[i].bodyId);
                }

                systemAPI.EntityCommandBuffer.RemoveComponent<PhysicsBodyRef>(entities[i]);
            }
        }

        ref var charQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_characterCleanupQueryID);
        foreach (var chunk in charQuery.GetChunkIterator())
        {
            var charRefs = chunk.GetComponentData<PhysicsCharacterRef>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                if (charRefs[i].IsValid)
                {
                    _physicsService.DestroyCharacter(systemAPI.World, charRefs[i].characterId);
                }

                systemAPI.EntityCommandBuffer.RemoveComponent<PhysicsCharacterRef>(entities[i]);
            }
        }
    }

    protected override void OnCleanup(scoped in SystemAPI systemAPI)
    {
        _physicsService.UnregisterWorld(systemAPI.World);
    }
}
