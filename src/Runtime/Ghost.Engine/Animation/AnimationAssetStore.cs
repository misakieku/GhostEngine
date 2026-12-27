using Ghost.Core;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Engine.Animation;

/// <summary>
/// Thread-safe unmanaged slot store for runtime <see cref="Skeleton"/> and <see cref="AnimationClip"/> assets.
/// </summary>
public sealed class AnimationAssetStore : IDisposable
{
    private UnsafeSlotMap<Skeleton> _skeletons;
    private UnsafeSlotMap<AnimationClip> _clips;
    private UnsafeSlotMap<BlendSpaceAsset> _blendSpaces;
    private readonly Lock _skeletonLock = new();
    private readonly Lock _clipLock = new();
    private readonly Lock _blendSpaceLock = new();
    private bool _disposed;

    public AnimationAssetStore(int initialCapacity = 32)
    {
        _skeletons = new UnsafeSlotMap<Skeleton>(initialCapacity, AllocationHandle.Persistent);
        _clips = new UnsafeSlotMap<AnimationClip>(initialCapacity * 4, AllocationHandle.Persistent);
        _blendSpaces = new UnsafeSlotMap<BlendSpaceAsset>(Math.Max(16, initialCapacity), AllocationHandle.Persistent);
    }

    public Handle<Skeleton> RegisterSkeleton(ref Skeleton skeleton)
    {
        lock (_skeletonLock)
        {
            var id = _skeletons.Add(skeleton, out var generation);
            return new Handle<Skeleton>(id, generation);
        }
    }

    public bool TryReplaceSkeleton(Handle<Skeleton> handle, ref Skeleton replacement)
    {
        if (handle.IsInvalid)
        {
            return false;
        }

        lock (_skeletonLock)
        {
            ref var existing = ref _skeletons.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
            if (!exists)
            {
                return false;
            }

            existing.Dispose();
            existing = replacement;
            return true;
        }
    }

    public RefResult<Skeleton, Error> GetSkeletonReference(Handle<Skeleton> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        ref var skel = ref _skeletons.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        if (!exists)
        {
            return Error.NotFound;
        }

        return RefResult<Skeleton, Error>.Success(ref skel);
    }

    public void ReleaseSkeleton(Handle<Skeleton> handle)
    {
        if (handle.IsInvalid)
        {
            return;
        }

        lock (_skeletonLock)
        {
            if (_skeletons.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public Handle<AnimationClip> RegisterClip(ref AnimationClip clip)
    {
        lock (_clipLock)
        {
            var id = _clips.Add(clip, out var generation);
            return new Handle<AnimationClip>(id, generation);
        }
    }

    public bool TryReplaceClip(Handle<AnimationClip> handle, ref AnimationClip replacement)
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

            existing.Dispose();
            existing = replacement;
            return true;
        }
    }

    public RefResult<AnimationClip, Error> GetClipReference(Handle<AnimationClip> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        ref var clip = ref _clips.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        if (!exists)
        {
            return Error.NotFound;
        }

        return RefResult<AnimationClip, Error>.Success(ref clip);
    }

    public void ReleaseClip(Handle<AnimationClip> handle)
    {
        if (handle.IsInvalid)
        {
            return;
        }

        lock (_clipLock)
        {
            if (_clips.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public Handle<BlendSpaceAsset> RegisterBlendSpace(ref BlendSpaceAsset blendSpace)
    {
        lock (_blendSpaceLock)
        {
            var id = _blendSpaces.Add(blendSpace, out var generation);
            return new Handle<BlendSpaceAsset>(id, generation);
        }
    }

    public bool TryReplaceBlendSpace(Handle<BlendSpaceAsset> handle, ref BlendSpaceAsset replacement)
    {
        if (handle.IsInvalid)
        {
            return false;
        }

        lock (_blendSpaceLock)
        {
            ref var existing = ref _blendSpaces.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
            if (!exists)
            {
                return false;
            }

            existing.Dispose();
            existing = replacement;
            return true;
        }
    }

    public RefResult<BlendSpaceAsset, Error> GetBlendSpaceReference(Handle<BlendSpaceAsset> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        ref var bs = ref _blendSpaces.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        if (!exists)
        {
            return Error.NotFound;
        }

        return RefResult<BlendSpaceAsset, Error>.Success(ref bs);
    }

    public void ReleaseBlendSpace(Handle<BlendSpaceAsset> handle)
    {
        if (handle.IsInvalid)
        {
            return;
        }

        lock (_blendSpaceLock)
        {
            if (_blendSpaces.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_skeletonLock)
        {
            foreach (ref var skel in _skeletons)
            {
                skel.Dispose();
            }
            _skeletons.Dispose();
        }

        lock (_clipLock)
        {
            foreach (ref var clip in _clips)
            {
                clip.Dispose();
            }
            _clips.Dispose();
        }

        lock (_blendSpaceLock)
        {
            foreach (ref var bs in _blendSpaces)
            {
                bs.Dispose();
            }
            _blendSpaces.Dispose();
        }

        _disposed = true;
    }
}
