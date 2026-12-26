using Ghost.Entities;
using Ghost.Jolt;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics.Backend;

internal struct BodyCreateDesc
{
    public Entity entity;
    public PhysicsMotionType motionType;
    public PhysicsMotionQuality motionQuality;
    public ColliderShapeType shapeType;
    public float3 dimensions;
    public float3 centerOffset;
    public quaternion rotationOffset;
    public float friction;
    public float restitution;
    public float convexRadius;
    public float mass;
    public float linearDamping;
    public float angularDamping;
    public float gravityFactor;
    public uint layer;
    public bool isTrigger;
    public bool allowSleeping;
    public PhysicsDOFs allowedDOFs;
    public float3 position;
    public quaternion rotation;
}

internal struct BodyMeta
{
    public Entity entity;
    public nint shapePtr;
    public bool isSensor;
}

/// <summary>
/// Internal wrapper owning all native Jolt objects and exposing engine-native operations to <see cref="PhysicsService"/>.
/// </summary>
internal sealed unsafe class JoltPhysicsBackend : IDisposable
{
    private const uint BROADPHASE_LAYER_COUNT = 2;
    private const byte BP_NON_MOVING = 0;
    private const byte BP_MOVING = 1;

    private JPH_BroadPhaseLayerInterface* _bpInterface;
    private JPH_ObjectLayerPairFilter* _objPairFilter;
    private JPH_ObjectVsBroadPhaseLayerFilter* _objVsBpFilter;
    private JPH_PhysicsSystem* _physicsSystem;
    private JPH_TempAllocator* _tempAllocator;
    private JPH_BodyInterface* _bodyInterface;
    private JPH_BodyLockInterface* _bodyLockInterface;
    private JPH_NarrowPhaseQuery* _narrowPhaseQuery;

    private readonly JoltJobSystemBridge _jobBridge;
    private readonly JoltEventCollector _eventCollector;
    private readonly JoltShapeCache _shapeCache;
    private readonly JoltCharacterManager _characterManager;

    private UnsafeHashMap<uint, BodyMeta> _bodies;
    private UnsafeArray<uint> _activeBodyBuffer;
    private bool _disposed;

    public uint CreateCharacter(in CharacterCreateDesc desc) => _characterManager.CreateCharacter(_physicsSystem, in desc);
    public void DestroyCharacter(uint characterId) => _characterManager.DestroyCharacter(characterId);
    public void UpdateCharacter(uint characterId, float deltaTime, float3 desiredVelocity, out float3 outPosition, out quaternion outRotation, out CharacterGroundInfo outGroundInfo)
        => _characterManager.UpdateCharacter(characterId, _physicsSystem, _tempAllocator, deltaTime, desiredVelocity, out outPosition, out outRotation, out outGroundInfo);

    public JPH_PhysicsSystem* NativeSystem => _physicsSystem;
    public JPH_TempAllocator* NativeTempAllocator => _tempAllocator;
    public JoltCharacterManager Characters => _characterManager;

    public ReadOnlySpan<ContactEvent> ContactEvents => _eventCollector.Contacts;
    public ReadOnlySpan<TriggerEvent> TriggerEvents => _eventCollector.Triggers;

