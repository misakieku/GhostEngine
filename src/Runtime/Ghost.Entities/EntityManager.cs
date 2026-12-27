using Ghost.Core;
using Ghost.Core.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.Runtime.CompilerServices;

namespace Ghost.Entities;

internal struct EntityLocation : IComparable<EntityLocation>
{
    public int archetypeID;
    public int chunkIndex;
    public int rowIndex;

    public readonly int CompareTo(EntityLocation other)
    {
        var archComp = archetypeID.CompareTo(other.archetypeID);
        if (archComp != 0)
        {
            return archComp;
        }

        var chunkComp = chunkIndex.CompareTo(other.chunkIndex);
        if (chunkComp != 0)
        {
            return chunkComp;
        }

        return rowIndex.CompareTo(other.rowIndex);
    }
}

/// <summary>
/// A manager for creating, destroying, and managing entities and their components.
/// </summary>
/// <remarks>
/// All methods in this class are not thread-safe and all of them will cause structural changes if not mentioned otherwise.
/// Use <see cref="EntityCommandBuffer"/> to defer structural changes to a safe point.
/// </remarks>
public unsafe partial class EntityManager : IDisposable
{
    private readonly World _world;
    private UnsafeSlotMap<EntityLocation> _entityLocations;
    private bool _disposed;

    public World World => _world;
    public int EntityCount => _entityLocations.Count;

    internal EntityManager(World world, int initialCapacity)
    {
        _world = world;
        _entityLocations = new UnsafeSlotMap<EntityLocation>(initialCapacity, AllocationHandle.Persistent, AllocationOption.Clear);
    }

