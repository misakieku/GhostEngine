using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using CommunityToolkit.HighPerformance;
using Ghost.Core.Graphics;
using Ghost.Core.Utilities;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

/// <summary>
/// Pure-C# MIT-licensed default <see cref="ITextureCompressor"/> backed by <c>BCnEncoder.Net</c>.
/// Supports BC4, BC5, BC6H (UF16), and BC7 with DDS10 headers and zero native dependencies.
/// </summary>
public sealed class BcEncoderTextureCompressor : ITextureCompressor
{
    private const uint DDS_FLAG_CAPS = 0x1;
    private const uint DDS_FLAG_HEIGHT = 0x2;
    private const uint DDS_FLAG_WIDTH = 0x4;
    private const uint DDS_FLAG_PIXELFORMAT = 0x1000;
    private const uint DDS_FLAG_MIPMAPCOUNT = 0x20000;
    private const uint DDS_FLAG_LINEARSIZE = 0x80000;
    private const uint DDS_CAPS_COMPLEX = 0x8;
    private const uint DDS_CAPS_TEXTURE = 0x1000;
    private const uint DDS_CAPS_MIPMAP = 0x400000;
    private const uint DDS_CAPS2_CUBEMAP_ALL_FACES = DDSUtility.DDSCAPS2_CUBEMAP | 0x0000FC00;
    private const uint DDPF_FOURCC = 0x4;

    private const uint DXGI_FORMAT_BC4_UNORM = 80;
    private const uint DXGI_FORMAT_BC5_UNORM = 83;
    private const uint DXGI_FORMAT_BC6H_UF16 = 95;
    private const uint DXGI_FORMAT_BC7_UNORM = 98;
    private const uint DXGI_FORMAT_BC7_UNORM_SRGB = 99;

    public static BcEncoderTextureCompressor Instance { get; } = new();

    private BcEncoderTextureCompressor()
    {
    }

    public TextureCompressionResult Compress2D(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings)
    {
        var isHdr = input.BitsPerChannel > 8;
        var format = SelectFormat(settings, isHdr, out var dxgiFormat, out var blockBytes);

        var encoder = CreateEncoder(format, settings.Advanced.CompressionLevel);

        if (isHdr)
        {
            return Compress2DHdr(outputPath, in input, settings, encoder, dxgiFormat, blockBytes);
        }

        return Compress2DLdr(outputPath, in input, settings, encoder, dxgiFormat, blockBytes);
    }

    public unsafe TextureCompressionResult CompressCubeMap(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings, ReadOnlySpan<TextureMipLevel> mipLevels)
    {
        var format = SelectFormat(settings, isHDR: true, out var dxgiFormat, out var blockBytes);
        var encoder = CreateEncoder(format, settings.Advanced.CompressionLevel);

        var maxCubeMips = mipLevels.Length;
        var w0 = mipLevels[0].Width;
        var pitch0 = ComputeMipSizeBytes(w0, w0, blockBytes);

        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteDds10Header(stream, w0, w0, maxCubeMips, pitch0, dxgiFormat, isCube: true);

        for (var face = 0; face < 6; face++)
        {
            for (var level = 0; level < maxCubeMips; level++)
            {
                var w = mipLevels[level].Width;
                var src = (float*)mipLevels[level].Data + face * w * w * input.ColorComponents;
                var pixels = new ColorRgbFloat[w * w];

                for (var i = 0; i < pixels.Length; i++)
                {
                    var offset = i * input.ColorComponents;
                    var r = src[offset];
                    var g = input.ColorComponents > 1 ? src[offset + 1] : r;
                    var b = input.ColorComponents > 2 ? src[offset + 2] : r;
                    if (settings.Basic.IsSRGB)
                    {
                        r = LinearToSrgbFloat(r);
                        g = LinearToSrgbFloat(g);
                        b = LinearToSrgbFloat(b);
                    }

                    pixels[i] = new ColorRgbFloat(r, g, b);
                }

                var encoded = encoder.EncodeToRawBytesHdr(new ReadOnlyMemory2D<ColorRgbFloat>(pixels, w, w), 0, out _, out _);
                stream.Write(encoded, 0, encoded.Length);
            }
        }

        return new TextureCompressionResult(maxCubeMips, w0, w0);
    }

