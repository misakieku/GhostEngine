namespace Ghost.Jolt;

/// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings"]/*' />
public partial struct JPH_FixedConstraintSettings
{
    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.autoDetectPoint"]/*' />
    [NativeTypeName("_Bool")]
    public bool autoDetectPoint;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.point1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point1;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.axisX1"]/*' />
    public JPH_Vec3 axisX1;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.axisY1"]/*' />
    public JPH_Vec3 axisY1;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.point2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point2;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.axisX2"]/*' />
    public JPH_Vec3 axisX2;

    /// <include file='JPH_FixedConstraintSettings.xml' path='doc/member[@name="JPH_FixedConstraintSettings.axisY2"]/*' />
    public JPH_Vec3 axisY2;
}
