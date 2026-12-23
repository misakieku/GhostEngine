namespace Ghost.Jolt;

/// <include file='JPH_Triangle.xml' path='doc/member[@name="JPH_Triangle"]/*' />
public partial struct JPH_Triangle
{
    /// <include file='JPH_Triangle.xml' path='doc/member[@name="JPH_Triangle.v1"]/*' />
    public JPH_Vec3 v1;

    /// <include file='JPH_Triangle.xml' path='doc/member[@name="JPH_Triangle.v2"]/*' />
    public JPH_Vec3 v2;

    /// <include file='JPH_Triangle.xml' path='doc/member[@name="JPH_Triangle.v3"]/*' />
    public JPH_Vec3 v3;

    /// <include file='JPH_Triangle.xml' path='doc/member[@name="JPH_Triangle.materialIndex"]/*' />
    [NativeTypeName("uint32_t")]
    public uint materialIndex;
}