    ~EntityManager()
    {
        Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetEntityLocation(Entity entity, out EntityLocation location)
    {
        return _entityLocations.TryGetElementAt(entity.ID, entity.Generation, out location);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Error UpdateEntityLocation(Entity entity, Identifier<Archetype> newArchetypeID, int newChunkIndex, int newRowIndex)
    {
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        location.archetypeID = newArchetypeID;
        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Result<EntityLocation, Error> GetEntityLocation(Entity entity)
    {
        if (_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return location;
        }

        return Error.NotFound;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Clear()
    {
        _entityLocations.Clear();
    }

    /// <summary>
    /// Get or compute the cleanup archetype for <paramref name="archetype"/>.
    /// The cleanup archetype contains only <see cref="ICleanupComponent"/> components,
    /// so they can get a final tick before the entity is fully destroyed.
    /// </summary>
    private Identifier<Archetype> GetOrCreateCleanupArchetype(ref Archetype archetype)
    {
        if (archetype._cleanupEdge >= 0)
        {
            return archetype._cleanupEdge;
        }

        // Capture the ID before CreateArchetype may reallocate _archetypes (which would
        // invalidate the `archetype` ref).
        var archetypeID = archetype.ID;
        ref var signature = ref archetype._signature;

        // Count cleanup components, then collect their IDs directly from the (always
        // cleared) signature bitset. Iterating the signature twice avoids building a
        // second bitset — the IDs are needed for the canonical hash anyway, and a
        // second allocation only adds a failure mode.
        var compCount = 0;
        var it = signature.GetIterator();
        while (it.Next(out var componentID))
        {
            if (ComponentRegistry.GetComponentInfo(componentID).IsCleanup)
            {
                compCount++;
            }
        }

        Span<Identifier<IComponent>> componentTypeIDs = stackalloc Identifier<IComponent>[compCount];
        var collectIt = signature.GetIterator();
        var i = 0;
        while (collectIt.Next(out var componentID))
        {
            if (ComponentRegistry.GetComponentInfo(componentID).IsCleanup)
            {
                componentTypeIDs[i++] = componentID;
            }
        }

        // Hash canonically from the component ID list so the lookup matches every other
        // creation path (see ComponentRegistry.GetHashCodeForTypeIDs).
        var newSignatureHash = ComponentRegistry.GetHashCodeForTypeIDs(componentTypeIDs);
        var newArcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(newSignatureHash);
        if (newArcID.IsInvalid)
        {
            newArcID = _world.ComponentManager.CreateArchetype(componentTypeIDs, newSignatureHash);
        }

        // IMPORTANT: CreateArchetype may have reallocated _archetypes — re-fetch by ID.
        _world.ComponentManager.GetArchetypeReference(archetypeID)._cleanupEdge = newArcID;
        return newArcID;
    }

    /// <summary>
    /// Look up or create an archetype from a <see cref="SpanBitSet"/> signature.
    /// The hash is computed canonically from the component ID list (see
    /// <see cref="ComponentRegistry.GetHashCodeForTypeIDs"/>), so it matches every
    /// other creation/lookup path regardless of bitset sizing.
    /// </summary>
    private Identifier<Archetype> FindOrCreateArchetype(scoped in SpanBitSet signature, int componentCount)
    {
        Span<Identifier<IComponent>> componentTypeIDs = stackalloc Identifier<IComponent>[componentCount];

        var it = signature.GetIterator();
        var i = 0;
        while (it.Next(out var cid))
        {
            componentTypeIDs[i++] = cid;
        }

        var hash = ComponentRegistry.GetHashCodeForTypeIDs(componentTypeIDs);
        var arcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(hash);
        if (arcID.IsInvalid)
        {
            arcID = _world.ComponentManager.CreateArchetype(componentTypeIDs, hash);
        }

        return arcID;
    }

    private static void CopyData(ref Archetype oldArch, int oldChunk, int oldRow,
                                 ref Archetype newArch, int newChunk, int newRow)
    {
        // Iterate every component space in the OLD archetype
        for (var i = 0; i < oldArch._layouts.Count; i++)
        {
            var layout = oldArch._layouts[i];

            var src = oldArch._chunks[oldChunk].GetUnsafePtr() + layout.offset + (layout.size * oldRow);
            var r = newArch.GetLayout(layout.componentID);
            if (r.Error != Error.None)
            {
                // New archetype does not have this component, skip it.
                // This can happen when removing components.
                continue;
            }

            var dst = newArch._chunks[newChunk].GetUnsafePtr() + r.Value.offset + (layout.size * newRow);

            MemoryUtility.MemCpy(dst, src, (nuint)layout.size);
        }
    }

    /// <summary>
    /// Create an entity with no components.
    /// </summary>
    /// <returns>The created entity.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity CreateEntity()
    {
        var entities = (Span<Entity>)stackalloc Entity[1];
        CreateEntities(entities);

        return entities[0];
    }

    /// <summary>
    /// Create an entity with specified components.
    /// </summary>
    /// <param name="set">A set of component space IDs to add to the entities.</param>
    /// <returns>The created entity.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity CreateEntity(ComponentSetView set)
    {
        var entities = (Span<Entity>)stackalloc Entity[1];
        CreateEntities(entities, set);

        return entities[0];
    }

    /// <summary>
    /// Create multiple entities with no components.
    /// </summary>
    /// <param name="entities">The span to store the created entities.</param>
    public void CreateEntities(Span<Entity> entities)
    {
        ref var emptyArchetype = ref _world.ComponentManager.GetArchetypeReference(World.EmptyArchetypeID);

        using var scope = AllocationManager.CreateStackScope();
        using var chunkIndices = new UnsafeArray<int>(entities.Length, scope.AllocationHandle);
        using var rowIndices = new UnsafeArray<int>(entities.Length, scope.AllocationHandle);

        emptyArchetype.AllocateEntities(chunkIndices, rowIndices);

        for (var i = 0; i < entities.Length; i++)
        {
            var id = _entityLocations.Add(new EntityLocation
            {
                archetypeID = World.EmptyArchetypeID,
                chunkIndex = chunkIndices[i],
                rowIndex = rowIndices[i]
            }, out var generation);

            var entity = new Entity(id, generation);
            emptyArchetype.SetEntity(chunkIndices[i], rowIndices[i], entity);

            entities[i] = entity;
        }
    }

    /// <summary>
    /// Create multiple entities with no components.
    /// </summary>
    /// <param name="count">The number of entities to create.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CreateEntities(int count)
    {
        ref var emptyArchetype = ref _world.ComponentManager.GetArchetypeReference(World.EmptyArchetypeID);

        using var scope = AllocationManager.CreateStackScope();
        using var chunkIndices = new UnsafeArray<int>(count, scope.AllocationHandle);
        using var rowIndices = new UnsafeArray<int>(count, scope.AllocationHandle);

        emptyArchetype.AllocateEntities(chunkIndices, rowIndices);

        for (var i = 0; i < count; i++)
        {
            var id = _entityLocations.Add(new EntityLocation
            {
                archetypeID = World.EmptyArchetypeID,
                chunkIndex = chunkIndices[i],
                rowIndex = rowIndices[i]
            }, out var generation);

            var entity = new Entity(id, generation);
            emptyArchetype.SetEntity(chunkIndices[i], rowIndices[i], entity);
        }
    }

    /// <summary>
    /// Create multiple entities with specified components.
    /// </summary>
    /// <param name="entities">The span to store the created entities.</param>
    /// <param name="set">A set of component space IDs to add to the entities.</param>
    /// <returns>An array of the created entities.</returns>
    public void CreateEntities(Span<Entity> entities, ComponentSetView set)
    {
        var hash = set.ComponentHashCode;
        var arcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(hash);

        if (arcID.IsInvalid)
        {
            arcID = _world.ComponentManager.CreateArchetype(set.Components, hash);
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(arcID);

        using var scope = AllocationManager.CreateStackScope();
        using var chunkIndices = new UnsafeArray<int>(entities.Length, scope.AllocationHandle);
        using var rowIndices = new UnsafeArray<int>(entities.Length, scope.AllocationHandle);

        archetype.AllocateEntities(set.SharedComponentData, set.SharedDataHashCode, chunkIndices, rowIndices);

        for (var i = 0; i < entities.Length; i++)
        {
            var id = _entityLocations.Add(new EntityLocation
            {
                archetypeID = arcID,
                chunkIndex = chunkIndices[i],
                rowIndex = rowIndices[i]
            }, out var generation);

            var entity = new Entity(id, generation);
            archetype.SetEntity(chunkIndices[i], rowIndices[i], entity);

            entities[i] = entity;
        }
    }

    /// <summary>
    /// Create multiple entities with specified components.
    /// </summary>
    /// <param name="count">The number of entities to create.</param>
    /// <param name="set">A set of component space IDs to add to the entities.</param>
    public void CreateEntities(int count, ComponentSetView set)
    {
        var hash = set.ComponentHashCode;
        var arcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(hash);

        if (arcID.IsInvalid)
        {
            arcID = _world.ComponentManager.CreateArchetype(set.Components, hash);
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(arcID);

        using var scope = AllocationManager.CreateStackScope();
        using var chunkIndices = new UnsafeArray<int>(count, scope.AllocationHandle);
        using var rowIndices = new UnsafeArray<int>(count, scope.AllocationHandle);

        archetype.AllocateEntities(set.SharedComponentData, set.SharedDataHashCode, chunkIndices, rowIndices);

        for (var i = 0; i < count; i++)
        {
            var id = _entityLocations.Add(new EntityLocation
            {
                archetypeID = arcID,
                chunkIndex = chunkIndices[i],
                rowIndex = rowIndices[i]
            }, out var generation);

            var entity = new Entity(id, generation);
            archetype.SetEntity(chunkIndices[i], rowIndices[i], entity);
        }
    }

    private Error DestroyEntity_Internal(Entity entity, EntityLocation location)
    {
        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        // DestoryManagedEntityIfExists(in archetype, location);
        var r = archetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        if (r != Error.None)
        {
            return r;
        }

        if (!_entityLocations.Remove(entity.ID, entity.Generation))
        {
            return Error.NotFound;
        }

        return Error.None;
    }

    /// <summary>
    /// Destroy the specified entity.
    /// </summary>
    /// <remarks>
    /// If the entity has <see cref="ICleanupComponent"/> components, it is moved to the
    /// cleanup archetype (where it survives until a system destroys it again) instead of
    /// being removed immediately. <see cref="Error.None"/> is returned in both cases.
    /// </remarks>
    /// <returns>The result status of the operation.</returns>
    public Error DestroyEntity(Entity entity)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        // 0 means no cleanup component (since 0 is the empty archetype), -1 means haven't computed yet, positive value means the archetype id of the cleanup edge.
        if (archetype._cleanupEdge == 0)
        {
            return DestroyEntity_Internal(entity, location);
        }

        var newArcID = GetOrCreateCleanupArchetype(ref archetype);

        // Entity is already in the cleanup archetype (e.g. it only carries cleanup
        // components): destroy it for real. Without this case, cleanup entities could
        // never actually be removed.
        if (newArcID.Value == location.archetypeID)
        {
            return DestroyEntity_Internal(entity, location);
        }

        // Migrate the entity into the cleanup archetype: copy its data (cleanup components
        // included) and remove it from the source archetype.
        ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);
        newArchetype.AllocateEntity(out var newChunkIndex, out var newRowIndex);

        // GetOrCreateCleanupArchetype may have reallocated _archetypes — re-fetch by ID.
        ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                ref newArchetype, newChunkIndex, newRowIndex);

        newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);

        var r = oldArchetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None);
        if (r != Error.None)
        {
            return r;
        }

        UpdateEntityLocation(entity, newArcID, newChunkIndex, newRowIndex);

        return Error.None;
    }

    private struct MigratedEntity
    {
        public Entity entity;
        public int archetypeID;
        public int chunkIndex;
        public int rowIndex;
    }

    /// <summary>
    /// Destroy the specified entities.
    /// </summary>
    /// <remarks>
    /// Entities with <see cref="ICleanupComponent"/> components are migrated to the cleanup
    /// archetype and survive until they are destroyed again. All removals are batched per
    /// (archetype, chunk) so the swap-removal bookkeeping stays consistent.
    /// </remarks>
    /// <param name="entities">The entities to destroy.</param>
    public void DestroyEntities(params ReadOnlySpan<Entity> entities)
    {
        if (entities.IsEmpty)
        {
            return;
        }

        using var scope = AllocationManager.CreateStackScope();
        using var toRemove = new UnsafeList<EntityLocation>(entities.Length, scope.AllocationHandle);
        using var destroyed = new UnsafeList<Entity>(entities.Length, scope.AllocationHandle);
        using var migrated = new UnsafeList<MigratedEntity>(entities.Length, scope.AllocationHandle);
        using var rowIndicesCache = new UnsafeList<int>(32, scope.AllocationHandle);

#if GHOST_SAFETY_CHECKS
        // Duplicate entities in one batch would remove the same row twice and corrupt the
        // chunk — fail fast in safety builds (no cost in release).
        using var dedupeCheck = new UnsafeList<Entity>(entities.Length, scope.AllocationHandle);
        dedupeCheck.AddRange(entities);
        var dedupeSpan = dedupeCheck.AsSpan();
        dedupeSpan.Sort(static (a, b) =>
        {
            var idComp = a.ID.CompareTo(b.ID);
            return idComp != 0 ? idComp : a.Generation.CompareTo(b.Generation);
        });

        for (var i = 1; i < dedupeSpan.Length; i++)
        {
            if (dedupeSpan[i - 1] == dedupeSpan[i])
            {
                Logger.DebugAssert(false, "DestroyEntities called with duplicate entities in the same batch.");
            }
        }
#endif

        // GATHER + MIGRATE (no removals yet)
        // Resolve all entities to their locations. Entities with ICleanupComponent are
        // moved to a cleanup-only archetype where they survive until cleanup systems
        // finish processing them. Nothing is removed from the source chunks here — the
        // captured locations stay valid until phase 2.
        for (var i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
            {
                continue;
            }

            ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

            // 0 means no cleanup component (empty archetype or no ICleanupComponent types).
            if (archetype._cleanupEdge == 0)
            {
                toRemove.Add(location);
                destroyed.Add(entity);
                continue;
            }

            var newArcID = GetOrCreateCleanupArchetype(ref archetype);

            // Already in the cleanup archetype: destroy for real.
            if (newArcID.Value == location.archetypeID)
            {
                toRemove.Add(location);
                destroyed.Add(entity);
                continue;
            }

            // Migrate: allocate in the cleanup archetype and copy the data. The source
            // row is still valid because nothing has been removed yet.
            ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);
            newArchetype.AllocateEntity(out var newChunkIndex, out var newRowIndex);

            // GetOrCreateCleanupArchetype may have reallocated _archetypes — re-fetch by ID.
            ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
            CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                    ref newArchetype, newChunkIndex, newRowIndex);

            newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);

