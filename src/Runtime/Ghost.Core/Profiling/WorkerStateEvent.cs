using System.Runtime.InteropServices;

namespace Ghost.Core.Profiling;

[StructLayout(LayoutKind.Sequential)]
public struct WorkerStateEvent
{
    public long tick;
    public byte state;
}
