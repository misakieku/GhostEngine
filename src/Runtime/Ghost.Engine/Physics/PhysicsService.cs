using Ghost.Engine.Components;
using Ghost.Engine.Physics.Backend;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Physics;

/// <summary>
/// Engine-wide physics service managing isolated per-world Jolt simulation backends.
/// Owned and disposed by whoever constructs it (typically <see cref="EngineCore"/>).
/// </summary>
public sealed class PhysicsService : IDisposable
{
    internal sealed class WorldPhysicsState : IDisposable
    {
        public readonly JoltPhysicsBackend Backend;
        public readonly PhysicsConfig Config;
        public bool IsPaused;
        public float InterpolationAlpha;

        public WorldPhysicsState(in PhysicsConfig config, JobScheduler? jobScheduler)
        {
            Config = config;
            Backend = new JoltPhysicsBackend(in config, jobScheduler);
        }

        public void Dispose()
        {
            Backend.Dispose();
        }
    }

    private readonly JobScheduler? _jobScheduler;
    private readonly Dictionary<int, WorldPhysicsState> _worlds = new(4);
    private readonly Lock _worldLock = new();
    private bool _disposed;

    public PhysicsService(JobScheduler? jobScheduler)
    {
        _jobScheduler = jobScheduler;
    }

    /// <summary>
    /// Creates an isolated native physics simulation for <paramref name="world"/> if one is not already registered.
    /// </summary>
    public void RegisterWorld(World world, in PhysicsConfig config)
    {
        lock (_worldLock)
        {
            var wid = world.ID.Value;
            if (!_worlds.ContainsKey(wid))
            {
                _worlds[wid] = new WorldPhysicsState(in config, _jobScheduler);
            }
        }
    }

    /// <summary>
    /// Disposes and removes the native physics simulation associated with <paramref name="world"/> without disposing the service itself.
    /// </summary>
    public void UnregisterWorld(World world)
    {
        if (_disposed)
        {
            return;
        }

        lock (_worldLock)
        {
            if (_worlds.Remove(world.ID.Value, out var state))
            {
                state.Dispose();
            }
        }
    }

    public bool HasWorld(World world)
    {
        lock (_worldLock)
        {
            return _worlds.ContainsKey(world.ID.Value);
        }
    }

    public PhysicsConfig GetConfig(World world) => GetWorldState(world).Config;
    public float GetFixedDeltaTime(World world) => GetWorldState(world).Config.fixedDeltaTime;
    public float GetInterpolationAlpha(World world) => GetWorldState(world).InterpolationAlpha;

    public bool IsPaused(World world) => GetWorldState(world).IsPaused;
    public void SetPaused(World world, bool paused) => GetWorldState(world).IsPaused = paused;

    public float3 GetGravity(World world) => GetWorldState(world).Backend.GetGravity();
    public void SetGravity(World world, float3 gravity) => GetWorldState(world).Backend.SetGravity(gravity);

    public ReadOnlySpan<ContactEvent> GetContactEvents(World world) => TryGetWorldState(world, out var state) ? state.Backend.ContactEvents : ReadOnlySpan<ContactEvent>.Empty;
    public ReadOnlySpan<TriggerEvent> GetTriggerEvents(World world) => TryGetWorldState(world, out var state) ? state.Backend.TriggerEvents : ReadOnlySpan<TriggerEvent>.Empty;

    public bool RayCast(World world, float3 origin, float3 direction, float maxDistance, out RayHit hit, uint layerMask = PhysicsLayer.All, Entity ignoreEntity = default)
    {
        if (maxDistance <= 0.0f || math.lengthsq(direction) < 1e-8f || !TryGetWorldState(world, out var state))
        {
            hit = default;
            return false;
        }

        var normalizedDir = math.normalize(direction);
        var ignoredBodyId = ResolveBodyId(world, ignoreEntity);
        return state.Backend.RayCast(origin, normalizedDir, maxDistance, out hit, layerMask, ignoredBodyId);
    }

    public int RayCastAll(World world, float3 origin, float3 direction, float maxDistance, Span<RayHit> results, uint layerMask = PhysicsLayer.All, Entity ignoreEntity = default)
    {
        if (maxDistance <= 0.0f || results.IsEmpty || math.lengthsq(direction) < 1e-8f || !TryGetWorldState(world, out var state))
        {
            return 0;
        }

        var normalizedDir = math.normalize(direction);
        var ignoredBodyId = ResolveBodyId(world, ignoreEntity);
        return state.Backend.RayCastAll(origin, normalizedDir, maxDistance, results, layerMask, ignoredBodyId);
    }

    public int OverlapSphere(World world, float3 center, float radius, Span<Entity> results, uint layerMask = PhysicsLayer.All)
    {
        return TryGetWorldState(world, out var state)
            ? state.Backend.OverlapShape(ColliderShapeType.Sphere, new float3(radius, 0.0f, 0.0f), center, quaternion.identity, results, layerMask)
            : 0;
    }

