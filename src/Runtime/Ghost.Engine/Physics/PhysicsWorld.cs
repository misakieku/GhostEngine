using Ghost.Engine.Components;
using Ghost.Engine.Physics.Backend;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Physics;

/// <summary>
/// High-level per-world physics service hiding the underlying native physics backend.
/// </summary>
public sealed class PhysicsWorld : IDisposable
{
    private readonly World _world;
    private readonly JoltPhysicsBackend _backend;
    private readonly PhysicsConfig _config;
    private bool _disposed;

    public PhysicsConfig Config => _config;
    public bool IsPaused { get; set; }
    public float FixedDeltaTime => _config.fixedDeltaTime;
    public float InterpolationAlpha { get; internal set; }

    public float3 Gravity
    {
        get => _backend.GetGravity();
        set => _backend.SetGravity(value);
    }

    public ReadOnlySpan<ContactEvent> ContactEvents => _backend.ContactEvents;
    public ReadOnlySpan<TriggerEvent> TriggerEvents => _backend.TriggerEvents;

    internal JoltPhysicsBackend Backend => _backend;

    public PhysicsWorld(World world, in PhysicsConfig config, JobScheduler? jobScheduler)
    {
        _world = world;
        _config = config;
        _backend = new JoltPhysicsBackend(in config, jobScheduler);
    }

    public bool RayCast(float3 origin, float3 direction, float maxDistance, out RayHit hit, uint layerMask = PhysicsLayer.All, Entity ignoreEntity = default)
    {
        if (maxDistance <= 0.0f || math.lengthsq(direction) < 1e-8f)
        {
            hit = default;
            return false;
        }

        var normalizedDir = math.normalize(direction);
        var ignoredBodyId = ResolveBodyId(ignoreEntity);
        return _backend.RayCast(origin, normalizedDir, maxDistance, out hit, layerMask, ignoredBodyId);
    }

    public int RayCastAll(float3 origin, float3 direction, float maxDistance, Span<RayHit> results, uint layerMask = PhysicsLayer.All, Entity ignoreEntity = default)
    {
        if (maxDistance <= 0.0f || results.IsEmpty || math.lengthsq(direction) < 1e-8f)
        {
            return 0;
        }

        var normalizedDir = math.normalize(direction);
        var ignoredBodyId = ResolveBodyId(ignoreEntity);
        return _backend.RayCastAll(origin, normalizedDir, maxDistance, results, layerMask, ignoredBodyId);
    }

    public int OverlapSphere(float3 center, float radius, Span<Entity> results, uint layerMask = PhysicsLayer.All)
    {
        return _backend.OverlapShape(ColliderShapeType.Sphere, new float3(radius, 0.0f, 0.0f), center, quaternion.identity, results, layerMask);
    }

    public int OverlapBox(float3 center, quaternion rotation, float3 halfExtents, Span<Entity> results, uint layerMask = PhysicsLayer.All)
    {
        return _backend.OverlapShape(ColliderShapeType.Box, halfExtents, center, rotation, results, layerMask);
    }

    public void AddImpulse(Entity entity, float3 impulse)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.AddImpulse(bodyId, impulse);
        }
    }

    public void AddForce(Entity entity, float3 force)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.AddForce(bodyId, force);
        }
    }

    public void AddTorque(Entity entity, float3 torque)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.AddTorque(bodyId, torque);
        }
    }

    public void SetLinearVelocity(Entity entity, float3 velocity)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.SetLinearVelocity(bodyId, velocity);
        }
    }

    public void SetAngularVelocity(Entity entity, float3 velocity)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.SetAngularVelocity(bodyId, velocity);
        }
    }

    public void Teleport(Entity entity, float3 position, quaternion rotation, bool wake = true)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.SetBodyTransformWhenChanged(bodyId, position, rotation, wake);
            return;
        }

        var charId = ResolveCharacterId(entity);
        if (charId != PhysicsCharacterRef.INVALID_ID)
        {
            _backend.Characters.Teleport(charId, position, rotation);
        }
    }

    public void MoveKinematic(Entity entity, float3 targetPosition, quaternion targetRotation, float deltaTime)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.MoveKinematic(bodyId, targetPosition, targetRotation, deltaTime);
        }
    }

    public void WakeBody(Entity entity)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.WakeBody(bodyId);
        }
    }

    public void SleepBody(Entity entity)
    {
        var bodyId = ResolveBodyId(entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            _backend.SleepBody(bodyId);
        }
    }

    public void SetCharacterVelocity(Entity entity, float3 linearVelocity)
    {
        var charId = ResolveCharacterId(entity);
        if (charId != PhysicsCharacterRef.INVALID_ID)
        {
            _backend.Characters.SetVelocity(charId, linearVelocity);
        }
    }

    public bool TryGetCharacterGroundInfo(Entity entity, out CharacterGroundInfo info)
    {
        var charId = ResolveCharacterId(entity);
        if (charId != PhysicsCharacterRef.INVALID_ID)
        {
            return _backend.Characters.TryGetGroundInfo(charId, out info);
        }

        info = default;
        return false;
    }

    internal uint CreateBody(in BodyCreateDesc desc) => _backend.CreateBody(in desc);
    internal void DestroyBody(uint bodyId) => _backend.DestroyBody(bodyId);
    internal uint CreateCharacter(in CharacterCreateDesc desc) => _backend.CreateCharacter(in desc);
    internal void DestroyCharacter(uint characterId) => _backend.DestroyCharacter(characterId);
    internal void OptimizeBroadPhase() => _backend.OptimizeBroadPhase();

    private uint ResolveBodyId(Entity entity)
    {
        if (!entity.IsValid)
        {
            return PhysicsBodyRef.INVALID_ID;
        }

        var em = _world.EntityManager;
        if (!em.HasComponent<PhysicsBodyRef>(entity))
        {
            return PhysicsBodyRef.INVALID_ID;
        }

        return em.GetComponent<PhysicsBodyRef>(entity).bodyId;
    }

    private uint ResolveCharacterId(Entity entity)
    {
        if (!entity.IsValid)
        {
            return PhysicsCharacterRef.INVALID_ID;
        }

        var em = _world.EntityManager;
        if (!em.HasComponent<PhysicsCharacterRef>(entity))
        {
            return PhysicsCharacterRef.INVALID_ID;
        }

        return em.GetComponent<PhysicsCharacterRef>(entity).characterId;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _backend.Dispose();
        _disposed = true;
    }
}
