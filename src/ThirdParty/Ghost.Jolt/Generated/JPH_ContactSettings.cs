namespace Ghost.Jolt;

/// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings"]/*' />
public partial struct JPH_ContactSettings
{
    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.combinedFriction"]/*' />
    public float combinedFriction;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.combinedRestitution"]/*' />
    public float combinedRestitution;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.invMassScale1"]/*' />
    public float invMassScale1;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.invInertiaScale1"]/*' />
    public float invInertiaScale1;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.invMassScale2"]/*' />
    public float invMassScale2;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.invInertiaScale2"]/*' />
    public float invInertiaScale2;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.isSensor"]/*' />
    [NativeTypeName("JPH_Bool")]
    public uint isSensor;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.relativeLinearSurfaceVelocity"]/*' />
    public JPH_Vec3 relativeLinearSurfaceVelocity;

    /// <include file='JPH_ContactSettings.xml' path='doc/member[@name="JPH_ContactSettings.relativeAngularSurfaceVelocity"]/*' />
    public JPH_Vec3 relativeAngularSurfaceVelocity;
}
