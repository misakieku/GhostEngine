using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Core.Utilities;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace Ghost.AssetForge.Core.Services;

public partial class ProjectService
{
    /// <summary>
    /// Returns an immutable snapshot of the currently loaded project's configuration.
    /// </summary>
    /// <exception cref="InvalidOperationException">No project is currently loaded.</exception>
    public readonly record struct ImportedAssetInfo(string DestinationPath, string RelativePath, bool HasBaker);

    /// <summary>
    /// Resolves the engine's shared <c>Assets</c> directory when running from a source checkout, if present.
    /// </summary>
    public static string ResolveEngineAssetDirectory()
    {
        var engineRoot = ResolveEngineRoot(null);
        if (string.IsNullOrEmpty(engineRoot))
        {
            return string.Empty;
        }

        var candidate = Path.Combine(engineRoot, "src", "Runtime", "Ghost.Engine", "Assets");
        return Directory.Exists(candidate) ? Path.GetFullPath(candidate) : string.Empty;
    }

    public ProjectContext GetContext()
    {
        var project = CurrentProject ?? throw new InvalidOperationException("No project loaded.");
        return new ProjectContext(project, AssetDirectories, CacheDirectory, BuildDirectory);
    }

    public void ImportAsset(string sourceFilePath, string targetVirtualPath)
    {
        ImportAssetFile(sourceFilePath, targetVirtualPath);
    }

    /// <summary>
    /// Summary of an asset deletion operation.
    /// </summary>
    public readonly record struct AssetDeletionReport(int DeletedItemCount, int DeletedCacheCount, IReadOnlyList<Guid> DeletedGuids);

    /// <summary>
    /// Copies a source file into the primary asset directory under <paramref name="targetVirtualPath"/>
    /// and creates or applies <c>.meta</c> settings when a baker is registered for its extension.
    /// </summary>
    public ImportedAssetInfo? ImportAssetFile(string sourceFilePath, string targetVirtualPath, AssetMetadata? preconfiguredMetadata = null, bool overwrite = true, string? targetFileNameOverride = null)
    {
        if (CurrentProject == null)
        {
            return null;
        }

        var primaryAssetDir = AssetDirectories.LastOrDefault();
        if (string.IsNullOrEmpty(primaryAssetDir))
        {
            return null;
        }

        var normalizedSubdir = string.IsNullOrWhiteSpace(targetVirtualPath) || targetVirtualPath == "."
            ? string.Empty
            : targetVirtualPath.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var assetDir = string.IsNullOrEmpty(normalizedSubdir) ? primaryAssetDir : Path.Combine(primaryAssetDir, normalizedSubdir);
        Directory.CreateDirectory(assetDir);

        var fileName = string.IsNullOrWhiteSpace(targetFileNameOverride) ? Path.GetFileName(sourceFilePath) : targetFileNameOverride;
        var destFilePath = Path.GetFullPath(Path.Combine(assetDir, fileName));
        var fullSourcePath = Path.GetFullPath(sourceFilePath);

        if (!string.Equals(fullSourcePath, destFilePath, StringComparison.OrdinalIgnoreCase))
        {
            if (!overwrite && File.Exists(destFilePath))
            {
                return null;
            }

            File.Copy(fullSourcePath, destFilePath, overwrite: true);
        }

        var extension = Path.GetExtension(fileName);
        var hasBaker = _bakerRegistry.HasBaker(extension);

        if (hasBaker)
        {
            var metaFilePath = destFilePath + ".meta";
            if (preconfiguredMetadata != null)
            {
                var existingId = Guid.Empty;
                if (overwrite && File.Exists(metaFilePath))
                {
                    existingId = LoadMetadata(metaFilePath)?.Id ?? Guid.Empty;
                }

                var finalId = preconfiguredMetadata.Id != Guid.Empty
                    ? preconfiguredMetadata.Id
                    : (existingId != Guid.Empty ? existingId : Guid.NewGuid());

                var metaToWrite = preconfiguredMetadata with
                {
                    Id = finalId,
                    Type = preconfiguredMetadata.Type != AssetType.Unknown ? preconfiguredMetadata.Type : _bakerRegistry.DetectAssetType(extension),
                };

                File.WriteAllText(metaFilePath, JsonSerializer.Serialize(metaToWrite, _jsonOptions));
            }
            else if (!File.Exists(metaFilePath))
            {
                var type = _bakerRegistry.DetectAssetType(extension);
                var meta = new AssetMetadata
                {
                    Id = Guid.NewGuid(),
                    Type = type,
                    Settings = _bakerRegistry.CreateDefaultSettings(extension)
                };

                File.WriteAllText(metaFilePath, JsonSerializer.Serialize(meta, _jsonOptions));
            }
        }

        var relativePath = Path.GetRelativePath(primaryAssetDir, destFilePath).Replace('\\', '/');
        return new ImportedAssetInfo(destFilePath, relativePath, hasBaker);
    }

