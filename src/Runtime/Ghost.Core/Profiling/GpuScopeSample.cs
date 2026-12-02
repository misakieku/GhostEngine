namespace Ghost.Core.Profiling;

public readonly struct GpuScopeSample
{
    public string Name
    {
        get; init;
    }

    public long StartTick
    {
        get; init;
    }

    public long EndTick
    {
        get; init;
    }

    public ushort Depth
    {
        get; init;
    }
}
