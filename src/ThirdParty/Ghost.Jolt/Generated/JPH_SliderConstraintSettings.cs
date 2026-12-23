namespace Ghost.Jolt;

/// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings"]/*' />
public partial struct JPH_SliderConstraintSettings
{
    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.autoDetectPoint"]/*' />
    [NativeTypeName("_Bool")]
    public bool autoDetectPoint;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.point1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point1;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.sliderAxis1"]/*' />
    public JPH_Vec3 sliderAxis1;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.normalAxis1"]/*' />
    public JPH_Vec3 normalAxis1;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.point2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point2;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.sliderAxis2"]/*' />
    public JPH_Vec3 sliderAxis2;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.normalAxis2"]/*' />
    public JPH_Vec3 normalAxis2;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.limitsMin"]/*' />
    public float limitsMin;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.limitsMax"]/*' />
    public float limitsMax;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.limitsSpringSettings"]/*' />
    public JPH_SpringSettings limitsSpringSettings;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.maxFrictionForce"]/*' />
    public float maxFrictionForce;

    /// <include file='JPH_SliderConstraintSettings.xml' path='doc/member[@name="JPH_SliderConstraintSettings.motorSettings"]/*' />
    public JPH_MotorSettings motorSettings;
}
