using Ghost.Core;
using Ghost.Core.Profiling;
using System.Diagnostics;
using System.Text.Json;

namespace Ghost.Profiler.Core;

public sealed class ProfilerTraceSession
{
    public const int DEFAULT_MAX_FRAMES = 1000;

    private readonly Dictionary<uint, string> _stringTable = new();
    private readonly Dictionary<int, ProfilerThreadTrack> _tracksByThreadId = new();

    public Lock SyncLock { get; } = new();

    public long StopwatchFrequency { get; private set; } = Stopwatch.Frequency;
    public int ProcessId { get; private set; }
    public string ProcessName { get; private set; } = string.Empty;
    public int MaxRetainedFrames { get; set; } = DEFAULT_MAX_FRAMES;

    public long SessionStartTick { get; private set; }
    public long SessionEndTick { get; private set; }
    public bool HasData => Frames.Count > 0 || RenderGraphSnapshots.Count > 0;

    public List<CapturedFrame> Frames { get; } = new(512);
    public List<ProfilerThreadTrack> Tracks { get; } = new(16);
    public List<RenderGraphDescriptor> ActiveRenderGraphs { get; } = new(8);
    public List<RenderGraphSnapshot> RenderGraphSnapshots { get; } = new(16);

    public double TicksToMs(long ticks)
    {
        return StopwatchFrequency > 0 ? ticks * 1000.0 / StopwatchFrequency : 0.0;
    }

    public long MsToTicks(double ms)
    {
        return (long)(ms * StopwatchFrequency / 1000.0);
    }

    public void Reset(long stopwatchFrequency, int processId, string processName)
    {
        lock (SyncLock)
        {
            _stringTable.Clear();
            _tracksByThreadId.Clear();
            Frames.Clear();
            Tracks.Clear();
            ActiveRenderGraphs.Clear();
            RenderGraphSnapshots.Clear();

            StopwatchFrequency = stopwatchFrequency > 0 ? stopwatchFrequency : Stopwatch.Frequency;
            ProcessId = processId;
            ProcessName = processName;
            SessionStartTick = 0;
            SessionEndTick = 0;
        }
    }

    public void ClearData()
    {
        lock (SyncLock)
        {
            Frames.Clear();
            for (var i = 0; i < Tracks.Count; i++)
            {
                Tracks[i].Clear();
            }

            RenderGraphSnapshots.Clear();
            SessionStartTick = 0;
            SessionEndTick = 0;
        }
    }

    public void AddStringEntries(ReadOnlySpan<(uint Id, string Text)> entries)
    {
        lock (SyncLock)
        {
            for (var i = 0; i < entries.Length; i++)
            {
                _stringTable[entries[i].Id] = entries[i].Text;
            }
        }
    }

    public int FindFirstFrameAtOrAfter(long tick)
    {
        var lo = 0;
        var hi = Frames.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (Frames[mid].EndTick < tick)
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

    public void IngestStream(Stream stream, CancellationToken ct = default, Action? onFrameIngested = null, Func<bool>? shouldAcceptFrame = null,
        Action? onRenderGraphRegistryUpdated = null, Action<RenderGraphSnapshot>? onRenderGraphIngested = null)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);

        if (!ProfilerBinaryFormat.TryReadSessionHeader(reader, out _, out var frequency, out var pid, out var processName))
        {
            throw new InvalidDataException("Invalid profiler stream header.");
        }

        if (shouldAcceptFrame == null || shouldAcceptFrame())
        {
            Reset(frequency, pid, processName);
        }
        else
        {
            lock (SyncLock)
            {
                StopwatchFrequency = frequency > 0 ? frequency : Stopwatch.Frequency;
                ProcessId = pid;
                ProcessName = processName;
                ActiveRenderGraphs.Clear();
            }
        }

