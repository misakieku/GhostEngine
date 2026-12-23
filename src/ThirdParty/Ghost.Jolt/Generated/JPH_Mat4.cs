using System.Runtime.CompilerServices;

namespace Ghost.Jolt;

/// <include file='JPH_Mat4.xml' path='doc/member[@name="JPH_Mat4"]/*' />
public partial struct JPH_Mat4
{
    /// <include file='JPH_Mat4.xml' path='doc/member[@name="JPH_Mat4.column"]/*' />
    [NativeTypeName("JPH_Vec4[4]")]
    public _column_e__FixedBuffer column;

    /// <include file='_column_e__FixedBuffer.xml' path='doc/member[@name="_column_e__FixedBuffer"]/*' />
    [InlineArray(4)]
    public partial struct _column_e__FixedBuffer
    {
        public JPH_Vec4 e0;
    }
}
