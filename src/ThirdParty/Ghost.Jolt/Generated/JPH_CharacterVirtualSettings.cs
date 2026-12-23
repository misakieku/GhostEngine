namespace Ghost.Jolt;

/// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings"]/*' />
public unsafe partial struct JPH_CharacterVirtualSettings
{
    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.@base"]/*' />
    public JPH_CharacterBaseSettings @base;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.ID"]/*' />
    [NativeTypeName("JPH_CharacterID")]
    public uint ID;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.mass"]/*' />
    public float mass;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.maxStrength"]/*' />
    public float maxStrength;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.shapeOffset"]/*' />
    public JPH_Vec3 shapeOffset;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.backFaceMode"]/*' />
    public JPH_BackFaceMode backFaceMode;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.predictiveContactDistance"]/*' />
    public float predictiveContactDistance;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.maxCollisionIterations"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxCollisionIterations;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.maxConstraintIterations"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxConstraintIterations;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.minTimeRemaining"]/*' />
    public float minTimeRemaining;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.collisionTolerance"]/*' />
    public float collisionTolerance;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.characterPadding"]/*' />
    public float characterPadding;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.maxNumHits"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxNumHits;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.hitReductionCosMaxAngle"]/*' />
    public float hitReductionCosMaxAngle;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.penetrationRecoverySpeed"]/*' />
    public float penetrationRecoverySpeed;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.innerBodyShape"]/*' />
    [NativeTypeName("const JPH_Shape *")]
    public JPH_Shape* innerBodyShape;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.innerBodyIDOverride"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint innerBodyIDOverride;

    /// <include file='JPH_CharacterVirtualSettings.xml' path='doc/member[@name="JPH_CharacterVirtualSettings.innerBodyLayer"]/*' />
    [NativeTypeName("JPH_ObjectLayer")]
    public uint innerBodyLayer;
}
