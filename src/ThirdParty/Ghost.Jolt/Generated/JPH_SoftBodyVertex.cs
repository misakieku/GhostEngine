namespace Ghost.Jolt;

/// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex"]/*' />
public partial struct JPH_SoftBodyVertex
{
    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.previousPosition"]/*' />
    public JPH_Vec3 previousPosition;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.position"]/*' />
    public JPH_Vec3 position;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.velocity"]/*' />
    public JPH_Vec3 velocity;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.collisionPlane"]/*' />
    public JPH_Plane collisionPlane;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.collidingShapeIndex"]/*' />
    [NativeTypeName("int32_t")]
    public int collidingShapeIndex;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.hasContact"]/*' />
    [NativeTypeName("_Bool")]
    public bool hasContact;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.largestPenetration"]/*' />
    public float largestPenetration;

    /// <include file='JPH_SoftBodyVertex.xml' path='doc/member[@name="JPH_SoftBodyVertex.invMass"]/*' />
    public float invMass;
}
