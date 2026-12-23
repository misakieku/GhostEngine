namespace Ghost.Jolt;

/// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult"]/*' />
public unsafe partial struct JPH_CollisionEstimationResult
{
    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.linearVelocity1"]/*' />
    public JPH_Vec3 linearVelocity1;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.angularVelocity1"]/*' />
    public JPH_Vec3 angularVelocity1;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.linearVelocity2"]/*' />
    public JPH_Vec3 linearVelocity2;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.angularVelocity2"]/*' />
    public JPH_Vec3 angularVelocity2;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.frictionPoint"]/*' />
    public JPH_Vec3 frictionPoint;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.frictionImpulse"]/*' />
    public JPH_Vec3 frictionImpulse;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.angularFrictionImpulse"]/*' />
    public float angularFrictionImpulse;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.contactImpulseCount"]/*' />
    [NativeTypeName("uint32_t")]
    public uint contactImpulseCount;

    /// <include file='JPH_CollisionEstimationResult.xml' path='doc/member[@name="JPH_CollisionEstimationResult.contactImpulses"]/*' />
    public float* contactImpulses;
}
