namespace Ghost.Jolt;

/// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend"]/*' />
public partial struct JPH_SoftDihedralBend
{
    /// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend.vertex1"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex1;

    /// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend.vertex2"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex2;

    /// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend.vertex3"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex3;

    /// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend.vertex4"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex4;

    /// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend.compliance"]/*' />
    public float compliance;

    /// <include file='JPH_SoftDihedralBend.xml' path='doc/member[@name="JPH_SoftDihedralBend.initialAngle"]/*' />
    public float initialAngle;
}
