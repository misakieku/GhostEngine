namespace Ghost.Jolt;

/// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult"]/*' />
public partial struct JPH_ShapeCastResult
{
    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.contactPointOn1"]/*' />
    public JPH_Vec3 contactPointOn1;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.contactPointOn2"]/*' />
    public JPH_Vec3 contactPointOn2;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.penetrationAxis"]/*' />
    public JPH_Vec3 penetrationAxis;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.penetrationDepth"]/*' />
    public float penetrationDepth;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.subShapeID1"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID1;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.subShapeID2"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID2;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.bodyID2"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint bodyID2;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.fraction"]/*' />
    public float fraction;

    /// <include file='JPH_ShapeCastResult.xml' path='doc/member[@name="JPH_ShapeCastResult.isBackFaceHit"]/*' />
    [NativeTypeName("_Bool")]
    public bool isBackFaceHit;
}
