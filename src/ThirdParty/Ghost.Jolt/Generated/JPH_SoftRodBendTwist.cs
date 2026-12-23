namespace Ghost.Jolt;

/// <include file='JPH_SoftRodBendTwist.xml' path='doc/member[@name="JPH_SoftRodBendTwist"]/*' />
public partial struct JPH_SoftRodBendTwist
{
    /// <include file='JPH_SoftRodBendTwist.xml' path='doc/member[@name="JPH_SoftRodBendTwist.rod1"]/*' />
    [NativeTypeName("uint32_t")]
    public uint rod1;

    /// <include file='JPH_SoftRodBendTwist.xml' path='doc/member[@name="JPH_SoftRodBendTwist.rod2"]/*' />
    [NativeTypeName("uint32_t")]
    public uint rod2;

    /// <include file='JPH_SoftRodBendTwist.xml' path='doc/member[@name="JPH_SoftRodBendTwist.compliance"]/*' />
    public float compliance;

    /// <include file='JPH_SoftRodBendTwist.xml' path='doc/member[@name="JPH_SoftRodBendTwist.omega0"]/*' />
    public JPH_Quat omega0;
}
