using Ghost.Jolt;
using Misaki.HighPerformance.Jobs;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics.Backend;

/// <summary>
/// Bridges Jolt's <see cref="JPH_JobSystem"/> callback interface onto <see cref="JobScheduler"/> via unmanaged function pointers.
/// </summary>
internal sealed unsafe class JoltJobSystemBridge : IDisposable
{
    [ThreadStatic]
    private static int t_currentThreadIndex;

    internal static int CurrentThreadIndex => t_currentThreadIndex;

    private struct JoltJob : IJob
    {
        public delegate* unmanaged[Cdecl]<void*, void> fn;
        public void* arg;
        public JoltJobSystemBridge bridge;

        public void Execute(ref readonly JobExecutionContext ctx)
        {
            var prevThreadIndex = t_currentThreadIndex;
            t_currentThreadIndex = ctx.ThreadIndex;
            try
            {
                fn(arg);
            }
            finally
            {
                t_currentThreadIndex = prevThreadIndex;
                Interlocked.Decrement(ref bridge._inFlightJobs);
            }
        }
    }

    private readonly JobScheduler? _scheduler;
    private readonly bool _useScheduler;
    private GCHandle _selfHandle;
    private JPH_JobSystem* _jobSystem;
    private int _inFlightJobs;
    private bool _disposed;

    public JPH_JobSystem* NativeJobSystem => _jobSystem;
    public int ThreadLocalCount => _useScheduler ? _scheduler!.ThreadLocalCount : 1;

    public JoltJobSystemBridge(JobScheduler? scheduler, bool useJobScheduler, uint maxBarriers = 8)
    {
        _scheduler = scheduler;
        // Fall back to inline single-threaded execution when WorkerCount <= 1 to prevent nested barrier deadlock.
        _useScheduler = useJobScheduler && scheduler != null && scheduler.WorkerCount > 1;
        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);

        var config = new JPH_JobSystemConfig
        {
            context = (void*)GCHandle.ToIntPtr(_selfHandle),
            queueJob = _useScheduler ? &QueueJobParallel : &QueueJobInline,
            queueJobs = _useScheduler ? &QueueJobsParallel : &QueueJobsInline,
            maxConcurrency = _useScheduler ? (uint)scheduler!.WorkerCount : 1u,
            maxBarriers = maxBarriers,
        };

        _jobSystem = JPH_JobSystem.CallbackCreate(&config);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueueJobInline(void* context, delegate* unmanaged[Cdecl]<void*, void> job, void* arg)
    {
        job(arg);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueueJobsInline(void* context, delegate* unmanaged[Cdecl]<void*, void> job, void** args, uint count)
    {
        for (var i = 0u; i < count; i++)
        {
            job(args[i]);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueueJobParallel(void* context, delegate* unmanaged[Cdecl]<void*, void> job, void* arg)
    {
        var bridge = (JoltJobSystemBridge)GCHandle.FromIntPtr((nint)context).Target!;
        Interlocked.Increment(ref bridge._inFlightJobs);

        var work = new JoltJob
        {
            fn = job,
            arg = arg,
            bridge = bridge,
        };

        bridge._scheduler!.Schedule(in work, preferLocal: true, JobPriority.High);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueueJobsParallel(void* context, delegate* unmanaged[Cdecl]<void*, void> job, void** args, uint count)
    {
        var bridge = (JoltJobSystemBridge)GCHandle.FromIntPtr((nint)context).Target!;
        var scheduler = bridge._scheduler!;

        for (var i = 0u; i < count; i++)
        {
            Interlocked.Increment(ref bridge._inFlightJobs);
            var work = new JoltJob
            {
                fn = job,
                arg = args[i],
                bridge = bridge,
            };

            scheduler.Schedule(in work, preferLocal: true, JobPriority.High);
        }
    }

    /// <summary>
    /// Waits for all queued Jolt jobs (including trailing Release calls after Jolt's barrier unblocks) to finish.
    /// </summary>
    public void DrainInFlightJobs()
    {
        if (!_useScheduler)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        var spin = new SpinWait();
        while (Volatile.Read(ref _inFlightJobs) > 0 && sw.ElapsedMilliseconds < 5000)
        {
            spin.SpinOnce();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        DrainInFlightJobs();

        if (_jobSystem != null)
        {
            _jobSystem->Dispose();
            _jobSystem = null;
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }

        _disposed = true;
    }
}
