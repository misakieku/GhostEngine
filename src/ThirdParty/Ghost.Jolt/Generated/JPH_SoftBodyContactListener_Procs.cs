namespace Ghost.Jolt;

/// <include file='JPH_SoftBodyContactListener_Procs.xml' path='doc/member[@name="JPH_SoftBodyContactListener_Procs"]/*' />
public unsafe partial struct JPH_SoftBodyContactListener_Procs
{
    /// <include file='JPH_SoftBodyContactListener_Procs.xml' path='doc/member[@name="JPH_SoftBodyContactListener_Procs.OnSoftBodyContactValidate"]/*' />
    [NativeTypeName("JPH_SoftBodyValidateResult (*)(void *, const JPH_Body *, const JPH_Body *, JPH_SoftBodyContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, JPH_Body*, JPH_SoftBodyContactSettings*, JPH_SoftBodyValidateResult> OnSoftBodyContactValidate;

    /// <include file='JPH_SoftBodyContactListener_Procs.xml' path='doc/member[@name="JPH_SoftBodyContactListener_Procs.OnSoftBodyContactAdded"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_Body *, const JPH_SoftBodyManifold *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, JPH_SoftBodyManifold*, void> OnSoftBodyContactAdded;
}
