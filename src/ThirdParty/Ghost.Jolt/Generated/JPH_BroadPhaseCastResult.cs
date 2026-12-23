namespace Ghost.Jolt;

/// <include file='JPH_BroadPhaseCastResult.xml' path='doc/member[@name="JPH_BroadPhaseCastResult"]/*' />
public partial struct JPH_BroadPhaseCastResult
{
    /// <include file='JPH_BroadPhaseCastResult.xml' path='doc/member[@name="JPH_BroadPhaseCastResult.bodyID"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint bodyID;

    /// <include file='JPH_BroadPhaseCastResult.xml' path='doc/member[@name="JPH_BroadPhaseCastResult.fraction"]/*' />
    public float fraction;
}
