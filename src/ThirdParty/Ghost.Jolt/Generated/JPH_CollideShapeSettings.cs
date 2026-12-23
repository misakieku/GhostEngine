namespace Ghost.Jolt;

/// <include file='JPH_CollideShapeSettings.xml' path='doc/member[@name="JPH_CollideShapeSettings"]/*' />
public partial struct JPH_CollideShapeSettings
{
    /// <include file='JPH_CollideShapeSettings.xml' path='doc/member[@name="JPH_CollideShapeSettings.@base"]/*' />
    public JPH_CollideSettingsBase @base;

    /// <include file='JPH_CollideShapeSettings.xml' path='doc/member[@name="JPH_CollideShapeSettings.maxSeparationDistance"]/*' />
    public float maxSeparationDistance;

    /// <include file='JPH_CollideShapeSettings.xml' path='doc/member[@name="JPH_CollideShapeSettings.backFaceMode"]/*' />
    public JPH_BackFaceMode backFaceMode;
}