            toRemove.Add(location);
            migrated.Add(new MigratedEntity
            {
                entity = entity,
                archetypeID = newArcID.Value,
                chunkIndex = newChunkIndex,
                rowIndex = newRowIndex
            });
        }

        if (toRemove.Count == 0)
        {
            return;
        }

        // BATCH REMOVAL
        // Sorting groups the locations by (archetype, chunk) automatically.
        toRemove.AsSpan().Sort(static (a, b) => a.CompareTo(b));

        var firstLoc = toRemove[0];
        var prevArchetypeID = firstLoc.archetypeID;
        var prevChunkIndex = firstLoc.chunkIndex;

        for (var i = 0; i < toRemove.Count; i++)
        {
            var loc = toRemove[i];

            // Flush the previous batch when crossing a (chunk, archetype) boundary.
            if (loc.chunkIndex != prevChunkIndex || loc.archetypeID != prevArchetypeID)
            {
                ref var prevArchetype = ref _world.ComponentManager.GetArchetypeReference(prevArchetypeID);
                prevArchetype.RemoveEntities(prevChunkIndex, rowIndicesCache.AsSpan());

                rowIndicesCache.Clear();
                prevArchetypeID = loc.archetypeID;
                prevChunkIndex = loc.chunkIndex;
            }

            rowIndicesCache.Add(loc.rowIndex);
        }

        // Process the stragglers remaining in the cache
        if (rowIndicesCache.Count > 0)
        {
            ref var lastArchetype = ref _world.ComponentManager.GetArchetypeReference(prevArchetypeID);
            lastArchetype.RemoveEntities(prevChunkIndex, rowIndicesCache.AsSpan());
        }

        // FINALIZE
        // Migrated entities keep their slot-map entry (pointing at the cleanup archetype);
        // destroyed entities are removed from the slot map.
        for (var i = 0; i < migrated.Count; i++)
        {
            ref var m = ref migrated[i];
            UpdateEntityLocation(m.entity, new Identifier<Archetype>(m.archetypeID), m.chunkIndex, m.rowIndex);
        }

        for (var i = 0; i < destroyed.Count; i++)
        {
            _entityLocations.Remove(destroyed[i].ID, destroyed[i].Generation);
        }
    }

    /// <summary>
    /// Check if the specified entity exists.
    /// </summary>
    /// <param name="entity">The entity to check.</param>
    /// <returns>True if the entity exists, false otherwise.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Exists(Entity entity)
    {
        return _entityLocations.Contains(entity.ID, entity.Generation);
    }

    /// <summary>
    /// Create a singleton entity with the specified component.
    /// </summary>
    /// <param name="componentID">The component space ID of the singleton.</param>
    /// <param name="pComponent">Pointer to the component data.</param>
    /// <returns>The result status of the operation.</returns>
    public Error CreateSingleton(Identifier<IComponent> componentID, void* pComponent)
    {
        if (pComponent == null)
        {
            return Error.InvalidArgument;
        }

        // Check if singleton already exists
        var signatureHash = ComponentRegistry.GetHashCodeForTypeIDs(componentID);
        var arcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(signatureHash);

        if (arcID.IsValid)
        {
            return Error.InvalidArgument;
        }

        arcID = _world.ComponentManager.CreateArchetype([componentID], signatureHash);

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(arcID);
        archetype.AllocateEntity(out var chunkIndex, out var rowIndex);

        var id = _entityLocations.Add(new EntityLocation
        {
            archetypeID = arcID,
            chunkIndex = chunkIndex,
            rowIndex = rowIndex
        }, out var generation);

        var entity = new Entity(id, generation);
        archetype.SetEntity(chunkIndex, rowIndex, entity);
        archetype.SetComponentData(chunkIndex, rowIndex, componentID, pComponent);

        return Error.None;
    }

    /// <summary>
    /// Create a singleton entity with the specified component.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <param name="component">The component data.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error CreateSingleton<T>(scoped in T component = default)
        where T : unmanaged, IComponentData
    {
        fixed (void* pComponent = &component)
        {
            return CreateSingleton(ComponentTypeID<T>.Value, pComponent);
        }
    }

    /// <summary>
    /// Get or create a singleton entity with the specified component.
    /// </summary>
    /// <param name="componentID">The component space ID of the singleton.</param>
    /// <param name="pComponent">Pointer to the component data.</param>
    /// <returns>Pointer to the component data, or null if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void* GetOrCreateSingleton(Identifier<IComponent> componentID, void* pComponent)
    {
        var ptr = GetSingleton(componentID);
        if (ptr != null)
        {
            return ptr;
        }
        var error = CreateSingleton(componentID, pComponent);
        Logger.DebugAssert(error == Error.None, "Failed to create singleton component.");
        return GetSingleton(componentID);
    }

    /// <summary>
    /// Get or create a singleton component of type T and return it by reference.
    /// </summary>
    /// <typeparam name="T">The component data type. Must be unmanaged and implement IComponentData.</typeparam>
    /// <param name="component">Optional initial value used when creating the singleton if one does not already exist.</param>
    /// <returns>A reference to the singleton component of type T.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetOrCreateSingleton<T>(scoped in T component = default)
        where T : unmanaged, IComponentData
    {
        fixed (void* pComponent = &component)
        {
            var ptr = GetOrCreateSingleton(ComponentTypeID<T>.Value, pComponent);
            Logger.DebugAssert(ptr != null, "Failed to get or create singleton component.");
            return ref *(T*)ptr;
        }
    }

    /// <summary>
    /// Get a pointer to the singleton component data.
    /// </summary>
    /// <param name="componentID">The component space ID of the singleton.</param>
    /// <returns>Pointer to the component data, or null if not found.</returns>
    public void* GetSingleton(Identifier<IComponent> componentID)
    {
        var signatureHash = ComponentRegistry.GetHashCodeForTypeIDs(componentID);
        var arcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(signatureHash);

        if (arcID.IsInvalid)
        {
            return null;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(arcID);
        var layoutResult = archetype.GetLayout(componentID);
        if (layoutResult.Error != Error.None)
        {
            return null;
        }

        var chunk = archetype._chunks[0];
        var ptr = chunk.GetUnsafePtr() + layoutResult.Value.offset;

        return ptr;
    }

    /// <summary>
    /// Get a reference to the singleton component data.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <returns>Reference to the component data. null ref if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetSingleton<T>()
        where T : unmanaged, IComponentData
    {
        var ptr = GetSingleton(ComponentTypeID<T>.Value);
        Logger.DebugAssert(ptr != null, "Singleton component not found.");
        return ref *(T*)ptr;
    }

    // non-null = adding shared, null = removing or non-shared change
    private static void BuildSharedData(ref Archetype oldArch, int oldGroupIndex, ref Archetype newArch, Identifier<IComponent> changedID, void* pNewData, Span<byte> outSharedData)
    {
        if (newArch._sharedLayouts.Count == 0)
        {
            return;
        }

        var oldShared = oldArch._chunkGroups.Count > 0 && oldArch._chunkGroups[oldGroupIndex].sharedData.IsCreated
            ? oldArch._chunkGroups[oldGroupIndex].sharedData.AsSpan()
            : ReadOnlySpan<byte>.Empty;

        for (var i = 0; i < newArch._sharedLayouts.Count; i++)
        {
            ref var newLayout = ref newArch._sharedLayouts[i];

            if (newLayout.componentID == changedID.Value && pNewData != null)
            {
                // Adding this shared component — write the provided value.
                new ReadOnlySpan<byte>(pNewData, newLayout.size)
                    .CopyTo(outSharedData.Slice(newLayout.offset, newLayout.size));
            }
            else
            {
                // Carry over from old archetype's shared data (skip if old doesn't have it).
                var oldLayoutResult = oldArch.GetSharedLayout(newLayout.componentID);
                if (oldLayoutResult.IsSuccess)
                {
                    oldShared.Slice(oldLayoutResult.Value.offset, oldLayoutResult.Value.size)
                        .CopyTo(outSharedData.Slice(newLayout.offset, newLayout.size));
                }
            }
        }
    }

    /// <summary>
    /// Add a component to the specified entity.
    /// </summary>
    /// <param name="entity">The entity to add the component to.</param>
    /// <param name="componentID">The component space ID to add.</param>
    /// <param name="pComponent">Pointer to the component data.</param>
    /// <returns>The result status of the operation.</returns>
    public Error AddComponent(Entity entity, Identifier<IComponent> componentID, void* pComponent)
    {
#if GHOST_SAFETY_CHECKS
        if (ComponentRegistry.GetComponentInfo(componentID).IsShared)
        {
            return Error.InvalidArgument;
        }
#endif

        // Find current location
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        // Build new archetype signature
        ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var oldSignature = oldArchetype._signature;

        if (oldSignature.IsSet(componentID))
        {
            // Component already exists
            return Error.InvalidArgument;
        }

        var newArcID = oldArchetype.GetEdgeAdd(componentID);
        if (newArcID.IsInvalid)
        {
            var largestComponentID = Math.Max(oldSignature.Count, componentID);
            var length = UnsafeBitSet.RequiredLength(largestComponentID + 1);

            Span<uint> bits = stackalloc uint[length];
            bits.Clear();

            var newSignature = new SpanBitSet(bits);

            var oldIt = oldSignature.GetIterator();
            var compCount = 0;
            while (oldIt.Next(out var index))
            {
                newSignature.SetBit(index);
                compCount++;
            }

            compCount++;
            newSignature.SetBit(componentID);

            // Find or create new archetype
            newArcID = FindOrCreateArchetype(newSignature, compCount);

            // FindOrCreateArchetype may have reallocated _archetypes (CreateArchetype) —
            // re-fetch by ID before writing the edge cache.
            _world.ComponentManager.GetArchetypeReference(location.archetypeID).AddEdgeAdd(componentID, newArcID);
        }

        // Move entity data
        ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);

        // Re-fetch the source archetype: it may have been reallocated above.
        oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        // Carry existing shared values into the new archetype unchanged.
        int newChunkIndex, newRowIndex;
        if (oldArchetype._sharedLayouts.Count > 0)
        {
            Span<byte> newSharedData = stackalloc byte[newArchetype._sharedDataSize];
            ref var oldChunk = ref oldArchetype.GetChunkReference(location.chunkIndex);
            BuildSharedData(ref oldArchetype, oldChunk._groupIndex,
                            ref newArchetype, default, null, newSharedData);

            var sharedHash = ComponentRegistry.GetHashCodeForSharedData(newSharedData);
            newArchetype.AllocateEntity(newSharedData, sharedHash, out newChunkIndex, out newRowIndex);
        }
        else
        {
            newArchetype.AllocateEntity(out newChunkIndex, out newRowIndex);
        }

        CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                 ref newArchetype, newChunkIndex, newRowIndex);

        newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);
        newArchetype.SetComponentData(newChunkIndex, newRowIndex, componentID, pComponent);

        var r = oldArchetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None); // We assert it because the entity should exist if the whole system is consistent.
        if (r != Error.None)
        {
            return r;
        }

        // Update location
        location.archetypeID = newArcID;
        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    /// <summary>
    /// Add a component to the specified entity.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <param name="entity">The entity to add the component to.</param>
    /// <param name="component">The component data.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error AddComponent<T>(Entity entity, scoped in T component = default)
        where T : unmanaged, IComponentData
    {
        fixed (void* pComponent = &component)
        {
            return AddComponent(entity, ComponentTypeID<T>.Value, pComponent);
        }
    }

    /// <summary>
    /// Remove a component from the specified entity.
    /// </summary>
    /// <param name="entity">The entity to remove the component from.</param>
    /// <param name="componentID">The component space ID to remove.</param>
    /// <returns>The result status of the operation.</returns>
    public Error RemoveComponent(Entity entity, Identifier<IComponent> componentID)
    {
#if GHOST_SAFETY_CHECKS
        if (ComponentRegistry.GetComponentInfo(componentID).IsShared)
        {
            return Error.InvalidArgument;
        }
#endif

        // Find current location
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        // Build new archetype signature
        ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var oldSignature = oldArchetype._signature;

        var newArcID = oldArchetype.GetEdgeRemove(componentID);
        if (newArcID.IsInvalid)
        {
            var largestComponentID = Math.Max(oldSignature.Count, componentID);
            var length = UnsafeBitSet.RequiredLength(largestComponentID + 1);

            Span<uint> bits = stackalloc uint[length];
            bits.Clear();

            var newSignature = new SpanBitSet(bits);

            var oldIt = oldSignature.GetIterator();
            var compCount = 0;
            while (oldIt.Next(out var index))
            {
                if (index != componentID)
                {
                    newSignature.SetBit(index);
                    compCount++;
                }
            }

            if (compCount == 0)
            {
                // If there is no component left, we destroy the entity directly.
                return DestroyEntity_Internal(entity, location);
            }

            // Find or create new archetype
            newArcID = FindOrCreateArchetype(newSignature, compCount);

            // FindOrCreateArchetype may have reallocated _archetypes (CreateArchetype) —
            // re-fetch by ID before writing the edge cache.
            _world.ComponentManager.GetArchetypeReference(location.archetypeID).AddEdgeRemove(componentID, newArcID);
        }

        // Move entity data
        ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);

        // Re-fetch the source archetype: it may have been reallocated above.
        oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        // Carry existing shared values into the new archetype unchanged.
        int newChunkIndex, newRowIndex;
        if (oldArchetype._sharedLayouts.Count > 0)
        {
            Span<byte> newSharedData = stackalloc byte[newArchetype._sharedDataSize];
            ref var oldChunk = ref oldArchetype.GetChunkReference(location.chunkIndex);
            BuildSharedData(ref oldArchetype, oldChunk._groupIndex,
                            ref newArchetype, default, null, newSharedData);

            var sharedHash = ComponentRegistry.GetHashCodeForSharedData(newSharedData);
            newArchetype.AllocateEntity(newSharedData, sharedHash, out newChunkIndex, out newRowIndex);
        }
        else
        {
            newArchetype.AllocateEntity(out newChunkIndex, out newRowIndex);
        }

        CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                 ref newArchetype, newChunkIndex, newRowIndex);

        newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);

        var r = oldArchetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None); // We assert it because the entity should exist if the whole system is consistent.
        if (r != Error.None)
        {
            return r;
        }

        // Update location
        location.archetypeID = newArcID;
        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    /// <summary>
    /// Remove a component from the specified entity.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <param name="entity">The entity to remove the component from.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error RemoveComponent<T>(Entity entity)
        where T : unmanaged, IComponentData
    {
        return RemoveComponent(entity, ComponentTypeID<T>.Value);
    }

    /// <summary>
    /// Migrate the specified entity to a new structural state defined by the component set.
    /// </summary>
    /// <param name="entity">The entity to migrate.</param>
    /// <param name="set">The target component set view defining the new structural state.</param>
    /// <returns>The result status of the operation.</returns>
    public Error MigrateEntity(Entity entity, ComponentSetView set)
    {
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        var hash = set.ComponentHashCode;
        var newArcID = _world.ComponentManager.GetArchetypeIDBySignatureHash(hash);

        if (newArcID.IsInvalid)
        {
            newArcID = _world.ComponentManager.CreateArchetype(set.Components, hash);
        }

        if (location.archetypeID == newArcID)
        {
            ref var currentArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

            // Check if shared data is exactly the same
            if (currentArchetype._sharedLayouts.Count > 0)
            {
                var sharedHash = set.SharedDataHashCode;
                var currentChunk = currentArchetype.GetChunkReference(location.chunkIndex);
                if (currentChunk._groupIndex >= 0)
                {
                    var currentGroup = currentArchetype._chunkGroups[currentChunk._groupIndex];
                    if (currentGroup.sharedDataHash == sharedHash && currentGroup.sharedData.AsSpan().SequenceEqual(set.SharedComponentData))
                    {
                        // Completely identical structure and shared group, no migration needed!
                        return Error.None;
                    }
                }
            }
            else
            {
                // No shared data, and archetype matches. No migration needed!
                return Error.None;
            }
        }

        ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);

        // Allocate the entity in the new archetype
        newArchetype.AllocateEntity(set.SharedComponentData, set.SharedDataHashCode, out var newChunkIndex, out var newRowIndex);

        // Copy overlapping data from old to new
        CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                 ref newArchetype, newChunkIndex, newRowIndex);

        // Set entity identity in the new chunk
        newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);

        // Remove from the old archetype
        var r = oldArchetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None);
        if (r != Error.None)
        {
            return r;
        }

        // Update location
        location.archetypeID = newArcID;
        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    /// <summary>
    /// Set the component data for the specified entity.
    /// </summary>
    /// <param name="entity">The entity to set the component data for.</param>
    /// <param name="componentID">The component space ID to set.</param>
    /// <param name="pComponent">Pointer to the component data.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error SetComponent(Entity entity, Identifier<IComponent> componentID, void* pComponent)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
