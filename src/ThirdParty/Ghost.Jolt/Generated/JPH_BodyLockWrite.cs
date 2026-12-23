namespace Ghost.Jolt;

/// <include file='JPH_BodyLockWrite.xml' path='doc/member[@name="JPH_BodyLockWrite"]/*' />
public unsafe partial struct JPH_BodyLockWrite
{
    /// <include file='JPH_BodyLockWrite.xml' path='doc/member[@name="JPH_BodyLockWrite.lockInterface"]/*' />
    [NativeTypeName("const JPH_BodyLockInterface *")]
    public JPH_BodyLockInterface* lockInterface;

    /// <include file='JPH_BodyLockWrite.xml' path='doc/member[@name="JPH_BodyLockWrite.mutex"]/*' />
    public JPH_SharedMutex* mutex;

    /// <include file='JPH_BodyLockWrite.xml' path='doc/member[@name="JPH_BodyLockWrite.body"]/*' />
    public JPH_Body* body;
}
