using Ghost.Core.Profiling;
using System.Diagnostics;
#if GHOST_ENABLE_PROFILING
using Misaki.HighPerformance.LowLevel.Buffer;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
#endif

namespace Ghost.Core;

public static class EngineProfiler
{
#if GHOST_ENABLE_PROFILING
    private const int MAX_QUEUED_FRAMES = 256;

    private struct OpenScope
    {
        public int scopeId;
        public int parentScopeId;
        public uint nameId;
        public ushort depth;
        public ushort flags;
        public long startTick;
        public long startAllocBytes;
        public nuint startNativeAllocBytes;
        public nuint startPersistentNativeAllocBytes;
        public ulong frameIndex;
    }

    private sealed class ThreadRecorder
    {
        public readonly int managedThreadId;
        public readonly Lock sync = new();

        private readonly List<OpenScope> _openStack = new(32);
        private List<RecordedScope> _completedScopes = new(256);
        private List<WorkerStateEvent> _stateEvents = new(128);
        private int _nextScopeId = 1;

        public int jobThreadIndex = -1;
        public uint threadNameId;
        public string? cachedThreadName;

        public ThreadRecorder(int managedThreadId)
        {
            this.managedThreadId = managedThreadId;
        }

        public void EnsureThreadMetadata()
        {
            var currentName = Thread.CurrentThread.Name;
            if (string.IsNullOrEmpty(currentName))
            {
                currentName = jobThreadIndex == 0
                    ? "Main Thread"
                    : jobThreadIndex > 0
                        ? $"Worker {jobThreadIndex}"
                        : $"Thread {managedThreadId}";
            }

            if (!string.Equals(cachedThreadName, currentName, StringComparison.Ordinal))
            {
                cachedThreadName = currentName;
                threadNameId = InternString(currentName);
            }
        }

        public void BeginScope(long startTick, string name, ProfilerScopeFlags flags)
        {
            EnsureThreadMetadata();

            var scopeId = _nextScopeId++;
            var parentScopeId = _openStack.Count > 0 ? _openStack[^1].scopeId : -1;
            var depth = (ushort)_openStack.Count;
            var nameId = InternString(name);
            var allocBytes = GC.GetAllocatedBytesForCurrentThread();
            var nativeAllocBytes = AllocationManager.ThreadLocalTotalAllocatedMemory;
            var persistentNativeAllocBytes = AllocationManager.ThreadLocalTotalAllocatedPersistentMemory;

            _openStack.Add(new OpenScope
            {
                scopeId = scopeId,
                parentScopeId = parentScopeId,
                nameId = nameId,
                depth = depth,
                flags = (ushort)flags,
                startTick = startTick,
                startAllocBytes = allocBytes,
                startNativeAllocBytes = nativeAllocBytes,
                startPersistentNativeAllocBytes = persistentNativeAllocBytes,
                frameIndex = GetActiveLogicalFrameIndex(),
            });
        }

        public void EndScope(long endTick)
        {
            if (_openStack.Count == 0)
            {
                return;
            }

            var topIdx = _openStack.Count - 1;
            var open = _openStack[topIdx];
            _openStack.RemoveAt(topIdx);

            var endAlloc = GC.GetAllocatedBytesForCurrentThread();
            var allocDelta = endAlloc > open.startAllocBytes ? endAlloc - open.startAllocBytes : 0L;
            var endNativeAlloc = AllocationManager.ThreadLocalTotalAllocatedMemory;
            var nativeAllocDelta = endNativeAlloc > open.startNativeAllocBytes ? (long)(endNativeAlloc - open.startNativeAllocBytes) : 0L;
            var endPersistentNativeAlloc = AllocationManager.ThreadLocalTotalAllocatedPersistentMemory;
            var persistentNativeAllocDelta = endPersistentNativeAlloc > open.startPersistentNativeAllocBytes ? (long)(endPersistentNativeAlloc - open.startPersistentNativeAllocBytes) : 0L;

            var recorded = new RecordedScope
            {
                scopeId = open.scopeId,
                parentScopeId = open.parentScopeId,
                nameId = open.nameId,
                depth = open.depth,
                flags = open.flags,
                startTick = open.startTick,
                endTick = endTick >= open.startTick ? endTick : open.startTick,
                allocBytes = allocDelta,
                nativeAllocBytes = nativeAllocDelta,
                persistentNativeAllocBytes = persistentNativeAllocDelta,
                frameIndex = open.frameIndex,
            };

            lock (sync)
            {
                _completedScopes.Add(recorded);
            }
        }

