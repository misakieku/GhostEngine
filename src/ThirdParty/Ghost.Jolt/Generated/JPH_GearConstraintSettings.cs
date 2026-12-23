namespace Ghost.Jolt;

/// <include file='JPH_GearConstraintSettings.xml' path='doc/member[@name="JPH_GearConstraintSettings"]/*' />
public partial struct JPH_GearConstraintSettings
{
    /// <include file='JPH_GearConstraintSettings.xml' path='doc/member[@name="JPH_GearConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_GearConstraintSettings.xml' path='doc/member[@name="JPH_GearConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_GearConstraintSettings.xml' path='doc/member[@name="JPH_GearConstraintSettings.hingeAxis1"]/*' />
    public JPH_Vec3 hingeAxis1;

    /// <include file='JPH_GearConstraintSettings.xml' path='doc/member[@name="JPH_GearConstraintSettings.hingeAxis2"]/*' />
    public JPH_Vec3 hingeAxis2;

    /// <include file='JPH_GearConstraintSettings.xml' path='doc/member[@name="JPH_GearConstraintSettings.ratio"]/*' />
    public float ratio;
}
