namespace Ghost.Jolt;

/// <include file='JPH_CharacterVsCharacterCollision_Procs.xml' path='doc/member[@name="JPH_CharacterVsCharacterCollision_Procs"]/*' />
public unsafe partial struct JPH_CharacterVsCharacterCollision_Procs
{
    /// <include file='JPH_CharacterVsCharacterCollision_Procs.xml' path='doc/member[@name="JPH_CharacterVsCharacterCollision_Procs.CollideCharacter"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_RMat4 *, const JPH_CollideShapeSettings *, const JPH_RVec3 *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_Mat4*, JPH_CollideShapeSettings*, JPH_Vec3*, void> CollideCharacter;

    /// <include file='JPH_CharacterVsCharacterCollision_Procs.xml' path='doc/member[@name="JPH_CharacterVsCharacterCollision_Procs.CastCharacter"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_CharacterVirtual *, const JPH_RMat4 *, const JPH_Vec3 *, const JPH_ShapeCastSettings *, const JPH_RVec3 *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_CharacterVirtual*, JPH_Mat4*, JPH_Vec3*, JPH_ShapeCastSettings*, JPH_Vec3*, void> CastCharacter;
}
