using System.Runtime.InteropServices;

namespace Ghost.Core.Profiling;

[StructLayout(LayoutKind.Sequential)]
public struct RecordedScope
{
    public int scopeId;
    public int parentScopeId;
    public uint nameId;
    public ushort depth;
    public ushort flags;
    public long startTick;
    public long endTick;
    public long allocBytes;
    public long nativeAllocBytes;
    public long persistentNativeAllocBytes;
    public ulong frameIndex;
}
