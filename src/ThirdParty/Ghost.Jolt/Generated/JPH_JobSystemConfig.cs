namespace Ghost.Jolt;

/// <include file='JPH_JobSystemConfig.xml' path='doc/member[@name="JPH_JobSystemConfig"]/*' />
public unsafe partial struct JPH_JobSystemConfig
{
    /// <include file='JPH_JobSystemConfig.xml' path='doc/member[@name="JPH_JobSystemConfig.context"]/*' />
    public void* context;

    /// <include file='JPH_JobSystemConfig.xml' path='doc/member[@name="JPH_JobSystemConfig.queueJob"]/*' />
    [NativeTypeName("JPH_QueueJobCallback *")]
    public delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, void>, void*, void> queueJob;

    /// <include file='JPH_JobSystemConfig.xml' path='doc/member[@name="JPH_JobSystemConfig.queueJobs"]/*' />
    [NativeTypeName("JPH_QueueJobsCallback *")]
    public delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, void>, void**, uint, void> queueJobs;

    /// <include file='JPH_JobSystemConfig.xml' path='doc/member[@name="JPH_JobSystemConfig.maxConcurrency"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxConcurrency;

    /// <include file='JPH_JobSystemConfig.xml' path='doc/member[@name="JPH_JobSystemConfig.maxBarriers"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxBarriers;
}