    /// <summary>
    /// Collects all source asset paths and associated GUIDs (including sub-assets) beneath <paramref name="fullPaths"/>.
    /// </summary>
    public (List<string> SourceFiles, HashSet<Guid> AssetGuids) CollectDeletionTargets(IReadOnlyList<string> fullPaths)
    {
        var sourceFiles = new List<string>();
        var guids = new HashSet<Guid>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < fullPaths.Count; i++)
        {
            var raw = fullPaths[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var canonical = Path.GetFullPath(raw);
            if (File.Exists(canonical))
            {
                AddSourceFile(canonical);
            }
            else if (Directory.Exists(canonical))
            {
                foreach (var file in Directory.EnumerateFiles(canonical, "*", SearchOption.AllDirectories))
                {
                    AddSourceFile(file);
                }
            }
        }

        return (sourceFiles, guids);

        void AddSourceFile(string filePath)
        {
            var full = Path.GetFullPath(filePath);
            if (full.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!seenFiles.Add(full))
            {
                return;
            }

            sourceFiles.Add(full);

            var meta = LoadMetadata(full + ".meta");
            if (meta != null && meta.Id != Guid.Empty)
            {
                guids.Add(meta.Id);

                var cacheBase = ResolveCacheBasePath(full);
                if (!string.IsNullOrEmpty(cacheBase))
                {
                    var subManifest = SubAssetManifest.Load(cacheBase + ".sub.json");
                    if (subManifest != null)
                    {
                        for (var s = 0; s < subManifest.SubAssets.Count; s++)
                        {
                            guids.Add(GuidUtility.DeriveSubAssetGuid(meta.Id, subManifest.SubAssets[s].SubPath));
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Deletes the specified asset files or subdirectories (sending sources and <c>.meta</c> files to the Recycle Bin when available)
    /// and permanently removes corresponding baked cache files from <see cref="CacheDirectory"/>.
    /// </summary>
    public Result<AssetDeletionReport> DeleteAssets(IReadOnlyList<string> fullPaths, bool preferRecycleBin = true)
    {
        if (CurrentProject == null)
        {
            return Result.Failure("No project is currently loaded.");
        }

        if (fullPaths == null || fullPaths.Count == 0)
        {
            return Result.Success(new AssetDeletionReport(0, 0, Array.Empty<Guid>()));
        }

        var normalizedTargets = NormalizeTopLevelDeletionTargets(fullPaths);
        if (normalizedTargets.IsFailure)
        {
            return Result.Failure(normalizedTargets.Message);
        }

        var targets = normalizedTargets.Value;
        var (sourceFiles, deletedGuids) = CollectDeletionTargets(targets);

        var deletedCacheCount = 0;
        for (var i = 0; i < sourceFiles.Count; i++)
        {
            deletedCacheCount += PurgeCacheArtifactsForSource(sourceFiles[i]);
        }

        var deletedItems = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (Directory.Exists(target))
            {
                var cacheDirForFolder = ResolveCacheDirectoryPath(target);
                if (!string.IsNullOrEmpty(cacheDirForFolder) && Directory.Exists(cacheDirForFolder))
                {
                    try
                    {
                        Directory.Delete(cacheDirForFolder, recursive: true);
                        deletedCacheCount++;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warning($"Failed to delete cache directory '{cacheDirForFolder}': {ex.Message}");
                    }
                }

                var dirRes = RecycleBinUtility.DeletePath(target, preferRecycleBin);
                if (dirRes.IsFailure)
                {
                    return Result.Failure(dirRes.Message);
                }

                deletedItems++;
            }
            else if (File.Exists(target))
            {
                var fileRes = RecycleBinUtility.DeletePath(target, preferRecycleBin);
                if (fileRes.IsFailure)
                {
                    return Result.Failure(fileRes.Message);
                }

                deletedItems++;

                var metaPath = target + ".meta";
                if (File.Exists(metaPath))
                {
                    var metaRes = RecycleBinUtility.DeletePath(metaPath, preferRecycleBin);
                    if (metaRes.IsFailure)
                    {
                        return Result.Failure(metaRes.Message);
                    }
                }
            }
        }

        var guidArray = deletedGuids.Count == 0 ? Array.Empty<Guid>() : deletedGuids.ToArray();
        return Result.Success(new AssetDeletionReport(deletedItems, deletedCacheCount, guidArray));
    }

    private Result<List<string>> NormalizeTopLevelDeletionTargets(IReadOnlyList<string> fullPaths)
    {
        var canonicalRoots = new List<string>(AssetDirectories.Count);
        for (var i = 0; i < AssetDirectories.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(AssetDirectories[i]))
            {
                canonicalRoots.Add(Path.GetFullPath(AssetDirectories[i]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
        }

        var unique = new List<string>(fullPaths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < fullPaths.Count; i++)
        {
            var raw = fullPaths[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var canonical = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (var r = 0; r < canonicalRoots.Count; r++)
            {
                if (string.Equals(canonical, canonicalRoots[r], StringComparison.OrdinalIgnoreCase))
                {
                    return Result.Failure("Cannot delete the project Assets root directory.");
                }
            }

            if (!IsInsideAnyRoot(canonical, canonicalRoots))
            {
                return Result.Failure($"Path '{canonical}' is outside the project asset directories.");
            }

            if (seen.Add(canonical))
            {
                unique.Add(canonical);
            }
        }

        // Remove files or subdirectories that are already covered by an ancestor directory in the selection.
        var topLevel = new List<string>(unique.Count);
        for (var i = 0; i < unique.Count; i++)
        {
            var candidate = unique[i];
            var covered = false;
            for (var j = 0; j < unique.Count; j++)
            {
                if (i == j)
                {
                    continue;
                }

                var parent = unique[j];
                if (Directory.Exists(parent) && candidate.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    covered = true;
                    break;
                }
            }

            if (!covered)
            {
                topLevel.Add(candidate);
            }
        }

        return Result.Success(topLevel);
    }

    private static bool IsInsideAnyRoot(string canonicalPath, List<string> canonicalRoots)
    {
        for (var i = 0; i < canonicalRoots.Count; i++)
        {
            var root = canonicalRoots[i];
            if (canonicalPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private string? ResolveCacheBasePath(string fullSourcePath)
    {
        if (string.IsNullOrWhiteSpace(CacheDirectory))
        {
            return null;
        }

        for (var i = 0; i < AssetDirectories.Count; i++)
        {
            var assetDir = Path.GetFullPath(AssetDirectories[i]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!fullSourcePath.StartsWith(assetDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rel = Path.GetRelativePath(assetDir, fullSourcePath);
            var relDir = Path.GetDirectoryName(rel);
            var stem = Path.GetFileNameWithoutExtension(rel);
            var extless = string.IsNullOrEmpty(relDir) || relDir == "." ? stem : Path.Combine(relDir, stem);
            return Path.Combine(CacheDirectory, extless);
        }

        return null;
    }

    private string? ResolveCacheDirectoryPath(string fullAssetSubDir)
    {
        if (string.IsNullOrWhiteSpace(CacheDirectory))
        {
            return null;
        }

        for (var i = 0; i < AssetDirectories.Count; i++)
        {
            var assetDir = Path.GetFullPath(AssetDirectories[i]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!fullAssetSubDir.StartsWith(assetDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rel = Path.GetRelativePath(assetDir, fullAssetSubDir);
            return Path.Combine(CacheDirectory, rel);
        }

        return null;
    }

    private int PurgeCacheArtifactsForSource(string fullSourcePath)
    {
        var cacheBase = ResolveCacheBasePath(fullSourcePath);
        if (string.IsNullOrEmpty(cacheBase))
        {
            return 0;
        }

        var count = 0;
        var singleFiles = new[] { cacheBase, cacheBase + ".deps", cacheBase + ".sub.json" };
        for (var i = 0; i < singleFiles.Length; i++)
        {
            if (File.Exists(singleFiles[i]))
            {
                try
                {
                    File.Delete(singleFiles[i]);
                    count++;
                }
                catch (Exception ex)
                {
                    Logger.Warning($"Failed to delete cache file '{singleFiles[i]}': {ex.Message}");
                }
            }
        }

        var subDir = cacheBase + ".sub";
        if (Directory.Exists(subDir))
        {
            try
            {
                Directory.Delete(subDir, recursive: true);
                count++;
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to delete sub-asset cache directory '{subDir}': {ex.Message}");
            }
        }

        return count;
    }

    public void SaveMetadata(string metaFilePath, AssetMetadata metadata)
    {
        File.WriteAllText(metaFilePath, JsonSerializer.Serialize(metadata, _jsonOptions));
    }

    public AssetMetadata? LoadMetadata(string metaFilePath)
    {
        if (!File.Exists(metaFilePath)) return null;
        var json = File.ReadAllText(metaFilePath);
        return JsonSerializer.Deserialize<AssetMetadata>(json, _jsonOptions);
    }

    public string SerializeMetadata(AssetMetadata metadata)
    {
        return JsonSerializer.Serialize(metadata, _jsonOptions);
    }

    public AssetMetadata? DeserializeMetadata(string json)
    {
        return JsonSerializer.Deserialize<AssetMetadata>(json, _jsonOptions);
    }

    /// <summary>
    /// Loads existing metadata for <paramref name="assetFilePath"/> or constructs default metadata
    /// when a baker is registered for its extension.
    /// </summary>
    public AssetMetadata? GetOrCreateMetadata(string assetFilePath)
    {
        var metaFilePath = assetFilePath + ".meta";
        var existing = LoadMetadata(metaFilePath);
        if (existing != null && existing.Settings != null)
        {
            return existing;
        }

        var ext = Path.GetExtension(assetFilePath);
        if (!_bakerRegistry.HasBaker(ext))
        {
            return existing;
        }

        return new AssetMetadata
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            Type = _bakerRegistry.DetectAssetType(ext),
            Settings = _bakerRegistry.CreateDefaultSettings(ext)
        };
    }
}
