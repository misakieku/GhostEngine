namespace Ghost.Core.Profiling;

[Flags]
public enum ProfilerScopeFlags : ushort
{
    None = 0,
    JobExecution = 1 << 0,
    GpuExecution = 1 << 1,
}
