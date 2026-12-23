namespace Ghost.Jolt;

/// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings"]/*' />
public partial struct JPH_CharacterSettings
{
    /// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings.@base"]/*' />
    public JPH_CharacterBaseSettings @base;

    /// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings.layer"]/*' />
    [NativeTypeName("JPH_ObjectLayer")]
    public uint layer;

    /// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings.mass"]/*' />
    public float mass;

    /// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings.friction"]/*' />
    public float friction;

    /// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings.gravityFactor"]/*' />
    public float gravityFactor;

    /// <include file='JPH_CharacterSettings.xml' path='doc/member[@name="JPH_CharacterSettings.allowedDOFs"]/*' />
    public JPH_AllowedDOFs allowedDOFs;
}
