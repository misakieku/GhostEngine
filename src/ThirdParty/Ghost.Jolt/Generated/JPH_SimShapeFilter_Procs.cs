namespace Ghost.Jolt;

/// <include file='JPH_SimShapeFilter_Procs.xml' path='doc/member[@name="JPH_SimShapeFilter_Procs"]/*' />
public unsafe partial struct JPH_SimShapeFilter_Procs
{
    /// <include file='JPH_SimShapeFilter_Procs.xml' path='doc/member[@name="JPH_SimShapeFilter_Procs.ShouldCollide"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_Body *, const JPH_Shape *, const JPH_SubShapeID *, const JPH_Body *, const JPH_Shape *, const JPH_SubShapeID *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, JPH_Shape*, uint*, JPH_Body*, JPH_Shape*, uint*, bool> ShouldCollide;
}
