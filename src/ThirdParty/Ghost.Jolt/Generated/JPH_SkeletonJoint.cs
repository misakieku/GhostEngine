namespace Ghost.Jolt;

/// <include file='JPH_SkeletonJoint.xml' path='doc/member[@name="JPH_SkeletonJoint"]/*' />
public unsafe partial struct JPH_SkeletonJoint
{
    /// <include file='JPH_SkeletonJoint.xml' path='doc/member[@name="JPH_SkeletonJoint.name"]/*' />
    [NativeTypeName("const char *")]
    public sbyte* name;

    /// <include file='JPH_SkeletonJoint.xml' path='doc/member[@name="JPH_SkeletonJoint.parentName"]/*' />
    [NativeTypeName("const char *")]
    public sbyte* parentName;

    /// <include file='JPH_SkeletonJoint.xml' path='doc/member[@name="JPH_SkeletonJoint.parentJointIndex"]/*' />
    public int parentJointIndex;
}
