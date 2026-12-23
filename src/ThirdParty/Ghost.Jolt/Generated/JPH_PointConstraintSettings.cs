namespace Ghost.Jolt;

/// <include file='JPH_PointConstraintSettings.xml' path='doc/member[@name="JPH_PointConstraintSettings"]/*' />
public partial struct JPH_PointConstraintSettings
{
    /// <include file='JPH_PointConstraintSettings.xml' path='doc/member[@name="JPH_PointConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_PointConstraintSettings.xml' path='doc/member[@name="JPH_PointConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_PointConstraintSettings.xml' path='doc/member[@name="JPH_PointConstraintSettings.point1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point1;

    /// <include file='JPH_PointConstraintSettings.xml' path='doc/member[@name="JPH_PointConstraintSettings.point2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point2;
}
