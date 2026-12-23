namespace Ghost.Jolt;

/// <include file='JPH_RayCastResult.xml' path='doc/member[@name="JPH_RayCastResult"]/*' />
public partial struct JPH_RayCastResult
{
    /// <include file='JPH_RayCastResult.xml' path='doc/member[@name="JPH_RayCastResult.bodyID"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint bodyID;

    /// <include file='JPH_RayCastResult.xml' path='doc/member[@name="JPH_RayCastResult.fraction"]/*' />
    public float fraction;

    /// <include file='JPH_RayCastResult.xml' path='doc/member[@name="JPH_RayCastResult.subShapeID2"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID2;
}
