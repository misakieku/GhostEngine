namespace Ghost.Jolt;

/// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume"]/*' />
public partial struct JPH_SoftVolume
{
    /// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume.vertex1"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex1;

    /// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume.vertex2"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex2;

    /// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume.vertex3"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex3;

    /// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume.vertex4"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex4;

    /// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume.sixRestVolume"]/*' />
    public float sixRestVolume;

    /// <include file='JPH_SoftVolume.xml' path='doc/member[@name="JPH_SoftVolume.compliance"]/*' />
    public float compliance;
}
