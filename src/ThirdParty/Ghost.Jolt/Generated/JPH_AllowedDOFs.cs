namespace Ghost.Jolt;

/// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs"]/*' />
public enum JPH_AllowedDOFs
{
    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_All"]/*' />
    JPH_AllowedDOFs_All = 0b111111,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_TranslationX"]/*' />
    JPH_AllowedDOFs_TranslationX = 0b000001,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_TranslationY"]/*' />
    JPH_AllowedDOFs_TranslationY = 0b000010,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_TranslationZ"]/*' />
    JPH_AllowedDOFs_TranslationZ = 0b000100,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_RotationX"]/*' />
    JPH_AllowedDOFs_RotationX = 0b001000,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_RotationY"]/*' />
    JPH_AllowedDOFs_RotationY = 0b010000,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_RotationZ"]/*' />
    JPH_AllowedDOFs_RotationZ = 0b100000,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs.JPH_AllowedDOFs_Plane2D"]/*' />
    JPH_AllowedDOFs_Plane2D = JPH_AllowedDOFs_TranslationX | JPH_AllowedDOFs_TranslationY | JPH_AllowedDOFs_RotationZ,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs._JPH_AllowedDOFs_Count"]/*' />
    _JPH_AllowedDOFs_Count,

    /// <include file='JPH_AllowedDOFs.xml' path='doc/member[@name="JPH_AllowedDOFs._JPH_AllowedDOFs_Force32"]/*' />
    _JPH_AllowedDOFs_Force32 = 0x7FFFFFFF,
}
