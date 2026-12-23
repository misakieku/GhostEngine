namespace Ghost.Jolt;

/// <include file='JPH_SoftBodyContactSettings.xml' path='doc/member[@name="JPH_SoftBodyContactSettings"]/*' />
public partial struct JPH_SoftBodyContactSettings
{
    /// <include file='JPH_SoftBodyContactSettings.xml' path='doc/member[@name="JPH_SoftBodyContactSettings.invMassScale1"]/*' />
    public float invMassScale1;

    /// <include file='JPH_SoftBodyContactSettings.xml' path='doc/member[@name="JPH_SoftBodyContactSettings.invMassScale2"]/*' />
    public float invMassScale2;

    /// <include file='JPH_SoftBodyContactSettings.xml' path='doc/member[@name="JPH_SoftBodyContactSettings.invInertiaScale2"]/*' />
    public float invInertiaScale2;

    /// <include file='JPH_SoftBodyContactSettings.xml' path='doc/member[@name="JPH_SoftBodyContactSettings.isSensor"]/*' />
    [NativeTypeName("_Bool")]
    public bool isSensor;
}
