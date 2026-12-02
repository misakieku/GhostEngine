namespace Ghost.Core.Profiling;

public enum ProfilerPacketType : byte
{
    SessionHeader = 1,
    StringTableEntries = 2,
    FrameData = 3,
    SessionEnd = 4,
    ScopeSlices = 5,
}
