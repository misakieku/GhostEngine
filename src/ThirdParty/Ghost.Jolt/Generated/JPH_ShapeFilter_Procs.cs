namespace Ghost.Jolt;

/// <include file='JPH_ShapeFilter_Procs.xml' path='doc/member[@name="JPH_ShapeFilter_Procs"]/*' />
public unsafe partial struct JPH_ShapeFilter_Procs
{
    /// <include file='JPH_ShapeFilter_Procs.xml' path='doc/member[@name="JPH_ShapeFilter_Procs.ShouldCollide"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_Shape *, const JPH_SubShapeID *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Shape*, uint*, bool> ShouldCollide;

    /// <include file='JPH_ShapeFilter_Procs.xml' path='doc/member[@name="JPH_ShapeFilter_Procs.ShouldCollide2"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_Shape *, const JPH_SubShapeID *, const JPH_Shape *, const JPH_SubShapeID *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Shape*, uint*, JPH_Shape*, uint*, bool> ShouldCollide2;
}
