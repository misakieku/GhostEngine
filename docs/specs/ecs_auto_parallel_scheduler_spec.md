# GhostEngine ECS Auto-Parallel Scheduler & `ComponentLookup<T>` Specification

> **Status**: Draft / Design Spec
> **Scope**: `Ghost.Entities` (`SystemGroup`, `SystemBase`, `SystemAPI`, `QueryBuilder`, `EntityQuery`, `ComponentLookup<T>`), `Ghost.Engine` (collapsible frame-phase groups noted in [EngineCore.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/EngineCore.cs#L159))
> **Goal**: Replace manual `[UpdateAfter<T>]`-only ordering and raw `EntityManager` random-access calls with explicit Read/Write component dependency tracking so `SystemGroup` automatically parallelizes non-conflicting systems without data races.

---

## 1. Problem Statement

Today in [System.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Entities/System.cs#L247-L370):
1. `SystemGroup.Sort` builds its execution DAG **solely** from `[UpdateAfter<T>]` / `[UpdateBefore<T>]` attributes. It has no knowledge of which components each system reads or writes.
2. `SystemBase.OnUpdate` can execute on **any worker thread** via `DynamicSystemJob`, so two systems in a parallel `SystemGroup` that touch the same component without an explicit attribute silently race.
3. Random-access reads by arbitrary `Entity` (such as `AnimLookAt.targetEntity` in [AnimationEvaluateSystem.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/AnimationEvaluateSystem.cs)) either call `EntityManager.GetComponent<T>` directly (invisible to the scheduler) or require manual pre-pass caches (`_lookAtTargetPositions`).
4. `QueryBuilder.WithAll<T>()` does not distinguish read-only iteration from read-write mutation (`GetComponentData<T>` vs `GetComponentDataRW<T>`).

---

## 2. Design Goals

- **Zero hidden dependencies**: Systems declare every component they read or write via typed handles (`QueryBuilder` + `ComponentLookup<T>` / `ComponentLookupRW<T>`) or explicit fallback attributes.
- **Deterministic conflict resolution**: Preserve explicit `[UpdateAfter<T>]` / `[UpdateBefore<T>]` ordering as hard edges, then synthesize minimal Read/Write hazard edges automatically in declaration order.
- **Zero-GC steady state**: Dependency analysis runs **once** during `SystemGroup` graph compilation (when `_version != _sortedVersion`), never per frame.
- **NativeAOT & unmanaged compatible**: `ComponentLookup<T>` and `ComponentLookupRW<T>` are thin `readonly struct` wrappers over `EntityManager` and `ComponentTypeID<T>.Value` with zero boxing or heap allocation.
- **Incremental adoption**: Existing systems continue compiling while migrating from `WithAll<T>()` / raw `EntityManager` to `WithRead<T>()` / `WithWrite<T>()` / `ComponentLookup<T>`.

---

## 3. Public API Design

### 3.1 `ComponentLookup<T>` & `ComponentLookupRW<T>` (Random Access)

Thin value-type handles mirroring `chunk.GetComponentData<T>()` vs `chunk.GetComponentDataRW<T>()` naming:

```csharp
/// <summary>
/// Read-only random-access lookup for component <typeparamref name="T"/> by arbitrary <see cref="Entity"/>.
/// Declares a Read dependency on <typeparamref name="T"/> with the owning <see cref="SystemGroup"/>.
/// </summary>
public readonly unsafe struct ComponentLookup<T>
    where T : unmanaged, IComponentData
{
    private readonly EntityManager _entityManager;

    internal ComponentLookup(EntityManager entityManager)
    {
        _entityManager = entityManager;
    }

    public bool Has(Entity entity) => _entityManager.HasComponent(entity, ComponentTypeID<T>.Value);

    public bool TryGet(Entity entity, out T value)
    {
        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        if (ptr == null)
        {
            value = default;
            return false;
        }

        value = *(T*)ptr;
        return true;
    }

    public ref readonly T GetRef(Entity entity)
    {
        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        Logger.DebugAssert(ptr != null, $"ComponentLookup<{typeof(T).Name}> missing on {entity}.");
        return ref *(T*)ptr;
    }
}

/// <summary>
/// Read-write random-access lookup for component <typeparamref name="T"/> by arbitrary <see cref="Entity"/>.
/// Declares a Write dependency on <typeparamref name="T"/> with the owning <see cref="SystemGroup"/>.
/// </summary>
public readonly unsafe struct ComponentLookupRW<T>
    where T : unmanaged, IComponentData
{
    private readonly EntityManager _entityManager;

    internal ComponentLookupRW(EntityManager entityManager)
    {
        _entityManager = entityManager;
    }

    public bool Has(Entity entity) => _entityManager.HasComponent(entity, ComponentTypeID<T>.Value);

    public bool TryGet(Entity entity, out T value)
    {
        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        if (ptr == null)
        {
            value = default;
            return false;
        }

        value = *(T*)ptr;
        return true;
    }

    public ref T GetRef(Entity entity)
    {
        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        Logger.DebugAssert(ptr != null, $"ComponentLookupRW<{typeof(T).Name}> missing on {entity}.");
        _entityManager.MarkChanged<T>(entity);
        return ref *(T*)ptr;
    }
}
```

#### Obtaining Lookups via `SystemAPI` / `SystemBase`

```csharp
// Inside OnInitialize(scoped in SystemAPI systemAPI):
_localToWorldLookup = systemAPI.GetComponentLookup<LocalToWorld>();
_localTransformLookup = systemAPI.GetComponentLookup<LocalTransform>();
```

Calling `systemAPI.GetComponentLookup<T>()` or `systemAPI.GetComponentLookupRW<T>()` registers `ComponentTypeID<T>.Value` into the system's `ComponentAccess` record (read set or write set).

### 3.2 `QueryBuilder` Read/Write Declaration

Extend `QueryBuilder` with explicit access intent while preserving structural filters (`WithAll`, `WithAny`, `WithAbsent`):

- `WithRead<T>()` — includes `T` in the archetype mask **and** records `Read(T)` in `EntityQuery.Access`.
- `WithWrite<T>()` — includes `T` in the archetype mask **and** records `Write(T)` in `EntityQuery.Access`.
- `WithAll<T>()` (migration default) — records **`Write(T)`** conservatively when strict mode is enabled (or `Unknown` / sync-barrier during transition) until call sites opt into `WithRead<T>()` / `WithWrite<T>()`.
- `WithReadOptional<T>()` / `WithWriteOptional<T>()` — records `Read(T)` / `Write(T)` without requiring `T` in the archetype filter (replaces implicit `chunk.HasComponent<T>()` reads/writes).

In `DEBUG` / `GHOST_SAFETY_CHECKS`:
- Calling `chunk.GetComponentDataRW<T>()` on a query that only registered `Read(T)` (and not `Write(T)`) triggers `Logger.DebugAssert`.

### 3.3 Escape-Hatch Attributes (Non-Query & External State)

For edge cases that don't fit queries or lookups:

```csharp
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class ReadComponentAttribute<T> : Attribute where T : unmanaged, IComponentData { }

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class WriteComponentAttribute<T> : Attribute where T : unmanaged, IComponentData { }

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class MainThreadOnlyAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class SyncPointAttribute : Attribute { }
```

- **`[ReadComponent<T>]` / `[WriteComponent<T>]`**: declares manual access when a system touches components via raw `EntityManager` or helper services.
- **`[MainThreadOnly]`**: forces execution on the calling thread instead of `DynamicSystemJob`.
- **`[SyncPoint]`**: inserts a full barrier (depends on all preceding systems; all subsequent systems depend on it) — used for systems that call `EntityManager` structurally or mutate shared external state (e.g., physics/audio world ticks).

### 3.4 `ComponentAccess` Footprint

Each `SystemBase` (or `ISystem` via optional interface `IComponentAccessProvider`) exposes a `ComponentAccess` snapshot built during `Initialize`:

```csharp
public struct ComponentAccess
{
    public BitSet readMask;   // Indexed by ComponentTypeID<T>.Value
    public BitSet writeMask;  // Indexed by ComponentTypeID<T>.Value
    public bool isSyncPoint;
    public bool mainThreadOnly;

    public readonly bool ConflictsWith(in ComponentAccess other)
    {
        if (isSyncPoint || other.isSyncPoint)
        {
            return true;
        }

        return writeMask.Overlaps(in other.readMask)
            || readMask.Overlaps(in other.writeMask)
            || writeMask.Overlaps(in other.writeMask);
    }
}
```

> **Random-access conservatism**: `ComponentLookup<T>` and `ComponentLookupRW<T>` can touch any archetype carrying `T`, so they set the bit for `T` unconditionally. Two systems reading `ComponentLookup<LocalToWorld>` still run in parallel; either conflicts with any system writing `LocalToWorld`.

---

## 4. `SystemGroup` DAG Compilation Rules

When `SystemGroup` compiles `_compiledNodes` (after `InitializeAll` or whenever `_version != _sortedVersion`):

```mermaid
flowchart TD
    A["Collect explicit edges ([UpdateAfter] / [UpdateBefore])"]
    B["Topological sort -> canonical linear order S[0..N-1]"]
    C["Gather ComponentAccess (Queries + Lookups + Attributes) per node"]
    D["For each i in 0..N-1, for each j in 0..i-1:"]
    E{"S[j] conflicts with S[i]?"}
    F["Add dependency edge j -> i"]
    G["Transitive reduction (remove redundant edges)"]
    H["Compile SystemNode[] + leaf indices for JobScheduler"]

    A --> B --> C --> D --> E
    E -- Yes --> F --> G
    E -- No --> G
    G --> H
```

1. **Explicit edges first**: Honor `[UpdateAfter<T>]` / `[UpdateBefore<T>]` and throw on explicit cycles exactly as today.
2. **Preserve deterministic order on conflict**: Using the topological order `S[0..N-1]`, whenever `S[j]` (`j < i`) has `S[j].Access.ConflictsWith(S[i].Access)`, add edge `j -> i`.
   - Write-after-Read, Read-after-Write, and Write-after-Write hazards are all automatically serialized in deterministic order.
   - Read-after-Read (`Write ∩ Read == ∅ && Read ∩ Write == ∅ && Write ∩ Write == ∅`) runs **concurrently** on `JobScheduler` workers.
3. **Transitive reduction**: Drop redundant edges (`a -> c` when `a -> b -> c` already exists) so `dependencyIndices` stays compact and job-wake overhead stays minimal.
4. **ECB isolation**: Structural mutations recorded into `SystemUpdateAPI.EntityCommandBuffer` are thread-local and play back at the world sync point, so they never introduce component conflicts inside the group.
5. **Debug validation**: In `GHOST_SAFETY_CHECKS`, optionally log the compiled DAG edges (and detect accidental `GetComponentDataRW<T>` without `Write(T)` declaration).

---

## 5. Before / After: `AnimationEvaluateSystem`

Once `ComponentLookup<T>` lands, `_lookAtTargetPositions` (`UnsafeHashMap<Entity, float3>`), `_lookAtQueryID`, `OnCleanup`, and the entire pre-pass loop in [AnimationEvaluateSystem.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/AnimationEvaluateSystem.cs) collapse to:

```csharp
// In OnInitialize:
_localToWorldLookup = systemAPI.GetComponentLookup<LocalToWorld>();
_localTransformLookup = systemAPI.GetComponentLookup<LocalTransform>();

// Inside the parallel evaluation job:
var targetWorld = lookAt.worldTarget;
if (lookAt.targetEntity.IsValid)
{
    if (localToWorldLookup.TryGet(lookAt.targetEntity, out var ltw))
    {
        targetWorld = ltw.matrix.c3.xyz;
    }
    else if (localTransformLookup.TryGet(lookAt.targetEntity, out var lt))
    {
        targetWorld = lt.position;
    }
}
```

- Zero pre-pass.
- Zero `UnsafeHashMap` allocation or lifetime management.
- Zero raw `EntityManager` inside worker jobs.
- Scheduler automatically knows `AnimationEvaluateSystem` reads `LocalToWorld` and `LocalTransform` and runs it in parallel with any other read-only consumer.

---

## 6. Phased Implementation Plan

1. **Phase 1 — Access Metadata & Lookups (`Ghost.Entities`)**
   - Add `ComponentAccess` bitset struct (sized dynamically or backed by unmanaged `UnsafeList<ulong>`).
   - Add `ComponentLookup<T>` and `ComponentLookupRW<T>`.
   - Extend `SystemAPI` with `GetComponentLookup<T>()` / `GetComponentLookupRW<T>()` and a `ComponentAccess` builder hook attached to `SystemBase`.
   - Add `[ReadComponent<T>]`, `[WriteComponent<T>]`, `[MainThreadOnly]`, and `[SyncPoint]` attributes.
2. **Phase 2 — `QueryBuilder` Read/Write Split**
   - Add `WithRead<T>()`, `WithWrite<T>()`, `WithReadOptional<T>()`, `WithWriteOptional<T>()` to `QueryBuilder` / `EntityQuery`.
   - Add `#if GHOST_SAFETY_CHECKS` assertions when calling `GetComponentDataRW<T>()` without `Write(T)`.
   - Default legacy `WithAll<T>()` conservatively to `Write(T)` (or opt-in `strictAccess` flag) while migrating engine systems.
3. **Phase 3 — `SystemGroup` Automatic Hazard Edges**
   - Update `SystemGroup` compilation to run **after** `InitializeAll()` (when all queries and lookups have been registered), insert hazard edges from `ComponentAccess.ConflictsWith`, apply transitive reduction, and honor `[MainThreadOnly]`.
   - Add unit tests in `Ghost.UnitTest` verifying: Read-Read parallelizes, Write-Read / Read-Write / Write-Write serialize in order, `ComponentLookup<T>` conflicts with any writer of `T`, and explicit `[UpdateAfter]` overrides remain intact.
4. **Phase 4 — Engine System Migration**
   - Replace `_lookAtTargetPositions` in `AnimationEvaluateSystem` with `ComponentLookup<LocalToWorld>` and `ComponentLookup<LocalTransform>`.
   - Audit existing `Ghost.Engine` systems to use `WithRead<T>()` / `WithWrite<T>()`, enabling the 4-group parallel DAG refactor noted in [EngineCore.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/EngineCore.cs#L159).
