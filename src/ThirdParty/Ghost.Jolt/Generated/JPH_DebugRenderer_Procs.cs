namespace Ghost.Jolt;

/// <include file='JPH_DebugRenderer_Procs.xml' path='doc/member[@name="JPH_DebugRenderer_Procs"]/*' />
public unsafe partial struct JPH_DebugRenderer_Procs
{
    /// <include file='JPH_DebugRenderer_Procs.xml' path='doc/member[@name="JPH_DebugRenderer_Procs.DrawLine"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_RVec3 *, const JPH_RVec3 *, JPH_Color) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Vec3*, JPH_Vec3*, uint, void> DrawLine;

    /// <include file='JPH_DebugRenderer_Procs.xml' path='doc/member[@name="JPH_DebugRenderer_Procs.DrawTriangle"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_RVec3 *, const JPH_RVec3 *, const JPH_RVec3 *, JPH_Color, JPH_DebugRenderer_CastShadow) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Vec3*, JPH_Vec3*, JPH_Vec3*, uint, JPH_DebugRenderer_CastShadow, void> DrawTriangle;

    /// <include file='JPH_DebugRenderer_Procs.xml' path='doc/member[@name="JPH_DebugRenderer_Procs.DrawText3D"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_RVec3 *, const char *, JPH_Color, float) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Vec3*, sbyte*, uint, float, void> DrawText3D;
}