    private static unsafe TextureCompressionResult Compress2DLdr(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings, BcEncoder encoder, uint dxgiFormat, uint blockBytes)
    {
        var srcWidth = input.Width;
        var srcHeight = input.Height;
        var isNormal = settings.Basic.TextureType == TextureType.Normal;
        var isSrgb = settings.Basic.IsSRGB && !isNormal;
        var srcPtr = (byte*)input.PixelData;

        var basePixels = new float[srcWidth * srcHeight * 4];
        for (var i = 0; i < srcWidth * srcHeight; i++)
        {
            var s = i * input.ColorComponents;
            var d = i * 4;
            var r = srcPtr[s] / 255f;
            var g = input.ColorComponents > 1 ? srcPtr[s + 1] / 255f : r;
            var b = input.ColorComponents > 2 ? srcPtr[s + 2] / 255f : r;
            var a = input.ColorComponents > 3 ? srcPtr[s + 3] / 255f : 1f;

            if (isSrgb)
            {
                r = SrgbToLinearFloat(r);
                g = SrgbToLinearFloat(g);
                b = SrgbToLinearFloat(b);
            }

            basePixels[d] = r;
            basePixels[d + 1] = g;
            basePixels[d + 2] = b;
            basePixels[d + 3] = a;
        }

        var (width, height) = ComputeTargetDimensions(srcWidth, srcHeight, (int)settings.Advanced.MaxSize, settings.Advanced.StretchToPowerOfTwo);
        if (width != srcWidth || height != srcHeight)
        {
            basePixels = ResizeBilinear(basePixels, srcWidth, srcHeight, width, height);
        }

        ApplyBorder(basePixels, width, height, settings);

        if (settings.Advanced.PremultiplyAlpha)
        {
            for (var i = 0; i < width * height; i++)
            {
                var d = i * 4;
                var a = basePixels[d + 3];
                basePixels[d] *= a;
                basePixels[d + 1] *= a;
                basePixels[d + 2] *= a;
            }
        }

        var mipCount = ComputeMipmapCount(width, height, settings);
        var pitch0 = ComputeMipSizeBytes(width, height, blockBytes);
        var refCoverage = settings.Advanced.ScaleAlphaForMipCoverage
            ? ComputeAlphaCoverage(basePixels, settings.Advanced.ScaleAlphaForMipCoverageThreshold / 255f)
            : 0f;

        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteDds10Header(stream, width, height, mipCount, pitch0, dxgiFormat, isCube: false);

        var curPixels = basePixels;
        var curW = width;
        var curH = height;

        for (var level = 0; level < mipCount; level++)
        {
            var levelPixels = curPixels;
            if (settings.Advanced.ScaleAlphaForMipCoverage && level > 0)
            {
                levelPixels = (float[])curPixels.Clone();
                ScaleAlphaToCoverage(levelPixels, refCoverage, settings.Advanced.ScaleAlphaForMipCoverageThreshold / 255f);
            }

            var encodedInput = new ColorRgba32[curW * curH];
            for (var i = 0; i < curW * curH; i++)
            {
                var s = i * 4;
                var r = levelPixels[s];
                var g = levelPixels[s + 1];
                var b = levelPixels[s + 2];
                var a = levelPixels[s + 3];

                if (isNormal)
                {
                    var nx = r * 2f - 1f;
                    var ny = g * 2f - 1f;
                    var nz = b * 2f - 1f;
                    var len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (len > 1e-6f)
                    {
                        var inv = 1f / len;
                        r = nx * inv * 0.5f + 0.5f;
                        g = ny * inv * 0.5f + 0.5f;
                        b = nz * inv * 0.5f + 0.5f;
                    }
                    else
                    {
                        r = 0.5f;
                        g = 0.5f;
                        b = 1f;
                    }
                }
                else if (isSrgb)
                {
                    r = LinearToSrgbFloat(r);
                    g = LinearToSrgbFloat(g);
                    b = LinearToSrgbFloat(b);
                }

                if (settings.Advanced.CutoutAlpha)
                {
                    var threshold = settings.Advanced.CutoutAlphaThreshold / 255f;
                    a = a >= threshold ? 1f : 0f;
                }

                encodedInput[i] = new ColorRgba32(FloatToByte(r), FloatToByte(g), FloatToByte(b), FloatToByte(a));
            }

            var encoded = encoder.EncodeToRawBytes(new ReadOnlyMemory2D<ColorRgba32>(encodedInput, curW, curH), 0, out _, out _);
            stream.Write(encoded, 0, encoded.Length);

            if (level + 1 < mipCount)
            {
                var nextW = Math.Max(1, curW >> 1);
                var nextH = Math.Max(1, curH >> 1);
                curPixels = DownsampleBox(curPixels, curW, curH, nextW, nextH);
                curW = nextW;
                curH = nextH;
            }
        }

        return new TextureCompressionResult(mipCount, width, height);
    }

