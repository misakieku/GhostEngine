using Ghost.Core.Profiling;

namespace Ghost.Profiler.Core;

public sealed class ProfileTreeNode
{
    public string Name { get; init; } = string.Empty;
    public string ThreadName { get; init; } = string.Empty;
    public int TrackIndex { get; init; }
    public int ScopeId { get; init; }
    public long StartTick { get; init; }
    public long EndTick { get; init; }
    public double TotalMs { get; set; }
    public double SelfMs { get; set; }
    public double FramePercent { get; set; }
    public int Calls { get; set; }
    public long AllocBytes { get; set; }
    public long NativeAllocBytes { get; set; }
    public long PersistentNativeAllocBytes { get; set; }
    public ProfilerScopeFlags Flags { get; init; }
    public ProfileTreeNode? Parent { get; set; }
    public List<ProfileTreeNode> Children { get; } = new();
    public List<(int TrackIndex, int ScopeId)> TimelineRefs { get; } = new();
}
