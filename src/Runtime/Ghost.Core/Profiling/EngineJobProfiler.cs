using Misaki.HighPerformance.Jobs;
using System.Runtime.CompilerServices;

namespace Ghost.Core.Profiling;

/// <summary>
/// Bridges <see cref="JobScheduler"/> execution and worker thread state transitions into <see cref="EngineProfiler"/>.
/// </summary>
public sealed class EngineJobProfiler : IJobProfiler
{
    public static EngineJobProfiler Instance { get; } = new EngineJobProfiler();

    private EngineJobProfiler()
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void OnWorkerStateChanged(int threadIndex, WorkerThreadState state)
    {
#if GHOST_ENABLE_PROFILING && MHP_ENABLE_PROFILING
        EngineProfiler.RecordWorkerState(threadIndex, (byte)state);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void OnBeginJob(int threadIndex, JobHandle handle, JobHandle parentHandle, JobPriority priority, string? jobTypeName)
    {
#if GHOST_ENABLE_PROFILING && MHP_ENABLE_PROFILING
        EngineProfiler.BeginJobScope(threadIndex, jobTypeName ?? "Job");
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void OnEndJob(int threadIndex, JobHandle handle)
    {
#if GHOST_ENABLE_PROFILING && MHP_ENABLE_PROFILING
        EngineProfiler.EndProfilingScope();
#endif
    }
}
