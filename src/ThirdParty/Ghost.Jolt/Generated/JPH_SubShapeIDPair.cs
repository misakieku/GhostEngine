namespace Ghost.Jolt;

/// <include file='JPH_SubShapeIDPair.xml' path='doc/member[@name="JPH_SubShapeIDPair"]/*' />
public partial struct JPH_SubShapeIDPair
{
    /// <include file='JPH_SubShapeIDPair.xml' path='doc/member[@name="JPH_SubShapeIDPair.Body1ID"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint Body1ID;

    /// <include file='JPH_SubShapeIDPair.xml' path='doc/member[@name="JPH_SubShapeIDPair.subShapeID1"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID1;

    /// <include file='JPH_SubShapeIDPair.xml' path='doc/member[@name="JPH_SubShapeIDPair.Body2ID"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint Body2ID;

    /// <include file='JPH_SubShapeIDPair.xml' path='doc/member[@name="JPH_SubShapeIDPair.subShapeID2"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID2;
}
