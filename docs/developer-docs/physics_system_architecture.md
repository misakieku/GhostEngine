# GhostEngine Physics System Architecture

This document describes GhostEngine's **JoltPhysics** integration for developers and AI agents. It covers the layered architecture, ECS components and system ordering, `PhysicsWorld` API, `JobScheduler` threading bridge, event collection, and native `joltc` quirks.

---

## 1. Overview & Design Goals

GhostEngine uses **JoltPhysics** (v5.7.0) via **`amerkoleci/joltc`** bindings in [Ghost.Jolt](file:///f:/csharp/GhostEngine/src/ThirdParty/Ghost.Jolt). All native physics types are strictly encapsulated behind an engine-native ECS surface layer:

- **Encapsulation**: `using Ghost.Jolt;` is confined exclusively to `internal` classes under `src/Runtime/Ghost.Engine/Physics/Backend/`. Public engine code and game projects never reference `Ghost.Jolt` types or pointers.
- **Job Scheduler Integration**: Jolt's internal task graph runs on `Misaki.HighPerformance.Jobs.JobScheduler` via unmanaged `[UnmanagedCallersOnly]` function pointers rather than spawning a separate thread pool.
- **Zero-GC Steady State**: Native proc tables, shape caching, active-body buffers, and per-thread contact/trigger buckets live in unmanaged memory with no per-frame managed allocations.
- **Fixed 32-Layer Model**: Object layers use indices `0..31` (`PhysicsLayer.MAX_LAYERS = 32`).
- **AOT Compatibility**: All ECS components are `unmanaged` sequential value types, and all native callbacks use `UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])`.

---

## 2. Architecture & Frame Pipeline

```mermaid
flowchart TD
    subgraph Game ["Game / Gameplay Layer"]
        ECS["ECS Entities (LocalTransform, PhysicsCollider, PhysicsBody, CharacterController)"]
        PW["PhysicsWorld (World Service)"]
        ECS --> PW
    end

    subgraph Systems ["PhysicsSystemGroup (parallelize: false, before SimulationSystemGroup)"]
        CLEAN["PhysicsCleanupSystem"]
        BUILD["PhysicsBuildSystem"]
        STEP["PhysicsStepSystem (Fixed-Timestep Accumulator)"]
        CLEAN --> BUILD --> STEP
    end

    subgraph Backend ["Internal Backend (sole location of using Ghost.Jolt)"]
        JPH["JoltPhysicsBackend"]
        JOB["JoltJobSystemBridge"]
        EVT["JoltEventCollector (Thread-Local Buckets)"]
        SHAPE["JoltShapeCache (Ref-Counted)"]
        CHAR["JoltCharacterManager"]
        QRY["JoltQueryFilters"]
        JPH --- JOB
        JPH --- EVT
        JPH --- SHAPE
        JPH --- CHAR
        JPH --- QRY
    end

    subgraph Native ["Native Layer"]
        JOLTC["Ghost.Jolt / joltc.dll (JoltPhysics v5.7.0)"]
        SCHED["Misaki.HighPerformance.Jobs.JobScheduler"]
    end

    PW --> JPH
    CLEAN --> PW
    BUILD --> PW
    STEP --> PW
    JPH --> JOLTC
    JOB <-->|"UnmanagedCallersOnly fn pointers"| SCHED
    STEP -->|"LocalTransform + MarkChanged"| TRANS["TransformSystemGroup"]
    TRANS -->|"LocalToWorld"| RENDER["RenderSystemGroup"]
```

### Directory Layout

| Layer | Path | Visibility |
| --- | --- | --- |
| Native bindings & wrapper gen | `src/ThirdParty/Ghost.Jolt/` | `Ghost.Jolt` package |
| Public service, config, enums, results | `src/Runtime/Ghost.Engine/Physics/` | `public` (zero `Ghost.Jolt` refs) |
| Internal Jolt backend | `src/Runtime/Ghost.Engine/Physics/Backend/` | `internal` (sole `using Ghost.Jolt;`) |
| ECS components | `src/Runtime/Ghost.Engine/Components/` | `public` |
| ECS systems | `src/Runtime/Ghost.Engine/Systems/Physics*.cs` | `public` |

---

## 3. Enabling Physics & Configuration

Pass a non-null `PhysicsConfig` to `EngineCore.SetupDefaultSystemGroups(...)` in [EngineCore.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/EngineCore.cs):

```csharp
engine.SetupDefaultSystemGroups(world, physicsConfig: PhysicsConfig.Default);
```

Passing `null` (the default) omits both the `PhysicsWorld` service and `PhysicsSystemGroup`. When non-null, `EngineCore`:
1. Registers `new PhysicsWorld(world, in resolvedPhysicsConfig, _jobScheduler)` as a world service (if not already present).
2. Inserts `PhysicsSystemGroup` **before** `SimulationSystemGroup`.

### `PhysicsConfig` Defaults

Defined in [PhysicsConfig.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/PhysicsConfig.cs):

| Field | Default | Notes |
| --- | --- | --- |
| `gravity` | `(0, -9.81, 0)` | World gravity vector (mutable at runtime via `PhysicsWorld.Gravity`) |
| `fixedDeltaTime` | `1 / 60f` | Fixed simulation step size |
| `maxFrameDeltaTime` | `0.1f` | Upper clamp on incoming frame `DeltaTime` |
| `maxSubstepsPerFrame` | `4` | Cap per frame; excess accumulated time is reset to prevent spiral of death |
| `collisionStepsPerSubstep` | `1` | Passed to `JPH_PhysicsSystem.Update` |
| `maxBodies` | `16_384` | Maximum Jolt bodies |
| `maxBodyPairs` | `16_384` | Broadphase body-pair budget |
| `maxContactConstraints` | `8_192` | Solver contact constraint budget |
| `tempAllocatorSizeBytes` | `16 MB` | `JPH_TempAllocatorImplWithMallocFallback` size |
| `maxContactEvents` | `4_096` | Initial total capacity across per-thread contact buckets (grows dynamically) |
| `maxTriggerEvents` | `4_096` | Initial total capacity across per-thread trigger buckets (grows dynamically) |
| `useJobScheduler` | `true` | Routes Jolt jobs through `JobScheduler` when `WorkerCount > 1` |

---

## 4. ECS Components

All physics components live in `src/Runtime/Ghost.Engine/Components/`:

| Component | Kind | Purpose |
| --- | --- | --- |
| `PhysicsCollider` | Authoring | Shape descriptor (`Box`, `Sphere`, `Capsule`, `Cylinder`), `size`, `centerOffset`, `rotationOffset`, `friction`, `restitution`, `convexRadius`, `layer`, `collisionMask`, `isTrigger` |
| `PhysicsBody` | Authoring | Rigid body properties (`motionType`, `motionQuality`, `allowSleeping`, `allowedDOFs`, `mass`, `linearDamping`, `angularDamping`, `gravityFactor`) |
| `PhysicsVelocity` | Authoring / Runtime | Optional `linear` and `angular` velocity synced bi-directionally for dynamic bodies |
| `CharacterController` | Authoring | Virtual character settings (`radius`, `halfHeight`, `maxSlopeAngleDeg`, `stepUpHeight`, `stickToFloorDistance`, `mass`, `maxPushStrength`, `layer`, `collisionMask`, `desiredVelocity`) |
| `CharacterControllerState` | `[TransientComponent]` | Runtime ground output (`groundState`, `isSupported`, `groundEntity`, `groundNormal`, `groundVelocity`, `actualVelocity`) |
| `PhysicsBodyRef` | `[TransientComponent]`, `ICleanupComponent` | Runtime cleanup handle storing `bodyId` (`INVALID_ID = uint.MaxValue`) |
| `PhysicsCharacterRef` | `[TransientComponent]`, `ICleanupComponent` | Runtime cleanup handle storing `characterId` (`INVALID_ID = uint.MaxValue`) |

### Static vs. Kinematic vs. Dynamic
- **Static**: Entity has `PhysicsCollider` + `LocalTransform`, and either has `StaticTransform` or omits `PhysicsBody`. Created with `DontActivate` on `BP_NON_MOVING` when `layer == PhysicsLayer.Static`.
- **Kinematic**: `PhysicsBody.Kinematic()`. Driven from ECS `LocalTransform` via `MoveKinematic(...)` inside `PhysicsStepSystem`.
- **Dynamic**: `PhysicsBody.Dynamic(mass, motionQuality)`. Automatically sleeps when inactive in Jolt; active dynamic bodies write poses (and `PhysicsVelocity`, if present) back to ECS.

### Factory Helpers
```csharp
// Static floor (cube mesh spans [-1, 1], scale sets half-extents in world space)
em.AddComponent(floor, PhysicsCollider.Box(float3.one, layer: PhysicsLayer.Static));
em.AddComponent(floor, default(StaticTransform));

// Dynamic cube
em.AddComponent(cube, PhysicsCollider.Box(float3.one, layer: PhysicsLayer.Dynamic));
em.AddComponent(cube, PhysicsBody.Dynamic(mass: 1.0f));
em.AddComponent(cube, default(PhysicsVelocity));

// Trigger volume
em.AddComponent(zone, PhysicsCollider.Sphere(2.0f, layer: PhysicsLayer.Trigger, isTrigger: true));
```

---

## 5. System Group & Execution Flow

### `PhysicsSystemGroup`

Defined in [PhysicsSystemGroup.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/PhysicsSystemGroup.cs):

```csharp
public sealed class PhysicsSystemGroup : SystemGroup
{
    public PhysicsSystemGroup()
        : base(parallelize: false)
    {
        AddSystem<PhysicsCleanupSystem>();
        AddSystem<PhysicsBuildSystem>();
        AddSystem<PhysicsStepSystem>();
    }
}
```

`parallelize: false` (added to `SystemGroup` in `Ghost.Entities`) keeps the three physics systems sequential on the calling thread so all `JobScheduler` worker threads stay free for Jolt's internal DAG jobs instead of contending with ECS system scheduling.

### Per-Frame Sequence

1. **`PhysicsCleanupSystem`** ([PhysicsCleanupSystem.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/PhysicsCleanupSystem.cs))
   - Matches `PhysicsBodyRef` without `PhysicsCollider` → calls `DestroyBody`, removes `PhysicsBodyRef`.
   - Matches `PhysicsCharacterRef` without `CharacterController` → calls `DestroyCharacter`, removes `PhysicsCharacterRef`.
   - Disposes `PhysicsWorld` in `OnCleanup`.

2. **`PhysicsBuildSystem`** ([PhysicsBuildSystem.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/PhysicsBuildSystem.cs))
   - Matches `PhysicsCollider` + `LocalTransform` without `PhysicsBodyRef` or `CharacterController`. Scales shape dimensions by `math.abs(transform.scale)` (note: sphere uses max axis; capsule/cylinder use max of X/Z for radius and Y for half-height) and attaches `PhysicsBodyRef` via `EntityCommandBuffer`.
   - Calls `OptimizeBroadPhase()` when 16 or more bodies are created in a single update (`OPTIMIZE_BROADPHASE_THRESHOLD = 16`).
   - Matches `CharacterController` + `LocalTransform` without `PhysicsCharacterRef`. Creates virtual characters, attaches `PhysicsCharacterRef`, and adds `CharacterControllerState` if missing.

3. **`PhysicsStepSystem`** ([PhysicsStepSystem.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/PhysicsStepSystem.cs))
   - Early-outs if `PhysicsWorld.IsPaused` or `fixedDeltaTime <= 0`.
   - Accumulates clamped frame `DeltaTime`. If `_accumulator < fixedDt`, updates `InterpolationAlpha` and returns without stepping.
   - **Sync ECS → Physics** (`SyncEcsToPhysics`): Queries `PhysicsBodyRef` + `PhysicsBody` + `LocalTransform` (without `Hierarchy`) and skips chunks where neither `LocalTransform` nor `PhysicsVelocity` changed since `LastSystemVersion`. Calls `MoveKinematic` for kinematics, `SetBodyTransformWhenChanged(..., wake: true)` when outside epsilon for non-kinematics, and `SetBodyVelocity` for dynamic bodies whose `PhysicsVelocity` changed.
   - **Substep Loop**: Up to `maxSubstepsPerFrame`, runs `backend.Step(fixedDt, collisionStepsPerSubstep)` and updates all `CharacterController` entities (writing back `LocalTransform`, calling `em.MarkChanged<LocalTransform>`, and updating `CharacterControllerState`). Excess accumulator time is zeroed if the substep cap is hit.
   - **Sync Physics → ECS** (`SyncPhysicsToEcs`): Iterates only **active** dynamic bodies from `GetActiveDynamicBodies()`. Writes `LocalTransform` (and calls `em.MarkChanged<LocalTransform>`) only when outside position/rotation epsilons (`1e-6f` squared / `0.99999f` dot). Writes `PhysicsVelocity` and marks it changed when present.
   - Sets `PhysicsWorld.InterpolationAlpha = _accumulator / fixedDt`.

> [!NOTE]
> `TransformSystem` and `UpdateGPUInstanceSystem` rely on `MarkChanged<LocalTransform>` to propagate moved bodies into `LocalToWorld` and `GPUScene`. Sleeping bodies are omitted from `GetActiveDynamicBodies()`, so they incur zero transform/GPU sync cost until woken.

---

## 6. `PhysicsWorld` API Reference

Exposed via `world.GetService<PhysicsWorld>()` ([PhysicsWorld.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/PhysicsWorld.cs)):

- **State & Events**: `Config`, `IsPaused`, `FixedDeltaTime`, `InterpolationAlpha`, `Gravity`, `ContactEvents` (`ReadOnlySpan<ContactEvent>`), `TriggerEvents` (`ReadOnlySpan<TriggerEvent>`).
- **Queries**:
  - `RayCast(origin, direction, maxDistance, out RayHit hit, layerMask = PhysicsLayer.All, ignoreEntity = default)`
  - `RayCastAll(origin, direction, maxDistance, Span<RayHit> results, layerMask = PhysicsLayer.All, ignoreEntity = default)`
  - `OverlapSphere(center, radius, Span<Entity> results, layerMask = PhysicsLayer.All)`
  - `OverlapBox(center, rotation, halfExtents, Span<Entity> results, layerMask = PhysicsLayer.All)`
- **Body Control**: `AddImpulse`, `AddForce`, `AddTorque`, `SetLinearVelocity`, `SetAngularVelocity`, `Teleport`, `MoveKinematic`, `WakeBody`, `SleepBody`.
- **Character Helpers**: `SetCharacterVelocity`, `TryGetCharacterGroundInfo`.

### Collision Layers (`PhysicsLayer`)

Fixed 32-layer table (`0..31`) in [PhysicsEnums.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/PhysicsEnums.cs):
- Built-in constants: `Default = 0`, `Static = 1`, `Dynamic = 2`, `Character = 3`, `Trigger = 4`, `Debris = 5`, `All = uint.MaxValue`.
- Helper: `PhysicsLayer.MaskOf(uint layer)`.
- Broadphase mapping in `JoltPhysicsBackend`: `PhysicsLayer.Static` maps to `BP_NON_MOVING (0)`; all other layers map to `BP_MOVING (1)`. All layer pairs collide except `Static` vs. `Static`.

---

## 7. Backend Internals (`Physics/Backend/`)

- **`JoltRuntime`** ([JoltRuntime.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/Backend/JoltRuntime.cs)): Process-wide ref-counted initialization (`RegisterDefaultAllocator`, trace/assert handlers, `CreateFactory`, `RegisterTypes`, and global proc table registration).
- **`JoltJobSystemBridge`** ([JoltJobSystemBridge.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/Backend/JoltJobSystemBridge.cs)):
  - Wraps `JPH_JobSystem.CallbackCreate`.
  - Falls back to inline single-threaded execution when `!useJobScheduler`, `scheduler == null`, or `scheduler.WorkerCount <= 1` (prevents nested barrier deadlock).
  - Stores `JoltJobSystemBridge bridge` directly inside `struct JoltJob : IJob` (no `GCHandle` lookup per job; `ConcurrentSlotMap<T>.Remove` clears completed slots to `default(T)`).
  - Tracks `[ThreadStatic] int t_currentThreadIndex` from `ctx.ThreadIndex` around `fn(arg)` so callbacks running inside Jolt jobs can index thread-local storage cleanly.
  - Maintains `_inFlightJobs` and calls `DrainInFlightJobs()` on `Dispose()` before destroying `JPH_JobSystem*`.
- **`JoltEventCollector`** ([JoltEventCollector.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/Backend/JoltEventCollector.cs)):
  - Allocates one cache-line-padded `ThreadBucket` (`UnsafeList<ContactEvent>` + `UnsafeList<TriggerEvent>` + 64 bytes padding) per `JobScheduler.ThreadLocalCount` slot (`0` = main thread, `1..WorkerCount` = worker threads).
  - `BeginStep()` clears all buckets and merged lists; `OnContactAdded`/`OnContactPersisted`/`OnContactRemoved` append non-atomically to `_buckets[GetBucketIndex()]`; `EndStep()` merges all buckets into flat `_contacts` and `_triggers` `UnsafeList<T>` spans.
- **`JoltShapeCache`** ([JoltShapeCache.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/Backend/JoltShapeCache.cs)): Ref-counted `UnsafeHashMap<ShapeKey, CacheEntry>` sharing native `JPH_Shape*` instances across entities with identical shape descriptors (including `centerOffset` / `rotationOffset` wrappers).
- **`JoltMath`** ([JoltMath.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Physics/Backend/JoltMath.cs)): Zero-cost conversions between Ghost math types and Jolt structs, plus `PackEntity`/`UnpackEntity` packing 8-byte `Entity` directly into Jolt `userData` (`ulong`) via `Unsafe.BitCast`.
- **`JoltQueryFilters`** & **`JoltCharacterManager`**: Native filter proc tables and `CharacterVirtual` lifecycle/update wrappers.

---

## 8. Known Quirks & Native Binding Notes

- **`joltc` `*_SetProcs` does not copy**: `JPH_ContactListener_SetProcs`, `JPH_ObjectLayerFilter_SetProcs`, and `JPH_BodyFilter_SetProcs` store raw pointers. Proc tables are allocated permanently via `NativeMemory.Alloc`, never on the stack.
- **`JobSystemCallback::CreateJobs` double-queue bug**: Pinned `joltc` (`add2fadd57f06468c1a5f70d0833ad6cf669a95d`) double-queues zero-dependency jobs. This is patched during native build in [generate.ps1](file:///f:/csharp/GhostEngine/src/ThirdParty/Ghost.Jolt/generate.ps1).
- **Trailing `job->Release()` after barrier unblock**: Jolt's barrier can unblock immediately after `job->Execute()` returns, while a worker is still executing the trailing `job->Release()`. Always drain `_inFlightJobs` to `0` before destroying the native job system.
- **`UnmanagedCallersOnly` bool return types**: Non-blittable `bool` return types throw `InvalidProgramException` in `UnmanagedCallersOnly` methods. Callbacks (`OnAssertFailed`, query filters) return `byte` (`1`/`0`) and are cast to the generated `bool` function-pointer signature.
- **`quaternion.GetHashCode()` recursion**: `Misaki.HighPerformance.Mathematics.quaternion.GetHashCode()` has an upstream infinite recursion (`math.hash(quaternion)` → `op_Implicit(float4)`). `ShapeKey.GetHashCode()` hashes the scalar `x, y, z, w` fields directly instead.
- **Note on `Ghost.Jolt` `Create*` wrapper generation**: Configured in [jolt.json](file:///f:/csharp/GhostEngine/src/Tools/Ghost.NativeWrapperGen/configs/jolt.json) (excludes `^JPH_BodyInterface_` from `Create*` factory mapping; renames `JPH_Shape_GetType`, `JPH_Body_GetBodyType`, and `JPH_Constraint_GetType` to avoid CS0108).

---

## 9. Reference & Tests

- **Sample scene**: [PhysicsTestScene.cs](file:///f:/csharp/GhostEngine/src/Test/TestGame/Scenes/PhysicsTestScene.cs) — static floor, 5-wide dynamic cube pyramid, dropped rotated cube, and Spacebar spawning. Select it in [LaunchProfile.cs](file:///f:/csharp/GhostEngine/src/Test/TestGame/LaunchProfile.cs).
- **Integration tests**: [JoltPhysicsIntegrationTests.cs](file:///f:/csharp/GhostEngine/src/Test/Ghost.UnitTest/Physics/JoltPhysicsIntegrationTests.cs).
- **Native binding smoke test**: [JoltBindingTest.cs](file:///f:/csharp/GhostEngine/src/Test/Ghost.MicroTest/JoltBindingTest.cs).
