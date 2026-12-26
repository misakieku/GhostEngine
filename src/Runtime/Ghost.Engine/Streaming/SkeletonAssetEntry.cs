using Ghost.Core;
using Ghost.Engine.Animation;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

internal sealed unsafe class SkeletonAssetEntry : AssetEntry, ILoadableAssetEntry
{
    private Handle<Skeleton> _handle;

    public SkeletonAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Skeleton, dependencies, assetName)
    {
        var empty = default(Skeleton);
        _handle = manager.AnimationAssets.RegisterSkeleton(ref empty);
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            var result = Skeleton.LoadFromBytes(payload.Slice(0, (int)payload.Size), AllocationHandle.Persistent);
            if (result.IsFailure)
            {
                return Result.Failure(result.Message);
            }

            var loaded = result.Value;
            if (!Manager.AnimationAssets.TryReplaceSkeleton(_handle, ref loaded))
            {
                loaded.Dispose();
                return Result.Failure($"Failed to bind loaded skeleton '{AssetName}'.");
            }

            return Result.Success();
        }
        finally
        {
            payload.Dispose();
        }
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        Logger.DebugAssert(dst.Length == sizeof(Handle<Skeleton>));
        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _handle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<Skeleton>));
        dst = Unsafe.BitCast<Handle<Skeleton>, T>(_handle);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (SkeletonAssetEntry)stagingEntry;
        var srcRef = Manager.AnimationAssets.GetSkeletonReference(staging._handle);
        if (srcRef.IsFailure)
        {
            return Result.Failure($"Staging skeleton '{AssetName}' has no loaded data.");
        }

        ref var src = ref srcRef.Value;
        if (!Manager.AnimationAssets.TryReplaceSkeleton(_handle, ref src))
        {
            return Result.Failure($"Failed to replace skeleton '{AssetName}'.");
        }

        src = default;
        return Result.Success();
    }

    protected override void OnReleaseResource()
    {
        if (_handle.IsValid)
        {
            Manager.AnimationAssets.ReleaseSkeleton(_handle);
            _handle = Handle<Skeleton>.Invalid;
        }
    }
}
