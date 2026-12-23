namespace Ghost.Jolt;

/// <include file='JPH_SoftEdge.xml' path='doc/member[@name="JPH_SoftEdge"]/*' />
public partial struct JPH_SoftEdge
{
    /// <include file='JPH_SoftEdge.xml' path='doc/member[@name="JPH_SoftEdge.vertex1"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex1;

    /// <include file='JPH_SoftEdge.xml' path='doc/member[@name="JPH_SoftEdge.vertex2"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex2;

    /// <include file='JPH_SoftEdge.xml' path='doc/member[@name="JPH_SoftEdge.restLength"]/*' />
    public float restLength;

    /// <include file='JPH_SoftEdge.xml' path='doc/member[@name="JPH_SoftEdge.compliance"]/*' />
    public float compliance;
}
