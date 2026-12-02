using Ghost.Core;
using Ghost.Core.Utilities;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.IO.Hashing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Entities;

public interface IComponent;
public interface IComponentData : IComponent;
public interface IEnableableComponent : IComponentData;
public interface ICleanupComponent : IComponentData;
public interface ISharedComponent : IComponent;

public interface IBufferElement : IComponent;

[AttributeUsage(AttributeTargets.Struct)]
public class InlineBufferCapacityAttribute : Attribute
{
    public int Capacity { get; }
    public InlineBufferCapacityAttribute(int capacity)
    {
        Capacity = capacity;
    }
}

[Flags]
internal enum ComponentFlags
{
    Default = 0,
    Enableable = 1 << 0,
    Cleanup = 1 << 1,
    Shared = 1 << 2,
    Buffer = 1 << 3,
}

internal readonly unsafe struct ComponentInfo
{
    public Identifier<IComponent> ID
    {
        get; init;
    }

    public int Size
    {
        get; init;
    }

    public int Alignment
    {
        get; init;
    }

    public ComponentFlags Flags
    {
        get; init;
    }

    public int InlineBufferCapacity
    {
        get; init;
    }

    public delegate*<void*, uint, in SceneFieldReader, void> FieldApplier
    {
        get; init;
    }

    public bool IsEnableable => (Flags & ComponentFlags.Enableable) != 0;
    public bool IsCleanup => (Flags & ComponentFlags.Cleanup) != 0;
    public bool IsShared => (Flags & ComponentFlags.Shared) != 0;
    public bool IsBuffer => (Flags & ComponentFlags.Buffer) != 0;
}

/// <summary>
/// Provides a unique identifier for the specified unmanaged component space.
/// </summary>
/// <typeparam name="T">The component space for which to obtain an identifier. Must be unmanaged and implement <see cref="IComponent"/>.</typeparam>
public static class ComponentTypeID<T>
    where T : unmanaged, IComponent
{
    public static readonly Identifier<IComponent> Value;
    public static readonly bool IsShared;
    public static readonly bool IsEnableable;
    public static readonly bool IsCleanup;
    public static readonly bool IsBufferComponent;
    public static readonly int InlineBufferCapacity;

    static ComponentTypeID()
    {
        Value = ComponentRegistry.GetOrRegisterComponentID<T>();

        var info = ComponentRegistry.GetComponentInfo(Value);
        IsShared = info.IsShared;
        IsEnableable = info.IsEnableable;
        IsCleanup = info.IsCleanup;
        IsBufferComponent = info.IsBuffer;
        InlineBufferCapacity = info.InlineBufferCapacity;
    }
}

public static class ComponentRegistry
{
    private static readonly List<ComponentInfo> s_registeredComponents = new();
    private static readonly Dictionary<IntPtr, int> s_typeHandleToID = new();
    private static readonly Dictionary<string, int> s_nameToRuntimeID = new();

#if DEBUG || GHOST_EDITOR
    internal static readonly Dictionary<int, Type> s_runtimeIDToType = new();
#endif

