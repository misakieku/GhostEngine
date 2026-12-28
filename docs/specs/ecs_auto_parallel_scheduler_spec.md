# GhostEngine ECS Auto-Parallel Scheduler & `ComponentLookup<T>` Specification

> **Status**: Implemented
> **Scope**: `Ghost.Entities` (`SystemGroup`, `SystemBase`, `SystemAPI`, `World`, `QueryBuilder`, `EntityQuery`, `ComponentAccess`, `ComponentLookup<T>`, `ComponentLookupRW<T>`), `Ghost.Engine` systems
> **Goal**: Replace manual `[UpdateAfter<T>]`-only ordering and raw `EntityManager` random-access calls with explicit Read/Write component dependency tracking so `SystemGroup` automatically parallelizes non-conflicting systems without data races.

---

## 1. Problem Statement

Previously in [System.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Entities/System.cs):
1. `SystemGroup.SortSystems` ran **before** `Initialize()` and built its execution DAG **solely** from `[UpdateAfter<T>]` / `[UpdateBefore<T>]` attributes, with no knowledge of which components each system reads or writes.
2. `SystemBase.OnUpdate` can execute on **any worker thread** via `DynamicSystemJob`, so two systems in a parallel `SystemGroup` touching the same component without an explicit attribute silently raced.
3. Random-access reads by arbitrary `Entity` (such as `AnimLookAt.targetEntity` in [AnimationEvaluateSystem.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/AnimationEvaluateSystem.cs)) either called `EntityManager.GetComponent<T>` directly or required manual pre-pass caches (`_lookAtTargetPositions`).
4. `ChunkView.GetComponentDataRW<T>()` did not validate `EntityQueryMask.writeAccess`, allowing systems to mutate components on queries built with `WithAll<T>()` instead of `WithAllRW<T>()`.

---

## 2. Design Principles

- **Single source of truth**: No duplicate `[ReadComponent<T>]` / `[WriteComponent<T>]` attributes. Dependency masks come exclusively from the handles acquired during `OnInitialize(scoped in SystemAPI systemAPI)`:
  - `QueryBuilder.Build(World)` (automatically recorded via `World.ActiveSystemAccess` scoped in `try/finally` during `SystemGroup.Initialize`)
  - `systemAPI.RegisterQuery(Identifier<EntityQuery>)` (for reusing an already-built query)
  - `systemAPI.GetComponentLookup<T>()` / `systemAPI.GetComponentLookupRW<T>()`
- **Existing query naming**: Keep `WithAll<T>()` / `WithPresent<T>()` as **Read** and `WithAllRW<T>()` / `WithPresentRW<T>()` as **Write** (matching `EntityQueryMask.writeAccess`, which already drives change-version bumping across `ForEach`, `JobEntity`, `ComponentIterator`, and `EntityComponentIterator`).
- **Deterministic conflict resolution**: Preserve explicit `[UpdateAfter<T>]` / `[UpdateBefore<T>]` ordering as hard edges, then synthesize minimal Read/Write hazard edges in canonical topological order.
- **Zero-GC steady state**: Dependency analysis runs **once** after `SystemGroup.Initialize` (or when `_version != _sortedVersion`), never per frame.
- **NativeAOT & unmanaged compatible**: `ComponentLookup<T>` / `ComponentLookupRW<T>` are thin `readonly unsafe struct` wrappers over `EntityManager` and `ComponentTypeID<T>.Value`; `ComponentAccess` uses `UnsafeList<ulong>` bitsets.

---

## 3. Public API Design

### 3.1 `ComponentLookup<T>` & `ComponentLookupRW<T>`

- `ComponentLookup<T>`: `Has(Entity)`, `TryGet(Entity, out T)`, `GetRef(Entity)` (`ref readonly T`). Safe for concurrent reads from parallel `IJobChunk` jobs when no writer runs concurrently.
- `ComponentLookupRW<T>`: `Has(Entity)`, `TryGet(Entity, out T)`, `GetRef(Entity)` (`ref T` + `MarkChanged<T>`). Serialized against all readers and writers of `T` at the system level. Do not call `GetRef` concurrently from multiple workers inside the same parallel `IJobChunk` because it writes the chunk version slot.