    public JoltPhysicsBackend(in PhysicsConfig config, JobScheduler? jobScheduler)
    {
        JoltRuntime.Acquire();

        _bpInterface = Api.JPH_BroadPhaseLayerInterfaceTable_Create(PhysicsLayer.MAX_LAYERS, BROADPHASE_LAYER_COUNT);
        _objPairFilter = Api.JPH_ObjectLayerPairFilterTable_Create(PhysicsLayer.MAX_LAYERS);

        for (var layer = 0u; layer < PhysicsLayer.MAX_LAYERS; layer++)
        {
            var bpLayer = layer == PhysicsLayer.Static ? BP_NON_MOVING : BP_MOVING;
            Api.JPH_BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(_bpInterface, layer, bpLayer);
        }

        for (var a = 0u; a < PhysicsLayer.MAX_LAYERS; a++)
        {
            for (var b = a; b < PhysicsLayer.MAX_LAYERS; b++)
            {
                if (a == PhysicsLayer.Static && b == PhysicsLayer.Static)
                {
                    continue;
                }

                Api.JPH_ObjectLayerPairFilterTable_EnableCollision(_objPairFilter, a, b);
            }
        }

        _objVsBpFilter = Api.JPH_ObjectVsBroadPhaseLayerFilterTable_Create(_bpInterface, BROADPHASE_LAYER_COUNT, _objPairFilter, PhysicsLayer.MAX_LAYERS);

        var settings = new JPH_PhysicsSystemSettings
        {
            maxBodies = config.maxBodies,
            numBodyMutexes = 0,
            maxBodyPairs = config.maxBodyPairs,
            maxContactConstraints = config.maxContactConstraints,
            broadPhaseLayerInterface = _bpInterface,
            objectLayerPairFilter = _objPairFilter,
            objectVsBroadPhaseLayerFilter = _objVsBpFilter,
        };

        _physicsSystem = JPH_PhysicsSystem.Create(&settings);
        var gravity = JoltMath.ToJolt(config.gravity);
        _physicsSystem->SetGravity(&gravity);

        _bodyInterface = _physicsSystem->GetBodyInterface();
        _bodyLockInterface = _physicsSystem->GetBodyLockInterfaceNoLock();
        _narrowPhaseQuery = _physicsSystem->GetNarrowPhaseQueryNoLock();
        _tempAllocator = JPH_TempAllocator.ImplWithMallocFallbackCreate(config.tempAllocatorSizeBytes);
        _jobBridge = new JoltJobSystemBridge(jobScheduler, config.useJobScheduler);

        _bodies = new UnsafeHashMap<uint, BodyMeta>(256, AllocationHandle.Persistent);
        _activeBodyBuffer = new UnsafeArray<uint>((int)Math.Max(64u, Math.Min(config.maxBodies, 4096u)), AllocationHandle.Persistent, AllocationOption.Clear);

        _eventCollector = new JoltEventCollector(this, _jobBridge.ThreadLocalCount, config.maxContactEvents, config.maxTriggerEvents);
        _physicsSystem->SetContactListener(_eventCollector.NativeListener);

        _shapeCache = new JoltShapeCache();
        _characterManager = new JoltCharacterManager(_shapeCache);
    }

    public float3 GetGravity()
    {
        JPH_Vec3 g;
        _physicsSystem->GetGravity(&g);
        return JoltMath.ToGhost(g);
    }

    public void SetGravity(float3 gravity)
    {
        var g = JoltMath.ToJolt(gravity);
        _physicsSystem->SetGravity(&g);
    }

    public uint CreateBody(in BodyCreateDesc desc)
    {
        var layer = desc.layer < PhysicsLayer.MAX_LAYERS ? desc.layer : PhysicsLayer.Default;
        var shapeKey = new ShapeKey(desc.shapeType, desc.dimensions, desc.centerOffset, desc.rotationOffset, desc.convexRadius);
        var shape = _shapeCache.Acquire(in shapeKey);
        if (shape == null)
        {
            return uint.MaxValue;
        }

        var pos = JoltMath.ToJolt(desc.position);
        var rot = JoltMath.ToJolt(desc.rotation);
        var bodySettings = JPH_BodyCreationSettings.Create3(shape, &pos, &rot, JoltMath.ToJolt(desc.motionType), layer);
        if (bodySettings == null)
        {
            _shapeCache.Release(shape);
            return uint.MaxValue;
        }

        uint bodyId;
        try
        {
            bodySettings->SetUserData(JoltMath.PackEntity(desc.entity));
            bodySettings->SetFriction(desc.friction);
            bodySettings->SetRestitution(desc.restitution);
            bodySettings->SetIsSensor(desc.isTrigger);
            bodySettings->SetAllowSleeping(desc.allowSleeping);

            if (desc.motionType != PhysicsMotionType.Static)
            {
                bodySettings->SetMotionQuality(JoltMath.ToJolt(desc.motionQuality));
                bodySettings->SetLinearDamping(desc.linearDamping);
                bodySettings->SetAngularDamping(desc.angularDamping);
                bodySettings->SetGravityFactor(desc.gravityFactor);
                bodySettings->SetAllowedDOFs(JoltMath.ToJolt(desc.allowedDOFs));

                if (desc.motionType == PhysicsMotionType.Dynamic && desc.mass > 0.0f)
                {
                    var massProps = new JPH_MassProperties { mass = desc.mass };
                    bodySettings->SetOverrideMassProperties(JPH_OverrideMassProperties.JPH_OverrideMassProperties_CalculateInertia);
                    bodySettings->SetMassPropertiesOverride(&massProps);
                }
            }

            var activation = desc.motionType == PhysicsMotionType.Static ? JPH_Activation.JPH_Activation_DontActivate : JPH_Activation.JPH_Activation_Activate;
            bodyId = _bodyInterface->CreateAndAddBody(bodySettings, activation);
        }
        finally
        {
            bodySettings->Dispose();
        }

        if (bodyId == uint.MaxValue)
        {
            _shapeCache.Release(shape);
            return uint.MaxValue;
        }

        _bodies.Add(bodyId, new BodyMeta { entity = desc.entity, shapePtr = (nint)shape, isSensor = desc.isTrigger });
        return bodyId;
    }

