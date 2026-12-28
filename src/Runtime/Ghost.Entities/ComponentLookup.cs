using Ghost.Core;
using System.Runtime.CompilerServices;

namespace Ghost.Entities;

/// <summary>
/// Read-only random-access lookup for component <typeparamref name="T"/> by arbitrary <see cref="Entity"/>.
/// Declares a Read dependency on <typeparamref name="T"/> with the owning <see cref="SystemGroup"/>.
/// </summary>
/// <remarks>
/// Safe for concurrent reads from worker threads and parallel <see cref="IJobChunk"/> jobs when no writer runs concurrently.
/// </remarks>
public readonly unsafe struct ComponentLookup<T>
    where T : unmanaged, IComponentData
{
    private readonly EntityManager _entityManager;

    internal ComponentLookup(EntityManager entityManager)
    {
        _entityManager = entityManager;
    }

    /// <summary>
    /// Determines whether <paramref name="entity"/> is alive and carries component <typeparamref name="T"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Has(Entity entity)
    {
        return entity.IsValid && _entityManager.HasComponent(entity, ComponentTypeID<T>.Value);
    }

    /// <summary>
    /// Attempts to read component <typeparamref name="T"/> from <paramref name="entity"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(Entity entity, out T value)
    {
        if (!entity.IsValid)
        {
            value = default;
            return false;
        }

        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        if (ptr == null)
        {
            value = default;
            return false;
        }

        value = *(T*)ptr;
        return true;
    }

    /// <summary>
    /// Gets a read-only reference to component <typeparamref name="T"/> on <paramref name="entity"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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
/// <remarks>
/// Serialized against all other readers and writers of <typeparamref name="T"/> at the system level.
/// Do not call <see cref="GetRef(Entity)"/> concurrently from multiple workers inside the same parallel <see cref="IJobChunk"/> because it updates the chunk version slot.
/// </remarks>
public readonly unsafe struct ComponentLookupRW<T>
    where T : unmanaged, IComponentData
{
    private readonly EntityManager _entityManager;

    internal ComponentLookupRW(EntityManager entityManager)
    {
        _entityManager = entityManager;
    }

    /// <summary>
    /// Determines whether <paramref name="entity"/> is alive and carries component <typeparamref name="T"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Has(Entity entity)
    {
        return entity.IsValid && _entityManager.HasComponent(entity, ComponentTypeID<T>.Value);
    }

    /// <summary>
    /// Attempts to read component <typeparamref name="T"/> from <paramref name="entity"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(Entity entity, out T value)
    {
        if (!entity.IsValid)
        {
            value = default;
            return false;
        }

        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        if (ptr == null)
        {
            value = default;
            return false;
        }

        value = *(T*)ptr;
        return true;
    }

    /// <summary>
    /// Gets a mutable reference to component <typeparamref name="T"/> on <paramref name="entity"/> and marks its chunk as changed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetRef(Entity entity)
    {
        var ptr = _entityManager.GetComponent(entity, ComponentTypeID<T>.Value);
        Logger.DebugAssert(ptr != null, $"ComponentLookupRW<{typeof(T).Name}> missing on {entity}.");
        _entityManager.MarkChanged<T>(entity);
        return ref *(T*)ptr;
    }
}