        public void RecordState(int jobIdx, long tick, byte state)
        {
            if (jobThreadIndex < 0)
            {
                jobThreadIndex = jobIdx;
            }

            EnsureThreadMetadata();

            lock (sync)
            {
                _stateEvents.Add(new WorkerStateEvent
                {
                    tick = tick,
                    state = state,
                });
            }
        }

        public void RecordExternalScopes(ReadOnlySpan<GpuScopeSample> scopes, ProfilerScopeFlags flags, ulong logicalFrameIndex)
        {
            Span<int> parentByDepth = stackalloc int[16];
            parentByDepth.Fill(-1);

            lock (sync)
            {
                for (var i = 0; i < scopes.Length; i++)
                {
                    ref readonly var src = ref scopes[i];
                    var scopeId = _nextScopeId++;
                    var depth = src.Depth;
                    var parentId = depth > 0 && depth - 1 < parentByDepth.Length
                        ? parentByDepth[depth - 1]
                        : -1;

                    if (depth < parentByDepth.Length)
                    {
                        parentByDepth[depth] = scopeId;
                    }

                    var startTick = src.StartTick;
                    var endTick = src.EndTick >= startTick ? src.EndTick : startTick;

                    _completedScopes.Add(new RecordedScope
                    {
                        scopeId = scopeId,
                        parentScopeId = parentId,
                        nameId = InternString(src.Name),
                        depth = depth,
                        flags = (ushort)flags,
                        startTick = startTick,
                        endTick = endTick,
                        allocBytes = 0L,
                        nativeAllocBytes = 0L,
                        persistentNativeAllocBytes = 0L,
                        frameIndex = logicalFrameIndex,
                    });
                }
            }
        }

        public bool TryDrain(List<RecordedScope> nextScopes, List<WorkerStateEvent> nextEvents, out List<RecordedScope> drainedScopes, out List<WorkerStateEvent> drainedEvents, out int outJobIdx, out uint outThreadNameId)
        {
            lock (sync)
            {
                outJobIdx = jobThreadIndex;
                outThreadNameId = threadNameId;

                if (_completedScopes.Count == 0 && _stateEvents.Count == 0)
                {
                    drainedScopes = nextScopes;
                    drainedEvents = nextEvents;
                    return false;
                }

                drainedScopes = _completedScopes;
                drainedEvents = _stateEvents;
                _completedScopes = nextScopes;
                _stateEvents = nextEvents;
                return true;
            }
        }
    }

    private struct ThreadFrameSlice
    {
        public int managedThreadId;
        public int jobThreadIndex;
        public uint threadNameId;
        public List<RecordedScope> scopes;
        public List<WorkerStateEvent> stateEvents;
    }

    private sealed class QueuedFrame
    {
        public bool isSlicesOnly;
        public ulong frameIndex;
        public long frameStartTick;
        public long frameEndTick;
        public readonly List<ThreadFrameSlice> slices = new(16);
    }

    private static readonly ConcurrentDictionary<string, uint> s_stringIds = new(StringComparer.Ordinal);
    private static readonly List<(uint Id, string Text)> s_stringEntries = new(256);
    private static readonly Lock s_stringLock = new();

    private static readonly List<ThreadRecorder> s_recorders = new(32);
    private static readonly ConcurrentDictionary<int, ThreadRecorder> s_syntheticRecorders = new();
    private static readonly Lock s_recorderListLock = new();
    private static readonly ThreadLocal<ThreadRecorder> s_threadRecorder = new(RegisterThreadRecorder);

    private static readonly ConcurrentBag<List<RecordedScope>> s_scopeListPool = new();
    private static readonly ConcurrentBag<List<WorkerStateEvent>> s_eventListPool = new();
    private static readonly ConcurrentBag<QueuedFrame> s_framePool = new();
    private static readonly ConcurrentQueue<QueuedFrame> s_frameQueue = new();
    private static readonly ConcurrentQueue<RenderGraphSnapshot> s_renderGraphQueue = new();
    private static readonly AutoResetEvent s_writerSignal = new(false);

    private static readonly Lock s_rgLock = new();
    private static readonly Dictionary<int, string> s_registeredRenderGraphs = new();
    private static readonly HashSet<int> s_pendingRenderGraphIds = new();
    private static int s_hasPendingRenderGraphCaptures;
    private static int s_pipeRegistryDirty;

    private static readonly Lock s_transportLock = new();
    private static Thread? s_writerThread;
    private static CancellationTokenSource? s_writerCts;
    private static string? s_pipeName;
    private static string? s_filePath;
    private static volatile bool s_enabled;

    private static ulong s_currentFrameIndex;
    private static long s_currentFrameStartTick;
    private static bool s_frameActive;

