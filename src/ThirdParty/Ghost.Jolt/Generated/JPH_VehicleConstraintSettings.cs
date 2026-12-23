namespace Ghost.Jolt;

/// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings"]/*' />
public unsafe partial struct JPH_VehicleConstraintSettings
{
    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.up"]/*' />
    public JPH_Vec3 up;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.forward"]/*' />
    public JPH_Vec3 forward;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.maxPitchRollAngle"]/*' />
    public float maxPitchRollAngle;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.wheelsCount"]/*' />
    [NativeTypeName("uint32_t")]
    public uint wheelsCount;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.wheels"]/*' />
    public JPH_WheelSettings** wheels;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.antiRollBarsCount"]/*' />
    [NativeTypeName("uint32_t")]
    public uint antiRollBarsCount;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.antiRollBars"]/*' />
    [NativeTypeName("const JPH_VehicleAntiRollBar *")]
    public JPH_VehicleAntiRollBar* antiRollBars;

    /// <include file='JPH_VehicleConstraintSettings.xml' path='doc/member[@name="JPH_VehicleConstraintSettings.controller"]/*' />
    public JPH_VehicleControllerSettings* controller;
}
