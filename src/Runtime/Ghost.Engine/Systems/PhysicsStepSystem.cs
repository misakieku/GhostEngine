using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.Physics;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Systems;

/// <summary>
/// Steps the physics world with a fixed-timestep accumulator, synchronizes dirty ECS transforms/velocities in,
/// updates virtual characters, and writes active body poses back to ECS.
/// </summary>
[UpdateAfter<PhysicsBuildSystem>]
[SyncPoint]
[MainThreadOnly]
public sealed class PhysicsStepSystem : SystemBase
{
    private const float POSITION_EPSILON_SQ = 1e-6f;
    private const float VELOCITY_EPSILON_SQ = 1e-6f;
    private const float ROTATION_DOT_EPSILON = 0.99999f;

    private PhysicsService _physicsService = null!;
    private Identifier<EntityQuery> _syncBodiesQueryID;
    private Identifier<EntityQuery> _charactersQueryID;
    private ComponentLookupRW<LocalTransform> _localTransformLookupRW;
    private ComponentLookupRW<PhysicsVelocity> _physicsVelocityLookupRW;
    private float _accumulator;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _physicsService = systemAPI.World.GetService<PhysicsService>();

        _syncBodiesQueryID = QueryBuilder.New()
            .WithAll<PhysicsBodyRef, PhysicsBody, LocalTransform>()
            .WithOptional<PhysicsVelocity>()
            .WithAbsent<Hierarchy>()
            .Build(systemAPI.World);

        _charactersQueryID = QueryBuilder.New()
            .WithAll<PhysicsCharacterRef, CharacterController>()
            .WithAllRW<LocalTransform>()
            .WithOptionalRW<CharacterControllerState>()
            .Build(systemAPI.World);

        _localTransformLookupRW = systemAPI.GetComponentLookupRW<LocalTransform>();
        _physicsVelocityLookupRW = systemAPI.GetComponentLookupRW<PhysicsVelocity>();
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        if (!_physicsService.TryGetWorldState(systemAPI.World, out var worldState) || worldState.IsPaused)
        {
            return;
        }

        var config = worldState.Config;
        var fixedDt = config.fixedDeltaTime;
        if (fixedDt <= 0.0f)
        {
            return;
        }

        var frameDt = Math.Clamp(systemAPI.Time.DeltaTime, 0.0f, config.maxFrameDeltaTime);
        _accumulator += frameDt;

        if (_accumulator < fixedDt)
        {
            worldState.InterpolationAlpha = _accumulator / fixedDt;
            return;
        }

        var backend = worldState.Backend;
        var em = systemAPI.World.EntityManager;
        var isFirstRun = LastSystemVersion == uint.MaxValue - 1;

        SyncEcsToPhysics(systemAPI.World, backend, fixedDt, isFirstRun);

        var substeps = 0;
        while (_accumulator >= fixedDt && substeps < config.maxSubstepsPerFrame)
        {
            backend.Step(fixedDt, config.collisionStepsPerSubstep);

            UpdateCharacters(systemAPI.World, backend, em, fixedDt);

            _accumulator -= fixedDt;
            substeps++;
        }

        if (substeps == config.maxSubstepsPerFrame && _accumulator >= fixedDt)
        {
            // Clamp excess accumulated time to prevent spiral of death on sustained frame drops.
            _accumulator = 0.0f;
        }