    private static unsafe TextureCompressionResult Compress2DHdr(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings, BcEncoder encoder, uint dxgiFormat, uint blockBytes)
    {
        var srcWidth = input.Width;
        var srcHeight = input.Height;
        var srcPtr = (float*)input.PixelData;

        var basePixels = new float[srcWidth * srcHeight * 4];
        for (var i = 0; i < srcWidth * srcHeight; i++)
        {
            var s = i * input.ColorComponents;
            var d = i * 4;
            var r = srcPtr[s];
            var g = input.ColorComponents > 1 ? srcPtr[s + 1] : r;
            var b = input.ColorComponents > 2 ? srcPtr[s + 2] : r;
            var a = input.ColorComponents > 3 ? srcPtr[s + 3] : 1f;
            basePixels[d] = r;
            basePixels[d + 1] = g;
            basePixels[d + 2] = b;
            basePixels[d + 3] = a;
        }

        var (width, height) = ComputeTargetDimensions(srcWidth, srcHeight, (int)settings.Advanced.MaxSize, settings.Advanced.StretchToPowerOfTwo);
        if (width != srcWidth || height != srcHeight)
        {
            basePixels = ResizeBilinear(basePixels, srcWidth, srcHeight, width, height);
        }

        var mipCount = ComputeMipmapCount(width, height, settings);
        var pitch0 = ComputeMipSizeBytes(width, height, blockBytes);

        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteDds10Header(stream, width, height, mipCount, pitch0, dxgiFormat, isCube: false);

        var curPixels = basePixels;
        var curW = width;
        var curH = height;

        for (var level = 0; level < mipCount; level++)
        {
            var encodedInput = new ColorRgbFloat[curW * curH];
            for (var i = 0; i < curW * curH; i++)
            {
                var s = i * 4;
                encodedInput[i] = new ColorRgbFloat(curPixels[s], curPixels[s + 1], curPixels[s + 2]);
            }

            var encoded = encoder.EncodeToRawBytesHdr(new ReadOnlyMemory2D<ColorRgbFloat>(encodedInput, curW, curH), 0, out _, out _);
            stream.Write(encoded, 0, encoded.Length);

            if (level + 1 < mipCount)
            {
                var nextW = Math.Max(1, curW >> 1);
                var nextH = Math.Max(1, curH >> 1);
                curPixels = DownsampleBox(curPixels, curW, curH, nextW, nextH);
                curW = nextW;
                curH = nextH;
            }
        }

        return new TextureCompressionResult(mipCount, width, height);
    }

    private static BcEncoder CreateEncoder(CompressionFormat format, TextureCompressionLevel level)
    {
        var quality = level switch
        {
            TextureCompressionLevel.Low => CompressionQuality.Fast,
            TextureCompressionLevel.High => CompressionQuality.BestQuality,
            _ => CompressionQuality.Balanced,
        };

        var encoder = new BcEncoder(format)
        {
            OutputOptions =
            {
                GenerateMipMaps = false,
                Quality = quality,
                FileFormat = OutputFileFormat.Dds,
                DdsPreferDxt10Header = true,
            },
            Options =
            {
                IsParallel = true,
            },
        };

        return encoder;
    }

    private static CompressionFormat SelectFormat(TextureBakeSettings settings, bool isHDR, out uint dxgiFormat, out uint blockBytes)
    {
        if (isHDR)
        {
            dxgiFormat = DXGI_FORMAT_BC6H_UF16;
            blockBytes = 16;
            return CompressionFormat.Bc6U;
        }

        switch (settings.Basic.TextureType)
        {
            case TextureType.Normal:
                dxgiFormat = DXGI_FORMAT_BC5_UNORM;
                blockBytes = 16;
                return CompressionFormat.Bc5;
            case TextureType.SingleChannel:
                dxgiFormat = DXGI_FORMAT_BC4_UNORM;
                blockBytes = 8;
                return CompressionFormat.Bc4;
            default:
                dxgiFormat = settings.Basic.IsSRGB ? DXGI_FORMAT_BC7_UNORM_SRGB : DXGI_FORMAT_BC7_UNORM;
                blockBytes = 16;
                return CompressionFormat.Bc7;
        }
    }

