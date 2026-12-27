using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Engine.Animation;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

internal sealed unsafe class BlendSpaceAssetEntry : AssetEntry, ILoadableAssetEntry
{
    private Handle<BlendSpaceAsset> _handle;

    public BlendSpaceAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.BlendSpace, dependencies, assetName)
    {
        var empty = default(BlendSpaceAsset);
        _handle = manager.AnimationAssets.RegisterBlendSpace(ref empty);
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            var data = payload.Slice(0, (int)payload.Size);
            if (data.Length < sizeof(BlendSpaceContentHeader))
            {
                return Result.Failure($"BlendSpace payload '{AssetName}' is smaller than BlendSpaceContentHeader.");
            }

            var header = MemoryMarshal.Read<BlendSpaceContentHeader>(data);
            if (header.magic != BlendSpaceContentHeader.MAGIC || header.version != BlendSpaceContentHeader.VERSION)
            {
                return Result.Failure($"Unsupported BlendSpace format 0x{header.magic:X8} v{header.version} in '{AssetName}'.");
            }

            var sampleBytes = (long)header.sampleCount * sizeof(BlendSpaceSampleRecord);
            if (header.sampleCount < 0 || header.samplesOffset < 0 || header.samplesOffset > data.Length || sampleBytes > data.Length - header.samplesOffset)
            {
                return Result.Failure($"BlendSpace '{AssetName}' has out-of-range sample table.");
            }

            var records = header.sampleCount > 0
                ? MemoryMarshal.Cast<byte, BlendSpaceSampleRecord>(data.Slice((int)header.samplesOffset, (int)sampleBytes))
                : ReadOnlySpan<BlendSpaceSampleRecord>.Empty;

            var asset = new BlendSpaceAsset
            {
                kind = header.kind,
                paramXHash = header.paramXHash,
                paramYHash = header.paramYHash,
                minX = header.minX,
                maxX = header.maxX,
                minY = header.minY,
                maxY = header.maxY,
            };

            if (header.kind == BlendSpaceKind.OneD)
            {
                var samples = header.sampleCount > 0 ? new BlendSpaceSample1D[header.sampleCount] : Array.Empty<BlendSpaceSample1D>();
                for (var i = 0; i < header.sampleCount; i++)
                {
                    ref readonly var rec = ref records[i];
                    var clipHandle = ResolveClipHandle(rec.clipGuid);
                    samples[i] = new BlendSpaceSample1D(rec.x, clipHandle, rec.rateScale, rec.syncPhaseOffset);
                }
                asset.blendSpace1D = BlendSpace1D.Create(samples, AllocationHandle.Persistent);
            }
            else if (header.kind == BlendSpaceKind.TwoD)
            {
                var samples = header.sampleCount > 0 ? new BlendSpaceSample2D[header.sampleCount] : Array.Empty<BlendSpaceSample2D>();
                for (var i = 0; i < header.sampleCount; i++)
                {
                    ref readonly var rec = ref records[i];
                    var clipHandle = ResolveClipHandle(rec.clipGuid);
                    samples[i] = new BlendSpaceSample2D(new float2(rec.x, rec.y), clipHandle, rec.rateScale, rec.syncPhaseOffset);
                }
                asset.blendSpace2D = BlendSpace2D.Create(samples, AllocationHandle.Persistent);
            }
            else
            {
                return Result.Failure($"Unknown BlendSpaceKind {(byte)header.kind} in '{AssetName}'.");
            }

            if (!Manager.AnimationAssets.TryReplaceBlendSpace(_handle, ref asset))
            {
                asset.Dispose();
                return Result.Failure($"Failed to bind loaded BlendSpace '{AssetName}'.");
            }

            return Result.Success();
        }
        finally
        {
            payload.Dispose();
        }
    }

    private Handle<AnimationClip> ResolveClipHandle(Guid clipGuid)
    {
        if (clipGuid != Guid.Empty && Manager.TryGetEntry(clipGuid, out var entry))
        {
            var clipHandle = Handle<AnimationClip>.Invalid;
            entry.ReadAssetData(ref clipHandle);
            return clipHandle;
        }

        return Handle<AnimationClip>.Invalid;
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        Logger.DebugAssert(dst.Length == sizeof(Handle<BlendSpaceAsset>));
        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _handle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<BlendSpaceAsset>));
        dst = Unsafe.BitCast<Handle<BlendSpaceAsset>, T>(_handle);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (BlendSpaceAssetEntry)stagingEntry;
        var srcRef = Manager.AnimationAssets.GetBlendSpaceReference(staging._handle);
        if (srcRef.IsFailure)
        {
            return Result.Failure($"Staging BlendSpace '{AssetName}' has no loaded data.");
        }

        ref var src = ref srcRef.Value;
        if (!Manager.AnimationAssets.TryReplaceBlendSpace(_handle, ref src))
        {
            return Result.Failure($"Failed to replace BlendSpace '{AssetName}'.");
        }

        src = default;
        return Result.Success();
    }

    protected override void OnReleaseResource()
    {
        if (_handle.IsValid)
        {
            Manager.AnimationAssets.ReleaseBlendSpace(_handle);
            _handle = Handle<BlendSpaceAsset>.Invalid;
        }
    }
}
