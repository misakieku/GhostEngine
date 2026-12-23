namespace Ghost.Jolt;

/// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult"]/*' />
public unsafe partial struct JPH_CollideShapeResult
{
    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.contactPointOn1"]/*' />
    public JPH_Vec3 contactPointOn1;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.contactPointOn2"]/*' />
    public JPH_Vec3 contactPointOn2;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.penetrationAxis"]/*' />
    public JPH_Vec3 penetrationAxis;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.penetrationDepth"]/*' />
    public float penetrationDepth;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.subShapeID1"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID1;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.subShapeID2"]/*' />
    [NativeTypeName("JPH_SubShapeID")]
    public uint subShapeID2;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.bodyID2"]/*' />
    [NativeTypeName("JPH_BodyID")]
    public uint bodyID2;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.shape1FaceCount"]/*' />
    [NativeTypeName("uint32_t")]
    public uint shape1FaceCount;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.shape1Faces"]/*' />
    public JPH_Vec3* shape1Faces;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.shape2FaceCount"]/*' />
    [NativeTypeName("uint32_t")]
    public uint shape2FaceCount;

    /// <include file='JPH_CollideShapeResult.xml' path='doc/member[@name="JPH_CollideShapeResult.shape2Faces"]/*' />
    public JPH_Vec3* shape2Faces;
}
