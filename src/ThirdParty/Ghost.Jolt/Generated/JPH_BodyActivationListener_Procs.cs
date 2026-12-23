namespace Ghost.Jolt;

/// <include file='JPH_BodyActivationListener_Procs.xml' path='doc/member[@name="JPH_BodyActivationListener_Procs"]/*' />
public unsafe partial struct JPH_BodyActivationListener_Procs
{
    /// <include file='JPH_BodyActivationListener_Procs.xml' path='doc/member[@name="JPH_BodyActivationListener_Procs.OnBodyActivated"]/*' />
    [NativeTypeName("void (*)(void *, JPH_BodyID, uint64_t) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, uint, ulong, void> OnBodyActivated;

    /// <include file='JPH_BodyActivationListener_Procs.xml' path='doc/member[@name="JPH_BodyActivationListener_Procs.OnBodyDeactivated"]/*' />
    [NativeTypeName("void (*)(void *, JPH_BodyID, uint64_t) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, uint, ulong, void> OnBodyDeactivated;
}