    public int OverlapBox(World world, float3 center, quaternion rotation, float3 halfExtents, Span<Entity> results, uint layerMask = PhysicsLayer.All)
    {
        return TryGetWorldState(world, out var state)
            ? state.Backend.OverlapShape(ColliderShapeType.Box, halfExtents, center, rotation, results, layerMask)
            : 0;
    }

    public void AddImpulse(World world, Entity entity, float3 impulse)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.AddImpulse(bodyId, impulse);
        }
    }

    public void AddForce(World world, Entity entity, float3 force)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.AddForce(bodyId, force);
        }
    }

    public void AddTorque(World world, Entity entity, float3 torque)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.AddTorque(bodyId, torque);
        }
    }

    public void SetLinearVelocity(World world, Entity entity, float3 velocity)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.SetLinearVelocity(bodyId, velocity);
        }
    }

    public void SetAngularVelocity(World world, Entity entity, float3 velocity)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.SetAngularVelocity(bodyId, velocity);
        }
    }

    public void Teleport(World world, Entity entity, float3 position, quaternion rotation, bool wake = true)
    {
        if (!TryGetWorldState(world, out var state))
        {
            return;
        }

        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID)
        {
            state.Backend.SetBodyTransformWhenChanged(bodyId, position, rotation, wake);
            return;
        }

        var charId = ResolveCharacterId(world, entity);
        if (charId != PhysicsCharacterRef.INVALID_ID)
        {
            state.Backend.Characters.Teleport(charId, position, rotation);
        }
    }

    public void MoveKinematic(World world, Entity entity, float3 targetPosition, quaternion targetRotation, float deltaTime)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.MoveKinematic(bodyId, targetPosition, targetRotation, deltaTime);
        }
    }

    public void WakeBody(World world, Entity entity)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.WakeBody(bodyId);
        }
    }

    public void SleepBody(World world, Entity entity)
    {
        var bodyId = ResolveBodyId(world, entity);
        if (bodyId != PhysicsBodyRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.SleepBody(bodyId);
        }
    }

    public void SetCharacterVelocity(World world, Entity entity, float3 linearVelocity)
    {
        var charId = ResolveCharacterId(world, entity);
        if (charId != PhysicsCharacterRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            state.Backend.Characters.SetVelocity(charId, linearVelocity);
        }
    }

    public bool TryGetCharacterGroundInfo(World world, Entity entity, out CharacterGroundInfo info)
    {
        var charId = ResolveCharacterId(world, entity);
        if (charId != PhysicsCharacterRef.INVALID_ID && TryGetWorldState(world, out var state))
        {
            return state.Backend.Characters.TryGetGroundInfo(charId, out info);
        }

        info = default;
        return false;
    }

    internal WorldPhysicsState GetWorldState(World world)
    {
        lock (_worldLock)
        {
            if (_worlds.TryGetValue(world.ID.Value, out var state))
            {
                return state;
            }
        }

        throw new InvalidOperationException($"World {world.ID} is not registered with PhysicsService. Call PhysicsService.RegisterWorld first.");
    }

    internal bool TryGetWorldState(World world, out WorldPhysicsState state)
    {
        lock (_worldLock)
        {
            return _worlds.TryGetValue(world.ID.Value, out state!);
        }
    }

    internal uint CreateBody(World world, in BodyCreateDesc desc) => GetWorldState(world).Backend.CreateBody(in desc);
    internal void DestroyBody(World world, uint bodyId) { if (TryGetWorldState(world, out var s)) s.Backend.DestroyBody(bodyId); }
    internal uint CreateCharacter(World world, in CharacterCreateDesc desc) => GetWorldState(world).Backend.CreateCharacter(in desc);
    internal void DestroyCharacter(World world, uint characterId) { if (TryGetWorldState(world, out var s)) s.Backend.DestroyCharacter(characterId); }
    internal void OptimizeBroadPhase(World world) { if (TryGetWorldState(world, out var s)) s.Backend.OptimizeBroadPhase(); }

    private static uint ResolveBodyId(World world, Entity entity)
    {
        if (!entity.IsValid)
        {
            return PhysicsBodyRef.INVALID_ID;
        }

        var em = world.EntityManager;
        if (!em.HasComponent<PhysicsBodyRef>(entity))
        {
            return PhysicsBodyRef.INVALID_ID;
        }

        return em.GetComponent<PhysicsBodyRef>(entity).bodyId;
    }

    private static uint ResolveCharacterId(World world, Entity entity)
    {
        if (!entity.IsValid)
        {
            return PhysicsCharacterRef.INVALID_ID;
        }

        var em = world.EntityManager;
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

        _disposed = true;

        lock (_worldLock)
        {
            foreach (var state in _worlds.Values)
            {
                state.Dispose();
            }
            _worlds.Clear();
        }
    }
}
