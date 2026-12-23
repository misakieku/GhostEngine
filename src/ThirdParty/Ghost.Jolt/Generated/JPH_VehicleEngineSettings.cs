namespace Ghost.Jolt;

/// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings"]/*' />
public unsafe partial struct JPH_VehicleEngineSettings
{
    /// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings.maxTorque"]/*' />
    public float maxTorque;

    /// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings.minRPM"]/*' />
    public float minRPM;

    /// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings.maxRPM"]/*' />
    public float maxRPM;

    /// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings.normalizedTorque"]/*' />
    [NativeTypeName("const JPH_LinearCurve *")]
    public JPH_LinearCurve* normalizedTorque;

    /// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings.inertia"]/*' />
    public float inertia;

    /// <include file='JPH_VehicleEngineSettings.xml' path='doc/member[@name="JPH_VehicleEngineSettings.angularDamping"]/*' />
    public float angularDamping;
}
