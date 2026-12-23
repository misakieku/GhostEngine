using Ghost.Engine.Physics;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PhysicsCollider : IComponentData
{
    public ColliderShapeType shapeType;
    public byte isTrigger;
    public float3 size;
    public float3 centerOffset;
    public quaternion rotationOffset;
    public float friction;
    public float restitution;
    public float convexRadius;
    public uint layer;
    public uint collisionMask;

    public readonly bool IsTrigger
    {
        get => isTrigger != 0;
    }

    public static PhysicsCollider Box(float3 halfExtents, uint layer = PhysicsLayer.Default, uint collisionMask = PhysicsLayer.All, bool isTrigger = false) => new()
    {
        shapeType = ColliderShapeType.Box,
        isTrigger = (byte)(isTrigger ? 1 : 0),
        size = halfExtents,
        centerOffset = float3.zero,
        rotationOffset = quaternion.identity,
        friction = 0.5f,
        restitution = 0.1f,
        convexRadius = 0.05f,
        layer = layer,
        collisionMask = collisionMask,
    };

    public static PhysicsCollider Sphere(float radius, uint layer = PhysicsLayer.Default, uint collisionMask = PhysicsLayer.All, bool isTrigger = false) => new()
    {
        shapeType = ColliderShapeType.Sphere,
        isTrigger = (byte)(isTrigger ? 1 : 0),
        size = new float3(radius, 0.0f, 0.0f),
        centerOffset = float3.zero,
        rotationOffset = quaternion.identity,
        friction = 0.5f,
        restitution = 0.1f,
        convexRadius = 0.0f,
        layer = layer,
        collisionMask = collisionMask,
    };

    public static PhysicsCollider Capsule(float radius, float halfHeight, uint layer = PhysicsLayer.Default, uint collisionMask = PhysicsLayer.All, bool isTrigger = false) => new()
    {
        shapeType = ColliderShapeType.Capsule,
        isTrigger = (byte)(isTrigger ? 1 : 0),
        size = new float3(radius, halfHeight, 0.0f),
        centerOffset = float3.zero,
        rotationOffset = quaternion.identity,
        friction = 0.5f,
        restitution = 0.1f,
        convexRadius = 0.0f,
        layer = layer,
        collisionMask = collisionMask,
    };

    public static PhysicsCollider Cylinder(float radius, float halfHeight, uint layer = PhysicsLayer.Default, uint collisionMask = PhysicsLayer.All, bool isTrigger = false) => new()
    {
        shapeType = ColliderShapeType.Cylinder,
        isTrigger = (byte)(isTrigger ? 1 : 0),
        size = new float3(radius, halfHeight, 0.0f),
        centerOffset = float3.zero,
        rotationOffset = quaternion.identity,
        friction = 0.5f,
        restitution = 0.1f,
        convexRadius = 0.0f,
        layer = layer,
        collisionMask = collisionMask,
    };
}
