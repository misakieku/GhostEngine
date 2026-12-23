namespace Ghost.Jolt;

/// <include file='JPH_CharacterBaseSettings.xml' path='doc/member[@name="JPH_CharacterBaseSettings"]/*' />
public unsafe partial struct JPH_CharacterBaseSettings
{
    /// <include file='JPH_CharacterBaseSettings.xml' path='doc/member[@name="JPH_CharacterBaseSettings.up"]/*' />
    public JPH_Vec3 up;

    /// <include file='JPH_CharacterBaseSettings.xml' path='doc/member[@name="JPH_CharacterBaseSettings.supportingVolume"]/*' />
    public JPH_Plane supportingVolume;

    /// <include file='JPH_CharacterBaseSettings.xml' path='doc/member[@name="JPH_CharacterBaseSettings.maxSlopeAngle"]/*' />
    public float maxSlopeAngle;

    /// <include file='JPH_CharacterBaseSettings.xml' path='doc/member[@name="JPH_CharacterBaseSettings.enhancedInternalEdgeRemoval"]/*' />
    [NativeTypeName("_Bool")]
    public bool enhancedInternalEdgeRemoval;

    /// <include file='JPH_CharacterBaseSettings.xml' path='doc/member[@name="JPH_CharacterBaseSettings.shape"]/*' />
    [NativeTypeName("const JPH_Shape *")]
    public JPH_Shape* shape;
}
