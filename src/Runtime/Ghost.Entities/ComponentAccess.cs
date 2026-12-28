using Ghost.Core;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;

namespace Ghost.Entities;

/// <summary>
/// Tracks component Read/Write access masks and scheduling constraints for a system inside a <see cref="SystemGroup"/>.
/// </summary>
internal struct ComponentAccess : IDisposable
{
    public UnsafeList<ulong> readMask;
    public UnsafeList<ulong> writeMask;
    public bool isSyncPoint;
    public bool mainThreadOnly;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetBit(ref UnsafeList<ulong> words, int bitIndex)
    {
        if (!words.IsCreated)
        {
            words = new UnsafeList<ulong>(4, AllocationHandle.Persistent);
        }

        var wordIndex = bitIndex >> 6;
        while (words.Count <= wordIndex)
        {
            words.Add(0UL);
        }

        words[wordIndex] |= 1UL << (bitIndex & 63);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OrInto(ref UnsafeList<ulong> dst, ref readonly UnsafeList<ulong> src)
    {
        if (!src.IsCreated || src.Count == 0)
        {
            return;
        }

        if (!dst.IsCreated)
        {
            dst = new UnsafeList<ulong>(src.Count, AllocationHandle.Persistent);
        }

        while (dst.Count < src.Count)
        {
            dst.Add(0UL);
        }

        for (var i = 0; i < src.Count; i++)
        {
            dst[i] |= src[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Overlaps(ref readonly UnsafeList<ulong> a, ref readonly UnsafeList<ulong> b)
    {
        if (!a.IsCreated || !b.IsCreated)
        {
            return false;
        }

        var count = Math.Min(a.Count, b.Count);
        for (var i = 0; i < count; i++)
        {
            if ((a[i] & b[i]) != 0UL)
            {
                return true;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RecordRead(Identifier<IComponent> componentID)
    {
        if (componentID.IsValid)
        {
            SetBit(ref readMask, componentID.Value);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RecordWrite(Identifier<IComponent> componentID)
    {
        if (componentID.IsValid)
        {
            SetBit(ref writeMask, componentID.Value);
        }
    }

    public void MergeQueryMask(ref readonly EntityQueryMask mask)
    {
        if (mask.readAccess.IsCreated)
        {
            var it = mask.readAccess.GetIterator();
            while (it.Next(out var id))
            {
                SetBit(ref readMask, id);
            }
        }

        if (mask.writeAccess.IsCreated)
        {
            var it = mask.writeAccess.GetIterator();
            while (it.Next(out var id))
            {
                SetBit(ref writeMask, id);
            }
        }
    }

    public void Merge(ref readonly ComponentAccess other)
    {
        OrInto(ref readMask, in other.readMask);
        OrInto(ref writeMask, in other.writeMask);
        isSyncPoint |= other.isSyncPoint;
        mainThreadOnly |= other.mainThreadOnly;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool ConflictsWith(ref readonly ComponentAccess other)
    {
        if (isSyncPoint || other.isSyncPoint)
        {
            return true;
        }

        return Overlaps(in writeMask, in other.readMask)
            || Overlaps(in readMask, in other.writeMask)
            || Overlaps(in writeMask, in other.writeMask);
    }

    public void Clear()
    {
        if (readMask.IsCreated)
        {
            readMask.Clear();
        }

        if (writeMask.IsCreated)
        {
            writeMask.Clear();
        }

        isSyncPoint = false;
        mainThreadOnly = false;
    }

    public void Dispose()
    {
        if (readMask.IsCreated)
        {
            readMask.Dispose();
        }

        if (writeMask.IsCreated)
        {
            writeMask.Dispose();
        }

        isSyncPoint = false;
        mainThreadOnly = false;
    }
}
