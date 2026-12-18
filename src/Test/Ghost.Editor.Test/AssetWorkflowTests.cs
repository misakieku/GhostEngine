using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Assets;
using Ghost.Editor.Core.Services;
using Ghost.StbI;
using Ghost.Studio.Documents;
using System.Text;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class AssetWorkflowTests
{
    private string _tempDir = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"GhostAssetWorkflowTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Teardown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static unsafe void WriteSolidPng(string filePath, int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 0] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }

        var utf8 = Encoding.UTF8.GetBytes(filePath + '\0');
        fixed (byte* pPath = utf8)
        fixed (byte* pPixels = pixels)
        {
            var ok = StbIApi.WritePng((sbyte*)pPath, width, height, 4, pPixels, width * 4);
            Assert.AreNotEqual(0, ok, $"WritePng failed for {filePath}");
        }
    }

    private static unsafe byte[] ReadRgbaPng(string filePath, out int width, out int height)
    {
        int w, h, comp;
        byte* ptr;
        var utf8 = Encoding.UTF8.GetBytes(filePath + '\0');
        fixed (byte* pPath = utf8)
        {
            ptr = StbIApi.Load((sbyte*)pPath, &w, &h, &comp, 4);
        }

        Assert.IsTrue(ptr != null, $"Failed to decode {filePath}");
        try
        {
            width = w;
            height = h;
            var result = new byte[w * h * 4];
            fixed (byte* pDst = result)
            {
                Buffer.MemoryCopy(ptr, pDst, result.Length, result.Length);
            }
            return result;
        }
        finally
        {
            StbIApi.ImageFree(ptr);
        }
    }

    [TestMethod]
    public void ImportPresetDetector_DetectsNamingConventionsAndAppliesPresets()
    {
        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("brick_normal.png", out var normPreset));
        Assert.AreEqual(TextureImportPreset.NormalMap, normPreset);

        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("brick_n.tga", out var shortNormPreset));
        Assert.AreEqual(TextureImportPreset.NormalMap, shortNormPreset);

        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("wood_roughness.png", out var roughPreset));
        Assert.AreEqual(TextureImportPreset.SingleChannelLinear, roughPreset);

        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("metal_orm.png", out var ormPreset));
        Assert.AreEqual(TextureImportPreset.OrmPacked, ormPreset);

        Assert.IsFalse(ImportPresetDetector.TryDetectTexturePreset("brick_albedo.png", out _));

        using var registry = new BakerRegistry();
        var normalSettings = ImportPresetDetector.CreateDefaultSettings("wall_nrm.png", registry) as TextureBakeSettings;
        Assert.IsNotNull(normalSettings);
        Assert.AreEqual(TextureType.Normal, normalSettings.Basic.TextureType);
        Assert.IsFalse(normalSettings.Basic.IsSRGB);
    }

    [TestMethod]
    public void OrmTexturePacker_PacksResamplesInvertsAndDetectsGroups()
    {
        var aoPath = Path.Combine(_tempDir, "stone_ao.png");
        var glossPath = Path.Combine(_tempDir, "stone_glossiness.png");
        var metalPath = Path.Combine(_tempDir, "stone_metallic.png");
        var albedoPath = Path.Combine(_tempDir, "stone_albedo.png");

        WriteSolidPng(aoPath, 4, 4, 210, 210, 210);
        WriteSolidPng(glossPath, 2, 2, 55, 55, 55);
        WriteSolidPng(metalPath, 4, 4, 90, 90, 90);
        WriteSolidPng(albedoPath, 4, 4, 255, 128, 64);

        var groups = OrmTexturePacker.DetectOrmGroups(new[] { aoPath, glossPath, metalPath, albedoPath });
        Assert.HasCount(1, groups);
        Assert.AreEqual("stone", groups[0].Stem);
        Assert.AreEqual(aoPath, groups[0].OcclusionPath);
        Assert.AreEqual(glossPath, groups[0].RoughnessPath);
        Assert.IsTrue(groups[0].InvertRoughness);
        Assert.AreEqual(metalPath, groups[0].MetallicPath);

        var outPath = Path.Combine(_tempDir, groups[0].OutputFileName);
        var packRes = OrmTexturePacker.PackToPngFile(new OrmPackRequest(
            new OrmChannelInput(aoPath, null, 0, false, 255),
            new OrmChannelInput(glossPath, null, 0, groups[0].InvertRoughness, 128),
            new OrmChannelInput(metalPath, null, 0, false, 0),
            outPath));

        Assert.IsTrue(packRes.IsSuccess, packRes.Message);
        var packed = ReadRgbaPng(outPath, out var w, out var h);
        Assert.AreEqual(4, w);
        Assert.AreEqual(4, h);
        Assert.AreEqual((byte)210, packed[0]);
        Assert.AreEqual((byte)200, packed[1]); // 255 - 55
        Assert.AreEqual((byte)90, packed[2]);
        Assert.AreEqual((byte)255, packed[3]);
    }

    [TestMethod]
    public void MultiAssetSettingsSession_MixedValuesAndPatchOnWrite()
    {
        using var registry = new BakerRegistry();
        var projectService = new ProjectService(registry);
        projectService.CreateProject(_tempDir, "MultiEditProj");

        var s1 = new TextureBakeSettings();
        s1.Basic.TextureType = TextureType.Default;
        s1.Basic.IsSRGB = true;
        s1.Advanced.MaxSize = TextureSize.Size1024;

        var s2 = new TextureBakeSettings();
        s2.Basic.TextureType = TextureType.Normal;
        s2.Basic.IsSRGB = false;
        s2.Advanced.MaxSize = TextureSize.Size2048;

        var item1 = new PendingImportItem
        {
            SourcePath = Path.Combine(_tempDir, "Assets", "a.png"),
            TargetDirectory = Path.Combine(_tempDir, "Assets"),
            TargetVirtualSubDir = string.Empty,
            IsNewImport = false,
            HasBaker = true,
            AlreadyExists = true,
            Metadata = new AssetMetadata { Id = Guid.NewGuid(), Type = AssetType.Texture, Settings = s1 },
        };
        item1.BaselineJson = projectService.SerializeMetadata(item1.Metadata);

        var item2 = new PendingImportItem
        {
            SourcePath = Path.Combine(_tempDir, "Assets", "b.png"),
            TargetDirectory = Path.Combine(_tempDir, "Assets"),
            TargetVirtualSubDir = string.Empty,
            IsNewImport = false,
            HasBaker = true,
            AlreadyExists = true,
            Metadata = new AssetMetadata { Id = Guid.NewGuid(), Type = AssetType.Texture, Settings = s2 },
        };
        item2.BaselineJson = projectService.SerializeMetadata(item2.Metadata);

        var session = new MultiAssetSettingsSession(projectService);
        session.SetTargets(new[] { item1, item2 });

        var active = session.GetActiveSettingsObjects();
        Assert.HasCount(2, active);

        var basicProp = typeof(TextureBakeSettings).GetProperty(nameof(TextureBakeSettings.Basic))!;
        var texTypeProp = typeof(TextureBakeSettings.BasicSettings).GetProperty(nameof(TextureBakeSettings.BasicSettings.TextureType))!;
        var maxSizeProp = typeof(TextureBakeSettings.AdvancedSettings).GetProperty(nameof(TextureBakeSettings.AdvancedSettings.MaxSize))!;

        var basics = new object[] { ((TextureBakeSettings)active[0]).Basic, ((TextureBakeSettings)active[1]).Basic };
        Assert.IsTrue(MultiAssetSettingsSession.TryGetSharedValue(basics, texTypeProp, out _, out var texTypeMixed));
        Assert.IsTrue(texTypeMixed);

        // Applying NormalMap preset updates TextureType & IsSRGB on both while leaving MaxSize intact per asset.
        Assert.IsTrue(session.ApplyPresetToActiveTargets(TextureImportPreset.NormalMap));
        Assert.AreEqual(TextureType.Normal, ((TextureBakeSettings)item1.Metadata!.Settings!).Basic.TextureType);
        Assert.AreEqual(TextureType.Normal, ((TextureBakeSettings)item2.Metadata!.Settings!).Basic.TextureType);
        Assert.IsFalse(((TextureBakeSettings)item1.Metadata!.Settings!).Basic.IsSRGB);
        Assert.IsFalse(((TextureBakeSettings)item2.Metadata!.Settings!).Basic.IsSRGB);

        var advs = new object[] { ((TextureBakeSettings)active[0]).Advanced, ((TextureBakeSettings)active[1]).Advanced };
        Assert.IsTrue(MultiAssetSettingsSession.TryGetSharedValue(advs, maxSizeProp, out _, out var maxSizeMixed));
        Assert.IsTrue(maxSizeMixed);
        Assert.AreEqual(TextureSize.Size1024, ((TextureBakeSettings)item1.Metadata!.Settings!).Advanced.MaxSize);
        Assert.AreEqual(TextureSize.Size2048, ((TextureBakeSettings)item2.Metadata!.Settings!).Advanced.MaxSize);
    }

    [TestMethod]
    public async Task ProjectService_DeleteAssets_DetectsReferencesPurgesCacheAndDeletesFiles()
    {
        using var registry = new BakerRegistry();
        var projectService = new ProjectService(registry);
        projectService.CreateProject(_tempDir, "DeleteProj");

        var texDir = Path.Combine(projectService.AssetDirectories[0], "Textures");
        var matDir = Path.Combine(projectService.AssetDirectories[0], "Materials");
        Directory.CreateDirectory(texDir);
        Directory.CreateDirectory(matDir);

        var texPath = Path.Combine(texDir, "Brick.png");
        WriteSolidPng(texPath, 4, 4, 180, 90, 60);
        var texMeta = projectService.GetOrCreateMetadata(texPath)!;
        projectService.SaveMetadata(texPath + ".meta", texMeta);

        var matPath = Path.Combine(matDir, "Brick.gmat");
        File.WriteAllText(matPath, $$"""
{
  "Version": 1,
  "Textures": {
    "baseColorMap": "{{texMeta.Id:D}}"
  }
}
""");
        var matMeta = projectService.GetOrCreateMetadata(matPath)!;
        projectService.SaveMetadata(matPath + ".meta", matMeta);

        var bakeService = new BakeService(projectService.GetContext(), registry);
        var bakeResult = await bakeService.BakeProjectAsync(new BakeConfig { ForceRebake = true });
        Assert.AreEqual(0, bakeResult.Failed);

        var builtInManifest = Path.Combine(AppContext.BaseDirectory, "BuiltInAssets", "manifest.json");
        using var provider = new EditorContentProvider(projectService, builtInManifest);
        Assert.IsTrue(provider.HasAsset(texMeta.Id));

        var (sourceFiles, targetGuids) = projectService.CollectDeletionTargets(new[] { texPath });
        Assert.Contains(texMeta.Id, targetGuids);

        var refs = AssetReferenceScanner.FindReferencingFiles(projectService, targetGuids, sourceFiles);
        Assert.HasCount(1, refs);
        Assert.AreEqual("Materials/Brick.gmat", refs[0]);

        var delRes = projectService.DeleteAssets(new[] { texPath }, preferRecycleBin: false);
        Assert.IsTrue(delRes.IsSuccess, delRes.Message);
        Assert.AreEqual(1, delRes.Value.DeletedItemCount);
        Assert.IsGreaterThan(0, delRes.Value.DeletedCacheCount);

        Assert.IsFalse(File.Exists(texPath));
        Assert.IsFalse(File.Exists(texPath + ".meta"));
        Assert.IsFalse(File.Exists(Path.Combine(projectService.CacheDirectory, "Textures", "Brick")));

        provider.RefreshProjectIndex();
        Assert.IsFalse(provider.HasAsset(texMeta.Id));
    }

    [TestMethod]
    public async Task AssetImportService_PrebuiltImport_AppliesMetadataAndPacksOrmOnFirstBake()
    {
        using var registry = new BakerRegistry();
        var projectService = new ProjectService(registry);
        projectService.CreateProject(_tempDir, "StageImportProj");

        var dropDir = Path.Combine(_tempDir, "ExternalDrop");
        Directory.CreateDirectory(dropDir);
        var normalSrc = Path.Combine(dropDir, "wall_normal.png");
        var aoSrc = Path.Combine(dropDir, "wall_ao.png");
        var roughSrc = Path.Combine(dropDir, "wall_roughness.png");
        var metalSrc = Path.Combine(dropDir, "wall_metallic.png");

        WriteSolidPng(normalSrc, 4, 4, 128, 128, 255);
        WriteSolidPng(aoSrc, 4, 4, 240, 240, 240);
        WriteSolidPng(roughSrc, 4, 4, 150, 150, 150);
        WriteSolidPng(metalSrc, 4, 4, 30, 30, 30);

        using var importService = new AssetImportService(projectService);
        var targetDir = Path.Combine(projectService.AssetDirectories[0], "Env");
        Directory.CreateDirectory(targetDir);

        var (items, ormGroups) = importService.BuildPendingImportItems(new[] { normalSrc, aoSrc, roughSrc, metalSrc }, targetDir, applyNamingPresets: true);
        Assert.HasCount(4, items);
        Assert.HasCount(1, ormGroups);

        ormGroups[0].Enabled = true;
        ormGroups[0].SkipSourceFiles = true;

        var startRev = importService.ImportRevision;
        importService.EnqueueImport(items, ormGroups);

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var snap = importService.GetProgress();
            if (!snap.IsImporting && importService.ImportRevision > startRev && File.Exists(Path.Combine(projectService.CacheDirectory, "Env", "wall_orm")))
            {
                break;
            }

            await Task.Delay(50);
        }

        var importedNormal = Path.Combine(targetDir, "wall_normal.png");
        var importedOrm = Path.Combine(targetDir, "wall_orm.png");

        Assert.IsTrue(File.Exists(importedNormal));
        Assert.IsTrue(File.Exists(importedOrm));
        Assert.IsFalse(File.Exists(Path.Combine(targetDir, "wall_ao.png")));
        Assert.IsFalse(File.Exists(Path.Combine(targetDir, "wall_roughness.png")));
        Assert.IsFalse(File.Exists(Path.Combine(targetDir, "wall_metallic.png")));

        var normalMeta = projectService.LoadMetadata(importedNormal + ".meta")?.Settings as TextureBakeSettings;
        Assert.IsNotNull(normalMeta);
        Assert.AreEqual(TextureType.Normal, normalMeta.Basic.TextureType);
        Assert.IsFalse(normalMeta.Basic.IsSRGB);

        var ormMeta = projectService.LoadMetadata(importedOrm + ".meta")?.Settings as TextureBakeSettings;
        Assert.IsNotNull(ormMeta);
        Assert.AreEqual(TextureType.Default, ormMeta.Basic.TextureType);
        Assert.IsFalse(ormMeta.Basic.IsSRGB);

        Assert.IsTrue(File.Exists(Path.Combine(projectService.CacheDirectory, "Env", "wall_normal")));
        Assert.IsTrue(File.Exists(Path.Combine(projectService.CacheDirectory, "Env", "wall_orm")));
    }

    [TestMethod]
    public void SearchQueryMatcher_SupportsSubstringSlashRegexForcedRegexAndInvalidSyntax()
    {
        var literal = SearchQueryMatcher.Create("wall_01");
        Assert.IsFalse(literal.IsRegexMode);
        Assert.IsTrue(literal.IsMatch("arch_stone_wall_01_BaseColor.png"));
        Assert.IsFalse(literal.IsMatch("arch_stone_wall_02_BaseColor.png"));

        var slashRegex = SearchQueryMatcher.Create("/stone_.*_(normal|orm)\\.png$/");
        Assert.IsTrue(slashRegex.IsRegexMode);
        Assert.IsFalse(slashRegex.IsInvalidRegex);
        Assert.IsTrue(slashRegex.IsMatch("arch_stone_wall_01_Normal.png"));
        Assert.IsTrue(slashRegex.IsMatch("arch_stone_wall_01_orm.png"));
        Assert.IsFalse(slashRegex.IsMatch("arch_stone_wall_01_BaseColor.png"));

        var forced = SearchQueryMatcher.Create("^brick_\\d+_n", forceRegex: true);
        Assert.IsTrue(forced.IsRegexMode);
        Assert.IsTrue(forced.IsMatch("brick_03_normal.png"));
        Assert.IsFalse(forced.IsMatch("old_brick_03_normal.png"));

        var invalid = SearchQueryMatcher.Create("[unclosed", forceRegex: true);
        Assert.IsTrue(invalid.IsInvalidRegex);
        Assert.IsFalse(invalid.IsMatch("anything"));
    }

    [TestMethod]
    public unsafe void TextureBaker_NormalMapFormatOpenGL_FlipsGreenChannelAndDetectsNaming()
    {
        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("brick_normalgl.png", out var glPreset));
        Assert.AreEqual(TextureImportPreset.NormalMapOpenGL, glPreset);

        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("brick_normal_gl.png", out var glSplitPreset));
        Assert.AreEqual(TextureImportPreset.NormalMapOpenGL, glSplitPreset);

        Assert.IsTrue(ImportPresetDetector.TryDetectTexturePreset("brick_normaldx.png", out var dxPreset));
        Assert.AreEqual(TextureImportPreset.NormalMap, dxPreset);

        using var registry = new BakerRegistry();
        var glSettings = ImportPresetDetector.CreateDefaultSettings("brick_normalgl.png", registry) as TextureBakeSettings;
        Assert.IsNotNull(glSettings);
        Assert.AreEqual(TextureType.Normal, glSettings.Basic.TextureType);
        Assert.AreEqual(NormalMapFormat.OpenGL, glSettings.Basic.NormalFormat);
        Assert.IsFalse(glSettings.Basic.IsSRGB);

        // Verify byte and float green-channel inversion helpers used by TextureBaker.GetImageInfo.
        var bytes = new byte[] { 128, 220, 255, 255, 100, 40, 255, 255 };
        fixed (byte* pBytes = bytes)
        {
            TextureBaker.FlipGreenChannel(pBytes, 2, 1);
        }

        Assert.AreEqual((byte)128, bytes[0]);
        Assert.AreEqual((byte)35, bytes[1]);
        Assert.AreEqual((byte)255, bytes[2]);
        Assert.AreEqual((byte)215, bytes[5]);

        var floats = new float[] { 0.5f, 0.8f, 1.0f, 1.0f };
        fixed (float* pFloats = floats)
        {
            TextureBaker.FlipGreenChannel(pFloats, 1, 1);
        }

        Assert.AreEqual(0.2f, floats[1], 1e-5f);
    }
}
