namespace Ghost.Jolt;

/// <include file='JPH_PhysicsStepListener_Procs.xml' path='doc/member[@name="JPH_PhysicsStepListener_Procs"]/*' />
public unsafe partial struct JPH_PhysicsStepListener_Procs
{
    /// <include file='JPH_PhysicsStepListener_Procs.xml' path='doc/member[@name="JPH_PhysicsStepListener_Procs.OnStep"]/*' />
    [NativeTypeName("void (*)(void *, const JPH_PhysicsStepListenerContext *) __attribute__((cdecl))")]
    public delegate* unmanaged[Cdecl]<void*, JPH_PhysicsStepListenerContext*, void> OnStep;
}
