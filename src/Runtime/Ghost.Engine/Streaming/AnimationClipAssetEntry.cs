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

internal sealed unsafe class AnimationClipAssetEntry : AssetEntry, ILoadableAssetEntry
{
    private Handle<AnimationClip> _handle;

    public AnimationClipAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.AnimationClip, dependencies, assetName)
    {
        var empty = default(AnimationClip);
        _handle = manager.AnimationAssets.RegisterClip(ref empty);
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            var result = AnimationClip.LoadFromBytes(payload.Slice(0, (int)payload.Size), AllocationHandle.Persistent);
            if (result.IsFailure)
            {
                return Result.Failure(result.Message);
            }

            var loaded = result.Value;
            if (!Manager.AnimationAssets.TryReplaceClip(_handle, ref loaded))
            {
                loaded.Dispose();
                return Result.Failure($"Failed to bind loaded animation clip '{AssetName}'.");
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
        Logger.DebugAssert(dst.Length == sizeof(Handle<AnimationClip>));
        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _handle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<AnimationClip>));
        dst = Unsafe.BitCast<Handle<AnimationClip>, T>(_handle);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (AnimationClipAssetEntry)stagingEntry;
        var srcRef = Manager.AnimationAssets.GetClipReference(staging._handle);
        if (srcRef.IsFailure)
        {
            return Result.Failure($"Staging animation clip '{AssetName}' has no loaded data.");
        }

        ref var src = ref srcRef.Value;
        if (!Manager.AnimationAssets.TryReplaceClip(_handle, ref src))
        {
            return Result.Failure($"Failed to replace animation clip '{AssetName}'.");
        }

        src = default;
        return Result.Success();
    }

    protected override void OnReleaseResource()
    {
        if (_handle.IsValid)
        {
            Manager.AnimationAssets.ReleaseClip(_handle);
            _handle = Handle<AnimationClip>.Invalid;
        }
    }
}
