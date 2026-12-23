using Ghost.Jolt;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Physics.Backend;

internal readonly struct ShapeKey : IEquatable<ShapeKey>
{
    public readonly ColliderShapeType shapeType;
    public readonly float3 dimensions;
    public readonly float3 centerOffset;
    public readonly quaternion rotationOffset;
    public readonly float convexRadius;

    public ShapeKey(ColliderShapeType shapeType, float3 dimensions, float3 centerOffset, quaternion rotationOffset, float convexRadius)
    {
        this.shapeType = shapeType;
        this.dimensions = dimensions;
        this.centerOffset = centerOffset;
        this.rotationOffset = rotationOffset;
        this.convexRadius = convexRadius;
    }

    public bool Equals(ShapeKey other)
    {
        return shapeType == other.shapeType
            && math.all(dimensions == other.dimensions)
            && math.all(centerOffset == other.centerOffset)
            && math.all(rotationOffset.value == other.rotationOffset.value)
            && convexRadius == other.convexRadius;
    }

    public override bool Equals(object? obj) => obj is ShapeKey key && Equals(key);

    public override int GetHashCode() => HashCode.Combine(shapeType, dimensions.x, dimensions.y, dimensions.z, centerOffset.x, centerOffset.y, centerOffset.z, HashCode.Combine(rotationOffset.value.x, rotationOffset.value.y, rotationOffset.value.z, rotationOffset.value.w, convexRadius));
}

/// <summary>
/// Ref-counted cache of Jolt <see cref="JPH_Shape"/> handles shared across entities with identical shape descriptors.
/// </summary>
internal sealed unsafe class JoltShapeCache : IDisposable
{
    private struct CacheEntry
    {
        public nint shapePtr;
        public int refCount;
    }

    private UnsafeHashMap<ShapeKey, CacheEntry> _cache;
    private UnsafeHashMap<nint, ShapeKey> _ptrToKey;
    private bool _disposed;

    public JoltShapeCache()
    {
        _cache = new UnsafeHashMap<ShapeKey, CacheEntry>(32, AllocationHandle.Persistent);
        _ptrToKey = new UnsafeHashMap<nint, ShapeKey>(32, AllocationHandle.Persistent);
    }

    public JPH_Shape* Acquire(in ShapeKey key)
    {
        if (_cache.TryGetValue(key, out var entry))
        {
            entry.refCount++;
            _cache[key] = entry;
            return (JPH_Shape*)entry.shapePtr;
        }

        var shape = CreateNativeShape(in key);
        if (shape == null)
        {
            return null;
        }

        _cache.Add(key, new CacheEntry { shapePtr = (nint)shape, refCount = 1 });
        _ptrToKey.Add((nint)shape, key);
        return shape;
    }

    public void Release(JPH_Shape* shape)
    {
        if (shape == null || !_ptrToKey.TryGetValue((nint)shape, out var key))
        {
            return;
        }

        if (_cache.TryGetValue(key, out var entry))
        {
            entry.refCount--;
            if (entry.refCount <= 0)
            {
                shape->Dispose();
                _cache.Remove(key);
                _ptrToKey.Remove((nint)shape);
            }
            else
            {
                _cache[key] = entry;
            }
        }
    }

    private static JPH_Shape* CreateNativeShape(in ShapeKey key)
    {
        JPH_Shape* baseShape = null;

        switch (key.shapeType)
        {
            case ColliderShapeType.Box:
            {
                var halfExtents = JoltMath.ToJolt(math.max(key.dimensions, new float3(0.005f)));
                var convexRadius = math.min(key.convexRadius, math.min(halfExtents.x, math.min(halfExtents.y, halfExtents.z)) * 0.9f);
                baseShape = (JPH_Shape*)JPH_BoxShape.Create(&halfExtents, math.max(0.0f, convexRadius));
                break;
            }
            case ColliderShapeType.Sphere:
            {
                var radius = math.max(key.dimensions.x, 0.005f);
                baseShape = (JPH_Shape*)JPH_SphereShape.Create(radius);
                break;
            }
            case ColliderShapeType.Capsule:
            {
                var radius = math.max(key.dimensions.x, 0.005f);
                var halfHeight = math.max(key.dimensions.y, 0.005f);
                baseShape = (JPH_Shape*)JPH_CapsuleShape.Create(halfHeight, radius);
                break;
            }
            case ColliderShapeType.Cylinder:
            {
                var radius = math.max(key.dimensions.x, 0.005f);
                var halfHeight = math.max(key.dimensions.y, 0.005f);
                baseShape = (JPH_Shape*)JPH_CylinderShape.Create(halfHeight, radius);
                break;
            }
        }

        if (baseShape == null)
        {
            return null;
        }

        var hasOffset = math.lengthsq(key.centerOffset) > 1e-8f;
        var hasRotation = math.abs(key.rotationOffset.value.w - 1.0f) > 1e-6f || math.lengthsq(key.rotationOffset.value.xyz) > 1e-8f;
        if (!hasOffset && !hasRotation)
        {
            return baseShape;
        }

        var offset = JoltMath.ToJolt(key.centerOffset);
        var rot = JoltMath.ToJolt(key.rotationOffset);
        var wrapped = (JPH_Shape*)JPH_RotatedTranslatedShape.Create(&offset, &rot, baseShape);
        // JPH_RotatedTranslatedShape retains its own ref to baseShape.
        baseShape->Dispose();
        return wrapped;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var pair in _cache)
        {
            var shape = (JPH_Shape*)pair.Value.shapePtr;
            if (shape != null)
            {
                shape->Dispose();
            }
        }

        _cache.Dispose();
        _ptrToKey.Dispose();
        _disposed = true;
    }
}
