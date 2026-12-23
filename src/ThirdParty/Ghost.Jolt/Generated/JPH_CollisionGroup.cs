namespace Ghost.Jolt;

/// <include file='JPH_CollisionGroup.xml' path='doc/member[@name="JPH_CollisionGroup"]/*' />
public unsafe partial struct JPH_CollisionGroup
{
    /// <include file='JPH_CollisionGroup.xml' path='doc/member[@name="JPH_CollisionGroup.groupFilter"]/*' />
    [NativeTypeName("const JPH_GroupFilter *")]
    public JPH_GroupFilter* groupFilter;

    /// <include file='JPH_CollisionGroup.xml' path='doc/member[@name="JPH_CollisionGroup.groupID"]/*' />
    [NativeTypeName("JPH_CollisionGroupID")]
    public uint groupID;

    /// <include file='JPH_CollisionGroup.xml' path='doc/member[@name="JPH_CollisionGroup.subGroupID"]/*' />
    [NativeTypeName("JPH_CollisionSubGroupID")]
    public uint subGroupID;
}