    private static (int width, int height) ComputeTargetDimensions(int srcW, int srcH, int maxExtent, bool stretchToPow2)
    {
        if (stretchToPow2)
        {
            var maxDim = Math.Max(srcW, srcH);
            var pow2 = Math.Clamp(NearestPowerOfTwo(maxDim), 1, maxExtent);
            return (pow2, pow2);
        }

        if (srcW <= maxExtent && srcH <= maxExtent)
        {
            return (srcW, srcH);
        }

        if (srcW >= srcH)
        {
            return (maxExtent, Math.Max(1, (int)Math.Round(srcH * (maxExtent / (double)srcW))));
        }

        return (Math.Max(1, (int)Math.Round(srcW * (maxExtent / (double)srcH))), maxExtent);
    }

    private static int NearestPowerOfTwo(int value)
    {
        if (value <= 1)
        {
            return 1;
        }

        return 1 << (int)Math.Round(Math.Log2(value));
    }

    private static int ComputeMipmapCount(int width, int height, TextureBakeSettings settings)
    {
        if (!settings.Advanced.GenerateMipmaps)
        {
            return 1;
        }

        var full = (int)Math.Floor(Math.Log2(Math.Max(width, height))) + 1;
        if (settings.Advanced.MipmapLevelCount == 0)
        {
            return full;
        }

        return Math.Clamp((int)settings.Advanced.MipmapLevelCount, 1, full);
    }

    private static uint ComputeMipSizeBytes(int width, int height, uint blockBytes)
    {
        var bx = (uint)((width + 3) / 4);
        var by = (uint)((height + 3) / 4);
        return bx * by * blockBytes;
    }

