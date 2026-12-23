using System.Runtime.CompilerServices;

namespace Ghost.Jolt;

/// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings"]/*' />
public partial struct JPH_SixDOFConstraintSettings
{
    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.@base"]/*' />
    public JPH_ConstraintSettings @base;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.space"]/*' />
    public JPH_ConstraintSpace space;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.position1"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 position1;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.axisX1"]/*' />
    public JPH_Vec3 axisX1;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.axisY1"]/*' />
    public JPH_Vec3 axisY1;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.position2"]/*' />
    [NativeTypeName("JPH_RVec3")]
    public JPH_Vec3 position2;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.axisX2"]/*' />
    public JPH_Vec3 axisX2;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.axisY2"]/*' />
    public JPH_Vec3 axisY2;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.maxFriction"]/*' />
    [NativeTypeName("float[6]")]
    public _maxFriction_e__FixedBuffer maxFriction;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.swingType"]/*' />
    public JPH_SwingType swingType;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.limitMin"]/*' />
    [NativeTypeName("float[6]")]
    public _limitMin_e__FixedBuffer limitMin;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.limitMax"]/*' />
    [NativeTypeName("float[6]")]
    public _limitMax_e__FixedBuffer limitMax;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.limitsSpringSettings"]/*' />
    [NativeTypeName("JPH_SpringSettings[3]")]
    public _limitsSpringSettings_e__FixedBuffer limitsSpringSettings;

    /// <include file='JPH_SixDOFConstraintSettings.xml' path='doc/member[@name="JPH_SixDOFConstraintSettings.motorSettings"]/*' />
    [NativeTypeName("JPH_MotorSettings[6]")]
    public _motorSettings_e__FixedBuffer motorSettings;

    /// <include file='_maxFriction_e__FixedBuffer.xml' path='doc/member[@name="_maxFriction_e__FixedBuffer"]/*' />
    [InlineArray(6)]
    public partial struct _maxFriction_e__FixedBuffer
    {
        public float e0;
    }

    /// <include file='_limitMin_e__FixedBuffer.xml' path='doc/member[@name="_limitMin_e__FixedBuffer"]/*' />
    [InlineArray(6)]
    public partial struct _limitMin_e__FixedBuffer
    {
        public float e0;
    }

    /// <include file='_limitMax_e__FixedBuffer.xml' path='doc/member[@name="_limitMax_e__FixedBuffer"]/*' />
    [InlineArray(6)]
    public partial struct _limitMax_e__FixedBuffer
    {
        public float e0;
    }

    /// <include file='_limitsSpringSettings_e__FixedBuffer.xml' path='doc/member[@name="_limitsSpringSettings_e__FixedBuffer"]/*' />
    [InlineArray(3)]
    public partial struct _limitsSpringSettings_e__FixedBuffer
    {
        public JPH_SpringSettings e0;
    }

    /// <include file='_motorSettings_e__FixedBuffer.xml' path='doc/member[@name="_motorSettings_e__FixedBuffer"]/*' />
    [InlineArray(6)]
    public partial struct _motorSettings_e__FixedBuffer
    {
        public JPH_MotorSettings e0;
    }
}
