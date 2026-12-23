namespace Ghost.Jolt;

/// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings"]/*' />
public partial struct JPH_DistanceConstraintSettings
{
    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.point1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point1;

    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.point2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 point2;

    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.minDistance"]/*' />
    public float minDistance;

    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.maxDistance"]/*' />
    public float maxDistance;

    /// <include file='JPH_DistanceConstraintSettings.xml' path='doc/member[@name="JPH_DistanceConstraintSettings.limitsSpringSettings"]/*' />
    public JPH_SpringSettings limitsSpringSettings;
}
