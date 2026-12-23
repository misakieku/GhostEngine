namespace Ghost.Jolt;

/// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs"]/*' />
public unsafe partial struct JPH_CharacterContactListener_Procs
{
    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnAdjustBodyVelocity"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_Body *, JPH_Vec3 *, JPH_Vec3 *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_Body*, JPH_Vec3*, JPH_Vec3*, void> OnAdjustBodyVelocity;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnContactValidate"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterContact *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterContact*, bool> OnContactValidate;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnCharacterContactValidate"]/*' />
    [NativeTypeName("_Bool (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterContact *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterContact*, bool> OnCharacterContactValidate;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnContactAdded"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterContact *, JPH_CharacterContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterContact*, JPH_CharacterContactSettings*, void> OnContactAdded;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnContactPersisted"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterContact *, JPH_CharacterContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterContact*, JPH_CharacterContactSettings*, void> OnContactPersisted;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnContactRemoved"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_BodyID, const JPH_SubShapeID) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, uint, uint, void> OnContactRemoved;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnCharacterContactAdded"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterContact *, JPH_CharacterContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterContact*, JPH_CharacterContactSettings*, void> OnCharacterContactAdded;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnCharacterContactPersisted"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterContact *, JPH_CharacterContactSettings *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterContact*, JPH_CharacterContactSettings*, void> OnCharacterContactPersisted;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnCharacterContactRemoved"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterID, const JPH_SubShapeID) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, uint, uint, void> OnCharacterContactRemoved;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnContactSolve"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_BodyID, const JPH_SubShapeID, const JPH_RVec3 *, const JPH_Vec3 *, const JPH_Vec3 *, const JPH_PhysicsMaterial *, const JPH_Vec3 *, JPH_Vec3 *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, uint, uint, JPH_Vec3*, JPH_Vec3*, JPH_Vec3*, JPH_PhysicsMaterial*, JPH_Vec3*, JPH_Vec3*, void> OnContactSolve;

    /// <include file='JPH_CharacterContactListener_Procs.xml' path='doc/member[@name="JPH_CharacterContactListener_Procs.OnCharacterContactSolve"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_CharacterVirtual *, const JPH_SubShapeID, const JPH_RVec3 *, const JPH_Vec3 *, const JPH_Vec3 *, const JPH_PhysicsMaterial *, const JPH_Vec3 *, JPH_Vec3 *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_CharacterVirtual*, uint, JPH_Vec3*, JPH_Vec3*, JPH_Vec3*, JPH_PhysicsMaterial*, JPH_Vec3*, JPH_Vec3*, void> OnCharacterContactSolve;
}
