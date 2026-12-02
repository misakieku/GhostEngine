using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ghost.Core.Profiling;

public static class ProfilerBinaryFormat
{
    public const uint MAGIC = 0x46525047u; // "GPRF"
    public const uint VERSION = 3u;
    public const ulong UNASSIGNED_FRAME = ulong.MaxValue;
    public const string DEFAULT_PIPE_NAME = "GhostEngine.Profiler";

    public static void WriteSessionHeader(BinaryWriter writer, long stopwatchFrequency, int processId, string processName)
    {
        writer.Write(MAGIC);
        writer.Write(VERSION);
        writer.Write(stopwatchFrequency);
        writer.Write(processId);
        writer.Write(processName ?? string.Empty);
    }

    public static bool TryReadSessionHeader(BinaryReader reader, out uint version, out long stopwatchFrequency, out int processId, out string processName)
    {
        version = 0;
        stopwatchFrequency = Stopwatch.Frequency;
        processId = 0;
        processName = string.Empty;

        var magic = reader.ReadUInt32();
        if (magic != MAGIC)
        {
            return false;
        }

        version = reader.ReadUInt32();
        if (version != VERSION)
        {
            return false;
        }

        stopwatchFrequency = reader.ReadInt64();
        processId = reader.ReadInt32();
        processName = reader.ReadString();
        return true;
    }

    public static void WriteSpan<T>(BinaryWriter writer, ReadOnlySpan<T> items)
        where T : unmanaged
    {
        if (items.IsEmpty)
        {
            return;
        }

        writer.Write(MemoryMarshal.AsBytes(items));
    }

    public static T[] ReadArray<T>(BinaryReader reader, int count)
        where T : unmanaged
    {
        if (count <= 0)
        {
            return Array.Empty<T>();
        }

        var result = new T[count];
        var bytes = MemoryMarshal.AsBytes(result.AsSpan());
        var totalRead = 0;
        while (totalRead < bytes.Length)
        {
            var read = reader.Read(bytes.Slice(totalRead));
            if (read <= 0)
            {
                throw new EndOfStreamException("Unexpected end of profiler stream while reading binary array.");
            }

            totalRead += read;
        }

        return result;
    }
}
