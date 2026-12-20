using Ghost.Core;
using Ghost.Core.Utilities;
using Ghost.StbI;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

public enum TextureType : uint
{
    Default,
    Normal,
    SingleChannel
}

public enum TextureShape : uint
{
    Texture2D,
    Texture3D,
    TextureCube
}

public enum TextureSize : uint
{
    Size256 = 256,
    Size512 = 512,
    Size1024 = 1024,
    Size2048 = 2048,
    Size4096 = 4096,
    Size8192 = 8192
}

public enum TextureCompressionLevel : uint
{
    Low,
    Normal,
    High
}

public enum MipmapFilter : uint
{
    Box,
    Triangle,
    Kaiser,
    MitchellNetravali
}

public enum TextureStreamingMode : uint
{
    Auto,
    Virtual,
    Resident
}

public enum NormalMapFormat : uint
{
    DirectX,
    OpenGL
}

public class TextureBakeSettings : IBakeSettings
{
    public class BasicSettings
    {
        public TextureType TextureType { get; set; } = TextureType.Default;

        public TextureShape TextureShape { get; set; } = TextureShape.Texture2D;

        [ShowWhen(nameof(TextureShape), TextureShape.Texture3D)]
        public int Columns { get; set; } = 1;

        [ShowWhen(nameof(TextureShape), TextureShape.Texture3D)]
        public int Rows { get; set; } = 1;

        [ShowWhen(nameof(TextureShape), TextureShape.Texture3D)]
        public int Depth { get; set; } = 1;

        [ShowWhen(nameof(TextureType), TextureType.Default)]
        public bool IsSRGB { get; set; } = true;

        [ShowWhen(nameof(TextureType), TextureType.Normal)]
        public NormalMapFormat NormalFormat { get; set; } = NormalMapFormat.DirectX;
    }

    public class AdvancedSettings
    {
        public TextureSize MaxSize { get; set; } = TextureSize.Size2048;

        public bool StretchToPowerOfTwo { get; set; } = true;

        public bool GenerateMipmaps { get; set; } = true;

        [ShowWhen(nameof(GenerateMipmaps), true)]
        public uint MipmapLevelCount { get; set; } = 0; // 0 means generate full mipmap levels.

        public bool PremultiplyAlpha { get; set; } = false;

        public MipmapFilter MipmapFilter { get; set; } = MipmapFilter.Kaiser;

        public TextureCompressionLevel CompressionLevel { get; set; } = TextureCompressionLevel.Normal;

        public bool UseBorderColor { get; set; } = false;

        [ShowWhen(nameof(UseBorderColor), true)]
        public float4 BorderColor { get; set; } = new float4(0, 0, 0, 0);

        public bool ZeroAlphaBorder { get; set; } = false;

        public bool CutoutAlpha { get; set; } = false;

        [ShowWhen(nameof(CutoutAlpha), true)]
        [Slider(0, 255)]
        public byte CutoutAlphaThreshold { get; set; } = 127;

        public bool ScaleAlphaForMipCoverage { get; set; } = false;

        [ShowWhen(nameof(ScaleAlphaForMipCoverage), true)]
        [Slider(0, 255)]
        public byte ScaleAlphaForMipCoverageThreshold { get; set; } = 127;

        public int4 CustomChannelMapping { get; set; } = new int4(0, 1, 2, 3); // Default mapping: R=0, G=1, B=2, A=3

        public TextureStreamingMode StreamingMode { get; set; } = TextureStreamingMode.Auto;

        [ShowWhen(nameof(StreamingMode), TextureStreamingMode.Auto)]
        public TextureSize MinVirtualSize { get; set; } = TextureSize.Size512;
    }

    public const int VERSION = 1;

    public int Version { get; set; } = VERSION;

    public BasicSettings Basic { get; set; } = new BasicSettings();

    public AdvancedSettings Advanced { get; set; } = new AdvancedSettings();
}

