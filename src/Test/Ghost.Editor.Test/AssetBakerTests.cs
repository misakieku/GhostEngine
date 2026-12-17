using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using System.Text.Json;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class AssetBakerTests
{
    private string _tempDir = "";
    private BakerRegistry _bakerRegistry = null!;
    private ProjectService _projectService = null!;
    private BakeService _bakeService = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostAssetBakerTest_" + Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempDir);

        _bakerRegistry = new BakerRegistry();

        _projectService = new ProjectService(_bakerRegistry);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch { }
        }
    }

    [TestMethod]
    public void TestMetadataPolymorphicSerialization()
    {
        var originalMetadata = new AssetMetadata
        {
            Id = Guid.NewGuid(),
            Type = AssetType.Texture,
            Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings
                {
                    TextureType = TextureType.Default,
                    TextureShape = TextureShape.Texture2D,
                    IsSRGB = true
                },
                Advanced = new TextureBakeSettings.AdvancedSettings
                {
                    GenerateMipmaps = true,
                    MipmapFilter = MipmapFilter.Kaiser,
                    CompressionLevel = TextureCompressionLevel.High
                }
            }
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        // Serialize
        var json = JsonSerializer.Serialize(originalMetadata, options);
        StringAssert.Contains(json, "\"Type\": \"Texture\"");
        StringAssert.Contains(json, "\"GenerateMipmaps\": true");

        // Deserialize
        var deserialized = JsonSerializer.Deserialize<AssetMetadata>(json, options);
        Assert.IsNotNull(deserialized);
        Assert.AreEqual(originalMetadata.Id, deserialized.Id);
        Assert.AreEqual(originalMetadata.Type, deserialized.Type);
        Assert.IsNotNull(deserialized.Settings);
        Assert.IsInstanceOfType(deserialized.Settings, typeof(TextureBakeSettings));

        var texSettings = (TextureBakeSettings)deserialized.Settings;
        Assert.AreEqual(TextureType.Default, texSettings.Basic.TextureType);
        Assert.AreEqual(TextureShape.Texture2D, texSettings.Basic.TextureShape);
        Assert.IsTrue(texSettings.Basic.IsSRGB);
        Assert.IsTrue(texSettings.Advanced.GenerateMipmaps);
        Assert.AreEqual(MipmapFilter.Kaiser, texSettings.Advanced.MipmapFilter);
        Assert.AreEqual(TextureCompressionLevel.High, texSettings.Advanced.CompressionLevel);
    }

    [TestMethod]
    public async Task TestDuplicateAssetNameReturnsFailedResult()
    {
        // Set up project
        var projectDir = Path.Combine(_tempDir, "MyProject");
        _projectService.CreateProject(projectDir, "MyProject");
        _bakeService = new BakeService(_projectService.GetContext(), _bakerRegistry);

        var assetDir = _projectService.AssetDirectories[0];
        var texDir = Path.Combine(assetDir, "Textures");
        Directory.CreateDirectory(texDir);

        // Create duplicate names (same key: Textures/skybox) with different extensions
        File.WriteAllText(Path.Combine(texDir, "skybox.png"), "dummy");
        File.WriteAllText(Path.Combine(texDir, "skybox.tga"), "dummy");

        // Write default metadata files
        var meta1 = new AssetMetadata { Type = AssetType.Texture, Settings = new TextureBakeSettings() };
        _projectService.SaveMetadata(Path.Combine(texDir, "skybox.png.meta"), meta1);
        _projectService.SaveMetadata(Path.Combine(texDir, "skybox.tga.meta"), meta1);

        // Run bake pipeline: duplicates are detected in a pre-scan, nothing is baked,
        // and the result reports every duplicated asset as failed (no exception thrown).
        var result = await _bakeService.BakeProjectAsync();

        Assert.AreEqual(2, result.Total);
        Assert.AreEqual(2, result.Failed);
        Assert.AreEqual(0, result.Succeeded);
        Assert.AreEqual(0, result.Skipped);
        Assert.HasCount(2, result.FailedAssets);
        Assert.Contains("Textures/skybox", result.FailedAssets[0]);
    }

    [TestMethod]
    public async Task TestBakeIncrementalLogic()
    {
        var projectDir = Path.Combine(_tempDir, "IncrementalProject");
        _projectService.CreateProject(projectDir, "IncrementalProject");
        _bakeService = new BakeService(_projectService.GetContext(), _bakerRegistry);

        var assetDir = _projectService.AssetDirectories[0];
        var cacheDir = _projectService.CacheDirectory;

        // Clear pre-created dummy assets to only test our file
        foreach (var dir in Directory.GetDirectories(assetDir))
        {
            Directory.Delete(dir, true);
        }

        var texDir = Path.Combine(assetDir, "Textures");
        Directory.CreateDirectory(texDir);

        var pngPath = Path.Combine(texDir, "test.png");
        // TextureBaker reads image info. For StbI/GetImageInfo not to fail, we write a valid 1x1 pixel PNG file:
        byte[] minimalPng = {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53,
            0xDE, 0x00, 0x00, 0x00, 0x0C, 0x49, 0x44, 0x41, 0x54, 0x08, 0xD7, 0x63, 0xF8, 0xCF, 0xC0, 0x00,
            0x00, 0x03, 0x01, 0x01, 0x00, 0x18, 0xDD, 0x8D, 0xB0, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
            0x44, 0xAE, 0x42, 0x60, 0x82
        };
        await File.WriteAllBytesAsync(pngPath, minimalPng);

        var meta = new AssetMetadata
        {
            Type = AssetType.Texture,
            Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings
                {
                    TextureType = TextureType.Default,
                    TextureShape = TextureShape.Texture2D,
                    IsSRGB = true
                },
                Advanced = new TextureBakeSettings.AdvancedSettings
                {
                    GenerateMipmaps = false,
                    CompressionLevel = TextureCompressionLevel.Low
                }
            }
        };
        _projectService.SaveMetadata(pngPath + ".meta", meta);

        // Run first bake
        await _bakeService.BakeProjectAsync();

        var cachedFile = Path.Combine(cacheDir, "Textures", "test");
        Assert.IsTrue(File.Exists(cachedFile), "Cache file should exist after bake.");
        var firstWriteTime = File.GetLastWriteTimeUtc(cachedFile);

        // Run second bake immediately without modification
        await _bakeService.BakeProjectAsync();
        var secondWriteTime = File.GetLastWriteTimeUtc(cachedFile);
        Assert.AreEqual(firstWriteTime, secondWriteTime, "Bake should be skipped and cache time unchanged.");

        // Modify source file slightly and bake again
        await Task.Delay(100); // Ensure timestamp difference
        await File.WriteAllBytesAsync(pngPath, minimalPng); // rewrite source
        await _bakeService.BakeProjectAsync();
        var thirdWriteTime = File.GetLastWriteTimeUtc(cachedFile);
        Assert.AreNotEqual(firstWriteTime, thirdWriteTime, "Bake should execute again when source file is modified.");
    }

    [TestMethod]
    public async Task TestBakeFailure_CleansUpCacheFile_DoesNotLeave16ByteFile()
    {
        var projectDir = Path.Combine(_tempDir, "FailedBakeProject");
        _projectService.CreateProject(projectDir, "FailedBakeProject");
        _bakeService = new BakeService(_projectService.GetContext(), _bakerRegistry);

        var assetDir = _projectService.AssetDirectories[0];
        var cacheDir = _projectService.CacheDirectory;

        foreach (var dir in Directory.GetDirectories(assetDir))
        {
            Directory.Delete(dir, true);
        }

        var meshDir = Path.Combine(assetDir, "Meshes");
        Directory.CreateDirectory(meshDir);

        // Write an invalid/empty OBJ file that will cause MeshBaker to throw
        var objPath = Path.Combine(meshDir, "corrupt.obj");
        await File.WriteAllTextAsync(objPath, "# empty obj file with no geometry");

        var meta = new AssetMetadata
        {
            Type = AssetType.Mesh,
            Settings = new MeshBakeSettings()
        };
        _projectService.SaveMetadata(objPath + ".meta", meta);

        var result = await _bakeService.BakeProjectAsync();
        Assert.AreEqual(1, result.Failed, "Corrupt asset should fail to bake.");

        var cachedFile = Path.Combine(cacheDir, "Meshes", "corrupt");
        var tempFile = cachedFile + ".tmp";
        Assert.IsFalse(File.Exists(cachedFile), "Cache file should NOT be left behind on failed bake.");
        Assert.IsFalse(File.Exists(tempFile), "Temporary cache file should NOT be left behind on failed bake.");
    }

    [TestMethod]
    public async Task TestBake_When16ByteCorruptFileExists_DoesNotSkipAndRebakes()
    {
        var projectDir = Path.Combine(_tempDir, "RebakeCorrupt16ByteProject");
        _projectService.CreateProject(projectDir, "RebakeCorrupt16ByteProject");
        _bakeService = new BakeService(_projectService.GetContext(), _bakerRegistry);

        var assetDir = _projectService.AssetDirectories[0];
        var cacheDir = _projectService.CacheDirectory;

        foreach (var dir in Directory.GetDirectories(assetDir))
        {
            Directory.Delete(dir, true);
        }

        var texDir = Path.Combine(assetDir, "Textures");
        Directory.CreateDirectory(texDir);

        var pngPath = Path.Combine(texDir, "valid.png");
        byte[] minimalPng = {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53,
            0xDE, 0x00, 0x00, 0x00, 0x0C, 0x49, 0x44, 0x41, 0x54, 0x08, 0xD7, 0x63, 0xF8, 0xCF, 0xC0, 0x00,
            0x00, 0x03, 0x01, 0x01, 0x00, 0x18, 0xDD, 0x8D, 0xB0, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
            0x44, 0xAE, 0x42, 0x60, 0x82
        };
        await File.WriteAllBytesAsync(pngPath, minimalPng);

        var meta = new AssetMetadata
        {
            Type = AssetType.Texture,
            Settings = new TextureBakeSettings
            {
                Basic = new TextureBakeSettings.BasicSettings
                {
                    TextureType = TextureType.Default,
                    TextureShape = TextureShape.Texture2D,
                    IsSRGB = true
                },
                Advanced = new TextureBakeSettings.AdvancedSettings
                {
                    GenerateMipmaps = false,
                    CompressionLevel = TextureCompressionLevel.Low
                }
            }
        };
        _projectService.SaveMetadata(pngPath + ".meta", meta);

        // Pre-create a 16-byte CacheFileHeader in the cache location with a future timestamp
        var cachedDir = Path.Combine(cacheDir, "Textures");
        Directory.CreateDirectory(cachedDir);
        var cachedFile = Path.Combine(cachedDir, "valid");

        var baker = _bakerRegistry.GetBaker(".png")!;
        var settingsType = _bakerRegistry.GetSettingsType(".png")!;
        var header = new CacheFileHeader
        {
            bakerVersion = CacheFileHeader.ComputeBakerVersion(baker.GetType(), settingsType)
        };
        using (var fs = new FileStream(cachedFile, FileMode.Create, FileAccess.Write))
        {
            header.WriteTo(fs);
        }
        Assert.AreEqual(16, new FileInfo(cachedFile).Length);
        File.SetLastWriteTimeUtc(cachedFile, DateTime.UtcNow.AddHours(1));

        // Baking must NOT skip this 16-byte invalid file; it must detect it has no payload and rebake
        var result = await _bakeService.BakeProjectAsync();
        Assert.AreEqual(1, result.Total);
        Assert.AreEqual(1, result.Succeeded, "Should have rebaked the asset.");
        Assert.AreEqual(0, result.Skipped, "Should NOT have skipped the 16-byte corrupt file.");
        Assert.IsGreaterThan(16L, new FileInfo(cachedFile).Length, "Cache file should contain actual baked payload.");
    }

    private sealed class PerAssetCompressionTestBaker : IAssetBaker
    {
        public bool CompressOutput => true;

        public Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
        {
            var mode = File.ReadAllText(src).Trim();
            var skipPackCompression = mode.Contains("skip-primary", StringComparison.OrdinalIgnoreCase);
            if (skipPackCompression)
            {
                ctx.CompressOutput = false;
            }

            var payload = new byte[256];
            Array.Fill(payload, (byte)'A');
            dst.Write(payload);

            using (var subInherited = ctx.AddSubAsset("inherited", AssetType.Texture))
            {
                subInherited.Write(payload);
            }

            using (var subForcedUncompressed = ctx.AddSubAsset("uncompressed", AssetType.Texture, compressOutput: false))
            {
                subForcedUncompressed.Write(payload);
            }

            using (var subForcedCompressed = ctx.AddSubAsset("compressed", AssetType.Texture, compressOutput: true))
            {
                subForcedCompressed.Write(payload);
            }

            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task TestPerAssetAndSubAssetCompressionOverride()
    {
        var registry = new BakerRegistry(autoDiscover: false);
        registry.Register<PerAssetCompressionTestBaker>(AssetType.Texture, typeof(TextureBakeSettings), TextureBakeSettings.VERSION, ".vttest");

        var projectService = new ProjectService(registry);
        var projectDir = Path.Combine(_tempDir, "PerAssetCompressionProject");
        projectService.CreateProject(projectDir, "PerAssetCompressionProject");
        projectService.CurrentProject!.BakeSettings.Compression = CompressionMethod.Zstd;

        var assetDir = projectService.AssetDirectories[0];
        foreach (var dir in Directory.GetDirectories(assetDir))
        {
            Directory.Delete(dir, true);
        }

        var texturesDir = Path.Combine(assetDir, "Textures");
        Directory.CreateDirectory(texturesDir);

        var compressedSrc = Path.Combine(texturesDir, "regular.vttest");
        var uncompressedSrc = Path.Combine(texturesDir, "virtual.vttest");
        await File.WriteAllTextAsync(compressedSrc, "compress-primary");
        await File.WriteAllTextAsync(uncompressedSrc, "skip-primary");

        var bakeService = new BakeService(projectService.GetContext(), registry);
        var bakeResult = await bakeService.BakeProjectAsync();
        Assert.AreEqual(2, bakeResult.Succeeded);

        var packService = new PackService(projectService.GetContext(), registry);
        await packService.PackProjectAsync();

        var manifest = await Manifest.LoadFromDiskAsync(Path.Combine(projectService.BuildDirectory, "manifest.json"));

        Assert.AreEqual(CompressionMethod.Zstd, manifest.Assets["Textures/regular"].Compression);
        Assert.AreEqual(CompressionMethod.Zstd, manifest.Assets["Textures/regular#inherited"].Compression);
        Assert.AreEqual(CompressionMethod.None, manifest.Assets["Textures/regular#uncompressed"].Compression);
        Assert.AreEqual(CompressionMethod.Zstd, manifest.Assets["Textures/regular#compressed"].Compression);

        Assert.AreEqual(CompressionMethod.None, manifest.Assets["Textures/virtual"].Compression);
        Assert.AreEqual(CompressionMethod.None, manifest.Assets["Textures/virtual#inherited"].Compression);
        Assert.AreEqual(CompressionMethod.None, manifest.Assets["Textures/virtual#uncompressed"].Compression);
        Assert.AreEqual(CompressionMethod.Zstd, manifest.Assets["Textures/virtual#compressed"].Compression);
    }
}