#if GHOST_SAFETY_CHECKS
        if (!archetype.HasComponent(componentID))
        {
            return Error.NotFound;
        }
#endif

        archetype.SetComponentData(location.chunkIndex, location.rowIndex, componentID, pComponent);

        return Error.None;
    }

    /// <summary>
    /// Set the component data for the specified entity.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <param name="entity">The entity to set the component data for.</param>
    /// <param name="component">The component data.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error SetComponent<T>(Entity entity, scoped in T component)
        where T : unmanaged, IComponentData
    {
        fixed (T* pComponent = &component)
        {
            return SetComponent(entity, ComponentTypeID<T>.Value, pComponent);
        }
    }

    private void SetComponentSequential_Core(ReadOnlySpan<Entity> entities, Identifier<IComponent> componentID, void* pComponent, ref readonly Archetype archetype)
    {
        var size = ComponentRegistry.GetComponentInfo(componentID).Size;
        var eIdx = 0;
        while (eIdx < entities.Length)
        {
            var first = entities[eIdx];
            ref readonly var location = ref _entityLocations.GetElementReferenceAt(first.ID, first.Generation, out var exist);
            Logger.DebugAssert(exist);

            var remainingInChunk = archetype.EntityCapacity - location.rowIndex;
            var countInChunk = Math.Min(entities.Length - eIdx, remainingInChunk);

            var ptr = archetype.GetComponentData(location.chunkIndex, location.rowIndex, componentID);
            CollectionUtility.Fill(ptr, (nuint)size, (nuint)countInChunk, pComponent);

            eIdx += countInChunk;
        }
    }

    /// <summary>
    /// Sets the component data for a sequential range of entities.
    /// </summary>
    /// <remarks>
    /// This method is valid only when all entities in the collection are stored in contiguous memory and ordered sequentially, with the first entity located at the very beginning of that memory.
    /// </remarks>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="entities">The entities whose component data is set.</param>
    /// <param name="componentID">The identifier of the component to set.</param>
    /// <param name="pComponent">A pointer to the component data to copy.</param>
    /// <returns>The result status of the operation.</returns>
    public Error SetComponentSequential(ReadOnlySpan<Entity> entities, Identifier<IComponent> componentID, void* pComponent)
    {
        return SetComponentsSequential(entities, [componentID], &pComponent);
    }

    /// <summary>
    /// Sets the specified component value for each entity in sequential order.
    /// </summary>
    /// <remarks>
    /// This method is valid only when all entities in the collection are stored in contiguous memory and ordered sequentially, with the first entity located at the very beginning of that memory.
    /// </remarks>
    /// <typeparam name="T">The component data type.</typeparam>
    /// <param name="entities">The entities to update.</param>
    /// <param name="component">The component value to set.</param>
    /// <returns>An error indicating whether the operation succeeded.</returns>
    public Error SetComponentSequential<T>(ReadOnlySpan<Entity> entities, scoped in T component)
        where T : unmanaged, IComponentData
    {
        fixed (T* pComponent = &component)
        {
            return SetComponentSequential(entities, ComponentTypeID<T>.Value, pComponent);
        }
    }

    /// <summary>
    /// Set multiple components for the specified entity.
    /// </summary>
    /// <param name="entity">The entity to set the component data for.</param>
    /// <param name="componentIDs">The component space IDs to set.</param>
    /// <param name="ppComponents">The pointers to the component data.</param>
    /// <returns>The result status of the operation.</returns>
    public Error SetComponents(Entity entity, ReadOnlySpan<Identifier<IComponent>> componentIDs, void** ppComponents)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
