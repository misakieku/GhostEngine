using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct RayHit
{
    public Entity entity;
    public float3 position;
    public float3 normal;
    public float fraction;
    public byte isValid;

    public readonly bool IsValid => isValid != 0;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct OverlapHit
{
    public Entity entity;
    public float3 contactPoint;
    public float3 penetrationAxis;
    public float penetrationDepth;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ContactEvent
{
    public Entity entityA;
    public Entity entityB;
    public float3 point;
    public float3 normal;
    public float penetrationDepth;
    public ContactEventType type;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct TriggerEvent
{
    public Entity triggerEntity;
    public Entity otherEntity;
    public TriggerEventType type;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct CharacterGroundInfo
{
    public GroundState state;
    public byte isSupported;
    public Entity groundEntity;
    public float3 groundNormal;
    public float3 groundVelocity;

    public readonly bool IsSupported => isSupported != 0;
}
