using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.AssetForge.Core.Bakers;

internal partial class TextureBaker
{
    private static async Task<(string tempFilePath, int mipmapCount, int width, int height)> GenerateMipAndCompressAsync(
        TextureInfo textureInfo, TextureBakeSettings settings, CancellationToken cancellationToken)
    {
        var tempFilePath = Path.GetTempFileName();

        UnsafeArray<MipLevel> mipLevels = default;
        var isHdrCube = textureInfo.isCube;
        try
        {
            if (isHdrCube)
            {
                int maxCubeMips;
                int edge;
                UnsafeArray<float> baseCubeData;
                unsafe
                {
                    var maxExtent = (int)settings.Advanced.MaxSize;
                    var targetEdge = 1 << (int)Math.Round(Math.Log2(textureInfo.width / 4.0));
                    edge = Math.Clamp(targetEdge, 1, maxExtent);
                    maxCubeMips = (int)Math.Floor(Math.Log2(edge)) + 1;

                    var pixelsPerFace = edge * edge;
                    var faceSize = pixelsPerFace * textureInfo.colorComponents;
                    baseCubeData = new UnsafeArray<float>(faceSize * 6, AllocationHandle.TLSF);

                    ProjectEquirectangularToCubemap((float*)textureInfo.pixelData, textureInfo.width, textureInfo.height, (float*)baseCubeData.GetUnsafePtr(), edge, textureInfo.colorComponents);
                }

                mipLevels = await GenerateMipHDRIsync(textureInfo, baseCubeData, edge, maxCubeMips).ConfigureAwait(false);
                baseCubeData.Dispose();
            }

            var input = new TextureCompressionInput(textureInfo.pixelData, textureInfo.width, textureInfo.height, textureInfo.depth, textureInfo.bitsPerChannel, textureInfo.colorComponents, textureInfo.isCube);
            var compressor = TextureCompressorRegistry.Default;
            TextureCompressionResult result;

            if (isHdrCube)
            {
                var mipViews = new TextureMipLevel[mipLevels.Length];
                unsafe
                {
                    for (var i = 0; i < mipLevels.Length; i++)
                    {
                        mipViews[i] = new TextureMipLevel((IntPtr)mipLevels[i].data.GetUnsafePtr(), mipLevels[i].width);
                    }
                }

                result = compressor.CompressCubeMap(tempFilePath, in input, settings, mipViews);
            }
            else
            {
                result = compressor.Compress2D(tempFilePath, in input, settings);
            }

            return (tempFilePath, result.MipmapCount, result.Width, result.Height);
        }
        finally
        {
            if (mipLevels.IsCreated)
            {
                for (var i = 0; i < mipLevels.Length; i++)
                {
                    mipLevels[i].data.Dispose();
                }

                mipLevels.Dispose();
            }
        }
    }
}
