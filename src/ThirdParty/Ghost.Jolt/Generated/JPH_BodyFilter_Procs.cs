namespace Ghost.Jolt;

/// <include file='JPH_BodyFilter_Procs.xml' path='doc/member[@name="JPH_BodyFilter_Procs"]/*' />
public unsafe partial struct JPH_BodyFilter_Procs
{
    /// <include file='JPH_BodyFilter_Procs.xml' path='doc/member[@name="JPH_BodyFilter_Procs.ShouldCollide"]/*' />
    [NativeTypeName("_Bool (*)(void *, JPH_BodyID) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, uint, bool> ShouldCollide;

    /// <include file='JPH_BodyFilter_Procs.xml' path='doc/member[@name="JPH_BodyFilter_Procs.ShouldCollideLocked"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_Body *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, bool> ShouldCollideLocked;
}
