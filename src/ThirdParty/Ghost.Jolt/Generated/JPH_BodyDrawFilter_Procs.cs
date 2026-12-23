namespace Ghost.Jolt;

/// <include file='JPH_BodyDrawFilter_Procs.xml' path='doc/member[@name="JPH_BodyDrawFilter_Procs"]/*' />
public unsafe partial struct JPH_BodyDrawFilter_Procs
{
    /// <include file='JPH_BodyDrawFilter_Procs.xml' path='doc/member[@name="JPH_BodyDrawFilter_Procs.ShouldDraw"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_Body *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, bool> ShouldDraw;
}
