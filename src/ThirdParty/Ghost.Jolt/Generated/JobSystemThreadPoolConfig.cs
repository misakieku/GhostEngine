namespace Ghost.Jolt;

/// <include file='JobSystemThreadPoolConfig.xml' path='doc/member[@name="JobSystemThreadPoolConfig"]/*' />
public partial struct JobSystemThreadPoolConfig
{
    /// <include file='JobSystemThreadPoolConfig.xml' path='doc/member[@name="JobSystemThreadPoolConfig.maxJobs"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxJobs;

    /// <include file='JobSystemThreadPoolConfig.xml' path='doc/member[@name="JobSystemThreadPoolConfig.maxBarriers"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxBarriers;

    /// <include file='JobSystemThreadPoolConfig.xml' path='doc/member[@name="JobSystemThreadPoolConfig.numThreads"]/*' />
    [NativeTypeName("int32_t")]
    public int numThreads;
}
