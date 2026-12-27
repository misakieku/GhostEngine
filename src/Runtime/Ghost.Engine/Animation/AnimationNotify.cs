using Ghost.Core;
using Ghost.Entities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Animation;

public enum AnimNotifyPhase : byte
{
    Instant = 0,
    Begin = 1,
    Tick = 2,
    End = 3,
}

/// <summary>
/// Unmanaged 64-byte (single cache line) event emitted when an entity's animation crosses a notify timestamp or notify-state window.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 64)]
public struct AnimationNotifyEvent
{
    public Entity entity;
    public Handle<AnimationClip> clip;
    public ulong nameHash;
    public ulong socketHash;
    public Guid assetGuid;
    public float clipTime;
    public float param0;
    public uint userData;
    public AnimNotifyPhase phase;
    private byte _pad0;
    private ushort _pad1;
}

/// <summary>
/// Thread-local, double-buffered collector for <see cref="AnimationNotifyEvent"/> records emitted during parallel evaluation.
/// Mirrors <c>JoltEventCollector</c> with zero locks and zero GC allocations in hot loops.
/// </summary>
internal sealed unsafe class AnimationNotifyCollector : IDisposable
{
    private readonly UnsafeList<AnimationNotifyEvent>[] _workerBuckets;
    private UnsafeList<AnimationNotifyEvent> _frontBuffer;
    private UnsafeList<AnimationNotifyEvent> _backBuffer;
    private readonly int _maxEvents;
    private bool _disposed;

    public ReadOnlySpan<AnimationNotifyEvent> Events => _frontBuffer.IsCreated ? _frontBuffer.AsSpan() : ReadOnlySpan<AnimationNotifyEvent>.Empty;

    public AnimationNotifyCollector(int workerCount, int maxEvents)
    {
        var bucketCount = Math.Max(1, workerCount);
        _maxEvents = Math.Max(64, maxEvents);
        _workerBuckets = new UnsafeList<AnimationNotifyEvent>[bucketCount];
        for (var i = 0; i < bucketCount; i++)
        {
            _workerBuckets[i] = new UnsafeList<AnimationNotifyEvent>(32, AllocationHandle.Persistent);
        }

        _frontBuffer = new UnsafeList<AnimationNotifyEvent>(64, AllocationHandle.Persistent);
        _backBuffer = new UnsafeList<AnimationNotifyEvent>(64, AllocationHandle.Persistent);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Emit(int threadIndex, in AnimationNotifyEvent ev)
    {
        var idx = (uint)threadIndex < (uint)_workerBuckets.Length ? threadIndex : 0;
        ref var bucket = ref _workerBuckets[idx];
        if (bucket.Count < _maxEvents)
        {
            bucket.Add(ev);
        }
    }

    /// <summary>
    /// Merges all worker buckets into the back buffer and swaps it to the front buffer so gameplay systems can read it lock-free.
    /// </summary>
    public void MergeAndSwap()
    {
        _backBuffer.Clear();
        for (var i = 0; i < _workerBuckets.Length; i++)
        {
            ref var bucket = ref _workerBuckets[i];
            if (bucket.Count == 0)
            {
                continue;
            }

            var remaining = _maxEvents - _backBuffer.Count;
            if (remaining > 0)
            {
                var copyCount = Math.Min(bucket.Count, remaining);
                _backBuffer.AddRange(bucket.AsSpan().Slice(0, copyCount));
            }
            bucket.Clear();
        }

        (_frontBuffer, _backBuffer) = (_backBuffer, _frontBuffer);
    }

    public void Clear()
    {
        for (var i = 0; i < _workerBuckets.Length; i++)
        {
            _workerBuckets[i].Clear();
        }
        _frontBuffer.Clear();
        _backBuffer.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        for (var i = 0; i < _workerBuckets.Length; i++)
        {
            _workerBuckets[i].Dispose();
        }
        _frontBuffer.Dispose();
        _backBuffer.Dispose();
    }
}
