using System.Runtime.CompilerServices;

namespace Ghost.Jolt;

/// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned"]/*' />
public partial struct JPH_SoftSkinned
{
    /// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned.vertex"]/*' />
    [NativeTypeName("uint32_t")]
    public uint vertex;

    /// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned.weights"]/*' />
    [NativeTypeName("JPH_SoftSkinWeight[4]")]
    public _weights_e__FixedBuffer weights;

    /// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned.maxDistance"]/*' />
    public float maxDistance;

    /// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned.backStopDistance"]/*' />
    public float backStopDistance;

    /// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned.backStopRadius"]/*' />
    public float backStopRadius;

    /// <include file='JPH_SoftSkinned.xml' path='doc/member[@name="JPH_SoftSkinned.normalInfo"]/*' />
    [NativeTypeName("uint32_t")]
    public uint normalInfo;

    /// <include file='_weights_e__FixedBuffer.xml' path='doc/member[@name="_weights_e__FixedBuffer"]/*' />
    [InlineArray(4)]
    public partial struct _weights_e__FixedBuffer
    {
        public JPH_SoftSkinWeight e0;
    }
}
