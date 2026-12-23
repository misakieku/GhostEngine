namespace Ghost.Jolt;

/// <include file='JPH_CollidePointResult.xml' path='doc/member[@name="JPH_CollidePointResult"]/*' />
public partial struct JPH_CollidePointResult
{
    /// <include file='JPH_CollidePointResult.xml' path='doc/member[@name="JPH_CollidePointResult.bodyID"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint bodyID;

    /// <include file='JPH_CollidePointResult.xml' path='doc/member[@name="JPH_CollidePointResult.subShapeID2"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID2;
}
