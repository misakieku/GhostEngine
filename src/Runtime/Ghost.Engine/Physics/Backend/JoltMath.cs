using Ghost.Entities;
using Ghost.Jolt;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Physics.Backend;

internal static class JoltMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JPH_Vec3 ToJolt(float3 v) => new() { x = v.x, y = v.y, z = v.z };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float3 ToGhost(JPH_Vec3 v) => new(v.x, v.y, v.z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JPH_Quat ToJolt(quaternion q) => new() { x = q.value.x, y = q.value.y, z = q.value.z, w = q.value.w };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static quaternion ToGhost(JPH_Quat q) => new(q.x, q.y, q.z, q.w);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong PackEntity(Entity entity) => Unsafe.BitCast<Entity, ulong>(entity);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity UnpackEntity(ulong userData) => Unsafe.BitCast<ulong, Entity>(userData);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JPH_MotionType ToJolt(PhysicsMotionType motionType) => motionType switch
    {
        PhysicsMotionType.Static => JPH_MotionType.JPH_MotionType_Static,
        PhysicsMotionType.Kinematic => JPH_MotionType.JPH_MotionType_Kinematic,
        _ => JPH_MotionType.JPH_MotionType_Dynamic,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JPH_MotionQuality ToJolt(PhysicsMotionQuality quality) => quality switch
    {
        PhysicsMotionQuality.LinearCast => JPH_MotionQuality.JPH_MotionQuality_LinearCast,
        _ => JPH_MotionQuality.JPH_MotionQuality_Discrete,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JPH_AllowedDOFs ToJolt(PhysicsDOFs dofs) => (JPH_AllowedDOFs)dofs;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GroundState ToGhost(JPH_GroundState state) => state switch
    {
        JPH_GroundState.JPH_GroundState_OnGround => GroundState.OnGround,
        JPH_GroundState.JPH_GroundState_OnSteepGround => GroundState.OnSteepGround,
        JPH_GroundState.JPH_GroundState_NotSupported => GroundState.NotSupported,
        _ => GroundState.InAir,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JPH_Mat4 ToJoltMatrix(float3 position, quaternion rotation)
    {
        var r = new float3x3(rotation);
        var m = new JPH_Mat4();
        m.column[0] = new JPH_Vec4 { x = r.c0.x, y = r.c0.y, z = r.c0.z, w = 0.0f };
        m.column[1] = new JPH_Vec4 { x = r.c1.x, y = r.c1.y, z = r.c1.z, w = 0.0f };
        m.column[2] = new JPH_Vec4 { x = r.c2.x, y = r.c2.y, z = r.c2.z, w = 0.0f };
        m.column[3] = new JPH_Vec4 { x = position.x, y = position.y, z = position.z, w = 1.0f };
        return m;
    }
}
