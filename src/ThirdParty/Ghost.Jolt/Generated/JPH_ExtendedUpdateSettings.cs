namespace Ghost.Jolt;

/// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings"]/*' />
public partial struct JPH_ExtendedUpdateSettings
{
    /// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings.stickToFloorStepDown"]/*' />
    public JPH_Vec3 stickToFloorStepDown;

    /// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings.walkStairsStepUp"]/*' />
    public JPH_Vec3 walkStairsStepUp;

    /// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings.walkStairsMinStepForward"]/*' />
    public float walkStairsMinStepForward;

    /// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings.walkStairsStepForwardTest"]/*' />
    public float walkStairsStepForwardTest;

    /// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings.walkStairsCosAngleForwardContact"]/*' />
    public float walkStairsCosAngleForwardContact;

    /// <include file='JPH_ExtendedUpdateSettings.xml' path='doc/member[@name="JPH_ExtendedUpdateSettings.walkStairsStepDownExtra"]/*' />
    public JPH_Vec3 walkStairsStepDownExtra;
}
