namespace Ghost.Jolt;

/// <include file='JPH_ObjectLayerFilter_Procs.xml' path='doc/member[@name="JPH_ObjectLayerFilter_Procs"]/*' />
public unsafe partial struct JPH_ObjectLayerFilter_Procs
{
    /// <include file='JPH_ObjectLayerFilter_Procs.xml' path='doc/member[@name="JPH_ObjectLayerFilter_Procs.ShouldCollide"]/*' />
    [NativeTypeName("_Bool (*)(void *, JPH_ObjectLayer) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, uint, bool> ShouldCollide;
}