    [ThreadStatic]
    private static bool t_hasLogicalFrameOverride;
    [ThreadStatic]
    private static ulong t_logicalFrameOverride;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetActiveLogicalFrameIndex()
    {
        if (t_hasLogicalFrameOverride)
        {
            return t_logicalFrameOverride;
        }

        return s_frameActive ? s_currentFrameIndex : ProfilerBinaryFormat.UNASSIGNED_FRAME;
    }
#endif

    public static ulong ActiveLogicalFrameIndex
    {
        get
        {
#if GHOST_ENABLE_PROFILING
            return GetActiveLogicalFrameIndex();
#else
            return ProfilerBinaryFormat.UNASSIGNED_FRAME;
#endif
        }
    }

    internal static Stopwatch? Stopwatch
    {
        get; set;
    }

    public static bool Enabled
    {
        get
        {
#if GHOST_ENABLE_PROFILING
            return s_enabled;
#else
            return false;
#endif
        }
        set
        {
#if GHOST_ENABLE_PROFILING
            s_enabled = value;
#endif
        }
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void BeginFrame(ulong frameIndex)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled)
        {
            return;
        }

        s_currentFrameIndex = frameIndex;
        s_currentFrameStartTick = Stopwatch.GetTimestamp();
        s_frameActive = true;
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void EndFrame()
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled || !s_frameActive)
        {
            return;
        }

        var frameEndTick = Stopwatch.GetTimestamp();
        s_frameActive = false;

        var hasSink = s_pipeName != null || s_filePath != null;

        var frame = s_framePool.TryTake(out var pooledFrame) ? pooledFrame : new QueuedFrame();
        frame.isSlicesOnly = false;
        frame.frameIndex = s_currentFrameIndex;
        frame.frameStartTick = s_currentFrameStartTick;
        frame.frameEndTick = frameEndTick >= s_currentFrameStartTick ? frameEndTick : s_currentFrameStartTick;
        DrainRecordersIntoFrame(frame, hasSink);

        if (!hasSink)
        {
            ReturnFrame(frame);
            return;
        }

        EnqueueFrame(frame);
#endif
    }

#if GHOST_ENABLE_PROFILING
    private static void DrainRecordersIntoFrame(QueuedFrame frame, bool hasSink)
    {
        frame.slices.Clear();

        lock (s_recorderListLock)
        {
            for (var i = 0; i < s_recorders.Count; i++)
            {
                var recorder = s_recorders[i];
                var nextScopes = RentScopeList();
                var nextEvents = RentEventList();

                if (recorder.TryDrain(nextScopes, nextEvents, out var drainedScopes, out var drainedEvents, out var jobIdx, out var threadNameId))
                {
                    if (!hasSink)
                    {
                        ReturnScopeList(drainedScopes);
                        ReturnEventList(drainedEvents);
                        continue;
                    }

                    if (threadNameId == 0)
                    {
                        threadNameId = InternString($"Thread {recorder.managedThreadId}");
                    }

                    frame.slices.Add(new ThreadFrameSlice
                    {
                        managedThreadId = recorder.managedThreadId,
                        jobThreadIndex = jobIdx,
                        threadNameId = threadNameId,
                        scopes = drainedScopes,
                        stateEvents = drainedEvents,
                    });
                }
                else
                {
                    ReturnScopeList(nextScopes);
                    ReturnEventList(nextEvents);
                }
            }
        }
    }

    private static void EnqueueFrame(QueuedFrame frame)
    {
        while (s_frameQueue.Count >= MAX_QUEUED_FRAMES && s_frameQueue.TryDequeue(out var dropped))
        {
            ReturnFrame(dropped);
        }

        s_frameQueue.Enqueue(frame);
        s_writerSignal.Set();
    }
#endif

    public static ProfilingScopeHandle Scope(string name)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled)
        {
            return default;
        }

        BeginProfilingScope(name);
        return new ProfilingScopeHandle(true);
