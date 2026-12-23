namespace Ghost.Jolt;

/// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult"]/*' />
public enum JPH_ValidateResult
{
    /// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult.JPH_ValidateResult_AcceptAllContactsForThisBodyPair"]/*' />
    JPH_ValidateResult_AcceptAllContactsForThisBodyPair = 0,

    /// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult.JPH_ValidateResult_AcceptContact"]/*' />
    JPH_ValidateResult_AcceptContact = 1,

    /// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult.JPH_ValidateResult_RejectContact"]/*' />
    JPH_ValidateResult_RejectContact = 2,

    /// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult.JPH_ValidateResult_RejectAllContactsForThisBodyPair"]/*' />
    JPH_ValidateResult_RejectAllContactsForThisBodyPair = 3,

    /// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult._JPH_ValidateResult_Count"]/*' />
    _JPH_ValidateResult_Count,

    /// <include file='JPH_ValidateResult.xml' path='doc/member[@name="JPH_ValidateResult._JPH_ValidateResult_Force32"]/*' />
    _JPH_ValidateResult_Force32 = 0x7fffffff,
}