    public void DestroyBody(uint bodyId)
    {
        if (!_bodies.TryGetValue(bodyId, out var meta))
        {
            return;
        }

        _bodyInterface->RemoveAndDestroyBody(bodyId);
        if (meta.shapePtr != 0)
        {
            _shapeCache.Release((JPH_Shape*)meta.shapePtr);
        }

        _bodies.Remove(bodyId);
    }

    public Entity ResolveEntity(uint bodyId, out bool isSensor)
    {
        if (_bodies.TryGetValue(bodyId, out var meta))
        {
            isSensor = meta.isSensor;
            return meta.entity;
        }

        isSensor = false;
        return Entity.Invalid;
    }

    public void OptimizeBroadPhase()
    {
        _physicsSystem->OptimizeBroadPhase();
    }

    public void Step(float fixedDeltaTime, int collisionSteps)
    {
        _eventCollector.BeginStep();
        var err = _physicsSystem->Update(fixedDeltaTime, Math.Max(1, collisionSteps), _tempAllocator, _jobBridge.NativeJobSystem);
        _eventCollector.EndStep();

        if (err != JPH_PhysicsUpdateError.JPH_PhysicsUpdateError_None)
        {
            Ghost.Core.Logger.Warning($"Physics simulation step reported error: {err}");
        }
    }

    public ReadOnlySpan<uint> GetActiveDynamicBodies()
    {
        var count = (int)_physicsSystem->GetNumActiveBodies(JPH_BodyType.JPH_BodyType_Rigid);
        if (count <= 0)
        {
            return ReadOnlySpan<uint>.Empty;
        }

        if (count > _activeBodyBuffer.Length)
        {
            _activeBodyBuffer.Dispose();
            _activeBodyBuffer = new UnsafeArray<uint>(count * 2, AllocationHandle.Persistent, AllocationOption.Clear);
        }

        _physicsSystem->GetActiveBodies(JPH_BodyType.JPH_BodyType_Rigid, (uint*)_activeBodyBuffer.GetUnsafePtr(), (uint)count);
        return _activeBodyBuffer.AsSpan().Slice(0, count);
    }

    public void GetBodyTransform(uint bodyId, out float3 position, out quaternion rotation)
    {
        JPH_Vec3 pos;
        JPH_Quat rot;
        _bodyInterface->GetPositionAndRotation(bodyId, &pos, &rot);
        position = JoltMath.ToGhost(pos);
        rotation = JoltMath.ToGhost(rot);
    }

    public void GetBodyVelocity(uint bodyId, out float3 linear, out float3 angular)
    {
        JPH_Vec3 lin;
        JPH_Vec3 ang;
        _bodyInterface->GetLinearAndAngularVelocity(bodyId, &lin, &ang);
        linear = JoltMath.ToGhost(lin);
        angular = JoltMath.ToGhost(ang);
    }

    public void SetBodyTransformWhenChanged(uint bodyId, float3 position, quaternion rotation, bool wake)
    {
        var pos = JoltMath.ToJolt(position);
        var rot = JoltMath.ToJolt(rotation);
        _bodyInterface->SetPositionAndRotationWhenChanged(bodyId, &pos, &rot, wake ? JPH_Activation.JPH_Activation_Activate : JPH_Activation.JPH_Activation_DontActivate);
    }

    public void MoveKinematic(uint bodyId, float3 targetPosition, quaternion targetRotation, float deltaTime)
    {
        var pos = JoltMath.ToJolt(targetPosition);
        var rot = JoltMath.ToJolt(targetRotation);
        _bodyInterface->MoveKinematic(bodyId, &pos, &rot, deltaTime);
    }

    public void SetBodyVelocity(uint bodyId, float3 linear, float3 angular)
    {
        var lin = JoltMath.ToJolt(linear);
        var ang = JoltMath.ToJolt(angular);
        _bodyInterface->SetLinearAndAngularVelocity(bodyId, &lin, &ang);
    }

    public void SetLinearVelocity(uint bodyId, float3 velocity)
    {
        var vel = JoltMath.ToJolt(velocity);
        _bodyInterface->SetLinearVelocity(bodyId, &vel);
    }

    public void SetAngularVelocity(uint bodyId, float3 velocity)
    {
        var vel = JoltMath.ToJolt(velocity);
        _bodyInterface->SetAngularVelocity(bodyId, &vel);
    }

