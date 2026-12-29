using Ghost.AssetForge.Core.Bakers;
using Ghost.Core.Utilities;

namespace Ghost.Editor.Test;

[TestClass]
public class BcEncoderTextureCompressorTests
{
    private string _tempDir = string.Empty;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostBcEncTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void DefaultCompressor_IsBcEncoderTextureCompressor()
    {
        Assert.IsInstanceOfType<BcEncoderTextureCompressor>(TextureCompressorRegistry.Default);
    }

    [TestMethod]
    public unsafe void Compress2D_ProducesValidDds10_ForBc7Srgb_Bc5_Bc4_AndBc6h()
    {
        const int w = 8;
        const int h = 8;
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            rgba[i * 4] = (byte)(i * 3);
            rgba[i * 4 + 1] = 128;
            rgba[i * 4 + 2] = 255;
            rgba[i * 4 + 3] = (byte)(i % 2 == 0 ? 255 : 0);
        }

        fixed (byte* pRgba = rgba)
        {
            var input = new TextureCompressionInput((IntPtr)pRgba, w, h, 1, 8, 4, false);

            var bc7Path = Path.Combine(_tempDir, "bc7.dds");
            var bc7Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings { TextureType = TextureType.Default, IsSRGB = true },
                Advanced = new TextureBakeSettings.AdvancedSettings { CompressionLevel = TextureCompressionLevel.Low, GenerateMipmaps = true, StretchToPowerOfTwo = true },
            };
            var bc7Res = BcEncoderTextureCompressor.Instance.Compress2D(bc7Path, in input, bc7Settings);
            Assert.AreEqual(4, bc7Res.MipmapCount);
            AssertDds10(bc7Path, expectedDxgiFormat: 99, expectedMips: 4, expectedWidth: w, expectedHeight: h, isCube: false);

            var bc5Path = Path.Combine(_tempDir, "bc5.dds");
            var bc5Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings { TextureType = TextureType.Normal, IsSRGB = false },
                Advanced = new TextureBakeSettings.AdvancedSettings { CompressionLevel = TextureCompressionLevel.Low, GenerateMipmaps = false, StretchToPowerOfTwo = true },
            };
            var bc5Res = BcEncoderTextureCompressor.Instance.Compress2D(bc5Path, in input, bc5Settings);
            Assert.AreEqual(1, bc5Res.MipmapCount);
            AssertDds10(bc5Path, expectedDxgiFormat: 83, expectedMips: 1, expectedWidth: w, expectedHeight: h, isCube: false);

            var bc4Path = Path.Combine(_tempDir, "bc4.dds");
            var bc4Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings { TextureType = TextureType.SingleChannel, IsSRGB = false },
                Advanced = new TextureBakeSettings.AdvancedSettings { CompressionLevel = TextureCompressionLevel.Low, GenerateMipmaps = false, StretchToPowerOfTwo = true },
            };
            BcEncoderTextureCompressor.Instance.Compress2D(bc4Path, in input, bc4Settings);
            AssertDds10(bc4Path, expectedDxgiFormat: 80, expectedMips: 1, expectedWidth: w, expectedHeight: h, isCube: false);
        }

        var hdr = new float[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            hdr[i * 4] = 2.0f;
            hdr[i * 4 + 1] = 0.5f;
            hdr[i * 4 + 2] = 0.25f;
            hdr[i * 4 + 3] = 1.0f;
        }

        fixed (float* pHdr = hdr)
        {
            var hdrInput = new TextureCompressionInput((IntPtr)pHdr, w, h, 1, 32, 4, false);
            var bc6Path = Path.Combine(_tempDir, "bc6h.dds");
            var bc6Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings { TextureType = TextureType.Default, IsSRGB = false },
                Advanced = new TextureBakeSettings.AdvancedSettings { CompressionLevel = TextureCompressionLevel.Low, GenerateMipmaps = false, StretchToPowerOfTwo = true },
            };
            BcEncoderTextureCompressor.Instance.Compress2D(bc6Path, in hdrInput, bc6Settings);
            AssertDds10(bc6Path, expectedDxgiFormat: 95, expectedMips: 1, expectedWidth: w, expectedHeight: h, isCube: false);
        }
    }

    [TestMethod]
    public unsafe void CompressCubeMap_ProducesValidCubeDds10()
    {
        var mip0 = new float[6 * 4 * 4 * 4];
        var mip1 = new float[6 * 2 * 2 * 4];
        Array.Fill(mip0, 1.5f);
        Array.Fill(mip1, 1.5f);

        fixed (float* p0 = mip0)
        fixed (float* p1 = mip1)
        {
            var input = new TextureCompressionInput((IntPtr)p0, 4, 4, 1, 32, 4, true);
            var mips = new[]
            {
                new TextureMipLevel((IntPtr)p0, 4),
                new TextureMipLevel((IntPtr)p1, 2),
            };
            var settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings { TextureType = TextureType.Default, TextureShape = TextureShape.TextureCube, IsSRGB = false },
                Advanced = new TextureBakeSettings.AdvancedSettings { CompressionLevel = TextureCompressionLevel.Low },
            };

            var cubePath = Path.Combine(_tempDir, "cube.dds");
            var res = BcEncoderTextureCompressor.Instance.CompressCubeMap(cubePath, in input, settings, mips);
            Assert.AreEqual(2, res.MipmapCount);
            Assert.AreEqual(4, res.Width);
            AssertDds10(cubePath, expectedDxgiFormat: 95, expectedMips: 2, expectedWidth: 4, expectedHeight: 4, isCube: true);
        }
    }

    private static void AssertDds10(string path, uint expectedDxgiFormat, uint expectedMips, uint expectedWidth, uint expectedHeight, bool isCube)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.IsTrue(DDSUtility.TryParseDdsHeader(bytes, out var header, out var dxt10, out var dataOffset));
        Assert.IsTrue(dxt10.HasValue);
        Assert.AreEqual(expectedDxgiFormat, dxt10.Value.dxgiFormat);
        Assert.AreEqual(expectedMips, header.dwMipMapCount);
        Assert.AreEqual(expectedWidth, header.dwWidth);
        Assert.AreEqual(expectedHeight, header.dwHeight);
        if (isCube)
        {
            Assert.AreEqual(DDSUtility.RESOURCE_MISC_TEXTURECUBE, dxt10.Value.miscFlag & DDSUtility.RESOURCE_MISC_TEXTURECUBE);
        }

        Assert.IsGreaterThan((int)dataOffset, bytes.Length);
    }
}
