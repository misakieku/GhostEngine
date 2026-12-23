namespace Ghost.Jolt;

/// <include file='JPH_CharacterContactSettings.xml' path='doc/member[@name="JPH_CharacterContactSettings"]/*' />
public partial struct JPH_CharacterContactSettings
{
    /// <include file='JPH_CharacterContactSettings.xml' path='doc/member[@name="JPH_CharacterContactSettings.canPushCharacter"]/*' />
    [NativeTypeName("_Bool")]
    public bool canPushCharacter;

    /// <include file='JPH_CharacterContactSettings.xml' path='doc/member[@name="JPH_CharacterContactSettings.canReceiveImpulses"]/*' />
    [NativeTypeName("_Bool")]
    public bool canReceiveImpulses;
}