internal struct TextureInfo
{
    public IntPtr pixelData;
    public int width;
    public int height;
    public int depth;
    public int bitsPerChannel;
    public int colorComponents;
    public bool isCube;
}

[AssetBaker(Extensions = [".png", ".jpg", ".jpeg", ".tga", ".bmp", ".hdr"], Type = AssetType.Texture, SettingsType = typeof(TextureBakeSettings), SettingsVersion = TextureBakeSettings.VERSION)]
internal partial class TextureBaker : IAssetBaker
{
    private static TextureDimension GetTextureDimension(TextureBakeSettings settings)
    {
        if (settings.Basic.TextureShape == TextureShape.TextureCube)
        {
            return TextureDimension.TextureCube;
        }

        if (settings.Basic.Columns > 1 && settings.Basic.Rows > 1)
        {
            if (settings.Basic.Depth > 1)
            {
                return TextureDimension.Texture3D;
            }
            return TextureDimension.Texture2DArray;
        }

        if (settings.Basic.Columns == 1 && settings.Basic.Rows == 1)
        {
            if (settings.Basic.Depth == 6)
            {
                return TextureDimension.TextureCube;
            }
            else if (settings.Basic.Depth > 6 && settings.Basic.Depth % 6 == 0)
            {
                return TextureDimension.TextureCubeArray;
            }
        }

        return TextureDimension.Texture2D;
    }