    public static unsafe Identifier<IComponent> GetOrRegisterComponentID<T>()
        where T : unmanaged, IComponent
    {
        var type = typeof(T);
        var typeHandle = type.TypeHandle.Value;

        if (s_typeHandleToID.TryGetValue(typeHandle, out var existingID))
        {
            return existingID;
        }

        var flags = ComponentFlags.Default;
        if (typeof(IEnableableComponent).IsAssignableFrom(type))
        {
            flags |= ComponentFlags.Enableable;
        }

        if (typeof(ICleanupComponent).IsAssignableFrom(type))
        {
            flags |= ComponentFlags.Cleanup;
        }

        if (typeof(ISharedComponent).IsAssignableFrom(type))
        {
            flags |= ComponentFlags.Shared;
        }

        if (typeof(IBufferElement).IsAssignableFrom(type))
        {
            flags |= ComponentFlags.Buffer;
        }

        var newID = new Identifier<IComponent>(s_registeredComponents.Count);
        var stableName = typeof(T).FullName ?? typeof(T).Name;
        var info = new ComponentInfo
        {
            ID = newID,
            Size = sizeof(T),
            Alignment = (int)MemoryUtility.AlignOf<T>(),
            Flags = flags,
            InlineBufferCapacity = type.GetCustomAttribute<InlineBufferCapacityAttribute>()?.Capacity ?? 0
        };

        s_registeredComponents.Add(info);

        s_typeHandleToID[typeHandle] = newID;
        s_nameToRuntimeID[stableName] = newID;
#if DEBUG || GHOST_EDITOR
        s_runtimeIDToType[newID.Value] = typeof(T);
#endif

        return newID;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Identifier<IComponent> GetComponentID(Type type)
    {
        var typeHandle = type.TypeHandle.Value;
        if (s_typeHandleToID.TryGetValue(typeHandle, out var existingID))
        {
            return existingID;
        }

        return Identifier<IComponent>.Invalid;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Identifier<IComponent> GetComponentIDByName(string fullName)
    {
        if (s_nameToRuntimeID.TryGetValue(fullName, out var id))
        {
            return id;
        }

        return Identifier<IComponent>.Invalid;
    }

    /// <summary>
    /// Registers an AOT compile-time generated field deserializer function pointer for component <typeparamref name="T"/>.
    /// </summary>
    public static unsafe void RegisterFieldApplier<T>(delegate*<void*, uint, in SceneFieldReader, void> fieldApplier)
        where T : unmanaged, IComponent
    {
        var id = GetOrRegisterComponentID<T>();
        s_registeredComponents[id] = s_registeredComponents[id] with { FieldApplier = fieldApplier };
    }

    /// <summary>
    /// Checks whether a serialized field applier is registered for <paramref name="componentId"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe bool HasFieldApplier(Identifier<IComponent> componentId)
    {
        return !componentId.IsInvalid && (uint)componentId.Value < (uint)s_registeredComponents.Count && s_registeredComponents[componentId].FieldApplier != null;
    }

    /// <summary>
    /// Invokes the AOT-generated field applier for <paramref name="componentId"/> to write a single baked field into <paramref name="componentPtr"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe bool TryApplySerializedField(Identifier<IComponent> componentId, void* componentPtr, uint fieldNameHash, in SceneFieldReader reader)
    {
        if (componentId.IsInvalid || (uint)componentId.Value >= (uint)s_registeredComponents.Count)
        {
            return false;
        }

        var applier = s_registeredComponents[componentId].FieldApplier;
        if (applier == null)
        {
            return false;
        }

        applier(componentPtr, fieldNameHash, in reader);
        return true;
    }

    /// <summary>
    /// Resolves an <see cref="Entity"/> reference stored in <paramref name="reader"/> using the active scene reference resolver.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity ResolveEntity(in SceneFieldReader reader)
    {
        reader.ResolveEntityRaw(out var id, out var generation);
        return generation != 0 ? new Entity(id, generation) : Entity.Invalid;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ComponentInfo GetComponentInfo(Identifier<IComponent> typeId)
    {
        return s_registeredComponents[typeId];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ComponentInfo GetComponentInfo(Type type)
    {
        var typeId = GetComponentID(type);
        if (typeId.IsInvalid)
        {
            throw new KeyNotFoundException($"Component type {type.FullName} is not registered.");
        }

        return s_registeredComponents[typeId];
    }

    /// <summary>
    /// Computes the canonical signature hash for a set of component IDs: XxHash32 over the
    /// SORTED id list. Order-independent and independent of any bitset sizing/padding, so
    /// every creation and lookup path (CreateEntities, AddComponent, MigrateEntity,
    /// cleanup edges, singletons) agrees on the same hash for the same logical signature.
    /// </summary>
    internal static int GetHashCodeForTypeIDs(params ReadOnlySpan<Identifier<IComponent>> componentTypeIDs)
    {
        if (componentTypeIDs.IsEmpty)
        {
            return 0;
        }

        Span<Identifier<IComponent>> sorted = stackalloc Identifier<IComponent>[componentTypeIDs.Length];
        componentTypeIDs.CopyTo(sorted);
        sorted.Sort(static (a, b) => a.Value.CompareTo(b.Value));

        return Unsafe.BitCast<uint, int>(XxHash32.HashToUInt32(MemoryMarshal.AsBytes(sorted)));
    }

    internal static int GetHashCodeForSharedData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return 0;
        }

        return Unsafe.BitCast<uint, int>(XxHash32.HashToUInt32(data));
    }
}

public partial class ComponentManager : IDisposable
{
    private readonly World _world;

    private UnsafeList<Archetype> _archetypes;
    private UnsafeList<EntityQuery> _entityQueries;

    private UnsafeHashMap<int, Identifier<Archetype>> _archetypeLookup; // Signature Hash to Archetype ID
    private UnsafeHashMap<int, Identifier<EntityQuery>> _querieLookup; // Query Mask Hash to Query ID

    private bool _isDisposed;

    public int ArchetypeCount => _archetypes.Count;

    internal ComponentManager(World world)
    {
        _world = world;

        _archetypes = new UnsafeList<Archetype>(16, AllocationHandle.Persistent);
        _entityQueries = new UnsafeList<EntityQuery>(16, AllocationHandle.Persistent);

        _archetypeLookup = new UnsafeHashMap<int, Identifier<Archetype>>(16, AllocationHandle.Persistent);
        _querieLookup = new UnsafeHashMap<int, Identifier<EntityQuery>>(16, AllocationHandle.Persistent);

        // Create the empty archetype
        CreateArchetype(ReadOnlySpan<Identifier<IComponent>>.Empty, 0);
    }

    ~ComponentManager()
    {
        Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Identifier<Archetype> CreateArchetype(ReadOnlySpan<Identifier<IComponent>> componentTypeIDs, int signatureHash)
    {
        var arcID = new Identifier<Archetype>(_archetypes.Count);
        _archetypes.Add(new Archetype(arcID, _world.ID, componentTypeIDs));
        _archetypeLookup.Add(signatureHash, arcID);

        for (var i = 0; i < _entityQueries.Count; i++)
        {
            ref var query = ref _entityQueries[i];
            query.AddArchetypeIfMatch(in _archetypes[arcID.Value]);
        }

        return arcID;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Identifier<Archetype> GetArchetypeIDBySignatureHash(int signatureHash)
    {
        if (_archetypeLookup.TryGetValue(signatureHash, out var arcID))
        {
            return arcID;
        }

        return Identifier<Archetype>.Invalid;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref Archetype GetArchetypeReference(Identifier<Archetype> id)
    {
        return ref _archetypes[id.Value];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Identifier<EntityQuery> CreateEntityQuery(scoped in EntityQueryMask mask, int maskHash)
    {
        var queryID = new Identifier<EntityQuery>(_entityQueries.Count);
        _entityQueries.Add(new EntityQuery(queryID, _world.ID, in mask));
        _querieLookup.Add(maskHash, queryID);

        ref var query = ref _entityQueries[queryID.Value];
        for (var i = 0; i < _archetypes.Count; i++)
        {
            query.AddArchetypeIfMatch(in _archetypes[i]);
        }

        return queryID;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Identifier<EntityQuery> GetEntityQueryIDByMaskHash(int maskHash)
    {
        if (_querieLookup.TryGetValue(maskHash, out var queryID))
        {
            return queryID;
        }

        return Identifier<EntityQuery>.Invalid;
    }

    /// <summary>
    /// Clears all entity data while keeping archetype and query identities stable, so cached
    /// <see cref="Identifier{Archetype}"/> / <see cref="Identifier{EntityQuery}"/> values
    /// (e.g. held by systems) remain valid across a World.Reset.
    /// </summary>
    internal void Clear()
    {
        for (var i = 0; i < _archetypes.Count; i++)
        {
            _archetypes[i].Clear();
        }

        // Queries keep their identity too; rebuild their matched-archetype lists against
        // the (unchanged) signatures.
        for (var i = 0; i < _entityQueries.Count; i++)
        {
            ref var query = ref _entityQueries[i];
            query.ClearArchetypes();
            for (var j = 0; j < _archetypes.Count; j++)
            {
                query.AddArchetypeIfMatch(in _archetypes[j]);
            }
        }
    }

    /// <summary>
    /// Trims memory used by empty chunks and dead shared-component groups. Never called
    /// automatically — invoke it at safe points such as scene unloads.
    /// </summary>
    public void Collect()
    {
        for (var i = 0; i < _archetypes.Count; i++)
        {
            _archetypes[i].Collect();
        }
    }

    /// <summary>
    /// Gets a reference to the entity query with the specified identifier.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref EntityQuery GetEntityQueryReference(Identifier<EntityQuery> id)
    {
        return ref _entityQueries[id.Value];
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        foreach (ref var archetype in _archetypes)
        {
            archetype.Dispose();
        }

        foreach (ref var query in _entityQueries)
        {
            query.Dispose();
        }

        _archetypes.Dispose();
        _entityQueries.Dispose();
        _archetypeLookup.Dispose();
        _querieLookup.Dispose();

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }
}

public struct SharedComponentSet : IDisposable
{
    private struct Element : IComparable<Element>
    {
        public int componentID;
        public int offset;
        public int size;

        public readonly int CompareTo(Element other) => componentID.CompareTo(other.componentID);
    }

    private BufferWriter _writer;
    private UnsafeList<Element> _elements;
    private bool _isSorted;

    public SharedComponentSet(int capacity, AllocationHandle allocationHandle)
    {
        _writer = new BufferWriter(capacity, allocationHandle);
        _elements = new UnsafeList<Element>(4, allocationHandle);
        _isSorted = true;
    }

    public void With<T>(scoped in T data)
        where T : unmanaged, ISharedComponent
    {
        var id = ComponentTypeID<T>.Value.Value;
        var offset = _writer.Position;
        int size;
        unsafe
        {
            size = sizeof(T);
        }

        if (_elements.Count > 0 && _elements[_elements.Count - 1].componentID > id)
        {
            _isSorted = false;
        }

        _elements.Add(new Element
        {
            componentID = id,
            offset = offset,
            size = size
        });

        _writer.Write(in data);
    }

    public ReadOnlySpan<byte> AsSpan()
    {
        if (!_isSorted && _elements.Count > 1)
        {
            SortData();
        }

        return _writer.AsSpan();
    }

    private void SortData()
    {
        _elements.AsSpan().InsertionSort();

        using var scope = AllocationManager.CreateStackScope();
        using var tempBuffer = new UnsafeArray<byte>(_writer.Position, scope.AllocationHandle);
        var srcSpan = _writer.AsSpan();
        var dstSpan = tempBuffer.AsSpan();

        var currentOffset = 0;
        for (var i = 0; i < _elements.Count; i++)
        {
            var el = _elements[i];
            srcSpan.Slice(el.offset, el.size).CopyTo(dstSpan.Slice(currentOffset, el.size));

            el.offset = currentOffset;
            _elements[i] = el;

            currentOffset += el.size;
        }

        dstSpan.CopyTo(srcSpan);
        _isSorted = true;
    }

    public void Reset()
    {
        _writer.Reset();
        _elements.Clear();
        _isSorted = true;
    }

    public void Dispose()
    {
        _writer.Dispose();
        _elements.Dispose();
    }
}

/// <summary>
/// Represents an immutable set of component identifiers used to define a group of components within an entity or system.
/// </summary>
public struct ComponentSet : IDisposable, IEquatable<ComponentSet>
{
    private UnsafeArray<Identifier<IComponent>> _components;
    private UnsafeArray<byte> _sharedData;
    private int _hashCode;
    private int _sharedHashCode;

    public readonly ReadOnlySpan<Identifier<IComponent>> Components => _components;
    public readonly ReadOnlySpan<byte> SharedComponentData => _sharedData;

    public int ComponentHashCode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_hashCode == -1)
            {
                _hashCode = ComponentRegistry.GetHashCodeForTypeIDs(_components);
            }

            return _hashCode;
        }
    }

    public int SharedDataHashCode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_sharedHashCode == -1)
            {
                _sharedHashCode = ComponentRegistry.GetHashCodeForSharedData(_sharedData);
            }

            return _sharedHashCode;
        }
    }

    public ComponentSet(AllocationHandle allocationHandle, params ReadOnlySpan<Identifier<IComponent>> components)
    {
        _components = new UnsafeArray<Identifier<IComponent>>(components.Length, allocationHandle);
        components.CopyTo(_components.AsSpan());
        _components.AsSpan().Sort(static (a, b) => a.Value.CompareTo(b.Value));

        _hashCode = -1;
        _sharedHashCode = -1;
    }

    public ComponentSet(AllocationHandle allocationHandle, ReadOnlySpan<Identifier<IComponent>> components, ref SharedComponentSet sharedComponentSet)
    {
        _components = new UnsafeArray<Identifier<IComponent>>(components.Length, allocationHandle);
        components.CopyTo(_components.AsSpan());
        _components.AsSpan().Sort(static (a, b) => a.Value.CompareTo(b.Value));

        var sharedData = sharedComponentSet.AsSpan();
        _sharedData = new UnsafeArray<byte>(sharedData.Length, allocationHandle);
        sharedData.CopyTo(_sharedData);

        _hashCode = -1;
        _sharedHashCode = -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ComponentSetView AsView()
    {
        return new ComponentSetView(_components, _sharedData);
    }

    public bool Equals(ComponentSet other)
    {
        return ComponentHashCode == other.ComponentHashCode && SharedDataHashCode == other.SharedDataHashCode && _components.AsSpan().SequenceEqual(other._components.AsSpan()) && _sharedData.AsSpan().SequenceEqual(other._sharedData.AsSpan());
    }

    public override int GetHashCode()
    {
        return ComponentHashCode ^ (SharedDataHashCode >> 16);
    }

    public void Dispose()
    {
        _components.Dispose();
        _sharedData.Dispose();
    }

    public override bool Equals(object? obj)
    {
        return obj is ComponentSet set && Equals(set);
    }

    public static bool operator ==([AllowCopy] ComponentSet left, ComponentSet right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(ComponentSet left, ComponentSet right)
    {
        return !(left == right);
    }

    public static implicit operator ComponentSetView(in ComponentSet set)
    {
        return set.AsView();
    }
}

/// <summary>
/// Represents a view of component set from external buffer, used to define a group of components within an entity or system.
/// </summary>
public ref struct ComponentSetView : IEquatable<ComponentSetView>
{
    private readonly ReadOnlySpan<Identifier<IComponent>> _components;
    private readonly ReadOnlySpan<byte> _sharedData;
    private int _hashCode;
    private int _sharedHashCode;

    public readonly ReadOnlySpan<Identifier<IComponent>> Components => _components;
    public readonly ReadOnlySpan<byte> SharedComponentData => _sharedData;

    public int ComponentHashCode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_hashCode == -1)
            {
                _hashCode = ComponentRegistry.GetHashCodeForTypeIDs(_components);
            }

            return _hashCode;
        }
    }