#else
        return default;
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void BeginProfilingScope(string name)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled)
        {
            return;
        }

        s_threadRecorder.Value?.BeginScope(Stopwatch.GetTimestamp(), name, ProfilerScopeFlags.None);
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    internal static void BeginJobScope(int threadIndex, string name)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled)
        {
            return;
        }

        var recorder = s_threadRecorder.Value;
        if (recorder == null)
        {
            return;
        }

        if (recorder.jobThreadIndex < 0)
        {
            recorder.jobThreadIndex = threadIndex;
        }

        recorder.BeginScope(Stopwatch.GetTimestamp(), name, ProfilerScopeFlags.JobExecution);
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    internal static void RecordWorkerState(int threadIndex, byte state)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled)
        {
            return;
        }

        s_threadRecorder.Value?.RecordState(threadIndex, Stopwatch.GetTimestamp(), state);
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void EndProfilingScope()
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled)
        {
            return;
        }

        s_threadRecorder.Value?.EndScope(Stopwatch.GetTimestamp());
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void SetThreadLogicalFrame(ulong frameIndex)
    {
#if GHOST_ENABLE_PROFILING
        t_hasLogicalFrameOverride = true;
        t_logicalFrameOverride = frameIndex;
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void ClearThreadLogicalFrame()
    {
#if GHOST_ENABLE_PROFILING
        t_hasLogicalFrameOverride = false;
        t_logicalFrameOverride = 0;
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void RecordGpuScopes(int trackId, string trackName, ulong logicalFrameIndex, ReadOnlySpan<GpuScopeSample> scopes)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled || scopes.IsEmpty)
        {
            return;
        }

        var recorder = s_syntheticRecorders.GetOrAdd(trackId, static (id, name) =>
        {
            var created = new ThreadRecorder(id)
            {
                jobThreadIndex = id,
                cachedThreadName = name,
                threadNameId = InternString(name),
            };
            lock (s_recorderListLock)
            {
                s_recorders.Add(created);
            }

            return created;
        }, trackName);

        recorder.RecordExternalScopes(scopes, ProfilerScopeFlags.GpuExecution, logicalFrameIndex);
#endif
    }

    public static void RegisterRenderGraph(int graphId, string name)
    {
#if GHOST_ENABLE_PROFILING
        lock (s_rgLock)
        {
            s_registeredRenderGraphs[graphId] = name;
        }

        Volatile.Write(ref s_pipeRegistryDirty, 1);
        s_writerSignal.Set();
#endif
    }

    public static void UnregisterRenderGraph(int graphId)
    {
#if GHOST_ENABLE_PROFILING
        lock (s_rgLock)
        {
            s_registeredRenderGraphs.Remove(graphId);
            s_pendingRenderGraphIds.Remove(graphId);
            if (s_pendingRenderGraphIds.Count == 0)
            {
                Volatile.Write(ref s_hasPendingRenderGraphCaptures, 0);
            }
        }

        Volatile.Write(ref s_pipeRegistryDirty, 1);
        s_writerSignal.Set();
#endif
    }

    public static void RequestRenderGraphCapture(int targetGraphId = -1)
    {
#if GHOST_ENABLE_PROFILING
        lock (s_rgLock)
        {
            if (targetGraphId < 0)
            {
                foreach (var id in s_registeredRenderGraphs.Keys)
                {
                    s_pendingRenderGraphIds.Add(id);
                }
            }
            else
            {
                s_pendingRenderGraphIds.Add(targetGraphId);
            }

            if (s_pendingRenderGraphIds.Count > 0)
            {
                Volatile.Write(ref s_hasPendingRenderGraphCaptures, 1);
            }
        }
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryConsumeRenderGraphCapture(int graphId)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled || Volatile.Read(ref s_hasPendingRenderGraphCaptures) == 0)
        {
            return false;
        }

        lock (s_rgLock)
        {
            var matched = s_pendingRenderGraphIds.Remove(graphId);
            if (s_pendingRenderGraphIds.Count == 0)
            {
                Volatile.Write(ref s_hasPendingRenderGraphCaptures, 0);
            }

            return matched;
        }
#else
        return false;
#endif
    }

    [Conditional("GHOST_ENABLE_PROFILING")]
    public static void SubmitRenderGraphSnapshot(RenderGraphSnapshot snapshot)
    {
#if GHOST_ENABLE_PROFILING
        if (!s_enabled || (s_pipeName == null && s_filePath == null))
        {
            return;
        }

        s_renderGraphQueue.Enqueue(snapshot);
        s_writerSignal.Set();
#endif
    }

    public static Result StartPipeStreaming(string pipeName = ProfilerBinaryFormat.DEFAULT_PIPE_NAME)
    {
#if GHOST_ENABLE_PROFILING
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return Result.Failure("Profiler pipe name cannot be empty.");
        }

        lock (s_transportLock)
        {
            s_pipeName = pipeName;
            s_enabled = true;
            EnsureWriterStartedLocked();
        }

        return Result.Success();
#else
        return Result.Failure("Profiling is disabled because GHOST_ENABLE_PROFILING is not defined.");
