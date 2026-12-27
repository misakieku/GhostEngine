using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Core.Animation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

public sealed class BlendSpaceBakeSettings : IBakeSettings
{
    public const int VERSION = 1;

    public int Version { get; set; } = VERSION;
}

/// <summary>
/// Bakes plain-JSON <c>.gblend</c> (<see cref="BlendSpaceDocument"/>) files into compact unmanaged
/// binary <see cref="BlendSpaceContentHeader"/> (<c>GBLD</c>) payloads for zero-GC runtime streaming.
/// </summary>
[AssetBaker(Extensions = new string[] { BlendSpaceDocument.EXTENSION }, SettingsType = typeof(BlendSpaceBakeSettings), SettingsVersion = BlendSpaceBakeSettings.VERSION)]
public sealed class BlendSpaceBaker : IAssetBaker
{
    public async Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
    {
        ctx.OutputAssetType = AssetType.BlendSpace;
        var json = await File.ReadAllTextAsync(src, cancellationToken).ConfigureAwait(false);
        var doc = BlendSpaceDocument.FromJson(json)
            ?? throw new InvalidDataException($"Failed to deserialize BlendSpace document '{src}'.");

        if (doc.Version != BlendSpaceDocument.CURRENT_VERSION)
        {
            throw new InvalidDataException($"Unsupported .gblend version {doc.Version} in '{src}'.");
        }

        for (var i = 0; i < doc.Samples.Count; i++)
        {
            var clipGuid = doc.Samples[i].ClipGuid;
            if (clipGuid != Guid.Empty)
            {
                ctx.AddAssetDependency(clipGuid);
            }
        }

        WriteBlendSpaceContent(doc, dst);
    }

    public static void WriteBlendSpaceContent(BlendSpaceDocument doc, Stream dst)
    {
        var assetStart = dst.Position;
        var sampleCount = doc.Samples.Count;
        var header = new BlendSpaceContentHeader
        {
            magic = BlendSpaceContentHeader.MAGIC,
            version = BlendSpaceContentHeader.VERSION,
            kind = doc.Dimension == BlendSpaceDimension.TwoD ? BlendSpaceKind.TwoD : BlendSpaceKind.OneD,
            sampleCount = sampleCount,
            paramXHash = AnimationNameHash.Hash(doc.ParameterXName),
            paramYHash = AnimationNameHash.Hash(doc.ParameterYName),
            minX = doc.MinX,
            maxX = doc.MaxX,
            minY = doc.MinY,
            maxY = doc.MaxY,
        };

        WriteStruct(dst, in header);
        header.samplesOffset = dst.Position - assetStart;

        for (var i = 0; i < sampleCount; i++)
        {
            var s = doc.Samples[i];
            var record = new BlendSpaceSampleRecord
            {
                clipGuid = s.ClipGuid,
                x = s.X,
                y = s.Y,
                rateScale = s.RateScale > 1e-4f ? s.RateScale : 1.0f,
                syncPhaseOffset = s.SyncPhaseOffset,
            };
            WriteStruct(dst, in record);
        }

        var endPos = dst.Position;
        dst.Position = assetStart;
        WriteStruct(dst, in header);
        dst.Position = endPos;
        dst.Flush();
    }

    private static void WriteStruct<T>(Stream stream, scoped in T value) where T : unmanaged
    {
        stream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in value), 1)));
    }
}
