namespace Ghost.Jolt;

/// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings"]/*' />
public partial struct JPH_SwingTwistConstraintSettings
{
    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.position1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 position1;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.twistAxis1"]/*' />
    public JPH_Vec3 twistAxis1;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.planeAxis1"]/*' />
    public JPH_Vec3 planeAxis1;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.position2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 position2;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.twistAxis2"]/*' />
    public JPH_Vec3 twistAxis2;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.planeAxis2"]/*' />
    public JPH_Vec3 planeAxis2;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.swingType"]/*' />
    public JPH_SwingType swingType;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.normalHalfConeAngle"]/*' />
    public float normalHalfConeAngle;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.planeHalfConeAngle"]/*' />
    public float planeHalfConeAngle;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.twistMinAngle"]/*' />
    public float twistMinAngle;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.twistMaxAngle"]/*' />
    public float twistMaxAngle;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.maxFrictionTorque"]/*' />
    public float maxFrictionTorque;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.swingMotorSettings"]/*' />
    public JPH_MotorSettings swingMotorSettings;

    /// <include file='JPH_SwingTwistConstraintSettings.xml' path='doc/member[@name="JPH_SwingTwistConstraintSettings.twistMotorSettings"]/*' />
    public JPH_MotorSettings twistMotorSettings;
}