    public void AddImpulse(uint bodyId, float3 impulse)
    {
        var imp = JoltMath.ToJolt(impulse);
        _bodyInterface->AddImpulse(bodyId, &imp);
    }

    public void AddForce(uint bodyId, float3 force)
    {
        var f = JoltMath.ToJolt(force);
        _bodyInterface->AddForce(bodyId, &f);
    }

    public void AddTorque(uint bodyId, float3 torque)
    {
        var t = JoltMath.ToJolt(torque);
        _bodyInterface->AddTorque(bodyId, &t);
    }

    public void WakeBody(uint bodyId) => _bodyInterface->ActivateBody(bodyId);
    public void SleepBody(uint bodyId) => _bodyInterface->DeactivateBody(bodyId);

    public bool RayCast(float3 origin, float3 direction, float maxDistance, out RayHit hit, uint layerMask, uint ignoredBodyId)
    {
        hit = default;
        var orig = JoltMath.ToJolt(origin);
        var dir = JoltMath.ToJolt(direction * maxDistance);

        var layerCtx = new LayerMaskFilterContext { mask = layerMask };
        var bodyCtx = new IgnoreBodyFilterContext { ignoredBodyId = ignoredBodyId };
        var layerFilter = layerMask != PhysicsLayer.All ? JPH_ObjectLayerFilter.Create(&layerCtx) : null;
        var bodyFilter = ignoredBodyId != uint.MaxValue ? JPH_BodyFilter.Create(&bodyCtx) : null;

        try
        {
            JPH_RayCastResult result;
            if (!_narrowPhaseQuery->CastRay(&orig, &dir, &result, null, layerFilter, bodyFilter))
            {
                return false;
            }

            hit = BuildRayHit(in result, origin, direction, maxDistance);
            return true;
        }
        finally
        {
            if (layerFilter != null)
            {
                layerFilter->Dispose();
            }

            if (bodyFilter != null)
            {
                bodyFilter->Dispose();
            }
        }
    }

    private struct RayCastAllCollectorState
    {
        public JPH_RayCastResult* hits;
        public int capacity;
        public int count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnRayCastAllHit(void* userData, JPH_RayCastResult* result)
    {
        var state = (RayCastAllCollectorState*)userData;
        if (state->count >= state->capacity)
        {
            return;
        }

        state->hits[state->count++] = *result;
    }

    public int RayCastAll(float3 origin, float3 direction, float maxDistance, Span<RayHit> results, uint layerMask, uint ignoredBodyId)
    {
        if (results.IsEmpty)
        {
            return 0;
        }

        var orig = JoltMath.ToJolt(origin);
        var dir = JoltMath.ToJolt(direction * maxDistance);
        var settings = new JPH_RayCastSettings();

        var layerCtx = new LayerMaskFilterContext { mask = layerMask };
        var bodyCtx = new IgnoreBodyFilterContext { ignoredBodyId = ignoredBodyId };
        var layerFilter = layerMask != PhysicsLayer.All ? JPH_ObjectLayerFilter.Create(&layerCtx) : null;
        var bodyFilter = ignoredBodyId != uint.MaxValue ? JPH_BodyFilter.Create(&bodyCtx) : null;

        try
        {
            var maxCount = Math.Min(results.Length, 256);
            var rawHits = maxCount <= 64
                ? stackalloc JPH_RayCastResult[maxCount]
                : new JPH_RayCastResult[maxCount];

            int hitCount;
            fixed (JPH_RayCastResult* pRaw = rawHits)
            {
                var state = new RayCastAllCollectorState
                {
                    hits = pRaw,
                    capacity = rawHits.Length,
                    count = 0,
                };

                _narrowPhaseQuery->CastRay3(&orig, &dir, &settings, JPH_CollisionCollectorType.JPH_CollisionCollectorType_AllHit, &OnRayCastAllHit, &state, null, layerFilter, bodyFilter, null);
                hitCount = state.count;
            }

            for (var i = 0; i < hitCount; i++)
            {
                results[i] = BuildRayHit(in rawHits[i], origin, direction, maxDistance);
            }

            return hitCount;
        }
        finally
        {
            if (layerFilter != null)
            {
                layerFilter->Dispose();
            }

            if (bodyFilter != null)
            {
                bodyFilter->Dispose();
            }
        }
    }

    private struct OverlapCollectorState
    {
        public uint* bodyIds;
        public int capacity;
        public int count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnOverlapHit(void* userData, JPH_CollideShapeResult* result)
    {
        var state = (OverlapCollectorState*)userData;
        if (state->count >= state->capacity)
        {
            return;
        }

        state->bodyIds[state->count++] = result->bodyID2;
    }

