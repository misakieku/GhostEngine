namespace Ghost.Jolt;

/// <include file='JPH_RayCastSettings.xml' path='doc/member[@name="JPH_RayCastSettings"]/*' />
public partial struct JPH_RayCastSettings
{
    /// <include file='JPH_RayCastSettings.xml' path='doc/member[@name="JPH_RayCastSettings.backFaceModeTriangles"]/*' />
    public JPH_BackFaceMode backFaceModeTriangles;

    /// <include file='JPH_RayCastSettings.xml' path='doc/member[@name="JPH_RayCastSettings.backFaceModeConvex"]/*' />
    public JPH_BackFaceMode backFaceModeConvex;

    /// <include file='JPH_RayCastSettings.xml' path='doc/member[@name="JPH_RayCastSettings.treatConvexAsSolid"]/*' />
    [NativeTypeName("_Bool")]
    public bool treatConvexAsSolid;
}