#endif
    }

    public static Result StartFileCapture(string filePath)
    {
#if GHOST_ENABLE_PROFILING
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result.Failure("Profiler trace file path cannot be empty.");
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        lock (s_transportLock)
        {
            s_filePath = Path.GetFullPath(filePath);
            s_enabled = true;
            EnsureWriterStartedLocked();
        }

        return Result.Success();
#else
        return Result.Failure("Profiling is disabled because GHOST_ENABLE_PROFILING is not defined.");
#endif
    }

    public static void StopCapture()
    {
#if GHOST_ENABLE_PROFILING
        Thread? writerToJoin;
        CancellationTokenSource? ctsToCancel;

        lock (s_transportLock)
        {
            var hasSink = s_pipeName != null || s_filePath != null;
            if (s_enabled && hasSink)
            {
                var trailing = s_framePool.TryTake(out var pooled) ? pooled : new QueuedFrame();
                trailing.isSlicesOnly = true;
                trailing.frameIndex = s_currentFrameIndex;
                trailing.frameStartTick = 0;
                trailing.frameEndTick = 0;
                DrainRecordersIntoFrame(trailing, hasSink: true);
                if (trailing.slices.Count > 0)
                {
                    EnqueueFrame(trailing);
                }
                else
                {
                    ReturnFrame(trailing);
                }
            }

            s_enabled = false;
            s_pipeName = null;
            s_filePath = null;
            writerToJoin = s_writerThread;
            ctsToCancel = s_writerCts;
            s_writerThread = null;
            s_writerCts = null;
        }

        if (ctsToCancel != null)
        {
            ctsToCancel.Cancel();
            s_writerSignal.Set();
        }

        writerToJoin?.Join(2000);
        ctsToCancel?.Dispose();

        while (s_frameQueue.TryDequeue(out var leftover))
        {
            ReturnFrame(leftover);
        }

        while (s_renderGraphQueue.TryDequeue(out _))
        {
        }

        lock (s_rgLock)
        {
            s_pendingRenderGraphIds.Clear();
            Volatile.Write(ref s_hasPendingRenderGraphCaptures, 0);
        }
#endif
    }

    public static void TryConfigureFromEnvironmentAndArgs(string[]? args)
    {
#if GHOST_ENABLE_PROFILING
        var enableProfile = false;
        string? pipeName = Environment.GetEnvironmentVariable("GHOST_PROFILE_PIPE");
        string? filePath = Environment.GetEnvironmentVariable("GHOST_PROFILE_FILE");

        if (!string.IsNullOrWhiteSpace(pipeName) || !string.IsNullOrWhiteSpace(filePath))
        {
            enableProfile = true;
        }

        if (args != null)
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.Equals(arg, "--profile", StringComparison.OrdinalIgnoreCase))
                {
                    enableProfile = true;
                }
                else if (arg.StartsWith("--profile-pipe=", StringComparison.OrdinalIgnoreCase))
                {
                    enableProfile = true;
                    pipeName = arg.Substring("--profile-pipe=".Length);
                }
                else if (arg.StartsWith("--profile-file=", StringComparison.OrdinalIgnoreCase))
                {
                    enableProfile = true;
                    filePath = arg.Substring("--profile-file=".Length);
                }
            }
        }

        if (!enableProfile)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            StartFileCapture(filePath);
        }

        if (!string.IsNullOrWhiteSpace(pipeName))
        {
            StartPipeStreaming(pipeName);
        }
        else if (string.IsNullOrWhiteSpace(filePath))
        {
            StartPipeStreaming(ProfilerBinaryFormat.DEFAULT_PIPE_NAME);
        }
#endif
    }

    internal static bool WaitForQueueDrain(int timeoutMs = 2000)
    {
#if GHOST_ENABLE_PROFILING
        var deadline = Environment.TickCount64 + timeoutMs;
        while ((!s_frameQueue.IsEmpty || !s_renderGraphQueue.IsEmpty) && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(5);
        }

        return s_frameQueue.IsEmpty && s_renderGraphQueue.IsEmpty;
#else
        return true;
#endif
    }

