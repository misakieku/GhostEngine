using Ghost.Engine.Physics;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct CharacterController : IComponentData
{
    public float radius;
    public float halfHeight;
    public float maxSlopeAngleDeg;
    public float stepUpHeight;
    public float stickToFloorDistance;
    public float mass;
    public float maxPushStrength;
    public uint layer;
    public uint collisionMask;
    public float3 desiredVelocity;

    public static CharacterController Default => new()
    {
        radius = 0.35f,
        halfHeight = 0.55f,
        maxSlopeAngleDeg = 50.0f,
        stepUpHeight = 0.4f,
        stickToFloorDistance = 0.5f,
        mass = 70.0f,
        maxPushStrength = 100.0f,
        layer = PhysicsLayer.Character,
        collisionMask = PhysicsLayer.All,
        desiredVelocity = float3.zero,
    };
}
