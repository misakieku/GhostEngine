namespace Ghost.AssetForge.Core.Bakers;

/// <summary>
/// Uncompressed source image description passed to an <see cref="ITextureCompressor"/>.
/// </summary>
public readonly struct TextureCompressionInput
{
    public readonly IntPtr PixelData;
    public readonly int Width;
    public readonly int Height;
    public readonly int Depth;
    public readonly int BitsPerChannel;
    public readonly int ColorComponents;
    public readonly bool IsCube;

    public TextureCompressionInput(IntPtr pixelData, int width, int height, int depth, int bitsPerChannel, int colorComponents, bool isCube)
    {
        PixelData = pixelData;
        Width = width;
        Height = height;
        Depth = depth;
        BitsPerChannel = bitsPerChannel;
        ColorComponents = colorComponents;
        IsCube = isCube;
    }
}

/// <summary>
/// Single precomputed cubemap mip level (6 contiguous square faces) passed to <see cref="ITextureCompressor.CompressCubeMap"/>.
/// </summary>
public readonly struct TextureMipLevel
{
    public readonly IntPtr Data;
    public readonly int Width;

    public TextureMipLevel(IntPtr data, int width)
    {
        Data = data;
        Width = width;
    }
}

/// <summary>
/// Output dimensions and mip count returned by an <see cref="ITextureCompressor"/>.
/// </summary>
public readonly struct TextureCompressionResult
{
    public readonly int MipmapCount;
    public readonly int Width;
    public readonly int Height;

    public TextureCompressionResult(int mipmapCount, int width, int height)
    {
        MipmapCount = mipmapCount;
        Width = width;
        Height = height;
    }
}

/// <summary>
/// Pluggable backend for generating mipmaps and compressing textures into DDS10 files.
/// </summary>
public interface ITextureCompressor
{
    /// <summary>
    /// Compresses a 2D (or 3D/array) source image to a DDS10 file at <paramref name="outputPath"/>.
    /// </summary>
    TextureCompressionResult Compress2D(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings);

    /// <summary>
    /// Compresses precomputed cubemap mip levels (6 faces per mip, RGBA32F) to a DDS10 cubemap file at <paramref name="outputPath"/>.
    /// </summary>
    TextureCompressionResult CompressCubeMap(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings, ReadOnlySpan<TextureMipLevel> mipLevels);
}

/// <summary>
/// Holds the active <see cref="ITextureCompressor"/> backend used by <c>TextureBaker</c>.
/// </summary>
public static class TextureCompressorRegistry
{
    /// <summary>
    /// Gets or sets the active texture compressor backend. Defaults to <see cref="BcEncoderTextureCompressor.Instance"/>.
    /// </summary>
    public static ITextureCompressor Default { get; set; } = BcEncoderTextureCompressor.Instance;
}