        SyncPhysicsToEcs(backend);
        worldState.InterpolationAlpha = _accumulator / fixedDt;
    }

    private void SyncEcsToPhysics(World world, Ghost.Engine.Physics.Backend.JoltPhysicsBackend backend, float fixedDt, bool isFirstRun)
    {
        ref var query = ref world.ComponentManager.GetEntityQueryReference(_syncBodiesQueryID);

        foreach (var chunk in query.GetChunkIterator())
        {
            var transformChanged = isFirstRun || chunk.HasChanged<LocalTransform>(LastSystemVersion);
            var hasVelocity = chunk.HasComponent<PhysicsVelocity>();
            var velocityChanged = hasVelocity && (isFirstRun || chunk.HasChanged<PhysicsVelocity>(LastSystemVersion));

            if (!transformChanged && !velocityChanged)
            {
                continue;
            }

            var bodyRefs = chunk.GetComponentData<PhysicsBodyRef>();
            var bodies = chunk.GetComponentData<PhysicsBody>();
            var transforms = chunk.GetComponentData<LocalTransform>();
            var velocities = hasVelocity ? chunk.GetComponentData<PhysicsVelocity>() : default;

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var bodyId = bodyRefs[i].bodyId;
                if (bodyId == PhysicsBodyRef.INVALID_ID)
                {
                    continue;
                }

                var motionType = bodies[i].motionType;
                if (transformChanged)
                {
                    ref readonly var tr = ref transforms[i];
                    if (motionType == PhysicsMotionType.Kinematic)
                    {
                        backend.MoveKinematic(bodyId, tr.position, tr.rotation, fixedDt);
                    }
                    else
                    {
                        backend.GetBodyTransform(bodyId, out var joltPos, out var joltRot);
                        if (!ApproximatelyEqual(tr.position, tr.rotation, joltPos, joltRot))
                        {
                            backend.SetBodyTransformWhenChanged(bodyId, tr.position, tr.rotation, wake: true);
                        }
                    }
                }

                if (velocityChanged && motionType == PhysicsMotionType.Dynamic)
                {
                    ref readonly var vel = ref velocities[i];
                    backend.GetBodyVelocity(bodyId, out var joltLin, out var joltAng);
                    if (math.lengthsq(vel.linear - joltLin) > VELOCITY_EPSILON_SQ || math.lengthsq(vel.angular - joltAng) > VELOCITY_EPSILON_SQ)
                    {
                        backend.SetBodyVelocity(bodyId, vel.linear, vel.angular);
                    }
                }
            }
        }
    }

    private void UpdateCharacters(World world, Ghost.Engine.Physics.Backend.JoltPhysicsBackend backend, EntityManager em, float fixedDt)
    {
        ref var charQuery = ref world.ComponentManager.GetEntityQueryReference(_charactersQueryID);

        foreach (var chunk in charQuery.GetChunkIterator())
        {
            var charRefs = chunk.GetComponentData<PhysicsCharacterRef>();
            var controllers = chunk.GetComponentData<CharacterController>();
            var transforms = chunk.GetComponentDataRW<LocalTransform>();
            var entities = chunk.GetEntities();
            var hasState = chunk.HasComponent<CharacterControllerState>();
            var states = hasState ? chunk.GetComponentDataRW<CharacterControllerState>() : default;

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var charId = charRefs[i].characterId;
                if (charId == PhysicsCharacterRef.INVALID_ID)
                {
                    continue;
                }

                var desiredVel = controllers[i].desiredVelocity;
                backend.UpdateCharacter(charId, fixedDt, desiredVel, out var pos, out var rot, out var groundInfo);

                transforms[i].position = pos;
                transforms[i].rotation = rot;
                em.MarkChanged<LocalTransform>(entities[i]);

                if (hasState)
                {
                    states[i] = new CharacterControllerState
                    {
                        groundState = groundInfo.state,
                        isSupported = groundInfo.isSupported,
                        groundEntity = groundInfo.groundEntity,
                        groundNormal = groundInfo.groundNormal,
                        groundVelocity = groundInfo.groundVelocity,
                        actualVelocity = desiredVel,
                    };
                }
            }
        }
    }

    private void SyncPhysicsToEcs(Ghost.Engine.Physics.Backend.JoltPhysicsBackend backend)
    {
        var activeIds = backend.GetActiveDynamicBodies();

        for (var i = 0; i < activeIds.Length; i++)
        {
            var bodyId = activeIds[i];
            var entity = backend.ResolveEntity(bodyId, out _);
            if (!entity.IsValid || !_localTransformLookupRW.Has(entity))
            {
                continue;
            }

            backend.GetBodyTransform(bodyId, out var pos, out var rot);
            ref var transform = ref _localTransformLookupRW.GetRef(entity);
            if (!ApproximatelyEqual(transform.position, transform.rotation, pos, rot))
            {
                transform.position = pos;
                transform.rotation = rot;
            }

            if (_physicsVelocityLookupRW.Has(entity))
            {
                backend.GetBodyVelocity(bodyId, out var lin, out var ang);
                ref var velocity = ref _physicsVelocityLookupRW.GetRef(entity);
                velocity.linear = lin;
                velocity.angular = ang;
            }
        }
    }

    private static bool ApproximatelyEqual(float3 posA, quaternion rotA, float3 posB, quaternion rotB)
    {
        if (math.lengthsq(posA - posB) > POSITION_EPSILON_SQ)
        {
            return false;
        }

        var dot = math.abs(math.dot(rotA.value, rotB.value));
        return dot >= ROTATION_DOT_EPSILON;
    }
}
