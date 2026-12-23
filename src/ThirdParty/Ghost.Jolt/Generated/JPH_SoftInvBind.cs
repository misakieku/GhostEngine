namespace Ghost.Jolt;

/// <include file='JPH_SoftInvBind.xml' path='doc/member[@name="JPH_SoftInvBind"]/*' />
public partial struct JPH_SoftInvBind
{
    /// <include file='JPH_SoftInvBind.xml' path='doc/member[@name="JPH_SoftInvBind.jointIndex"]/*' />
    [NativeTypeName("uint32_t")]
    public uint jointIndex;

    /// <include file='JPH_SoftInvBind.xml' path='doc/member[@name="JPH_SoftInvBind.invBind"]/*' />
    public JPH_Mat4 invBind;
}
