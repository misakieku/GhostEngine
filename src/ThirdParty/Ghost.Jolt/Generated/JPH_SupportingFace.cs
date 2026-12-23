using System.Runtime.CompilerServices;

namespace Ghost.Jolt;

/// <include file='JPH_SupportingFace.xml' path='doc/member[@name="JPH_SupportingFace"]/*' />
public partial struct JPH_SupportingFace
{
    /// <include file='JPH_SupportingFace.xml' path='doc/member[@name="JPH_SupportingFace.count"]/*' />
    [NativeTypeName("uint32_t")]
    public uint count;

    /// <include file='JPH_SupportingFace.xml' path='doc/member[@name="JPH_SupportingFace.vertices"]/*' />
    [NativeTypeName("JPH_Vec3[32]")]
    public _vertices_e__FixedBuffer vertices;

    /// <include file='_vertices_e__FixedBuffer.xml' path='doc/member[@name="_vertices_e__FixedBuffer"]/*' />
    [InlineArray(32)]
    public partial struct _vertices_e__FixedBuffer
    {
        public JPH_Vec3 e0;
    }
}
