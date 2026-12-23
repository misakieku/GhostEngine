namespace Ghost.Jolt;

/// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear"]/*' />
public partial struct JPH_SoftRodStretchShear
{
    /// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear.vertex1"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex1;

    /// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear.vertex2"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex2;

    /// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear.length"]/*' />
    public float length;

    /// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear.invMass"]/*' />
    public float invMass;

    /// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear.compliance"]/*' />
    public float compliance;

    /// <include file='JPH_SoftRodStretchShear.xml' path='doc/member[@name="JPH_SoftRodStretchShear.bishop"]/*' />
    public JPH_Quat bishop;
}
