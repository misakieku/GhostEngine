namespace Ghost.Jolt;

/// <include file='JPH_BodyLockRead.xml' path='doc/member[@name="JPH_BodyLockRead"]/*' />
public unsafe partial struct JPH_BodyLockRead
{
    /// <include file='JPH_BodyLockRead.xml' path='doc/member[@name="JPH_BodyLockRead.lockInterface"]/*' />
    [NativeTypeName("const JPH_BodyLockInterface *")]
    public JPH_BodyLockInterface* lockInterface;

    /// <include file='JPH_BodyLockRead.xml' path='doc/member[@name="JPH_BodyLockRead.mutex"]/*' />
    public JPH_SharedMutex* mutex;

    /// <include file='JPH_BodyLockRead.xml' path='doc/member[@name="JPH_BodyLockRead.body"]/*' />
    [NativeTypeName("const JPH_Body *")]
    public JPH_Body* body;
}
