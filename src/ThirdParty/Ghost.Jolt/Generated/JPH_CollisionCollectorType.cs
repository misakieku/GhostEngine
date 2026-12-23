namespace Ghost.Jolt;

/// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType"]/*' />
public enum JPH_CollisionCollectorType
{
    /// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType.JPH_CollisionCollectorType_AllHit"]/*' />
    JPH_CollisionCollectorType_AllHit = 0,

    /// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType.JPH_CollisionCollectorType_AllHitSorted"]/*' />
    JPH_CollisionCollectorType_AllHitSorted = 1,

    /// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType.JPH_CollisionCollectorType_ClosestHit"]/*' />
    JPH_CollisionCollectorType_ClosestHit = 2,

    /// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType.JPH_CollisionCollectorType_AnyHit"]/*' />
    JPH_CollisionCollectorType_AnyHit = 3,

    /// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType._JPH_CollisionCollectorType_Count"]/*' />
    _JPH_CollisionCollectorType_Count,

    /// <include file='JPH_CollisionCollectorType.xml' path='doc/member[@name="JPH_CollisionCollectorType._JPH_CollisionCollectorType_Force32"]/*' />
    _JPH_CollisionCollectorType_Force32 = 0x7FFFFFFF,
}
