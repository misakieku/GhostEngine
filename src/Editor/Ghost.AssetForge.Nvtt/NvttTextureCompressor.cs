using Ghost.AssetForge.Core.Bakers;
using Ghost.Nvtt;
using Misaki.HighPerformance.LowLevel;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.AssetForge.Nvtt;

/// <summary>
/// Optional NVIDIA Texture Tools 3 (NVTT3) CUDA-accelerated implementation of <see cref="ITextureCompressor"/>.
/// Kept in its own assembly so <c>Ghost.AssetForge.Core</c> has no dependency on <c>Ghost.Nvtt</c> or <c>nvtt.dll</c>.
/// </summary>
public sealed class NvttTextureCompressor : ITextureCompressor
{
    public static NvttTextureCompressor Instance { get; } = new();

    private NvttTextureCompressor()
    {
    }

    /// <summary>
    /// Registers <see cref="Instance"/> as <see cref="TextureCompressorRegistry.Default"/> if <c>nvtt.dll</c> can be loaded.
    /// </summary>
    public static bool TryRegisterIfAvailable()
    {
        if (!NativeLibrary.TryLoad("nvtt", typeof(NvttTextureCompressor).Assembly, null, out var handle))
        {
            return false;
        }

        NativeLibrary.Free(handle);
        TextureCompressorRegistry.Default = Instance;
        return true;
    }

    public unsafe TextureCompressionResult Compress2D(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings)
    {
        using var pSurface = new DisposablePtr<NvttSurface>(NvttSurface.Create());
        using var pCompOpts = new DisposablePtr<NvttCompressionOptions>(NvttCompressionOptions.Create());
        using var pOutOpts = new DisposablePtr<NvttOutputOptions>(NvttOutputOptions.Create());
        using var pCtx = new DisposablePtr<NvttContext>(NvttContext.Create());
        using var timing = new DisposablePtr<NvttTimingContext>(NvttTimingContext.Create(3));

        var inputFormat = input.ColorComponents == 1
            ? NvttInputFormat.NVTT_InputFormat_R_32F
            : input.BitsPerChannel > 8
                ? NvttInputFormat.NVTT_InputFormat_RGBA_32F
                : NvttInputFormat.NVTT_InputFormat_BGRA_8UB;

        var isNormal = settings.Basic.TextureType == TextureType.Normal;
        var isSignedNormalSurface = isNormal && inputFormat == NvttInputFormat.NVTT_InputFormat_BGRA_8UB;
        if (!pSurface.Get()->SetImageData(inputFormat, input.Width, input.Height, input.Depth, (void*)input.PixelData, isSignedNormalSurface, null))
        {
            throw new Exception("Failed to set image data for NVTT compression.");
        }

        if (isNormal)
        {
            pSurface.Get()->SetNormalMap(true);
        }

        if (input.ColorComponents > 1 && input.BitsPerChannel <= 8)
        {
            pSurface.Get()->Swizzle(2, 1, 0, 3, null);
        }

        var maxExtent = (int)settings.Advanced.MaxSize;
        if (settings.Advanced.StretchToPowerOfTwo)
        {
            pSurface.Get()->ResizeMakeSquare(maxExtent, NvttRoundMode.NVTT_RoundMode_ToNearestPowerOfTwo, NvttResizeFilter.NVTT_ResizeFilter_Box, null);
        }
        else if (pSurface.Get()->Width() > maxExtent || pSurface.Get()->Height() > maxExtent)
        {
            pSurface.Get()->ResizeMax(maxExtent, NvttRoundMode.NVTT_RoundMode_None, NvttResizeFilter.NVTT_ResizeFilter_Box, null);
        }

        if (settings.Advanced.UseBorderColor)
        {
            var c = settings.Advanced.BorderColor;
            pSurface.Get()->SetBorder(c.x, c.y, c.z, c.w, null);
        }
        else if (settings.Advanced.ZeroAlphaBorder)
        {
            pSurface.Get()->SetBorder(0f, 0f, 0f, 0f, null);
        }

        if (settings.Basic.IsSRGB)
        {
            pSurface.Get()->ToLinearFromSrgb(null);
        }

        if (settings.Advanced.PremultiplyAlpha)
        {
            pSurface.Get()->PremultiplyAlpha(null);
        }

        pCompOpts.Get()->SetFormat(SelectFormat(settings, input.BitsPerChannel > 8));
        pCompOpts.Get()->SetQuality(SelectQuality(settings.Advanced.CompressionLevel));

        if (settings.Advanced.CutoutAlpha)
        {
            pCompOpts.Get()->SetQuantization(false, false, true, settings.Advanced.CutoutAlphaThreshold);
        }

        pOutOpts.Get()->SetOutputHeader(true);
        pOutOpts.Get()->SetSrgbFlag(settings.Basic.IsSRGB);
        pOutOpts.Get()->SetContainer(NvttContainer.NVTT_Container_DDS10);
        pOutOpts.Get()->SetFileName(Encoding.UTF8.GetBytes(outputPath));

        var nvttFilter = SelectMipmapFilter(settings.Advanced.MipmapFilter);

        int mipmapCount;
        if (!settings.Advanced.GenerateMipmaps)
        {
            mipmapCount = 1;
        }
        else if (settings.Advanced.MipmapLevelCount == 0)
        {
            mipmapCount = pSurface.Get()->CountMipmaps(1);
        }
        else
        {
            mipmapCount = (int)settings.Advanced.MipmapLevelCount;
        }

        pCtx.Get()->SetCudaAcceleration(NvttApi.IsCudaSupported());

        pCtx.Get()->OutputHeader(pSurface.Get(), mipmapCount, pCompOpts.Get(), pOutOpts.Get());

        using var pMip = new DisposablePtr<NvttSurface>(pSurface.Get()->Clone());
        if (pMip.Get() == null)
        {
            throw new Exception("Failed to clone surface for mipmap generation.");
        }

        for (var level = 0; level < mipmapCount; level++)
        {
            if (settings.Advanced.ScaleAlphaForMipCoverage && level > 0)
            {
                var refCoverage = pMip.Get()->AlphaTestCoverage(settings.Advanced.ScaleAlphaForMipCoverageThreshold / 255f, 3);
                pMip.Get()->ScaleAlphaToCoverage(refCoverage, settings.Advanced.ScaleAlphaForMipCoverageThreshold / 255f, 3, null);
            }

            using var compressMip = new DisposablePtr<NvttSurface>(pMip.Get()->Clone());
            if (settings.Basic.IsSRGB)
            {
                compressMip.Get()->ToSrgb(null);
            }

            if (isSignedNormalSurface)
            {
                compressMip.Get()->PackNormals(0.5f, 0.5f, null);
            }

            if (!pCtx.Get()->Compress(compressMip.Get(), 0, level, pCompOpts.Get(), pOutOpts.Get()))
            {
                throw new Exception("Failed to compress mipmap.");
            }

            if (level + 1 < mipmapCount)
            {
                if (!pMip.Get()->BuildNextMipmapDefaults(nvttFilter, 1, null))
                {
                    throw new Exception("Failed to build next mipmap.");
                }
            }
        }

        return new TextureCompressionResult(mipmapCount, pSurface.Get()->Width(), pSurface.Get()->Height());
    }

