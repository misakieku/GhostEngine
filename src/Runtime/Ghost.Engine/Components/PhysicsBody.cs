using Ghost.Engine.Physics;
using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PhysicsBody : IComponentData
{
    public PhysicsMotionType motionType;
    public PhysicsMotionQuality motionQuality;
    public byte allowSleeping;
    public PhysicsDOFs allowedDOFs;
    public float mass;
    public float linearDamping;
    public float angularDamping;
    public float gravityFactor;

    public readonly bool AllowSleeping => allowSleeping != 0;

    public static PhysicsBody Dynamic(float mass = 1.0f, PhysicsMotionQuality motionQuality = PhysicsMotionQuality.Discrete) => new()
    {
        motionType = PhysicsMotionType.Dynamic,
        motionQuality = motionQuality,
        allowSleeping = 1,
        allowedDOFs = PhysicsDOFs.All,
        mass = mass,
        linearDamping = 0.05f,
        angularDamping = 0.05f,
        gravityFactor = 1.0f,
    };

    public static PhysicsBody Kinematic() => new()
    {
        motionType = PhysicsMotionType.Kinematic,
        motionQuality = PhysicsMotionQuality.Discrete,
        allowSleeping = 0,
        allowedDOFs = PhysicsDOFs.All,
        mass = 0.0f,
        linearDamping = 0.0f,
        angularDamping = 0.0f,
        gravityFactor = 0.0f,
    };
}
