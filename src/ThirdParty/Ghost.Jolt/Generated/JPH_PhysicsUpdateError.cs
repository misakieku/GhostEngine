namespace Ghost.Jolt;

/// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError"]/*' />
public enum JPH_PhysicsUpdateError
{
    /// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError.JPH_PhysicsUpdateError_None"]/*' />
    JPH_PhysicsUpdateError_None = 0,

    /// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError.JPH_PhysicsUpdateError_ManifoldCacheFull"]/*' />
    JPH_PhysicsUpdateError_ManifoldCacheFull = 1 << 0,

    /// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError.JPH_PhysicsUpdateError_BodyPairCacheFull"]/*' />
    JPH_PhysicsUpdateError_BodyPairCacheFull = 1 << 1,

    /// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError.JPH_PhysicsUpdateError_ContactConstraintsFull"]/*' />
    JPH_PhysicsUpdateError_ContactConstraintsFull = 1 << 2,

    /// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError._JPH_PhysicsUpdateError_Count"]/*' />
    _JPH_PhysicsUpdateError_Count,

    /// <include file='JPH_PhysicsUpdateError.xml' path='doc/member[@name="JPH_PhysicsUpdateError._JPH_PhysicsUpdateError_Force32"]/*' />
    _JPH_PhysicsUpdateError_Force32 = 0x7fffffff,
}
