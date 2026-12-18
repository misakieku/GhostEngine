using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Editor.Core.Services;
using System.Collections.Concurrent;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class AssetRegistryAndWatcherTests
{
    private string _tempDir = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"GhostRegistryWatcherTest_{Guid.NewGuid():N}");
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

    [TestMethod]
    public void EditorAssetCatalog_PersistsCacheTracksReverseDepsSearchesAndUpsertsIncrementally()
    {
        using var registry = new BakerRegistry();
        var projectService = new ProjectService(registry);
        projectService.CreateProject(_tempDir, "RegistryProj");

        var texDir = Path.Combine(projectService.AssetDirectories[0], "Env", "Stone");
        var matDir = Path.Combine(projectService.AssetDirectories[0], "Materials");
        Directory.CreateDirectory(texDir);
        Directory.CreateDirectory(matDir);

        var texPath = Path.Combine(texDir, "granite_albedo.png");
        File.WriteAllBytes(texPath, new byte[] { 1, 2, 3, 4 });
        var texMeta = projectService.GetOrCreateMetadata(texPath)!;
        projectService.SaveMetadata(texPath + ".meta", texMeta);

        var matPath = Path.Combine(matDir, "Granite.gmat");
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

        var catalog = new EditorAssetCatalog(projectService);
        Assert.IsTrue(catalog.TryGetByGuid(texMeta.Id, out var texEntry));
        Assert.AreEqual("Env/Stone/granite_albedo.png", texEntry.VirtualPath);

        var refs = catalog.GetReferencingRelativePaths(new[] { texMeta.Id });
        Assert.HasCount(1, refs);
        Assert.AreEqual("Materials/Granite.gmat", refs[0]);

        var searchResults = new List<EditorAssetCatalog.Entry>();
        var matcher = SearchQueryMatcher.Create("/stone\\/granite_.*\\.png$/");
        catalog.SearchProjectAssets(in matcher, searchResults);
        Assert.HasCount(1, searchResults);
        Assert.AreEqual(texMeta.Id, searchResults[0].Guid);

        // Cache file should be persisted under CacheDirectory and reloadable on a new catalog instance.
        var cachePath = AssetRegistryCache.GetCacheFilePath(projectService.CacheDirectory);
        Assert.IsTrue(File.Exists(cachePath));

        var catalog2 = new EditorAssetCatalog(projectService);
        Assert.IsTrue(catalog2.TryGetBySourcePath(texPath, out var cachedEntry));
        Assert.AreEqual(texMeta.Id, cachedEntry.Guid);
        var refsFromCache = catalog2.GetReferencingRelativePaths(new[] { texMeta.Id });
        Assert.HasCount(1, refsFromCache);

        // Test incremental UpsertAsset and RemovePath without MarkDirty.
        var startRev = catalog2.CatalogRevision;
        var extraPath = Path.Combine(texDir, "granite_normal.png");
        File.WriteAllBytes(extraPath, new byte[] { 5, 6, 7, 8 });
        var extraMeta = projectService.GetOrCreateMetadata(extraPath)!;
        projectService.SaveMetadata(extraPath + ".meta", extraMeta);

        catalog2.UpsertAsset(extraPath);
        Assert.IsGreaterThan(startRev, catalog2.CatalogRevision);
        Assert.IsTrue(catalog2.TryGetByGuid(extraMeta.Id, out _));

        catalog2.RemovePath(extraPath, isDirectory: false);
        Assert.IsFalse(catalog2.TryGetByGuid(extraMeta.Id, out _));
    }

    [TestMethod]
    public async Task ProjectFileWatcherService_DebouncesExternalChangesAndSuppressesSelfWrites()
    {
        var watchDir = Path.Combine(_tempDir, "Assets");
        Directory.CreateDirectory(watchDir);

        var batches = new ConcurrentQueue<IReadOnlyList<WatchedAssetChange>>();
        using var watcher = new ProjectFileWatcherService(new[] { watchDir }, debounceMs: 120);
        watcher.BatchReady += batch => batches.Enqueue(batch);

        var suppressedFile = Path.Combine(watchDir, "internal.txt");
        watcher.SuppressPath(suppressedFile, durationMs: 2000);
        File.WriteAllText(suppressedFile, "internal");

        var externalFile = Path.Combine(watchDir, "external.png");
        File.WriteAllBytes(externalFile, new byte[] { 10, 20, 30 });

        var deadline = DateTime.UtcNow.AddSeconds(5);
        IReadOnlyList<WatchedAssetChange>? received = null;
        while (DateTime.UtcNow < deadline)
        {
            if (batches.TryDequeue(out var batch))
            {
                received = batch;
                break;
            }

            await Task.Delay(40);
        }

        Assert.IsNotNull(received, "Expected debounced FileSystemWatcher batch.");
        var sawExternal = false;
        var sawSuppressed = false;
        for (var i = 0; i < received.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(received[i].FullPath), Path.GetFullPath(externalFile), StringComparison.OrdinalIgnoreCase))
            {
                sawExternal = true;
            }

            if (string.Equals(Path.GetFullPath(received[i].FullPath), Path.GetFullPath(suppressedFile), StringComparison.OrdinalIgnoreCase))
            {
                sawSuppressed = true;
            }
        }

        Assert.IsTrue(sawExternal, "External file creation should be reported.");
        Assert.IsFalse(sawSuppressed, "Suppressed internal write should be ignored.");
    }
}
