namespace Ghost.Jolt;

/// <include file='JPH_CollideSettingsBase.xml' path='doc/member[@name="JPH_CollideSettingsBase"]/*' />
public partial struct JPH_CollideSettingsBase
{
    /// <include file='JPH_CollideSettingsBase.xml' path='doc/member[@name="JPH_CollideSettingsBase.activeEdgeMode"]/*' />
    public JPH_ActiveEdgeMode activeEdgeMode;

    /// <include file='JPH_CollideSettingsBase.xml' path='doc/member[@name="JPH_CollideSettingsBase.collectFacesMode"]/*' />
    public JPH_CollectFacesMode collectFacesMode;

    /// <include file='JPH_CollideSettingsBase.xml' path='doc/member[@name="JPH_CollideSettingsBase.collisionTolerance"]/*' />
    public float collisionTolerance;

    /// <include file='JPH_CollideSettingsBase.xml' path='doc/member[@name="JPH_CollideSettingsBase.penetrationTolerance"]/*' />
    public float penetrationTolerance;

    /// <include file='JPH_CollideSettingsBase.xml' path='doc/member[@name="JPH_CollideSettingsBase.activeEdgeMovementDirection"]/*' />
    public JPH_Vec3 activeEdgeMovementDirection;
}
