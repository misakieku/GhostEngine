namespace Ghost.Jolt;

/// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings"]/*' />
public unsafe partial struct JPH_VehicleTrackSettings
{
    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.drivenWheel"]/*' />
    [NativeTypeName("uint32_t")]
    public uint drivenWheel;

    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.wheels"]/*' />
    [NativeTypeName("const uint32_t *")]
    public uint* wheels;

    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.wheelsCount"]/*' />
    [NativeTypeName("uint32_t")]
    public uint wheelsCount;

    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.inertia"]/*' />
    public float inertia;

    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.angularDamping"]/*' />
    public float angularDamping;

    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.maxBrakeTorque"]/*' />
    public float maxBrakeTorque;

    /// <include file='JPH_VehicleTrackSettings.xml' path='doc/member[@name="JPH_VehicleTrackSettings.differentialRatio"]/*' />
    public float differentialRatio;
}
