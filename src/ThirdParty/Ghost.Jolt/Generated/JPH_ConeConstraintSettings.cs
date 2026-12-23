namespace Ghost.Jolt;

/// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings"]/*' />
public partial struct JPH_ConeConstraintSettings
{
    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.point1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point1;

    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.twistAxis1"]/*' />
    public JPH_Vec3 twistAxis1;

    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.point2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point2;

    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.twistAxis2"]/*' />
    public JPH_Vec3 twistAxis2;

    /// <include file='JPH_ConeConstraintSettings.xml' path='doc/member[@name="JPH_ConeConstraintSettings.halfConeAngle"]/*' />
    public float halfConeAngle;
}
