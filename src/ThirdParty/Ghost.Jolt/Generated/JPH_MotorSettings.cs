namespace Ghost.Jolt;

/// <include file='JPH_MotorSettings.xml' path='doc/member[@name="JPH_MotorSettings"]/*' />
public partial struct JPH_MotorSettings
{
    /// <include file='JPH_MotorSettings.xml' path='doc/member[@name="JPH_MotorSettings.springSettings"]/*' />
    public JPH_SpringSettings springSettings;

    /// <include file='JPH_MotorSettings.xml' path='doc/member[@name="JPH_MotorSettings.minForceLimit"]/*' />
    public float minForceLimit;

    /// <include file='JPH_MotorSettings.xml' path='doc/member[@name="JPH_MotorSettings.maxForceLimit"]/*' />
    public float maxForceLimit;

    /// <include file='JPH_MotorSettings.xml' path='doc/member[@name="JPH_MotorSettings.minTorqueLimit"]/*' />
    public float minTorqueLimit;

    /// <include file='JPH_MotorSettings.xml' path='doc/member[@name="JPH_MotorSettings.maxTorqueLimit"]/*' />
    public float maxTorqueLimit;
}