        while (!ct.IsCancellationRequested)
        {
            int packetByte;
            try
            {
                packetByte = stream.ReadByte();
            }
            catch (EndOfStreamException)
            {
                break;
            }

            if (packetByte < 0)
            {
                break;
            }

            var packetType = (ProfilerPacketType)packetByte;
            switch (packetType)
            {
                case ProfilerPacketType.StringTableEntries:
                {
                    var count = reader.ReadInt32();
                    var entries = new (uint Id, string Text)[count];
                    for (var i = 0; i < count; i++)
                    {
                        entries[i] = (reader.ReadUInt32(), reader.ReadString());
                    }

                    AddStringEntries(entries);
                    break;
                }

                case ProfilerPacketType.FrameData:
                {
                    var accept = shouldAcceptFrame == null || shouldAcceptFrame();
                    ReadAndAppendFrame(reader, accept);
                    if (accept)
                    {
                        onFrameIngested?.Invoke();
                    }
                    break;
                }

                case ProfilerPacketType.ScopeSlices:
                {
                    var accept = shouldAcceptFrame == null || shouldAcceptFrame();
                    ReadAndAppendSlices(reader, accept);
                    if (accept)
                    {
                        onFrameIngested?.Invoke();
                    }
                    break;
                }

                case ProfilerPacketType.RenderGraphRegistry:
                {
                    var count = reader.ReadInt32();
                    var descriptors = new List<RenderGraphDescriptor>(count);
                    for (var i = 0; i < count; i++)
                    {
                        descriptors.Add(new RenderGraphDescriptor(reader.ReadInt32(), reader.ReadString()));
                    }

                    lock (SyncLock)
                    {
                        ActiveRenderGraphs.Clear();
                        ActiveRenderGraphs.AddRange(descriptors);
                    }

                    onRenderGraphRegistryUpdated?.Invoke();
                    break;
                }

                case ProfilerPacketType.RenderGraphDump:
                {
                    var byteCount = reader.ReadInt32();
                    var payload = reader.ReadBytes(byteCount);
                    if (payload.Length != byteCount)
                    {
                        throw new EndOfStreamException("Unexpected end of profiler stream while reading RenderGraphDump.");
                    }

                    var snapshot = JsonSerializer.Deserialize(payload, RenderGraphSnapshotJsonContext.Default.RenderGraphSnapshot);
                    if (snapshot != null)
                    {
                        lock (SyncLock)
                        {
                            RenderGraphSnapshots.Add(snapshot);
                        }

                        onRenderGraphIngested?.Invoke(snapshot);
                    }
                    break;
                }

                case ProfilerPacketType.SessionEnd:
                    return;

                default:
                    throw new InvalidDataException($"Unknown profiler packet type: {packetByte}");
            }
        }
    }

    public Result SaveToFile(string filePath, GprofExportSections sections = GprofExportSections.All)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result.Failure("Trace file path cannot be empty.");
        }

        if (sections == GprofExportSections.None)
        {
            return Result.Failure("Select at least one profiler section to save.");
        }

        try
        {
            var fullPath = Path.GetFullPath(filePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536);
            using var writer = new BinaryWriter(fs);

            lock (SyncLock)
            {
                ProfilerBinaryFormat.WriteSessionHeader(writer, StopwatchFrequency, ProcessId, ProcessName);

                if (sections.HasFlag(GprofExportSections.Timeline) && Frames.Count > 0)
                {
                    WriteTimelinePacketsLocked(writer);
                }

                if (sections.HasFlag(GprofExportSections.RenderGraph) && RenderGraphSnapshots.Count > 0)
                {
                    for (var i = 0; i < RenderGraphSnapshots.Count; i++)
                    {
                        var payload = JsonSerializer.SerializeToUtf8Bytes(RenderGraphSnapshots[i], RenderGraphSnapshotJsonContext.Default.RenderGraphSnapshot);
                        writer.Write((byte)ProfilerPacketType.RenderGraphDump);
                        writer.Write(payload.Length);
                        writer.Write(payload);
                    }
                }

                writer.Write((byte)ProfilerPacketType.SessionEnd);
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to save profiler trace: {ex.Message}");
        }
    }

    private void WriteTimelinePacketsLocked(BinaryWriter writer)
    {
        var stringToId = new Dictionary<string, uint>(StringComparer.Ordinal);
        var strings = new List<(uint Id, string Text)>();
        uint Intern(string text)
        {
            if (stringToId.TryGetValue(text, out var existing))
            {
                return existing;
            }

            var id = (uint)(strings.Count + 1);
            stringToId[text] = id;
            strings.Add((id, text));
            return id;
        }

        for (var t = 0; t < Tracks.Count; t++)
        {
            Intern(Tracks[t].Name);
            var scopes = Tracks[t].Scopes;
            for (var s = 0; s < scopes.Count; s++)
            {
                Intern(scopes[s].Name);
            }
        }

        if (strings.Count > 0)
        {
            writer.Write((byte)ProfilerPacketType.StringTableEntries);
            writer.Write(strings.Count);
            for (var i = 0; i < strings.Count; i++)
            {
                writer.Write(strings[i].Id);
                writer.Write(strings[i].Text);
            }
        }

        for (var f = 0; f < Frames.Count; f++)
        {
            var frame = Frames[f];
            writer.Write((byte)ProfilerPacketType.FrameData);
            writer.Write(frame.FrameIndex);
            writer.Write(frame.StartTick);
            writer.Write(frame.EndTick);

            if (f == 0)
            {
                writer.Write(Tracks.Count);
                for (var t = 0; t < Tracks.Count; t++)
                {
                    var track = Tracks[t];
                    writer.Write(track.ManagedThreadId);
                    writer.Write(track.JobThreadIndex);
                    writer.Write(Intern(track.Name));

                    var recorded = new RecordedScope[track.Scopes.Count];
                    for (var s = 0; s < track.Scopes.Count; s++)
                    {
                        var src = track.Scopes[s];
                        recorded[s] = new RecordedScope
                        {
                            scopeId = src.ScopeId,
                            parentScopeId = src.ParentScopeId,
                            nameId = Intern(src.Name),
                            depth = src.Depth,
                            flags = (ushort)src.Flags,
                            startTick = src.StartTick,
                            endTick = src.EndTick,
                            allocBytes = src.AllocBytes,
                            nativeAllocBytes = src.NativeAllocBytes,
                            persistentNativeAllocBytes = src.PersistentNativeAllocBytes,
                            frameIndex = src.FrameIndex,
                        };
                    }

                    writer.Write(recorded.Length);
                    ProfilerBinaryFormat.WriteSpan<RecordedScope>(writer, recorded);

                    var stateCount = track.StateSpans.Count > 0 ? track.StateSpans.Count + 1 : 0;
                    writer.Write(stateCount);
                    if (stateCount > 0)
                    {
                        var events = new WorkerStateEvent[stateCount];
                        for (var e = 0; e < track.StateSpans.Count; e++)
                        {
                            events[e] = new WorkerStateEvent
                            {
                                tick = track.StateSpans[e].StartTick,
                                state = track.StateSpans[e].State,
                            };
                        }

                        var lastSpan = track.StateSpans[^1];
                        events[^1] = new WorkerStateEvent
                        {
                            tick = lastSpan.EndTick,
                            state = lastSpan.State,
                        };
                        ProfilerBinaryFormat.WriteSpan<WorkerStateEvent>(writer, events);
                    }
                }
            }
            else
            {
                writer.Write(0);
            }
        }
    }

    public Result LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Result.Failure($"Trace file not found: '{filePath}'.");
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            IngestStream(fs);
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to load profiler trace: {ex.Message}");
        }
    }

    private void ReadAndAppendFrame(BinaryReader reader, bool storeFrame)
    {
        var frameIndex = reader.ReadUInt64();
        var frameStartTick = reader.ReadInt64();
        var frameEndTick = reader.ReadInt64();
        var parsedSlices = ReadSlices(reader, storeFrame);

        if (!storeFrame)
        {
            return;
        }

        lock (SyncLock)
        {
            if (Frames.Count == 0 || frameStartTick < SessionStartTick)
            {
                SessionStartTick = frameStartTick;
            }

            if (frameEndTick > SessionEndTick)
            {
                SessionEndTick = frameEndTick;
            }

            Frames.Add(new CapturedFrame
            {
                FrameIndex = frameIndex,
                StartTick = frameStartTick,
                EndTick = frameEndTick,
            });

            IngestSlicesLocked(parsedSlices);
            TrimFramesIfNeededLocked();
        }
    }

    private void ReadAndAppendSlices(BinaryReader reader, bool storeFrame)
    {
        var parsedSlices = ReadSlices(reader, storeFrame);
        if (!storeFrame || parsedSlices.Count == 0)
        {
            return;
        }

        lock (SyncLock)
        {
            IngestSlicesLocked(parsedSlices);
        }
    }

    private List<(int ThreadId, int JobIdx, uint ThreadNameId, RecordedScope[] Scopes, WorkerStateEvent[] Events)> ReadSlices(BinaryReader reader, bool store)
    {
        var sliceCount = reader.ReadInt32();
        var parsedSlices = new List<(int ThreadId, int JobIdx, uint ThreadNameId, RecordedScope[] Scopes, WorkerStateEvent[] Events)>(store ? sliceCount : 0);
        for (var s = 0; s < sliceCount; s++)
        {
            var threadId = reader.ReadInt32();
            var jobIdx = reader.ReadInt32();
            var threadNameId = reader.ReadUInt32();
            var scopeCount = reader.ReadInt32();
            var scopes = ProfilerBinaryFormat.ReadArray<RecordedScope>(reader, scopeCount);
            var eventCount = reader.ReadInt32();
            var events = ProfilerBinaryFormat.ReadArray<WorkerStateEvent>(reader, eventCount);
            if (store)
            {
                parsedSlices.Add((threadId, jobIdx, threadNameId, scopes, events));
            }
        }

        return parsedSlices;
    }

    private void IngestSlicesLocked(List<(int ThreadId, int JobIdx, uint ThreadNameId, RecordedScope[] Scopes, WorkerStateEvent[] Events)> parsedSlices)
    {
        for (var s = 0; s < parsedSlices.Count; s++)
        {
            var slice = parsedSlices[s];
            var threadName = _stringTable.TryGetValue(slice.ThreadNameId, out var resolvedThreadName)
                ? resolvedThreadName
                : $"Thread {slice.ThreadId}";

            if (!_tracksByThreadId.TryGetValue(slice.ThreadId, out var track))
            {
                track = new ProfilerThreadTrack(Tracks.Count, slice.ThreadId, slice.JobIdx, threadName);
                _tracksByThreadId[slice.ThreadId] = track;
                Tracks.Add(track);
                SortTracksOrder();
            }
            else if (!string.IsNullOrEmpty(threadName))
            {
                track.Name = threadName;
            }

            if (slice.Scopes.Length > 0)
            {
                var converted = new TimelineScope[slice.Scopes.Length];
                for (var i = 0; i < slice.Scopes.Length; i++)
                {
                    ref readonly var src = ref slice.Scopes[i];
                    var name = _stringTable.TryGetValue(src.nameId, out var resolvedName) ? resolvedName : $"#{src.nameId}";
                    converted[i] = new TimelineScope
                    {
                        ScopeId = src.scopeId,
                        ParentScopeId = src.parentScopeId,
                        NameId = src.nameId,
                        Name = name,
                        Depth = src.depth,
                        Flags = (ProfilerScopeFlags)src.flags,
                        StartTick = src.startTick,
                        EndTick = src.endTick,
                        AllocBytes = src.allocBytes,
                        NativeAllocBytes = src.nativeAllocBytes,
                        PersistentNativeAllocBytes = src.persistentNativeAllocBytes,
                        FrameIndex = src.frameIndex,
                    };

                    if (Frames.Count == 0 && Tracks.Count == 1 && i == 0 && SessionStartTick == 0)
                    {
                        SessionStartTick = src.startTick;
                    }
                    else if (src.startTick < SessionStartTick)
                    {
                        SessionStartTick = src.startTick;
                    }

                    if (src.endTick > SessionEndTick)
                    {
                        SessionEndTick = src.endTick;
                    }
                }

                track.AddScopes(converted);
            }

            if (slice.Events.Length > 0)
            {
                var ticks = new long[slice.Events.Length];
                var states = new byte[slice.Events.Length];
                for (var i = 0; i < slice.Events.Length; i++)
                {
                    ticks[i] = slice.Events[i].tick;
                    states[i] = slice.Events[i].state;
                }

                track.AddStateEvents(ticks, states);
            }
        }
    }

    private void TrimFramesIfNeededLocked()
    {
        if (MaxRetainedFrames > 0 && Frames.Count > MaxRetainedFrames)
        {
            var removeCount = Frames.Count - MaxRetainedFrames;
            Frames.RemoveRange(0, removeCount);
            var minTick = Frames[0].StartTick;
            SessionStartTick = minTick;
            for (var t = 0; t < Tracks.Count; t++)
            {
                Tracks[t].TrimBefore(minTick);
            }
        }
    }

    private void SortTracksOrder()
    {
        Tracks.Sort(static (a, b) =>
        {
            var rankA = GetTrackSortRank(a);
            var rankB = GetTrackSortRank(b);
            var cmp = rankA.CompareTo(rankB);
            if (cmp != 0)
            {
                return cmp;
            }

            return a.JobThreadIndex.CompareTo(b.JobThreadIndex);
        });

        for (var i = 0; i < Tracks.Count; i++)
        {
            Tracks[i].TrackIndex = i;
        }
    }

    private static int GetTrackSortRank(ProfilerThreadTrack track)
    {
        if (track.JobThreadIndex == 0 || string.Equals(track.Name, "Main Thread", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (track.Name.Contains("Render", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (string.Equals(track.Name, "GPU Graphics", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (track.Name.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (track.JobThreadIndex > 0)
        {
            return 4;
        }

        return 5;
    }
}