    public int OverlapShape(ColliderShapeType shapeType, float3 dimensions, float3 center, quaternion rotation, Span<Entity> results, uint layerMask)
    {
        if (results.IsEmpty)
        {
            return 0;
        }

        var shapeKey = new ShapeKey(shapeType, dimensions, float3.zero, quaternion.identity, 0.02f);
        var shape = _shapeCache.Acquire(in shapeKey);
        if (shape == null)
        {
            return 0;
        }

        var layerCtx = new LayerMaskFilterContext { mask = layerMask };
        var layerFilter = layerMask != PhysicsLayer.All ? JPH_ObjectLayerFilter.Create(&layerCtx) : null;

        try
        {
            var scale = new JPH_Vec3 { x = 1.0f, y = 1.0f, z = 1.0f };
            var transform = JoltMath.ToJoltMatrix(center, rotation);
            var baseOffset = JoltMath.ToJolt(center);
            JPH_CollideShapeSettings settings = default;
            settings.Init();

            var maxCount = Math.Min(results.Length, 256);
            var rawBodyIds = maxCount <= 128
                ? stackalloc uint[maxCount]
                : new uint[maxCount];

            int hitCount;
            fixed (uint* pRaw = rawBodyIds)
            {
                var state = new OverlapCollectorState
                {
                    bodyIds = pRaw,
                    capacity = rawBodyIds.Length,
                    count = 0,
                };

                _narrowPhaseQuery->CollideShape2(shape, &scale, &transform, &settings, &baseOffset, JPH_CollisionCollectorType.JPH_CollisionCollectorType_AllHit, &OnOverlapHit, &state, null, layerFilter, null, null);
                hitCount = state.count;
            }

            var outCount = 0;
            for (var i = 0; i < hitCount && outCount < results.Length; i++)
            {
                var entity = ResolveEntity(rawBodyIds[i], out _);
                if (entity.IsValid)
                {
                    results[outCount++] = entity;
                }
            }

            return outCount;
        }
        finally
        {
            if (layerFilter != null)
            {
                layerFilter->Dispose();
            }

            _shapeCache.Release(shape);
        }
    }

    private RayHit BuildRayHit(in JPH_RayCastResult result, float3 origin, float3 direction, float maxDistance)
    {
        var hitPos = origin + direction * (maxDistance * result.fraction);
        var normal = new float3(0.0f, 1.0f, 0.0f);
        var entity = Entity.Invalid;

        JPH_BodyLockRead bodyLock;
        _bodyLockInterface->LockRead(result.bodyID, &bodyLock);
        try
        {
            if (bodyLock.body != null)
            {
                entity = JoltMath.UnpackEntity(bodyLock.body->GetUserData());
                var jPos = JoltMath.ToJolt(hitPos);
                JPH_Vec3 jNormal;
                bodyLock.body->GetWorldSpaceSurfaceNormal(result.subShapeID2, &jPos, &jNormal);
                normal = JoltMath.ToGhost(jNormal);
            }
        }
        finally
        {
            _bodyLockInterface->UnlockRead(&bodyLock);
        }

        return new RayHit
        {
            entity = entity,
            position = hitPos,
            normal = normal,
            fraction = result.fraction,
            isValid = 1,
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _characterManager.Dispose();

        using var scope = AllocationManager.CreateStackScope();
        var ids = new UnsafeList<uint>(Math.Max(1, _bodies.Count), scope.AllocationHandle);
        foreach (var pair in _bodies)
        {
            ids.Add(pair.Key);
        }

        for (var i = 0; i < ids.Count; i++)
        {
            DestroyBody(ids[i]);
        }

        ids.Dispose();

        _jobBridge.Dispose();

        if (_physicsSystem != null)
        {
            _physicsSystem->Dispose();
            _physicsSystem = null;
        }

        _eventCollector.Dispose();

        if (_objVsBpFilter != null)
        {
            _objVsBpFilter->Dispose();
            _objVsBpFilter = null;
        }

        if (_objPairFilter != null)
        {
            _objPairFilter->Dispose();
            _objPairFilter = null;
        }

        if (_bpInterface != null)
        {
            _bpInterface->Dispose();
            _bpInterface = null;
        }

        if (_tempAllocator != null)
        {
            _tempAllocator->Dispose();
            _tempAllocator = null;
        }

        _shapeCache.Dispose();
        _bodies.Dispose();
        _activeBodyBuffer.Dispose();

        JoltRuntime.Release();
        _disposed = true;
    }
}
