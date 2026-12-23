namespace Ghost.Jolt;

/// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings"]/*' />
public partial struct JPH_ConstraintSettings
{
    /// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings.enabled"]/*' />
    [NativeTypeName("_Bool")]
    public bool enabled;

    /// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings.constraintPriority"]/*' />
    [NativeTypeName("uint32_t")]
    public uint constraintPriority;

    /// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings.numVelocityStepsOverride"]/*' />
    [NativeTypeName("uint32_t")]
    public uint numVelocityStepsOverride;

    /// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings.numPositionStepsOverride"]/*' />
    [NativeTypeName("uint32_t")]
    public uint numPositionStepsOverride;

    /// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings.drawConstraintSize"]/*' />
    public float drawConstraintSize;

    /// <include file='JPH_ConstraintSettings.xml' path='doc/member[@name="JPH_ConstraintSettings.userData"]/*' />
    [NativeTypeName("uint64_t")]
    public ulong userData;
}
