using Ghost.Core.Profiling;

namespace Ghost.Profiler.Core;

public sealed class ProfilerThreadTrack
{
    private readonly Dictionary<ulong, (long MinStartTick, long MaxStartTick)> _frameTickBounds = new(128);
    private readonly List<ulong> _pruneScratch = new(64);
    private long _pendingStateStartTick;
    private byte _pendingState;
    private bool _hasPendingState;

    public int TrackIndex { get; internal set; }
    public int ManagedThreadId { get; init; }
    public int JobThreadIndex { get; init; }
    public string Name { get; set; }

    public List<TimelineScope> Scopes { get; } = new(1024);
    public List<WorkerStateSpan> StateSpans { get; } = new(512);

    public long MaxScopeDurationTicks { get; private set; }
    public ushort MaxDepth { get; private set; }

    public ProfilerThreadTrack(int trackIndex, int managedThreadId, int jobThreadIndex, string name)
    {
        TrackIndex = trackIndex;
        ManagedThreadId = managedThreadId;
        JobThreadIndex = jobThreadIndex;
        Name = name;
    }

    public bool TryGetFrameTickRange(ulong frameIndex, out long minStartTick, out long maxStartTick)
    {
        if (_frameTickBounds.TryGetValue(frameIndex, out var bounds))
        {
            minStartTick = bounds.MinStartTick;
            maxStartTick = bounds.MaxStartTick;
            return true;
        }

        minStartTick = 0;
        maxStartTick = 0;
        return false;
    }

    public void Clear()
    {
        Scopes.Clear();
        StateSpans.Clear();
        _frameTickBounds.Clear();
        MaxScopeDurationTicks = 0;
        MaxDepth = 0;
        _pendingStateStartTick = 0;
        _pendingState = 0;
        _hasPendingState = false;
    }

    public void AddScopes(ReadOnlySpan<TimelineScope> incoming)
    {
        if (incoming.IsEmpty)
        {
            return;
        }

        for (var i = 0; i < incoming.Length; i++)
        {
            ref readonly var scope = ref incoming[i];
            if (scope.DurationTicks > MaxScopeDurationTicks)
            {
                MaxScopeDurationTicks = scope.DurationTicks;
            }

            if (scope.Depth > MaxDepth)
            {
                MaxDepth = scope.Depth;
            }

            if (scope.FrameIndex != ProfilerBinaryFormat.UNASSIGNED_FRAME)
            {
                if (_frameTickBounds.TryGetValue(scope.FrameIndex, out var existing))
                {
                    _frameTickBounds[scope.FrameIndex] = (Math.Min(existing.MinStartTick, scope.StartTick), Math.Max(existing.MaxStartTick, scope.StartTick));
                }
                else
                {
                    _frameTickBounds[scope.FrameIndex] = (scope.StartTick, scope.StartTick);
                }
            }

            InsertSortedScope(in scope);
        }
    }

    public void AddStateEvents(long[] ticks, byte[] states)
    {
        for (var i = 0; i < ticks.Length; i++)
        {
            var tick = ticks[i];
            var state = states[i];

            if (_hasPendingState && tick >= _pendingStateStartTick)
            {
                if (tick > _pendingStateStartTick)
                {
                    StateSpans.Add(new WorkerStateSpan
                    {
                        StartTick = _pendingStateStartTick,
                        EndTick = tick,
                        State = _pendingState,
                    });
                }
            }

            _pendingStateStartTick = tick;
            _pendingState = state;
            _hasPendingState = true;
        }
    }

    public void TrimBefore(long minTick)
    {
        var scopeCut = FindFirstIndexAtOrAfter(minTick - MaxScopeDurationTicks);
        if (scopeCut > 0)
        {
            Scopes.RemoveRange(0, scopeCut);
            if (Scopes.Count == 0)
            {
                _frameTickBounds.Clear();
            }
            else if (_frameTickBounds.Count > 0)
            {
                var earliestTick = Scopes[0].StartTick;
                _pruneScratch.Clear();
                foreach (var kvp in _frameTickBounds)
                {
                    if (kvp.Value.MaxStartTick < earliestTick)
                    {
                        _pruneScratch.Add(kvp.Key);
                    }
                }

                for (var i = 0; i < _pruneScratch.Count; i++)
                {
                    _frameTickBounds.Remove(_pruneScratch[i]);
                }
            }
        }

        var stateCut = FindFirstStateIndexAtOrAfter(minTick);
        if (stateCut > 0)
        {
            StateSpans.RemoveRange(0, stateCut);
        }
    }

    public int FindFirstIndexAtOrAfter(long tick)
    {
        var lo = 0;
        var hi = Scopes.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (Scopes[mid].StartTick < tick)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    public int FindFirstStateIndexAtOrAfter(long tick)
    {
        var lo = 0;
        var hi = StateSpans.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (StateSpans[mid].EndTick < tick)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private void InsertSortedScope(in TimelineScope scope)
    {
        var count = Scopes.Count;
        if (count == 0)
        {
            Scopes.Add(scope);
            return;
        }

        var last = Scopes[count - 1];
        if (CompareScopeOrder(in last, in scope) <= 0)
        {
            Scopes.Add(scope);
            return;
        }

        var lo = 0;
        var hi = count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var existing = Scopes[mid];
            if (CompareScopeOrder(in existing, in scope) <= 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        Scopes.Insert(lo, scope);
    }

    private static int CompareScopeOrder(in TimelineScope a, in TimelineScope b)
    {
        var tickCmp = a.StartTick.CompareTo(b.StartTick);
        if (tickCmp != 0)
        {
            return tickCmp;
        }

        return a.Depth.CompareTo(b.Depth);
    }
}
