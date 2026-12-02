using Ghost.Core.Profiling;

namespace Ghost.Profiler.Core;

public readonly struct TimelineScope
{
    public int ScopeId { get; init; }
    public int ParentScopeId { get; init; }
    public uint NameId { get; init; }
    public string Name { get; init; }
    public ushort Depth { get; init; }
    public ProfilerScopeFlags Flags { get; init; }
    public long StartTick { get; init; }
    public long EndTick { get; init; }
    public long AllocBytes { get; init; }
    public long NativeAllocBytes { get; init; }
    public long PersistentNativeAllocBytes { get; init; }
    public ulong FrameIndex { get; init; }

    public long DurationTicks => EndTick >= StartTick ? EndTick - StartTick : 0L;
}
