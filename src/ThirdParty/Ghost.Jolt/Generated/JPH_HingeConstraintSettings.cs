namespace Ghost.Jolt;

/// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings"]/*' />
public partial struct JPH_HingeConstraintSettings
{
    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.point1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point1;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.hingeAxis1"]/*' />
    public JPH_Vec3 hingeAxis1;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.normalAxis1"]/*' />
    public JPH_Vec3 normalAxis1;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.point2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point2;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.hingeAxis2"]/*' />
    public JPH_Vec3 hingeAxis2;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.normalAxis2"]/*' />
    public JPH_Vec3 normalAxis2;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.limitsMin"]/*' />
    public float limitsMin;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.limitsMax"]/*' />
    public float limitsMax;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.limitsSpringSettings"]/*' />
    public JPH_SpringSettings limitsSpringSettings;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.maxFrictionTorque"]/*' />
    public float maxFrictionTorque;

    /// <include file='JPH_HingeConstraintSettings.xml' path='doc/member[@name="JPH_HingeConstraintSettings.motorSettings"]/*' />
    public JPH_MotorSettings motorSettings;
}