    private static void WriteDds10Header(FileStream stream, int width, int height, int mipCount, uint pitch0, uint dxgiFormat, bool isCube)
    {
        var flags = DDS_FLAG_CAPS | DDS_FLAG_HEIGHT | DDS_FLAG_WIDTH | DDS_FLAG_PIXELFORMAT | DDS_FLAG_LINEARSIZE;
        var caps = DDS_CAPS_TEXTURE;
        if (mipCount > 1)
        {
            flags |= DDS_FLAG_MIPMAPCOUNT;
            caps |= DDS_CAPS_COMPLEX | DDS_CAPS_MIPMAP;
        }

        if (isCube)
        {
            caps |= DDS_CAPS_COMPLEX;
        }

        var header = new DDS_HEADER
        {
            dwSize = 124,
            dwFlags = flags,
            dwHeight = (uint)height,
            dwWidth = (uint)width,
            dwPitchOrLinearSize = pitch0,
            dwDepth = 1,
            dwMipMapCount = (uint)mipCount,
            dwCaps = caps,
            dwCaps2 = isCube ? DDS_CAPS2_CUBEMAP_ALL_FACES : 0u,
            ddspf = new DDS_PIXELFORMAT
            {
                dwSize = 32,
                dwFlags = DDPF_FOURCC,
                dwFourCC = DDSUtility.FOURCC_DX10,
            },
        };

        var dx10Header = new DDS_HEADER_DXT10
        {
            dxgiFormat = dxgiFormat,
            resourceDimension = 3,
            miscFlag = isCube ? DDSUtility.RESOURCE_MISC_TEXTURECUBE : 0u,
            arraySize = 1,
            miscFlags2 = 0,
        };

        var magic = DDSUtility.DDS_MAGIC;
        stream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref magic, 1)));
        stream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));
        stream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref dx10Header, 1)));
    }

    private static void ApplyBorder(float[] pixels, int width, int height, TextureBakeSettings settings)
    {
        float r, g, b, a;
        if (settings.Advanced.UseBorderColor)
        {
            var c = settings.Advanced.BorderColor;
            r = c.x;
            g = c.y;
            b = c.z;
            a = c.w;
        }
        else if (settings.Advanced.ZeroAlphaBorder)
        {
            r = 0f;
            g = 0f;
            b = 0f;
            a = 0f;
        }
        else
        {
            return;
        }

        for (var x = 0; x < width; x++)
        {
            SetPixel(pixels, width, x, 0, r, g, b, a);
            SetPixel(pixels, width, x, height - 1, r, g, b, a);
        }

        for (var y = 0; y < height; y++)
        {
            SetPixel(pixels, width, 0, y, r, g, b, a);
            SetPixel(pixels, width, width - 1, y, r, g, b, a);
        }
    }

    private static void SetPixel(float[] pixels, int width, int x, int y, float r, float g, float b, float a)
    {
        var d = (y * width + x) * 4;
        pixels[d] = r;
        pixels[d + 1] = g;
        pixels[d + 2] = b;
        pixels[d + 3] = a;
    }

    private static float[] ResizeBilinear(float[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new float[dstW * dstH * 4];
        var scaleX = srcW / (float)dstW;
        var scaleY = srcH / (float)dstH;

        for (var y = 0; y < dstH; y++)
        {
            var sy = (y + 0.5f) * scaleY - 0.5f;
            var y0 = Math.Clamp((int)MathF.Floor(sy), 0, srcH - 1);
            var y1 = Math.Clamp(y0 + 1, 0, srcH - 1);
            var fy = Math.Clamp(sy - y0, 0f, 1f);

            for (var x = 0; x < dstW; x++)
            {
                var sx = (x + 0.5f) * scaleX - 0.5f;
                var x0 = Math.Clamp((int)MathF.Floor(sx), 0, srcW - 1);
                var x1 = Math.Clamp(x0 + 1, 0, srcW - 1);
                var fx = Math.Clamp(sx - x0, 0f, 1f);

                var i00 = (y0 * srcW + x0) * 4;
                var i10 = (y0 * srcW + x1) * 4;
                var i01 = (y1 * srcW + x0) * 4;
                var i11 = (y1 * srcW + x1) * 4;
                var d = (y * dstW + x) * 4;

                for (var c = 0; c < 4; c++)
                {
                    var top = src[i00 + c] + (src[i10 + c] - src[i00 + c]) * fx;
                    var bot = src[i01 + c] + (src[i11 + c] - src[i01 + c]) * fx;
                    dst[d + c] = top + (bot - top) * fy;
                }
            }
        }

        return dst;
    }

    private static float[] DownsampleBox(float[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new float[dstW * dstH * 4];
        for (var y = 0; y < dstH; y++)
        {
            var y0 = Math.Min(y * 2, srcH - 1);
            var y1 = Math.Min(y0 + 1, srcH - 1);
            for (var x = 0; x < dstW; x++)
            {
                var x0 = Math.Min(x * 2, srcW - 1);
                var x1 = Math.Min(x0 + 1, srcW - 1);

                var i00 = (y0 * srcW + x0) * 4;
                var i10 = (y0 * srcW + x1) * 4;
                var i01 = (y1 * srcW + x0) * 4;
                var i11 = (y1 * srcW + x1) * 4;
                var d = (y * dstW + x) * 4;

                for (var c = 0; c < 4; c++)
                {
                    dst[d + c] = (src[i00 + c] + src[i10 + c] + src[i01 + c] + src[i11 + c]) * 0.25f;
                }
            }
        }

        return dst;
    }

    private static float ComputeAlphaCoverage(float[] pixels, float threshold, float scale = 1f)
    {
        var count = pixels.Length / 4;
        if (count == 0)
        {
            return 0f;
        }

        var passed = 0;
        for (var i = 0; i < count; i++)
        {
            if (pixels[i * 4 + 3] * scale >= threshold)
            {
                passed++;
            }
        }

        return passed / (float)count;
    }

    private static void ScaleAlphaToCoverage(float[] pixels, float targetCoverage, float threshold)
    {
        var lo = 0f;
        var hi = 4f;
        var bestScale = 1f;
        var bestDiff = MathF.Abs(ComputeAlphaCoverage(pixels, threshold, 1f) - targetCoverage);

        for (var iter = 0; iter < 12; iter++)
        {
            var mid = (lo + hi) * 0.5f;
            var cov = ComputeAlphaCoverage(pixels, threshold, mid);
            var diff = MathF.Abs(cov - targetCoverage);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestScale = mid;
            }

            if (cov < targetCoverage)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = Math.Clamp(pixels[i] * bestScale, 0f, 1f);
        }
    }

    private static float SrgbToLinearFloat(float c)
    {
        c = Math.Clamp(c, 0f, 1f);
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private static float LinearToSrgbFloat(float c)
    {
        c = Math.Clamp(c, 0f, 1f);
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
    }

    private static byte FloatToByte(float value)
    {
        return (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
    }
}
