using System.Runtime.InteropServices;

namespace Ghost.Core.Utilities;

public static class SpanUtility
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<byte> AsBytes<T>(ref T value)
        where T : struct
    {
        return MemoryMarshal.AsBytes(new Span<T>(ref value));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T AsRef<T>(Span<byte> bytes)
        where T : struct
    {
        Logger.DebugAssert(bytes.Length >= Unsafe.SizeOf<T>(), "Byte span is too small to contain the target type.");
        return ref MemoryMarshal.AsRef<T>(bytes);
    }

    /// <summary>
    /// Sorts the elements of a <see cref="Span{T}"/> in ascending order using insertion sort with zero heap allocations.
    /// Best suited for small spans.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void InsertionSort<T>(this Span<T> span)
        where T : IComparable<T>
    {
        for (var i = 1; i < span.Length; i++)
        {
            var key = span[i];
            var j = i - 1;
            while (j >= 0 && span[j].CompareTo(key) > 0)
            {
                span[j + 1] = span[j];
                j--;
            }

            span[j + 1] = key;
        }
    }
}
