namespace Ghost.Jolt;

/// <include file='JPH_ContactListener_Procs.xml' path='doc/member[@name="JPH_ContactListener_Procs"]/*' />
public unsafe partial struct JPH_ContactListener_Procs
{
    /// <include file='JPH_ContactListener_Procs.xml' path='doc/member[@name="JPH_ContactListener_Procs.OnContactValidate"]/*' />
    [NativeTypeName("JPH_ValidateResult (*)(void *, const JPH_Body *, const JPH_Body *, const JPH_RVec3 *, const JPH_CollideShapeResult *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, JPH_Body*, JPH_Vec3*, JPH_CollideShapeResult*, JPH_ValidateResult> OnContactValidate;

    /// <include file='JPH_ContactListener_Procs.xml' path='doc/member[@name="JPH_ContactListener_Procs.OnContactAdded"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_Body *, const JPH_Body *, const JPH_ContactManifold *, JPH_ContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, JPH_Body*, JPH_ContactManifold*, JPH_ContactSettings*, void> OnContactAdded;

    /// <include file='JPH_ContactListener_Procs.xml' path='doc/member[@name="JPH_ContactListener_Procs.OnContactPersisted"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_Body *, const JPH_Body *, const JPH_ContactManifold *, JPH_ContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_Body*, JPH_Body*, JPH_ContactManifold*, JPH_ContactSettings*, void> OnContactPersisted;

    /// <include file='JPH_ContactListener_Procs.xml' path='doc/member[@name="JPH_ContactListener_Procs.OnContactRemoved"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_SubShapeIDPair *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_SubShapeIDPair*, void> OnContactRemoved;
}