    private static unsafe void SwizzleChannels<T>(T* pixelData, int width, int height, int4 channelMapping)
        where T : unmanaged
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixelIndex = (y * width + x) * 4;
                var r = pixelData[pixelIndex + channelMapping.x];
                var g = pixelData[pixelIndex + channelMapping.y];
                var b = pixelData[pixelIndex + channelMapping.z];
                var a = pixelData[pixelIndex + channelMapping.w];
                pixelData[pixelIndex] = r;
                pixelData[pixelIndex + 1] = g;
                pixelData[pixelIndex + 2] = b;
                pixelData[pixelIndex + 3] = a;
            }
        }
    }

    internal static unsafe void FlipGreenChannel(byte* pixelData, int width, int height)
    {
        var count = width * height * 4;
        for (var i = 1; i < count; i += 4)
        {
            pixelData[i] = (byte)(255 - pixelData[i]);
        }
    }

    internal static unsafe void FlipGreenChannel(float* pixelData, int width, int height)
    {
        var count = width * height * 4;
        for (var i = 1; i < count; i += 4)
        {
            pixelData[i] = 1.0f - pixelData[i];
        }
    }

    private static unsafe TextureInfo GetImageInfo(string sourcePath, TextureBakeSettings settings)
    {
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(sourcePath);

        try
        {
            var ext = Path.GetExtension(sourcePath);
            var isCube = settings.Basic.TextureShape == TextureShape.TextureCube;

            int imageWidth, imageHeight, colorComponents;
            bool isFloat;
            void* pPixels;

            fixed (byte* ptr = nameBytes)
            {
                var pName = (sbyte*)ptr;
                var bitsPerChannel = StbIApi.Is16Bit(pName) > 0 ? 16 : 8;
                isFloat = isCube || bitsPerChannel > 8;

                if (isFloat)
                {
                    pPixels = StbIApi.Loadf(pName, &imageWidth, &imageHeight, &colorComponents, 4);
                }
                else
                {
                    pPixels = StbIApi.Load(pName, &imageWidth, &imageHeight, &colorComponents, 4);
                }
            }

            if (pPixels == null)
            {
                throw new Exception($"Failed to decode image using StbIApi: {sourcePath}");
            }

            if (!settings.Advanced.CustomChannelMapping.Equals(new int4(0, 1, 2, 3)))
            {
                if (math.any(settings.Advanced.CustomChannelMapping > 3) || math.any(settings.Advanced.CustomChannelMapping < 0))
                {
                    throw new ArgumentException("Invalid custom channel mapping. All values must be between 0 and 3.");
                }

                if (isFloat)
                {
                    SwizzleChannels((float*)pPixels, imageWidth, imageHeight, settings.Advanced.CustomChannelMapping);
                }
                else
                {
                    SwizzleChannels((byte*)pPixels, imageWidth, imageHeight, settings.Advanced.CustomChannelMapping);
                }
            }

            if (settings.Basic.TextureType == TextureType.Normal && settings.Basic.NormalFormat == NormalMapFormat.OpenGL)
            {
                if (isFloat)
                {
                    FlipGreenChannel((float*)pPixels, imageWidth, imageHeight);
                }
                else
                {
                    FlipGreenChannel((byte*)pPixels, imageWidth, imageHeight);
                }
            }

            return new TextureInfo
            {
                pixelData = (IntPtr)pPixels,
                width = imageWidth,
                height = imageHeight,
                depth = 1,
                bitsPerChannel = isFloat ? 32 : 8,
                colorComponents = 4, // Forced 4 channels in stbi call
                isCube = isCube,
            };
        }
        catch (Exception ex)
        {
            throw new Exception($"Failed to load image info: {ex.Message}", ex);
        }
    }

    public async Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
    {
        if (settings is not TextureBakeSettings textureSettings)
        {
            throw new ArgumentException("Invalid settings type. Expected TextureBakeSettings.", nameof(settings));
        }

        var info = GetImageInfo(src, textureSettings);

        try
        {
            var (tempFilePath, mipCount, finalWidth, finalHeight) = await GenerateMipAndCompressAsync(info, textureSettings, cancellationToken).ConfigureAwait(false);

            try
            {
                var dimension = GetTextureDimension(textureSettings);
                using var ddsStream = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

                var bakeAsVirtual = false;
                uint dxgiFormat = 0;
                uint arraySize = dimension == TextureDimension.TextureCube ? 6u : 1u;
                if (DDSUtility.TryParseDdsHeader(ddsStream, ddsStream.Length, out var ddsHeader, out var dxt10, out _))
                {
                    dxgiFormat = ResolveDxgiFormatFromDds(in ddsHeader, in dxt10);
                    if (dxt10.HasValue && dxt10.Value.arraySize > 0)
                    {
                        arraySize = dimension == TextureDimension.TextureCube ? dxt10.Value.arraySize * 6u : dxt10.Value.arraySize;
                    }
                    bakeAsVirtual = ShouldBakeAsVirtualTexture(textureSettings, (uint)finalWidth, (uint)finalHeight, dimension, dxgiFormat);
                }

                ddsStream.Position = 0;

                if (bakeAsVirtual)
                {
                    ctx.OutputAssetType = AssetType.VirtualTexture;
                    ctx.CompressOutput = false;
                    var ddsBytes = new byte[ddsStream.Length];
                    await ddsStream.ReadExactlyAsync(ddsBytes, cancellationToken).ConfigureAwait(false);
                    WriteTiledVirtualTextureFromDds(ddsBytes, dst, dimension, (uint)info.bitsPerChannel, (uint)info.colorComponents, out var texHeader, out var vtHeader);
                    ctx.SetAssetHeader(in texHeader, in vtHeader);
                }
                else
                {
                    ctx.OutputAssetType = AssetType.Texture;
                    ctx.CompressOutput = true;
                    var header = new TextureContentHeader
                    {
                        width = (uint)finalWidth,
                        height = (uint)finalHeight,
                        bpc = (uint)info.bitsPerChannel,
                        colorComponents = (uint)info.colorComponents,
                        mipLevels = (uint)mipCount,
                        dimension = dimension,
                        dxgiFormat = dxgiFormat,
                        arraySize = arraySize
                    };

                    ctx.SetAssetHeader(in header);

                    // Write pure DDS bulk payload
                    await ddsStream.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                if (File.Exists(tempFilePath))
                {
                    try { File.Delete(tempFilePath); } catch { }
                }
            }
        }
        finally
        {
            // Free the decoded pixels
            unsafe { StbIApi.ImageFree((void*)info.pixelData); }
        }
    }
}
