using Ghost.Core;
using Ghost.Core.Utilities;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

internal class DDSBakeSettings : IBakeSettings
{
    public int Version { get; set; } = VERSION;
    public const int VERSION = 1;
}

[AssetBaker(Extensions = [".dds"], SettingsType = typeof(DDSBakeSettings), SettingsVersion = DDSBakeSettings.VERSION)]
internal class DDSBaker : IAssetBaker
{
    public async Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
    {
        ctx.OutputAssetType = AssetType.Texture;
        using var fs = File.OpenRead(src);
        if (DDSUtility.TryParseDdsHeader(fs, fs.Length, out var ddsHeader, out var dxt10, out _))
        {
            var dxgiFormat = TextureBaker.ResolveDxgiFormatFromDds(in ddsHeader, in dxt10);
            var isCube = (ddsHeader.dwCaps2 & DDSUtility.DDSCAPS2_CUBEMAP) != 0 || (dxt10.HasValue && (dxt10.Value.miscFlag & DDSUtility.RESOURCE_MISC_TEXTURECUBE) != 0);
            var arraySize = dxt10.HasValue ? Math.Max(1u, dxt10.Value.arraySize) : 1u;
            var dimension = dxt10.HasValue
                ? dxt10.Value.resourceDimension switch
                {
                    2 => TextureDimension.Texture1D,
                    4 => TextureDimension.Texture3D,
                    _ => isCube ? (arraySize > 1 ? TextureDimension.TextureCubeArray : TextureDimension.TextureCube) : (arraySize > 1 ? TextureDimension.Texture2DArray : TextureDimension.Texture2D),
                }
                : (isCube ? TextureDimension.TextureCube : TextureDimension.Texture2D);

            var header = new TextureContentHeader
            {
                width = Math.Max(1u, ddsHeader.dwWidth),
                height = Math.Max(1u, ddsHeader.dwHeight),
                mipLevels = Math.Max(1u, ddsHeader.dwMipMapCount),
                dimension = dimension,
                dxgiFormat = dxgiFormat,
                arraySize = isCube ? arraySize * 6u : arraySize,
            };
            ctx.SetAssetHeader(in header);
        }
        else
        {
            throw new InvalidOperationException($"Failed to parse DDS header for {src}");
        }

        fs.Position = 0;
        await fs.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
    }
}