### 3.2 `QueryBuilder` & `ChunkView`

- `WithAll<T>()` / `WithPresent<T>()` record `Read(T)` in `EntityQueryMask.readAccess`.
- `WithAllRW<T>()` / `WithPresentRW<T>()` record `Write(T)` in `EntityQueryMask.writeAccess`.
- `WithOptional<T>()` / `WithOptionalRW<T>()` record `Read(T)` / `Write(T)` without adding a structural archetype requirement (for conditional `chunk.HasComponent<T>()` accesses).
- `QueryBuilder.Build(World)` stays a single API: if `world.ActiveSystemAccess != null`, it merges the resolved query's `readAccess` and `writeAccess` into the initializing system's `ComponentAccess`.
- Under `#if GHOST_SAFETY_CHECKS`, `ChunkView.GetComponentDataRW<T>()` asserts that `T` is present in `_writeAccess`.

### 3.3 Scheduling Attributes

- `[MainThreadOnly]`: forces execution on the calling thread instead of `DynamicSystemJob` (waits on valid dependency handles inline and leaves its own handle invalid for downstream nodes).
- `[SyncPoint]`: inserts a full barrier (conflicts with every other system in the group), used for systems that mutate external state or perform direct structural work.

### 3.4 `ComponentAccess`

```csharp
internal struct ComponentAccess : IDisposable
{
    public UnsafeList<ulong> readMask;
    public UnsafeList<ulong> writeMask;
    public bool isSyncPoint;
    public bool mainThreadOnly;
}
```

`ConflictsWith` returns `true` when either node is a sync point or when `(write ∩ other.read) ∪ (read ∩ other.write) ∪ (write ∩ other.write) ≠ ∅`.

---

## 4. `SystemGroup` DAG Compilation Flow

1. `SystemManager.InitializeAll()` calls `Initialize` directly without a pre-init `SortSystems()` pass.
2. `SystemGroup.Initialize` allocates one `ComponentAccess` slot per child system (`AllocationOption.Clear`), sets `World.ActiveSystemAccess` inside `try/finally`, and invokes `Initialize(in nodeAPI)` for each child.
3. After all children initialize, `SystemGroup` calls `SortSystems()` once:
   - Topologically sorts explicit `[UpdateAfter]` / `[UpdateBefore]` edges into canonical order `S[0..N-1]`.
   - Adds directed hazard edge `j -> i` (`j < i`) whenever `access[j].ConflictsWith(access[i])`.
   - Runs transitive reduction so redundant edges (`j -> i` when `j -> k -> i` exists) are removed.
   - Compiles `SystemNode[]` (including `mainThreadOnly`) and `_leafNodeIndices`.
4. Nested `SystemGroup`s merge all child `ComponentAccess` masks into the parent group's `systemAPI.Access`.

---

## 5. Phased Rollout

- **Implemented**:
  - `ComponentAccess`, `ComponentLookup<T>`, `ComponentLookupRW<T>`, `[MainThreadOnly]`, `[SyncPoint]`.
  - `EntityQueryMask.readAccess`, `WithOptional` / `WithOptionalRW` (plus T4 generic overloads), `ChunkView.GetComponentDataRW<T>()` safety assert, `World.ActiveSystemAccess` auto-registration in `QueryBuilder.Build(World)`.
  - Post-`Initialize` `SystemGroup` DAG compilation with transitive reduction, `[MainThreadOnly]`, `[SyncPoint]`, and nested group propagation.
  - Migration of `Ghost.Engine` systems (including removing `_lookAtTargetPositions` and `_lookAtQueryID` from `AnimationEvaluateSystem`).
  - Collapsed `EngineCore.SetupDefaultSystemGroups` into 4 parallel DAG groups (`PreSimulationSystemGroup`, `SimulationSystemGroup`, `PostSimulationSystemGroup`, `RenderSystemGroup`) and removed the obsolete `AnimationSystemGroup`, `PhysicsSystemGroup`, `TransformSystemGroup`, and `AudioSystemGroup` classes.