    public int SharedDataHashCode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_sharedHashCode == -1)
            {
                _sharedHashCode = ComponentRegistry.GetHashCodeForSharedData(_sharedData);
            }

            return _sharedHashCode;
        }
    }

    /// <summary>
    /// Creates a new instance of <see cref="ComponentSetView"/> with the specified component identifiers and no shared component data.
    /// </summary>
    /// <param name="components">The collection of component identifiers.</param>
    public ComponentSetView(ReadOnlySpan<Identifier<IComponent>> components)
    {
        _components = components;
        _hashCode = -1;
        _sharedHashCode = -1;
    }

    /// <summary>
    /// Create a new instance of <see cref="ComponentSetView"/> with the specified component identifiers and shared component data.
    /// </summary>
    /// <remarks>
    /// This API does not sort the shared component data internally. Which means [A, B] is different from [B, A] during chunk grouping.
    /// </remarks>
    /// <param name="components">The collection of component identifiers.</param>
    /// <param name="sharedData">The shared component data.</param>
    public ComponentSetView(ReadOnlySpan<Identifier<IComponent>> components, ReadOnlySpan<byte> sharedData)
    {
        _components = components;
        _sharedData = sharedData;
        _hashCode = -1;
        _sharedHashCode = -1;
    }

    /// <summary>
    /// Creates a new instance of <see cref="ComponentSetView"/> with the specified component identifiers and shared component set.
    /// </summary>
    /// <param name="components">The collection of component identifiers.</param>
    /// <param name="sharedComponentSet">The shared component set.</param>
    public ComponentSetView(ReadOnlySpan<Identifier<IComponent>> components, ref SharedComponentSet sharedComponentSet)
        : this(components, sharedComponentSet.AsSpan())
    {
    }

    public bool Equals(ComponentSetView other)
    {
        return ComponentHashCode == other.ComponentHashCode && SharedDataHashCode == other.SharedDataHashCode && _components.SequenceEqual(other._components) && _sharedData.SequenceEqual(other._sharedData);
    }

    public override int GetHashCode()
    {
        return ComponentHashCode ^ (SharedDataHashCode >> 16);
    }

    public override readonly bool Equals(object? obj)
    {
        return false;
    }

    public static bool operator ==(ComponentSetView left, ComponentSetView right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(ComponentSetView left, ComponentSetView right)
    {
        return !(left == right);
    }
}
