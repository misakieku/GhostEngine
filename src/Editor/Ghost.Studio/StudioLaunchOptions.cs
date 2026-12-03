namespace Ghost.Studio;

public sealed class StudioLaunchOptions
{
    public string? ProjectPath { get; init; }
    public int? SmokeFrames { get; init; }
    public bool AutoCreateTempSmokeProject { get; init; }
}
