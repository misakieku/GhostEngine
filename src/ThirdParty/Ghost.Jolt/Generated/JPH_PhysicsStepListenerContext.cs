namespace Ghost.Jolt;

/// <include file='JPH_PhysicsStepListenerContext.xml' path='doc/member[@name="JPH_PhysicsStepListenerContext"]/*' />
public unsafe partial struct JPH_PhysicsStepListenerContext
{
    /// <include file='JPH_PhysicsStepListenerContext.xml' path='doc/member[@name="JPH_PhysicsStepListenerContext.deltaTime"]/*' />
    public float deltaTime;

    /// <include file='JPH_PhysicsStepListenerContext.xml' path='doc/member[@name="JPH_PhysicsStepListenerContext.isFirstStep"]/*' />
    [NativeTypeName("JPH_Bool")]
    public uint isFirstStep;

    /// <include file='JPH_PhysicsStepListenerContext.xml' path='doc/member[@name="JPH_PhysicsStepListenerContext.isLastStep"]/*' />
    [NativeTypeName("JPH_Bool")]
    public uint isLastStep;

    /// <include file='JPH_PhysicsStepListenerContext.xml' path='doc/member[@name="JPH_PhysicsStepListenerContext.physicsSystem"]/*' />
    public JPH_PhysicsSystem* physicsSystem;
}
