namespace Ghost.Jolt;

/// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact"]/*' />
public unsafe partial struct JPH_CharacterContact
{
    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.hash"]/*' />
    [NativeTypeName("uint64_t")]
    public ulong hash;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.bodyB"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint bodyB;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.characterIDB"]/*' />
    [NativeTypeName("JPH_CharacterID")]
    public uint characterIDB;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.subShapeIDB"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeIDB;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.position"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 position;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.linearVelocity"]/*' />
    public JPH_Vec3 linearVelocity;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.contactNormal"]/*' />
    public JPH_Vec3 contactNormal;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.surfaceNormal"]/*' />
    public JPH_Vec3 surfaceNormal;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.distance"]/*' />
    public float distance;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.fraction"]/*' />
    public float fraction;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.motionTypeB"]/*' />
    public JPH_MotionType motionTypeB;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.isSensorB"]/*' />
    [NativeTypeName("_Bool")]
    public bool isSensorB;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.characterB"]/*' />
    [NativeTypeName("const JPH_CharacterVirtual *")]
    public JPH_CharacterVirtual* characterB;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.userData"]/*' />
    [NativeTypeName("uint64_t")]
    public ulong userData;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.material"]/*' />
    [NativeTypeName("const JPH_PhysicsMaterial *")]
    public JPH_PhysicsMaterial* material;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.hadCollision"]/*' />
    [NativeTypeName("_Bool")]
    public bool hadCollision;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.wasDiscarded"]/*' />
    [NativeTypeName("_Bool")]
    public bool wasDiscarded;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.canPushCharacter"]/*' />
    [NativeTypeName("_Bool")]
    public bool canPushCharacter;

    /// <include file='JPH_CharacterContact.xml' path='doc/member[@name="JPH_CharacterContact.isBackFacingContact"]/*' />
    [NativeTypeName("_Bool")]
    public bool isBackFacingContact;
}
