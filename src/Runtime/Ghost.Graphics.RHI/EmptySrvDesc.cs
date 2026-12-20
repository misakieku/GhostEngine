using Ghost.Core;

namespace Ghost.Graphics.RHI;

/// <summary>
/// Describes the null SRV created for a placeholder resource slot allocated via <see cref="IResourceDatabase.CreateEmpty"/>.
/// </summary>
public readonly struct EmptySrvDesc
{
    public TextureFormat Format { get; init; }
    public TextureDimension Dimension { get; init; }
    public uint MipLevels { get; init; }
    public uint ArraySize { get; init; }
    public bool UseReservedRange { get; init; }

    public static EmptySrvDesc DefaultTexture2D(bool useReservedRange = false)
    {
        return new EmptySrvDesc
        {
            Format = TextureFormat.R8G8B8A8_UNorm,
            Dimension = TextureDimension.Texture2D,
            MipLevels = 1,
            ArraySize = 1,
            UseReservedRange = useReservedRange,
        };
    }

    public static EmptySrvDesc FromTextureHeader(uint dxgiFormat, TextureDimension dimension, uint mipLevels, uint arraySize, bool useReservedRange)
    {
        var format = RHIUtility.FromDxgiFormat(dxgiFormat);
        return new EmptySrvDesc
        {
            Format = format != TextureFormat.Unknown ? format : TextureFormat.R8G8B8A8_UNorm,
            Dimension = dimension != TextureDimension.Unknown && dimension != TextureDimension.None ? dimension : TextureDimension.Texture2D,
            MipLevels = Math.Max(1u, mipLevels),
            ArraySize = Math.Max(1u, arraySize),
            UseReservedRange = useReservedRange,
        };
    }
}
