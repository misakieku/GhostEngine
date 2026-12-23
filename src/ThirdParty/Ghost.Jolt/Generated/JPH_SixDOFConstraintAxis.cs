namespace Ghost.Jolt;

/// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis"]/*' />
public enum JPH_SixDOFConstraintAxis
{
    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis.JPH_SixDOFConstraintAxis_TranslationX"]/*' />
    JPH_SixDOFConstraintAxis_TranslationX,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis.JPH_SixDOFConstraintAxis_TranslationY"]/*' />
    JPH_SixDOFConstraintAxis_TranslationY,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis.JPH_SixDOFConstraintAxis_TranslationZ"]/*' />
    JPH_SixDOFConstraintAxis_TranslationZ,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis.JPH_SixDOFConstraintAxis_RotationX"]/*' />
    JPH_SixDOFConstraintAxis_RotationX,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis.JPH_SixDOFConstraintAxis_RotationY"]/*' />
    JPH_SixDOFConstraintAxis_RotationY,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis.JPH_SixDOFConstraintAxis_RotationZ"]/*' />
    JPH_SixDOFConstraintAxis_RotationZ,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis._JPH_SixDOFConstraintAxis_Num"]/*' />
    _JPH_SixDOFConstraintAxis_Num,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis._JPH_SixDOFConstraintAxis_NumTranslation"]/*' />
    _JPH_SixDOFConstraintAxis_NumTranslation = JPH_SixDOFConstraintAxis_TranslationZ + 1,

    /// <include file='JPH_SixDOFConstraintAxis.xml' path='doc/member[@name="JPH_SixDOFConstraintAxis._JPH_SixDOFConstraintAxis_Force32"]/*' />
    _JPH_SixDOFConstraintAxis_Force32 = 0x7FFFFFFF,
}
