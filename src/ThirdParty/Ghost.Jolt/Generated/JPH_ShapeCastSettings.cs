namespace Ghost.Jolt;

/// <include file='JPH_ShapeCastSettings.xml' path='doc/member[@name="JPH_ShapeCastSettings"]/*' />
public partial struct JPH_ShapeCastSettings
{
    /// <include file='JPH_ShapeCastSettings.xml' path='doc/member[@name="JPH_ShapeCastSettings.@base"]/*' />
    public JPH_CollideSettingsBase @base;

    /// <include file='JPH_ShapeCastSettings.xml' path='doc/member[@name="JPH_ShapeCastSettings.backFaceModeTriangles"]/*' />
    public JPH_BackFaceMode backFaceModeTriangles;

    /// <include file='JPH_ShapeCastSettings.xml' path='doc/member[@name="JPH_ShapeCastSettings.backFaceModeConvex"]/*' />
    public JPH_BackFaceMode backFaceModeConvex;

    /// <include file='JPH_ShapeCastSettings.xml' path='doc/member[@name="JPH_ShapeCastSettings.useShrunkenShapeAndConvexRadius"]/*' />
    [NativeTypeName("_Bool")]
    public bool useShrunkenShapeAndConvexRadius;

    /// <include file='JPH_ShapeCastSettings.xml' path='doc/member[@name="JPH_ShapeCastSettings.returnDeepestPoint"]/*' />
    [NativeTypeName("_Bool")]
    public bool returnDeepestPoint;
}