#if GHOST_ENABLE_PROFILING
    private static ThreadRecorder RegisterThreadRecorder()
    {
        var recorder = new ThreadRecorder(Environment.CurrentManagedThreadId);
        lock (s_recorderListLock)
        {
            s_recorders.Add(recorder);
        }
        return recorder;
    }

    private static uint InternString(string value)
    {
        if (s_stringIds.TryGetValue(value, out var existing))
        {
            return existing;
        }

        lock (s_stringLock)
        {
            if (s_stringIds.TryGetValue(value, out existing))
            {
                return existing;
            }

            var id = (uint)(s_stringEntries.Count + 1);
            s_stringIds[value] = id;
            s_stringEntries.Add((id, value));
            return id;
        }
    }

    private static List<RecordedScope> RentScopeList()
    {
        if (s_scopeListPool.TryTake(out var list))
        {
            list.Clear();
            return list;
        }

        return new List<RecordedScope>(256);
    }

    private static void ReturnScopeList(List<RecordedScope> list)
    {
        list.Clear();
        s_scopeListPool.Add(list);
    }

    private static List<WorkerStateEvent> RentEventList()
    {
        if (s_eventListPool.TryTake(out var list))
        {
            list.Clear();
            return list;
        }

        return new List<WorkerStateEvent>(128);
    }

    private static void ReturnEventList(List<WorkerStateEvent> list)
    {
        list.Clear();
        s_eventListPool.Add(list);
    }

    private static void ReturnFrame(QueuedFrame frame)
    {
        for (var i = 0; i < frame.slices.Count; i++)
        {
            ReturnScopeList(frame.slices[i].scopes);
            ReturnEventList(frame.slices[i].stateEvents);
        }

        frame.slices.Clear();
        s_framePool.Add(frame);
    }

    private static void EnsureWriterStartedLocked()
    {
        if (s_writerThread != null)
        {
            return;
        }

        s_writerCts = new CancellationTokenSource();
        var token = s_writerCts.Token;
        s_writerThread = new Thread(() => WriterLoop(token))
        {
            IsBackground = true,
            Name = "GhostEngine Profiler Writer",
            Priority = ThreadPriority.BelowNormal,
        };
        s_writerThread.Start();
    }

    private static void WriterLoop(CancellationToken ct)
    {
        NamedPipeClientStream? pipeClient = null;
        BinaryWriter? pipeWriter = null;
        CancellationTokenSource? pipeReaderCts = null;
        string? activePipeName = null;
        var pipeSentStrings = 0;
        var pipeNeedsRegistrySync = false;
        var consecutivePipeFailures = 0;
        var nextPipeConnectTick = 0L;

        FileStream? fileStream = null;
        BinaryWriter? fileWriter = null;
        string? activeFilePath = null;
        var fileSentStrings = 0;

        var waitHandles = new WaitHandle[] { s_writerSignal, ct.WaitHandle };

        void DisconnectPipe(bool sendEnd = false)
        {
            CancelPipeReader(ref pipeReaderCts);
            ClosePipe(ref pipeWriter, ref pipeClient, sendEnd);
            pipeSentStrings = 0;
            pipeNeedsRegistrySync = false;
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                WaitHandle.WaitAny(waitHandles, 100);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                var targetFilePath = s_filePath;
                if (!string.Equals(activeFilePath, targetFilePath, StringComparison.Ordinal))
                {
                    CloseWriter(ref fileWriter, ref fileStream, sendEnd: true);
                    activeFilePath = targetFilePath;
                    fileSentStrings = 0;

                    if (!string.IsNullOrEmpty(activeFilePath))
                    {
                        try
                        {
                            fileStream = new FileStream(activeFilePath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536);
                            fileWriter = new BinaryWriter(fileStream);
                            WriteHeader(fileWriter);
                        }
                        catch (Exception ex)
                        {
                            Logger.Warning($"Profiler failed to open trace file '{activeFilePath}': {ex.Message}");
                            CloseWriter(ref fileWriter, ref fileStream, sendEnd: false);
                        }
                    }
                }

                var targetPipeName = s_pipeName;
                if (!string.Equals(activePipeName, targetPipeName, StringComparison.Ordinal))
                {
                    DisconnectPipe();
                    activePipeName = targetPipeName;
                    consecutivePipeFailures = 0;
                    nextPipeConnectTick = 0L;
                }

                if (!string.IsNullOrEmpty(targetPipeName))
                {
                    if (pipeClient == null || !pipeClient.IsConnected)
                    {
                        DisconnectPipe();

                        var nowTick = Environment.TickCount64;
                        if (nowTick >= nextPipeConnectTick)
                        {
                            NamedPipeClientStream? pendingClient = null;
                            try
                            {
                                pendingClient = new NamedPipeClientStream(".", targetPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                                pendingClient.Connect(0);
                                pipeClient = pendingClient;
                                pendingClient = null;
                                pipeWriter = new BinaryWriter(new BufferedStream(pipeClient, 65536));
                                WriteHeader(pipeWriter);
                                pipeWriter.Flush();
                                pipeNeedsRegistrySync = true;
                                pipeReaderCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                _ = ReadPipeCommandsAsync(pipeClient, pipeReaderCts.Token);
                                consecutivePipeFailures = 0;
                                nextPipeConnectTick = 0L;
                            }
                            catch
                            {
                                consecutivePipeFailures++;
                                if (consecutivePipeFailures >= 5)
                                {
                                    nextPipeConnectTick = nowTick + 250L;
                                }

                                if (pendingClient != null)
                                {
                                    try
                                    {
                                        pendingClient.Dispose();
                                    }
                                    catch
                                    {
                                    }
                                }
                                DisconnectPipe();
                            }
                        }
                    }
                }
                else if (pipeClient != null)
                {
                    DisconnectPipe();
                }

                while (s_frameQueue.TryDequeue(out var frame))
                {
                    try
                    {
                        if (fileWriter != null)
                        {
                            FlushStrings(fileWriter, ref fileSentStrings);
                            WriteFrame(fileWriter, frame);
                        }

                        if (pipeWriter != null && pipeClient != null && pipeClient.IsConnected)
                        {
                            try
                            {
                                FlushStrings(pipeWriter, ref pipeSentStrings);
                                WriteFrame(pipeWriter, frame);
                                pipeWriter.Flush();
                            }
                            catch
                            {
                                consecutivePipeFailures = 5;
                                nextPipeConnectTick = Environment.TickCount64 + 250L;
                                DisconnectPipe();
                            }
                        }
                    }
                    finally
                    {
                        ReturnFrame(frame);
                    }
                }

                if (pipeWriter != null && pipeClient != null && pipeClient.IsConnected)
                {
                    var needsRegistry = pipeNeedsRegistrySync || Interlocked.Exchange(ref s_pipeRegistryDirty, 0) != 0;
                    if (needsRegistry)
                    {
                        pipeNeedsRegistrySync = false;
                        try
                        {
                            WriteRenderGraphRegistry(pipeWriter);
                            pipeWriter.Flush();
                        }
                        catch
                        {
                            consecutivePipeFailures = 5;
                            nextPipeConnectTick = Environment.TickCount64 + 250L;
                            DisconnectPipe();
                        }
                    }
                }

                while (s_renderGraphQueue.TryDequeue(out var rgSnapshot))
                {
                    var payload = JsonSerializer.SerializeToUtf8Bytes(rgSnapshot, RenderGraphSnapshotJsonContext.Default.RenderGraphSnapshot);
                    if (fileWriter != null)
                    {
                        WriteRenderGraphSnapshotPacket(fileWriter, payload);
                    }

                    if (pipeWriter != null && pipeClient != null && pipeClient.IsConnected)
                    {
                        try
                        {
                            WriteRenderGraphSnapshotPacket(pipeWriter, payload);
                            pipeWriter.Flush();
                        }
                        catch
                        {
                            consecutivePipeFailures = 5;
                            nextPipeConnectTick = Environment.TickCount64 + 250L;
                            DisconnectPipe();
                        }
                    }
                }

                fileWriter?.Flush();
            }

            while (s_frameQueue.TryDequeue(out var remaining))
            {
                try
                {
                    if (fileWriter != null)
                    {
                        FlushStrings(fileWriter, ref fileSentStrings);
                        WriteFrame(fileWriter, remaining);
                    }
                }
                finally
                {
                    ReturnFrame(remaining);
                }
            }

            while (s_renderGraphQueue.TryDequeue(out var remainingSnapshot))
            {
                if (fileWriter != null)
                {
                    var payload = JsonSerializer.SerializeToUtf8Bytes(remainingSnapshot, RenderGraphSnapshotJsonContext.Default.RenderGraphSnapshot);
                    WriteRenderGraphSnapshotPacket(fileWriter, payload);
                }
            }
        }
        finally
        {
            CloseWriter(ref fileWriter, ref fileStream, sendEnd: true);
            DisconnectPipe(sendEnd: true);
        }
    }

    private static void CancelPipeReader(ref CancellationTokenSource? cts)
    {
        var active = cts;
        cts = null;
        if (active == null)
        {
            return;
        }

        try
        {
            active.Cancel();
        }
        catch
        {
        }

        try
        {
            active.Dispose();
        }
        catch
        {
        }
    }

    private static async Task ReadPipeCommandsAsync(NamedPipeClientStream pipeClient, CancellationToken ct)
    {
        var cmdBuf = new byte[1];
        var argBuf = new byte[4];

        try
        {
            while (!ct.IsCancellationRequested && pipeClient.IsConnected)
            {
                var read = await pipeClient.ReadAsync(cmdBuf.AsMemory(0, 1), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                switch ((ProfilerCommandType)cmdBuf[0])
                {
                    case ProfilerCommandType.RequestRenderGraphCapture:
                    {
                        await pipeClient.ReadExactlyAsync(argBuf.AsMemory(0, 4), ct).ConfigureAwait(false);
                        var targetGraphId = BinaryPrimitives.ReadInt32LittleEndian(argBuf);
                        RequestRenderGraphCapture(targetGraphId);
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (EndOfStreamException)
        {
        }
        catch
        {
        }
    }

    private static void WriteRenderGraphRegistry(BinaryWriter writer)
    {
        List<RenderGraphDescriptor> entries;
        lock (s_rgLock)
        {
            entries = new List<RenderGraphDescriptor>(s_registeredRenderGraphs.Count);
            foreach (var kvp in s_registeredRenderGraphs)
            {
                entries.Add(new RenderGraphDescriptor(kvp.Key, kvp.Value));
            }
        }

        writer.Write((byte)ProfilerPacketType.RenderGraphRegistry);
        writer.Write(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            writer.Write(entries[i].Id);
            writer.Write(entries[i].Name);
        }
    }

    private static void WriteRenderGraphSnapshotPacket(BinaryWriter writer, byte[] utf8Payload)
    {
        writer.Write((byte)ProfilerPacketType.RenderGraphDump);
        writer.Write(utf8Payload.Length);
        writer.Write(utf8Payload);
    }

    private static void WriteHeader(BinaryWriter writer)
    {
        var proc = Process.GetCurrentProcess();
        ProfilerBinaryFormat.WriteSessionHeader(writer, Stopwatch.Frequency, proc.Id, proc.ProcessName);
    }

    private static void FlushStrings(BinaryWriter writer, ref int sentCount)
    {
        List<(uint Id, string Text)>? delta = null;
        lock (s_stringLock)
        {
            if (s_stringEntries.Count > sentCount)
            {
                var count = s_stringEntries.Count - sentCount;
                delta = new List<(uint, string)>(count);
                for (var i = sentCount; i < s_stringEntries.Count; i++)
                {
                    delta.Add(s_stringEntries[i]);
                }
                sentCount = s_stringEntries.Count;
            }
        }

        if (delta == null || delta.Count == 0)
        {
            return;
        }

        writer.Write((byte)ProfilerPacketType.StringTableEntries);
        writer.Write(delta.Count);
        for (var i = 0; i < delta.Count; i++)
        {
            writer.Write(delta[i].Id);
            writer.Write(delta[i].Text);
        }
    }

    private static void WriteFrame(BinaryWriter writer, QueuedFrame frame)
    {
        if (frame.isSlicesOnly)
        {
            writer.Write((byte)ProfilerPacketType.ScopeSlices);
            writer.Write(frame.slices.Count);
        }
        else
        {
            writer.Write((byte)ProfilerPacketType.FrameData);
            writer.Write(frame.frameIndex);
            writer.Write(frame.frameStartTick);
            writer.Write(frame.frameEndTick);
            writer.Write(frame.slices.Count);
        }

        for (var i = 0; i < frame.slices.Count; i++)
        {
            var slice = frame.slices[i];
            writer.Write(slice.managedThreadId);
            writer.Write(slice.jobThreadIndex);
            writer.Write(slice.threadNameId);

            var scopesSpan = CollectionsMarshal.AsSpan(slice.scopes);
            writer.Write(scopesSpan.Length);
            ProfilerBinaryFormat.WriteSpan<RecordedScope>(writer, scopesSpan);

            var eventsSpan = CollectionsMarshal.AsSpan(slice.stateEvents);
            writer.Write(eventsSpan.Length);
            ProfilerBinaryFormat.WriteSpan<WorkerStateEvent>(writer, eventsSpan);
        }
    }

    private static void CloseWriter(ref BinaryWriter? writer, ref FileStream? stream, bool sendEnd)
    {
        CloseTransport(ref writer, ref stream, sendEnd);
    }

    private static void ClosePipe(ref BinaryWriter? writer, ref NamedPipeClientStream? client, bool sendEnd = false)
    {
        var canWriteEnd = sendEnd && client is { IsConnected: true };
        CloseTransport(ref writer, ref client, canWriteEnd);
    }

    private static void CloseTransport<TStream>(ref BinaryWriter? writer, ref TStream? stream, bool canWriteEnd)
        where TStream : Stream
    {
        var activeWriter = writer;
        var activeStream = stream;
        writer = null;
        stream = null;

        if (activeWriter != null)
        {
            try
            {
                if (canWriteEnd)
                {
                    activeWriter.Write((byte)ProfilerPacketType.SessionEnd);
                }

                activeWriter.Flush();
            }
            catch
            {
            }

            try
            {
                activeWriter.Dispose();
            }
            catch
            {
            }
        }

        if (activeStream != null)
        {
            try
            {
                activeStream.Dispose();
            }
            catch
            {
            }
        }
    }
#endif
}
