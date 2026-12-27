using Ghost.Core;
using Ghost.Engine.Streaming;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Engine.Audio;

/// <summary>
/// Unmanaged payload metadata for a loaded <see cref="AudioClip"/> slot inside <see cref="AudioAssetStore"/>.
/// Owns its underlying <see cref="AssetPayload"/> until released or replaced.
/// </summary>
public struct AudioClipData : IDisposable
{
    public Guid assetId;
    public AudioContentHeader header;
    public int contentVersion;
    internal AssetPayload payload;

    public readonly bool IsLoaded => payload.IsValid && header.magic == AudioContentHeader.MAGIC;
    public readonly long DataByteSize => header.dataSize > 0 ? header.dataSize : payload.Size;
    public readonly bool CanStreamFromFile => payload.BackingFileId != PageReadRequest.INVALID_FILE_ID;

    public void Dispose()
    {
        payload.Dispose();
        header = default;
        assetId = Guid.Empty;
        contentVersion = 0;
    }
}

/// <summary>
/// Thread-safe unmanaged slot store for runtime <see cref="AudioClip"/> assets, mirroring <see cref="Animation.AnimationAssetStore"/>.
/// </summary>
public sealed class AudioAssetStore : IDisposable
{
    private UnsafeSlotMap<AudioClipData> _clips;
    private readonly Lock _clipLock = new();
    private bool _disposed;

    public event Action<Handle<AudioClip>>? ClipReleased;

    public AudioAssetStore(int initialCapacity = 64)
    {
        _clips = new UnsafeSlotMap<AudioClipData>(initialCapacity, AllocationHandle.Persistent);
    }

    public Handle<AudioClip> RegisterClip(ref AudioClipData clip)
    {
        lock (_clipLock)
        {
            var id = _clips.Add(clip, out var generation);
            return new Handle<AudioClip>(id, generation);
        }
    }

    public bool TryReplaceClip(Handle<AudioClip> handle, ref AudioClipData replacement)
    {
        if (handle.IsInvalid)
        {
            return false;
        }

        lock (_clipLock)
        {
            ref var existing = ref _clips.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
            if (!exists)
            {
                return false;
            }

            replacement.contentVersion = existing.contentVersion + 1;
            existing.Dispose();
            existing = replacement;
            return true;
        }
    }

    public RefResult<AudioClipData, Error> GetClipReference(Handle<AudioClip> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        lock (_clipLock)
        {
            ref var clip = ref _clips.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
            if (!exists)
            {
                return Error.NotFound;
            }

            return RefResult<AudioClipData, Error>.Success(ref clip);
        }
    }

    public bool TryGetClipSnapshot(Handle<AudioClip> handle, out AudioClipData snapshot)
    {
        if (handle.IsInvalid)
        {
            snapshot = default;
            return false;
        }

        lock (_clipLock)
        {
            ref var clip = ref _clips.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
            if (!exists)
            {
                snapshot = default;
                return false;
            }

            snapshot = clip;
            return true;
        }
    }

    public void ReleaseClip(Handle<AudioClip> handle)
    {
        if (handle.IsInvalid)
        {
            return;
        }

        var removedOk = false;
        lock (_clipLock)
        {
            if (_clips.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
                removedOk = true;
            }
        }

        if (removedOk)
        {
            ClipReleased?.Invoke(handle);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_clipLock)
        {
            foreach (ref var clip in _clips)
            {
                clip.Dispose();
            }

            _clips.Dispose();
        }

        _disposed = true;
    }
}