#if GHOST_SAFETY_CHECKS
        if (!archetype.HasComponents(componentIDs))
        {
            return Error.NotFound;
        }
#endif

        for (var i = 0; i < componentIDs.Length; i++)
        {
            archetype.SetComponentData(location.chunkIndex, location.rowIndex, componentIDs[i], ppComponents[i]);
        }

        return Error.None;
    }

    /// <summary>
    /// Sets the component data for a sequential range of entities.
    /// </summary>
    /// <remarks>
    /// This method is valid only when all entities in the collection are stored in contiguous memory and ordered sequentially, with the first entity located at the very beginning of that memory.
    /// </remarks>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="entities">The entities whose component data is set.</param>
    /// <param name="componentIDs">The component space IDs to set.</param>
    /// <param name="ppComponents">The pointers to the component data.</param>
    /// <returns>The result status of the operation.</returns>
    public Error SetComponentsSequential(ReadOnlySpan<Entity> entities, ReadOnlySpan<Identifier<IComponent>> componentIDs, void** ppComponents)
    {
        if (entities.IsEmpty)
        {
            return Error.None;
        }

        var first = entities[0];
        if (!_entityLocations.TryGetElementAt(first.ID, first.Generation, out var location))
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

#if GHOST_SAFETY_CHECKS
        if (!archetype.HasComponents(componentIDs))
        {
            return Error.NotFound;
        }
#endif

        for (var i = 0; i < componentIDs.Length; i++)
        {
            var componentID = componentIDs[i];
            SetComponentSequential_Core(entities, componentID, ppComponents[i], ref archetype);
        }

        return Error.None;
    }

    /// <summary>
    /// Marks the chunk holding <typeparamref name="T"/> for <paramref name="entity"/> as modified at the current world version.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error MarkChanged<T>(Entity entity)
        where T : unmanaged, IComponentData
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        return archetype.MarkChanged(location.chunkIndex, ComponentTypeID<T>.Value, _world.Version);
    }

    /// <summary>
    /// Get a pointer to the component data for the specified entity.
    /// </summary>
    /// <param name="entity">The entity to get the component data for.</param>
    /// <param name="componentID">The component space ID to get.</param>
    /// <returns>Pointer to the component data, or null if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void* GetComponent(Entity entity, Identifier<IComponent> componentID)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return null;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        return archetype.GetComponentData(location.chunkIndex, location.rowIndex, componentID);
    }

    /// <summary>
    /// Get a reference to the component data for the specified entity.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <param name="entity">The entity to get the component data for.</param>
    /// <returns>Reference to the component data. null ref if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetComponent<T>(Entity entity)
        where T : unmanaged, IComponentData
    {
        var ptr = GetComponent(entity, ComponentTypeID<T>.Value);
        Logger.DebugAssert(ptr != null, "GetComponent<T> called for an entity that does not have the component.");
        return ref *(T*)ptr;
    }

    /// <summary>
    /// Check if the specified entity has the specified component.
    /// </summary>
    /// <param name="entity">The entity to check.</param>
    /// <param name="componentID">The component space ID to check.</param>
    /// <returns>True if the entity has the component, false otherwise.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent(Entity entity, Identifier<IComponent> componentID)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return false;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        return archetype.HasComponent(componentID);
    }

    /// <summary>
    /// Check if the specified entity has the specified components.
    /// </summary>
    /// <param name="entity">The entity to check.</param>
    /// <param name="componentIDs">The component space IDs to check.</param>
    /// <returns>True if the entity has all components, false otherwise.</returns>
    public bool HasComponents(Entity entity, ReadOnlySpan<Identifier<IComponent>> componentIDs)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return false;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        return archetype.HasComponents(componentIDs);
    }

    /// <summary>
    /// Check if the specified entity has the specified component.
    /// </summary>
    /// <typeparam name="T">The component space.</typeparam>
    /// <param name="entity">The entity to check.</param>
    /// <returns>True if the entity has the component, false otherwise.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        return HasComponent(entity, ComponentTypeID<T>.Value);
    }

    /// <summary>
    /// Gets whether an enableable component is currently enabled on the specified entity.
    /// </summary>
    public bool IsEnabled(Entity entity, Identifier<IComponent> componentID)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return false;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var layoutResult = archetype.GetLayout(componentID);
        if (layoutResult.Error != Error.None || layoutResult.Value.enableBitsOffset == -1)
        {
            return false;
        }

        ref var chunk = ref archetype.GetChunkReference(location.chunkIndex);
        var maskBase = chunk.GetUnsafePtr() + layoutResult.Value.enableBitsOffset;
        var byteIndex = location.rowIndex >> Chunk.BIT_SHIFT;
        var bitIndex = location.rowIndex & Chunk.BIT_ALIGNMENT_MINUS_ONE;
        return (maskBase[byteIndex] & (byte)(1 << bitIndex)) != 0;
    }

    /// <summary>
    /// Gets whether an enableable component is currently enabled on the specified entity.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsEnabled<T>(Entity entity)
        where T : unmanaged, IEnableableComponent
    {
        return IsEnabled(entity, ComponentTypeID<T>.Value);
    }

    /// <summary>
    /// Set the enabled state of an enableable component for the specified entity.
    /// </summary>
    /// <param name="entity">The entity to set the enabled state for.</param>
    /// <param name="componentID">The component space ID of the enableable component.</
    /// <param name="enabled">True to enable the component, false to disable it.</param>
    /// <returns>The result status of the operation.</returns>
    public Error SetEnabled(Entity entity, Identifier<IComponent> componentID, bool enabled)
    {
        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var chunkIndex = location.chunkIndex;
        var rowIndex = location.rowIndex;

        var layoutResult = archetype.GetLayout(componentID);
        if (layoutResult.Error != Error.None)
        {
            return layoutResult.Error;
        }

        if (layoutResult.Value.enableBitsOffset == -1)
        {
            return Error.InvalidArgument;
        }

        ref var chunk = ref archetype.GetChunkReference(chunkIndex);
        var chunkBase = chunk.GetUnsafePtr();
        var maskBase = chunkBase + layoutResult.Value.enableBitsOffset;

        var byteIndex = rowIndex >> Chunk.BIT_SHIFT;
        var bitIndex = rowIndex & Chunk.BIT_ALIGNMENT_MINUS_ONE;

        if (enabled)
        {
            maskBase[byteIndex] |= (byte)(1 << bitIndex);
        }
        else
        {
            maskBase[byteIndex] &= (byte)~(1 << bitIndex);
        }

        chunk.GetVersionUnsafePtr()[layoutResult.Value.versionIndex] = _world.Version;

        return Error.None;
    }

    /// <summary>
    /// Set the enabled state of an enableable component for the specified entity.
    /// </summary>
    /// <typeparam name="T">The enableable component space.</typeparam>
    /// <param name="entity">The entity to set the enabled state for.</param>
    /// <param name="enabled">True to enable the component, false to disable it.</
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error SetEnabled<T>(Entity entity, bool enabled)
        where T : unmanaged, IEnableableComponent
    {
        return SetEnabled(entity, ComponentTypeID<T>.Value, enabled);
    }

    /// <summary>
    /// Add a shared component to the specified entity, moving it into the appropriate chunk group.
    /// </summary>
    /// <param name="entity">The entity to add the shared component to.</param>
    /// <param name="componentID">The shared component ID to add.</param>
    /// <param name="pComponent">Pointer to the shared component value.</param>
    /// <returns>The result status of the operation.</returns>
    public Error AddSharedComponent(Entity entity, Identifier<IComponent> componentID, void* pComponent)
    {
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var oldSignature = oldArchetype._signature;

        if (oldSignature.IsSet(componentID))
        {
            return Error.InvalidArgument;
        }

        var newArcID = oldArchetype.GetEdgeAdd(componentID);
        if (newArcID.IsInvalid)
        {
            var largestComponentID = Math.Max(oldSignature.Count, componentID);
            var length = UnsafeBitSet.RequiredLength(largestComponentID + 1);

            Span<uint> bits = stackalloc uint[length];
            bits.Clear();

            var newSignature = new SpanBitSet(bits);

            var oldIt = oldSignature.GetIterator();
            var compCount = 0;
            while (oldIt.Next(out var index))
            {
                newSignature.SetBit(index);
                compCount++;
            }

            compCount++;
            newSignature.SetBit(componentID);

            newArcID = FindOrCreateArchetype(newSignature, compCount);

            // FindOrCreateArchetype may have reallocated _archetypes (CreateArchetype) —
            // re-fetch by ID before writing the edge cache.
            _world.ComponentManager.GetArchetypeReference(location.archetypeID).AddEdgeAdd(componentID, newArcID);
        }

        ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);

        // Re-fetch the source archetype: it may have been reallocated above.
        oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        // Build shared data: carry existing values + insert the new shared component.
        Span<byte> newSharedData = stackalloc byte[newArchetype._sharedDataSize];
        ref var oldChunk = ref oldArchetype.GetChunkReference(location.chunkIndex);
        BuildSharedData(ref oldArchetype, oldChunk._groupIndex,
                        ref newArchetype, componentID, pComponent, newSharedData);

        var sharedHash = ComponentRegistry.GetHashCodeForSharedData(newSharedData);
        newArchetype.AllocateEntity(newSharedData, sharedHash, out var newChunkIndex, out var newRowIndex);

        CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                 ref newArchetype, newChunkIndex, newRowIndex);

        newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);

        var r = oldArchetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None);
        if (r != Error.None)
        {
            return r;
        }

        location.archetypeID = newArcID;
        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    /// <summary>
    /// Add a shared component to the specified entity, moving it into the appropriate chunk group.
    /// </summary>
    /// <typeparam name="T">The shared component type.</typeparam>
    /// <param name="entity">The entity to add the shared component to.</param>
    /// <param name="value">The shared component value.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error AddSharedComponent<T>(Entity entity, T value = default)
        where T : unmanaged, ISharedComponent
    {
        return AddSharedComponent(entity, ComponentTypeID<T>.Value, &value);
    }

    /// <summary>
    /// Remove a shared component from the specified entity, moving it to the appropriate chunk group.
    /// </summary>
    /// <param name="entity">The entity to remove the shared component from.</param>
    /// <param name="componentID">The shared component ID to remove.</param>
    /// <returns>The result status of the operation.</returns>
    public Error RemoveSharedComponent(Entity entity, Identifier<IComponent> componentID)
    {
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        ref var oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var oldSignature = oldArchetype._signature;

        var newArcID = oldArchetype.GetEdgeRemove(componentID);
        if (newArcID.IsInvalid)
        {
            var largestComponentID = Math.Max(oldSignature.Count, componentID);
            var length = UnsafeBitSet.RequiredLength(largestComponentID + 1);

            Span<uint> bits = stackalloc uint[length];
            bits.Clear();

            var newSignature = new SpanBitSet(bits);

            var oldIt = oldSignature.GetIterator();
            var compCount = 0;
            while (oldIt.Next(out var index))
            {
                if (index != componentID)
                {
                    newSignature.SetBit(index);
                    compCount++;
                }
            }

            if (compCount == 0)
            {
                return DestroyEntity_Internal(entity, location);
            }

            newArcID = FindOrCreateArchetype(newSignature, compCount);

            // FindOrCreateArchetype may have reallocated _archetypes (CreateArchetype) —
            // re-fetch by ID before writing the edge cache.
            _world.ComponentManager.GetArchetypeReference(location.archetypeID).AddEdgeRemove(componentID, newArcID);
        }

        ref var newArchetype = ref _world.ComponentManager.GetArchetypeReference(newArcID);

        // Re-fetch the source archetype: it may have been reallocated above.
        oldArchetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        // Build shared data: carry existing values, omitting the removed shared component.
        Span<byte> newSharedData = stackalloc byte[newArchetype._sharedDataSize];
        ref var oldChunk = ref oldArchetype.GetChunkReference(location.chunkIndex);
        BuildSharedData(ref oldArchetype, oldChunk._groupIndex,
                        ref newArchetype, componentID, null, newSharedData);

        var sharedHash = ComponentRegistry.GetHashCodeForSharedData(newSharedData);
        newArchetype.AllocateEntity(newSharedData, sharedHash, out var newChunkIndex, out var newRowIndex);

        CopyData(ref oldArchetype, location.chunkIndex, location.rowIndex,
                 ref newArchetype, newChunkIndex, newRowIndex);

        newArchetype.SetEntity(newChunkIndex, newRowIndex, entity);

        var r = oldArchetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None);
        if (r != Error.None)
        {
            return r;
        }

        location.archetypeID = newArcID;
        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    /// <summary>
    /// Remove a shared component from the specified entity, moving it to the appropriate chunk group.
    /// </summary>
    /// <typeparam name="T">The shared component type.</typeparam>
    /// <param name="entity">The entity to remove the shared component from.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error RemoveSharedComponent<T>(Entity entity)
        where T : unmanaged, ISharedComponent
    {
        return RemoveSharedComponent(entity, ComponentTypeID<T>.Value);
    }

    /// <summary>
    /// Get a pointer to the shared component value for the specified entity.
    /// </summary>
    /// <param name="entity">The entity for which to get the shared component.</param>
    /// <param name="componentID">The ID of the shared component to retrieve.</param>
    /// <returns>A pointer to the shared component value, or null if not found.</returns>
    /// <exception cref="InvalidOperationException"></exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void* GetSharedComponent(Entity entity, Identifier<IComponent> componentID)
    {
#if GHOST_SAFETY_CHECKS
        if (!ComponentRegistry.GetComponentInfo(componentID).IsShared)
        {
            throw new InvalidOperationException("GetSharedComponent can only be used with shared components.");
        }
#endif

        if (!_entityLocations.TryGetElementAt(entity.ID, entity.Generation, out var location))
        {
            return null;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);
        var sharedLayoutResult = archetype.GetSharedLayout(componentID);
        if (sharedLayoutResult.IsFailure)
        {
            return null;
        }

        ref var chunk = ref archetype.GetChunkReference(location.chunkIndex);
        var group = archetype._chunkGroups[chunk._groupIndex];
        return (byte*)group.sharedData.GetUnsafePtr() + sharedLayoutResult.Value.offset;
    }

    /// <summary>
    /// Get a reference to the shared component value for the specified entity.
    /// </summary>
    /// <typeparam name="T">The type of the shared component.</typeparam>
    /// <param name="entity">The entity for which to get the shared component.</param>
    /// <returns>A reference to the shared component value. null ref if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetSharedComponent<T>(Entity entity)
        where T : unmanaged, ISharedComponent
    {
        var ptr = GetSharedComponent(entity, ComponentTypeID<T>.Value);
        Logger.DebugAssert(ptr != null, "GetSharedComponent<T> called for an entity that does not have the shared component.");
        return ref *(T*)ptr;
    }

    /// <summary>
    /// Move an entity to the chunk group matching the new shared component value.
    /// The archetype is unchanged — only the chunk group (and thus the chunk) changes.
    /// </summary>
    /// <param name="entity">The entity to update.</param>
    /// <param name="componentID">The shared component ID to change.</param>
    /// <param name="pComponent">Pointer to the new shared component value.</param>
    /// <returns>The result status of the operation.</returns>
    public Error SetSharedComponent(Entity entity, Identifier<IComponent> componentID, void* pComponent)
    {
        ref var location = ref _entityLocations.GetElementReferenceAt(entity.ID, entity.Generation, out var exist);
        if (!exist)
        {
            return Error.NotFound;
        }

        ref var archetype = ref _world.ComponentManager.GetArchetypeReference(location.archetypeID);

        var sharedLayoutResult = archetype.GetSharedLayout(componentID);
        if (sharedLayoutResult.IsFailure)
        {
            return sharedLayoutResult.Error;
        }

        // Build new shared data blob: copy the current group's data, then overwrite the changed component.
        ref var oldChunk = ref archetype.GetChunkReference(location.chunkIndex);
        var oldGroup = archetype._chunkGroups[oldChunk._groupIndex];

        Span<byte> newSharedData = stackalloc byte[archetype._sharedDataSize];
        oldGroup.sharedData.AsSpan().CopyTo(newSharedData);

        var layout = sharedLayoutResult.Value;
        new ReadOnlySpan<byte>(pComponent, layout.size).CopyTo(newSharedData.Slice(layout.offset, layout.size));

        var sharedHash = ComponentRegistry.GetHashCodeForSharedData(newSharedData);

        // Same hash and same bytes → entity is already in the right group, nothing to do.
        if (sharedHash == oldGroup.sharedDataHash && oldGroup.sharedData.AsSpan().SequenceEqual(newSharedData))
        {
            return Error.None;
        }

        // Allocate a slot in the target chunk group (may create a new group + chunk).
        archetype.AllocateEntity(newSharedData, sharedHash, out var newChunkIndex, out var newRowIndex);

        // memcpy all per-entity component data (layouts are identical — same archetype).
        CopyData(ref archetype, location.chunkIndex, location.rowIndex,
                 ref archetype, newChunkIndex, newRowIndex);

        archetype.SetEntity(newChunkIndex, newRowIndex, entity);

        var r = archetype.RemoveEntity(location.chunkIndex, location.rowIndex);
        Logger.DebugAssert(r == Error.None);
        if (r != Error.None)
        {
            return r;
        }

        location.chunkIndex = newChunkIndex;
        location.rowIndex = newRowIndex;

        return Error.None;
    }

    /// <summary>
    /// Move an entity to the chunk group matching the new shared component value.
    /// </summary>
    /// <typeparam name="T">The shared component type.</typeparam>
    /// <param name="entity">The entity to update.</param>
    /// <param name="value">The new shared component value.</param>
    /// <returns>The result status of the operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Error SetSharedComponent<T>(Entity entity, T value)
        where T : unmanaged, ISharedComponent
    {
        return SetSharedComponent(entity, ComponentTypeID<T>.Value, &value);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _entityLocations.Dispose();
        _disposed = true;

        GC.SuppressFinalize(this);
    }
}
