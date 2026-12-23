namespace Ghost.Jolt;

/// <include file='JPH_ConstraintSpace.xml' path='doc/member[@name="JPH_ConstraintSpace"]/*' />
public enum JPH_ConstraintSpace
{
    /// <include file='JPH_ConstraintSpace.xml' path='doc/member[@name="JPH_ConstraintSpace.JPH_ConstraintSpace_LocalToBodyCOM"]/*' />
    JPH_ConstraintSpace_LocalToBodyCOM = 0,

    /// <include file='JPH_ConstraintSpace.xml' path='doc/member[@name="JPH_ConstraintSpace.JPH_ConstraintSpace_WorldSpace"]/*' />
    JPH_ConstraintSpace_WorldSpace = 1,

    /// <include file='JPH_ConstraintSpace.xml' path='doc/member[@name="JPH_ConstraintSpace._JPH_ConstraintSpace_Count"]/*' />
    _JPH_ConstraintSpace_Count,

    /// <include file='JPH_ConstraintSpace.xml' path='doc/member[@name="JPH_ConstraintSpace._JPH_ConstraintSpace_Force32"]/*' />
    _JPH_ConstraintSpace_Force32 = 0x7fffffff,
}
