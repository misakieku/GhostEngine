using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.Physics;
using Ghost.Engine.Physics.Backend;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Systems;

/// <summary>
/// Registers newly spawned entities carrying <see cref="PhysicsCollider"/> or <see cref="CharacterController"/> inside <see cref="PhysicsService"/>.
/// </summary>
[UpdateAfter<PhysicsCleanupSystem>]
public sealed class PhysicsBuildSystem : SystemBase
{
    private const int OPTIMIZE_BROADPHASE_THRESHOLD = 16;

    private PhysicsService _physicsService = null!;
    private Identifier<EntityQuery> _newBodiesQueryID;
    private Identifier<EntityQuery> _newCharactersQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _physicsService = systemAPI.World.GetService<PhysicsService>();

        _newBodiesQueryID = QueryBuilder.New()
            .WithAll<PhysicsCollider, LocalTransform>()
            .WithOptional<PhysicsBody, StaticTransform>()
            .WithAbsent<PhysicsBodyRef, CharacterController>()
            .Build(systemAPI.World);

        _newCharactersQueryID = QueryBuilder.New()
            .WithAll<CharacterController, LocalTransform>()
            .WithOptional<CharacterControllerState>()
            .WithAbsent<PhysicsCharacterRef>()
            .Build(systemAPI.World);
    }

    protected override bool ShouldUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var bodyQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_newBodiesQueryID);
        if (bodyQuery.HasMatchingEntity())
        {
            return true;
        }

        ref var charQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_newCharactersQueryID);
        return charQuery.HasMatchingEntity();
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var em = systemAPI.World.EntityManager;
        var createdCount = 0;

        ref var bodyQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_newBodiesQueryID);
        foreach (var chunk in bodyQuery.GetChunkIterator())
        {
            var colliders = chunk.GetComponentData<PhysicsCollider>();
            var transforms = chunk.GetComponentData<LocalTransform>();
            var entities = chunk.GetEntities();
            var hasBody = chunk.HasComponent<PhysicsBody>();
            var isStaticTag = chunk.HasComponent<StaticTransform>();

            var bodies = hasBody ? chunk.GetComponentData<PhysicsBody>() : default;

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var entity = entities[i];
                ref readonly var collider = ref colliders[i];
                ref readonly var transform = ref transforms[i];

                var isStatic = isStaticTag || !hasBody;
                var motionType = isStatic ? PhysicsMotionType.Static : bodies[i].motionType;
                var absScale = math.abs(transform.scale);
                var dimensions = ComputeScaledDimensions(collider.shapeType, collider.size, absScale);

                var desc = new BodyCreateDesc
                {
                    entity = entity,
                    motionType = motionType,
                    motionQuality = hasBody ? bodies[i].motionQuality : PhysicsMotionQuality.Discrete,
                    shapeType = collider.shapeType,
                    dimensions = dimensions,
                    centerOffset = collider.centerOffset * absScale,
                    rotationOffset = collider.rotationOffset,
                    friction = collider.friction,
                    restitution = collider.restitution,
                    convexRadius = collider.convexRadius,
                    mass = hasBody ? bodies[i].mass : 0.0f,
                    linearDamping = hasBody ? bodies[i].linearDamping : 0.0f,
                    angularDamping = hasBody ? bodies[i].angularDamping : 0.0f,
                    gravityFactor = hasBody ? bodies[i].gravityFactor : 1.0f,
                    layer = collider.layer,
                    isTrigger = collider.IsTrigger,
                    allowSleeping = !hasBody || bodies[i].AllowSleeping,
                    allowedDOFs = hasBody ? bodies[i].allowedDOFs : PhysicsDOFs.All,
                    position = transform.position,
                    rotation = transform.rotation,
                };

                var bodyId = _physicsService.CreateBody(systemAPI.World, in desc);
                if (bodyId != PhysicsBodyRef.INVALID_ID)
                {
                    systemAPI.EntityCommandBuffer.AddComponent(entity, new PhysicsBodyRef { bodyId = bodyId });
                    createdCount++;
                }
            }
        }

        if (createdCount >= OPTIMIZE_BROADPHASE_THRESHOLD)
        {
            _physicsService.OptimizeBroadPhase(systemAPI.World);
        }

        ref var charQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_newCharactersQueryID);
        foreach (var chunk in charQuery.GetChunkIterator())
        {
            var controllers = chunk.GetComponentData<CharacterController>();
            var transforms = chunk.GetComponentData<LocalTransform>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var entity = entities[i];
                ref readonly var controller = ref controllers[i];
                ref readonly var transform = ref transforms[i];

                var desc = new CharacterCreateDesc
                {
                    radius = controller.radius,
                    halfHeight = controller.halfHeight,
                    maxSlopeAngleDeg = controller.maxSlopeAngleDeg,
                    stepUpHeight = controller.stepUpHeight,
                    stickToFloorDistance = controller.stickToFloorDistance,
                    mass = controller.mass,
                    maxPushStrength = controller.maxPushStrength,
                    layer = controller.layer,
                    collisionMask = controller.collisionMask,
                    position = transform.position,
                    rotation = transform.rotation,
                    entity = entity,
                };

                var characterId = _physicsService.CreateCharacter(systemAPI.World, in desc);
                if (characterId != PhysicsCharacterRef.INVALID_ID)
                {
                    systemAPI.EntityCommandBuffer.AddComponent(entity, new PhysicsCharacterRef { characterId = characterId });
                    if (!em.HasComponent<CharacterControllerState>(entity))
                    {
                        systemAPI.EntityCommandBuffer.AddComponent(entity, default(CharacterControllerState));
                    }
                }
            }
        }
    }

    private static float3 ComputeScaledDimensions(ColliderShapeType shapeType, float3 size, float3 absScale)
    {
        return shapeType switch
        {
            ColliderShapeType.Box => size * absScale,
            ColliderShapeType.Sphere => new float3(size.x * math.max(absScale.x, math.max(absScale.y, absScale.z)), 0.0f, 0.0f),
            ColliderShapeType.Capsule => new float3(size.x * math.max(absScale.x, absScale.z), size.y * absScale.y, 0.0f),
            ColliderShapeType.Cylinder => new float3(size.x * math.max(absScale.x, absScale.z), size.y * absScale.y, 0.0f),
            _ => size,
        };
    }
}
