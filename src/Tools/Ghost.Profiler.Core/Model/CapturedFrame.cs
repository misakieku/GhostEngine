namespace Ghost.Profiler.Core;

public readonly struct CapturedFrame
{
    public ulong FrameIndex { get; init; }
    public long StartTick { get; init; }
    public long EndTick { get; init; }
    public long DurationTicks => EndTick >= StartTick ? EndTick - StartTick : 0L;
}
