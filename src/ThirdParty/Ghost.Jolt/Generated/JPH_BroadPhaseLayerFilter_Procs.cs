namespace Ghost.Jolt;

/// <include file='JPH_BroadPhaseLayerFilter_Procs.xml' path='doc/member[@name="JPH_BroadPhaseLayerFilter_Procs"]/*' />
public unsafe partial struct JPH_BroadPhaseLayerFilter_Procs
{
    /// <include file='JPH_BroadPhaseLayerFilter_Procs.xml' path='doc/member[@name="JPH_BroadPhaseLayerFilter_Procs.ShouldCollide"]/*' />
    [NativeTypeName("_Bool (*)(void *, JPH_BroadPhaseLayer) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, byte, bool> ShouldCollide;
}
