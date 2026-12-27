using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

internal sealed unsafe class AudioAssetEntry : AssetEntry, ILoadableAssetEntry
{
    private Handle<AudioClip> _handle;

    public AudioAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Audio, dependencies, assetName)
    {
        var empty = default(AudioClipData);
        empty.assetId = assetId;
        _handle = manager.AudioAssets.RegisterClip(ref empty);
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        var headerBytes = Manager.ContentProvider.GetAssetHeader(AssetId);
        AudioContentHeader header;

        if (headerBytes.Length >= sizeof(AudioContentHeader))
        {
            header = MemoryMarshal.Read<AudioContentHeader>(headerBytes);
            if (header.magic != AudioContentHeader.MAGIC)
            {
                payload.Dispose();
                return Result.Failure($"Audio asset '{AssetName}' has invalid header magic.");
            }
        }
        else if (payload.Size >= sizeof(AudioContentHeader))
        {
            // Fallback for cache payloads that embed AudioContentHeader inline.
            header = payload.Read<AudioContentHeader>(0);
            if (header.magic != AudioContentHeader.MAGIC)
            {
                payload.Dispose();
                return Result.Failure($"Audio asset '{AssetName}' is missing a valid AudioContentHeader.");
            }
        }
        else
        {
            payload.Dispose();
            return Result.Failure($"Audio asset '{AssetName}' is missing an AudioContentHeader.");
        }

        var loaded = new AudioClipData
        {
            assetId = AssetId,
            header = header,
            payload = payload,
        };

        // Ownership of payload transfers into AudioAssetStore (or is disposed on failure).
        if (!Manager.AudioAssets.TryReplaceClip(_handle, ref loaded))
        {
            loaded.Dispose();
            return Result.Failure($"Failed to bind loaded audio clip '{AssetName}'.");
        }

        return Result.Success();
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        Logger.DebugAssert(dst.Length == sizeof(Handle<AudioClip>));
        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _handle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<AudioClip>));
        dst = Unsafe.BitCast<Handle<AudioClip>, T>(_handle);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (AudioAssetEntry)stagingEntry;
        var srcRef = Manager.AudioAssets.GetClipReference(staging._handle);
        if (srcRef.IsFailure)
        {
            return Result.Failure($"Staging audio clip '{AssetName}' has no loaded data.");
        }

        ref var src = ref srcRef.Value;
        if (!Manager.AudioAssets.TryReplaceClip(_handle, ref src))
        {
            return Result.Failure($"Failed to replace audio clip '{AssetName}'.");
        }

        src = default;
        return Result.Success();
    }

    protected override void OnReleaseResource()
    {
        if (_handle.IsValid)
        {
            Manager.AudioAssets.ReleaseClip(_handle);
            _handle = Handle<AudioClip>.Invalid;
        }
    }
}
