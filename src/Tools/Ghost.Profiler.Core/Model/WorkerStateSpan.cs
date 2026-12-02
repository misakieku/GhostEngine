namespace Ghost.Profiler.Core;

public readonly struct WorkerStateSpan
{
    public long StartTick { get; init; }
    public long EndTick { get; init; }
    public byte State { get; init; }

    public long DurationTicks => EndTick >= StartTick ? EndTick - StartTick : 0L;
}