    public unsafe TextureCompressionResult CompressCubeMap(string outputPath, in TextureCompressionInput input, TextureBakeSettings settings, ReadOnlySpan<TextureMipLevel> mipLevels)
    {
        using var pCompOpts = new DisposablePtr<NvttCompressionOptions>(NvttCompressionOptions.Create());
        using var pOutOpts = new DisposablePtr<NvttOutputOptions>(NvttOutputOptions.Create());
        using var pCtx = new DisposablePtr<NvttContext>(NvttContext.Create());

        pCompOpts.Get()->SetFormat(SelectFormat(settings, input.BitsPerChannel > 8));
        pCompOpts.Get()->SetQuality(SelectQuality(settings.Advanced.CompressionLevel));

        pOutOpts.Get()->SetOutputHeader(true);
        pOutOpts.Get()->SetSrgbFlag(settings.Basic.IsSRGB);
        pOutOpts.Get()->SetContainer(NvttContainer.NVTT_Container_DDS10);
        pOutOpts.Get()->SetFileName(Encoding.UTF8.GetBytes(outputPath));

        pCtx.Get()->SetCudaAcceleration(NvttApi.IsCudaSupported());

        var maxCubeMips = mipLevels.Length;
        var w0 = mipLevels[0].Width;

        if (!pCtx.Get()->OutputHeaderData(NvttTextureType.NVTT_TextureType_Cube, w0, w0, 1, maxCubeMips, false, pCompOpts.Get(), pOutOpts.Get()))
        {
            throw new Exception("Failed to output header for cube map.");
        }

        for (var face = 0; face < 6; face++)
        {
            for (var level = 0; level < maxCubeMips; level++)
            {
                using var faceSurf = new DisposablePtr<NvttSurface>(NvttSurface.Create());
                var w = mipLevels[level].Width;
                var faceSize = w * w * input.ColorComponents;
                var pSrcData = (float*)mipLevels[level].Data + face * faceSize;

                if (!faceSurf.Get()->SetImageData(NvttInputFormat.NVTT_InputFormat_RGBA_32F, w, w, 1, pSrcData, false, null))
                {
                    throw new Exception("Failed to set image data for NVTT compression.");
                }

                if (settings.Basic.IsSRGB)
                {
                    faceSurf.Get()->ToSrgb(null);
                }

                if (!pCtx.Get()->Compress(faceSurf.Get(), face, level, pCompOpts.Get(), pOutOpts.Get()))
                {
                    throw new Exception("Failed to compress cube map face.");
                }
            }
        }

        return new TextureCompressionResult(maxCubeMips, w0, w0);
    }

    private static NvttFormat SelectFormat(TextureBakeSettings settings, bool isHDR)
        => isHDR
            ? NvttFormat.NVTT_Format_BC6U
            : settings.Basic.TextureType switch
            {
                TextureType.Normal => NvttFormat.NVTT_Format_BC5,
                TextureType.SingleChannel => NvttFormat.NVTT_Format_BC4,
                _ => NvttFormat.NVTT_Format_BC7,
            };

    private static NvttQuality SelectQuality(TextureCompressionLevel level)
        => level switch
        {
            TextureCompressionLevel.Low => NvttQuality.NVTT_Quality_Fastest,
            TextureCompressionLevel.High => NvttQuality.NVTT_Quality_Production,
            _ => NvttQuality.NVTT_Quality_Normal,
        };

    private static NvttMipmapFilter SelectMipmapFilter(MipmapFilter filter)
        => filter switch
        {
            MipmapFilter.Box => NvttMipmapFilter.NVTT_MipmapFilter_Box,
            MipmapFilter.Triangle => NvttMipmapFilter.NVTT_MipmapFilter_Triangle,
            MipmapFilter.MitchellNetravali => NvttMipmapFilter.NVTT_MipmapFilter_Mitchell,
            _ => NvttMipmapFilter.NVTT_MipmapFilter_Kaiser,
        };
}
