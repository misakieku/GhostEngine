using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Core.Utilities;
using Ghost.Editor.Core.Assets;
using Ghost.Engine.Streaming;

namespace Ghost.Editor.Core.Services;

/// <summary>
/// Thread-safe, incrementally updated in-memory Asset Registry backed by a timestamp-validated cache file
/// (<c>AssetRegistry.cache.json</c>) and an in-memory forward/reverse reference graph for fast queries and O(1) dependency lookups.
/// </summary>
public sealed class EditorAssetCatalog
{
    public readonly record struct Entry(Guid Guid, string DisplayName, string VirtualPath, string Extension, AssetType AssetType, string FullSourcePath, bool IsBuiltIn);

    private readonly ProjectService _projectService;
    private readonly EditorContentProvider? _contentProvider;
    private readonly Lock _syncLock = new();

    private readonly Dictionary<Guid, Entry> _byGuid = new();
    private readonly Dictionary<string, Entry> _bySourcePath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedAssetRecord> _recordsBySourcePath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, HashSet<Guid>> _dependenciesByGuid = new();
    private readonly Dictionary<Guid, HashSet<Guid>> _dependentsByGuid = new();
    private readonly List<Entry> _allEntries = new();

    private bool _dirty = true;
    private bool _cacheLoaded;
    private bool _sortDirty;
    private int _catalogRevision;

    public int CatalogRevision => Volatile.Read(ref _catalogRevision);

    public EditorAssetCatalog(ProjectService projectService, EditorContentProvider? contentProvider = null)
    {
        _projectService = projectService;
        _contentProvider = contentProvider;
        _projectService.OnProjectLoaded += OnProjectLoaded;
    }

    public void MarkDirty()
    {
        lock (_syncLock)
        {
            _dirty = true;
        }
    }

    public void SaveCacheSnapshot()
    {
        lock (_syncLock)
        {
            PersistCacheLocked();
        }
    }

    public bool TryGetByGuid(Guid guid, out Entry entry)
    {
        lock (_syncLock)
        {
            EnsureUpToDateLocked();
            return _byGuid.TryGetValue(guid, out entry);
        }
    }

    public bool TryGetBySourcePath(string fullPath, out Entry entry)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            entry = default;
            return false;
        }

        var canonical = Path.GetFullPath(fullPath);
        lock (_syncLock)
        {
            EnsureUpToDateLocked();
            return _bySourcePath.TryGetValue(canonical, out entry);
        }
    }

    public void GetAssets(AssetType filterType, List<Entry> destination)
    {
        lock (_syncLock)
        {
            EnsureUpToDateLocked();
            EnsureSortedLocked();
            destination.Clear();

            for (var i = 0; i < _allEntries.Count; i++)
            {
                var entry = _allEntries[i];
                if (filterType == AssetType.Unknown || entry.AssetType == filterType || (filterType == AssetType.Texture && entry.AssetType == AssetType.VirtualTexture))
                {
                    destination.Add(entry);
                }
            }
        }
    }

    public void SearchProjectAssets(in SearchQueryMatcher matcher, List<Entry> destination, bool includeBuiltIn = false)
    {
        lock (_syncLock)
        {
            EnsureUpToDateLocked();
            EnsureSortedLocked();
            destination.Clear();

            for (var i = 0; i < _allEntries.Count; i++)
            {
                var entry = _allEntries[i];
                if (!includeBuiltIn && entry.IsBuiltIn)
                {
                    continue;
                }

                if (matcher.IsMatch(entry.DisplayName) || matcher.IsMatch(entry.VirtualPath))
                {
                    destination.Add(entry);
                }
            }
        }
    }

    public List<string> GetReferencingRelativePaths(IReadOnlyCollection<Guid> targetGuids, IReadOnlyCollection<string>? excludedSourcePaths = null)
    {
        var results = new List<string>();
        if (targetGuids.Count == 0)
        {
            return results;
        }

        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (excludedSourcePaths != null)
        {
            foreach (var p in excludedSourcePaths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    excluded.Add(Path.GetFullPath(p));
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        lock (_syncLock)
        {
            EnsureUpToDateLocked();

            foreach (var targetGuid in targetGuids)
            {
                if (targetGuid == Guid.Empty || !_dependentsByGuid.TryGetValue(targetGuid, out var dependents))
                {
                    continue;
                }

                foreach (var depGuid in dependents)
                {
                    if (!_byGuid.TryGetValue(depGuid, out var depEntry) || depEntry.IsBuiltIn)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(depEntry.FullSourcePath) && excluded.Contains(Path.GetFullPath(depEntry.FullSourcePath)))
                    {
                        continue;
                    }

                    if (seen.Add(depEntry.VirtualPath))
                    {
                        results.Add(depEntry.VirtualPath);
                    }
                }
            }
        }

        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;
    }

    /// <summary>
    /// Incrementally updates or inserts a single asset entry and its reverse dependencies without scanning directories.
    /// </summary>
    public void UpsertAsset(string sourceFilePath, bool persistCache = false)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
        {
            return;
        }

        var canonical = Path.GetFullPath(sourceFilePath);
        if (canonical.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        {
            canonical = canonical[..^5];
        }

        lock (_syncLock)
        {
            if (_dirty)
            {
                EnsureUpToDateLocked();
                if (persistCache)
                {
                    PersistCacheLocked();
                }

                return;
            }

            if (!File.Exists(canonical) || !File.Exists(canonical + ".meta"))
            {
                RemoveSourcePathLocked(canonical);
                Interlocked.Increment(ref _catalogRevision);
                if (persistCache)
                {
                    PersistCacheLocked();
                }

                return;
            }

            var rootDir = FindOwningAssetDirectory(canonical);
            if (string.IsNullOrEmpty(rootDir))
            {
                return;
            }

            RemoveSourcePathLocked(canonical);
            var record = BuildRecordFromDisk(canonical, rootDir);
            if (record != null)
            {
                AddRecordToMemoryLocked(record);
                _sortDirty = true;
            }

            Interlocked.Increment(ref _catalogRevision);
            if (persistCache)
            {
                PersistCacheLocked();
            }
        }
    }

    /// <summary>
    /// Incrementally removes an asset or directory subtree from the in-memory registry.
    /// </summary>
    public void RemovePath(string fullPath, bool isDirectory, bool persistCache = false)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        var canonical = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        lock (_syncLock)
        {
            if (_dirty)
            {
                return;
            }

            var removedAny = false;
            if (!isDirectory)
            {
                removedAny = RemoveSourcePathLocked(canonical);
            }
            else
            {
                var prefix = canonical + Path.DirectorySeparatorChar;
                var toRemove = new List<string>();
                foreach (var key in _recordsBySourcePath.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || string.Equals(key, canonical, StringComparison.OrdinalIgnoreCase))
                    {
                        toRemove.Add(key);
                    }
                }

                for (var i = 0; i < toRemove.Count; i++)
                {
                    if (RemoveSourcePathLocked(toRemove[i]))
                    {
                        removedAny = true;
                    }
                }
            }

            if (removedAny)
            {
                Interlocked.Increment(ref _catalogRevision);
                if (persistCache)
                {
                    PersistCacheLocked();
                }
            }
        }
    }

    public static string GetTypeTag(AssetType type, string extension)
    {
        if (!string.IsNullOrEmpty(extension))
        {
            return extension.ToUpperInvariant() switch
            {
                ".GMAT" => "[MAT]",
                ".GSHDR" or ".GCOMP" or ".GGRAPH" or ".HLSL" => "[SHD]",
                ".OBJ" or ".FBX" or ".GLTF" or ".GLB" => "[MSH]",
                ".PNG" or ".JPG" or ".TGA" or ".DDS" => "[TEX]",
                ".GBLEND" => "[BLD]",
                ".GRETARGET" => "[RTG]",
                _ => GetTagFromAssetType(type),
            };
        }

        return GetTagFromAssetType(type);
    }

    private static string GetTagFromAssetType(AssetType type)
    {
        return type switch
        {
            AssetType.Material => "[MAT]",
            AssetType.Mesh => "[MSH]",
            AssetType.Texture => "[TEX]",
            AssetType.VirtualTexture => "[VT]",
            AssetType.Shader or AssetType.ComputeShader or AssetType.WorkGraph => "[SHD]",
            AssetType.EntityPrefab => "[PFB]",
            AssetType.Scene => "[SCN]",
            AssetType.Audio => "[AUD]",
            AssetType.Skeleton => "[SKL]",
            AssetType.AnimationClip => "[ANM]",
            AssetType.BlendSpace => "[BLD]",
            _ => "[AST]",
        };
    }

    private void OnProjectLoaded()
    {
        lock (_syncLock)
        {
            _cacheLoaded = false;
            _recordsBySourcePath.Clear();
            _dirty = true;
            Interlocked.Increment(ref _catalogRevision);
        }
    }

    private void EnsureUpToDateLocked()
    {
        if (!_dirty)
        {
            return;
        }

        ReconcileLocked();
        _dirty = false;
    }

    private void EnsureSortedLocked()
    {
        if (!_sortDirty)
        {
            return;
        }

        _allEntries.Sort(static (a, b) =>
        {
            var builtInCmp = a.IsBuiltIn.CompareTo(b.IsBuiltIn);
            return builtInCmp != 0 ? builtInCmp : string.Compare(a.VirtualPath, b.VirtualPath, StringComparison.OrdinalIgnoreCase);
        });
        _sortDirty = false;
    }

    private void ReconcileLocked()
    {
        var previousCache = new Dictionary<string, CachedAssetRecord>(_recordsBySourcePath, StringComparer.OrdinalIgnoreCase);
        if (!_cacheLoaded)
        {
            _cacheLoaded = true;
            var diskCache = AssetRegistryCache.TryLoad(_projectService.CacheDirectory);
            if (diskCache != null)
            {
                for (var i = 0; i < diskCache.Records.Count; i++)
                {
                    var rec = diskCache.Records[i];
                    if (!string.IsNullOrWhiteSpace(rec.FullSourcePath))
                    {
                        previousCache[Path.GetFullPath(rec.FullSourcePath)] = rec;
                    }
                }
            }
        }

        _byGuid.Clear();
        _bySourcePath.Clear();
        _recordsBySourcePath.Clear();
        _dependenciesByGuid.Clear();
        _dependentsByGuid.Clear();
        _allEntries.Clear();

        var cacheChanged = false;
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assetDirs = _projectService.AssetDirectories;

        for (var d = 0; d < assetDirs.Count; d++)
        {
            var dir = assetDirs[d];
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            var fullDir = Path.GetFullPath(dir);
            var metaFiles = Directory.GetFiles(fullDir, "*.meta", SearchOption.AllDirectories);
            for (var i = 0; i < metaFiles.Length; i++)
            {
                var metaPath = metaFiles[i];
                var sourcePath = metaPath[..^5];
                if (!File.Exists(sourcePath))
                {
                    continue;
                }

                var fullSource = Path.GetFullPath(sourcePath);
                seenSources.Add(fullSource);

                var srcTicks = File.GetLastWriteTimeUtc(fullSource).Ticks;
                var metaTicks = File.GetLastWriteTimeUtc(metaPath).Ticks;
                var relPath = Path.GetRelativePath(fullDir, fullSource).Replace('\\', '/');
                var subJsonPath = ResolveSubManifestPath(relPath);
                var subTicks = !string.IsNullOrEmpty(subJsonPath) && File.Exists(subJsonPath) ? File.GetLastWriteTimeUtc(subJsonPath).Ticks : 0L;

                CachedAssetRecord? record = null;
                if (previousCache.TryGetValue(fullSource, out var cached)
                    && cached.SourceLastWriteTicks == srcTicks
                    && cached.MetaLastWriteTicks == metaTicks
                    && cached.SubJsonLastWriteTicks == subTicks
                    && string.Equals(cached.VirtualPath, relPath, StringComparison.Ordinal))
                {
                    record = cached;
                }
                else
                {
                    record = BuildRecordFromDisk(fullSource, fullDir, srcTicks, metaTicks, subTicks, subJsonPath);
                    cacheChanged = true;
                }

                if (record != null)
                {
                    AddRecordToMemoryLocked(record);
                }
            }
        }

        if (previousCache.Count != _recordsBySourcePath.Count)
        {
            cacheChanged = true;
        }

        if (_contentProvider != null)
        {
            foreach (var (virtualPath, info) in _contentProvider.BuiltInAssets)
            {
                if (info.AssetId == Guid.Empty || info.AssetId == ShaderBytecodePool.POOL_ASSET_ID || _byGuid.ContainsKey(info.AssetId))
                {
                    continue;
                }

                var displayName = Path.GetFileName(virtualPath);
                var entry = new Entry(info.AssetId, string.IsNullOrEmpty(displayName) ? virtualPath : displayName, virtualPath, string.Empty, info.AssetType, string.Empty, IsBuiltIn: true);
                _byGuid[entry.Guid] = entry;
                _allEntries.Add(entry);
            }
        }

        _sortDirty = true;
        EnsureSortedLocked();
        Interlocked.Increment(ref _catalogRevision);

        if (cacheChanged)
        {
            PersistCacheLocked();
        }
    }

    private CachedAssetRecord? BuildRecordFromDisk(string fullSource, string rootDir)
    {
        var metaPath = fullSource + ".meta";
        var srcTicks = File.GetLastWriteTimeUtc(fullSource).Ticks;
        var metaTicks = File.GetLastWriteTimeUtc(metaPath).Ticks;
        var relPath = Path.GetRelativePath(rootDir, fullSource).Replace('\\', '/');
        var subJsonPath = ResolveSubManifestPath(relPath);
        var subTicks = !string.IsNullOrEmpty(subJsonPath) && File.Exists(subJsonPath) ? File.GetLastWriteTimeUtc(subJsonPath).Ticks : 0L;
        return BuildRecordFromDisk(fullSource, rootDir, srcTicks, metaTicks, subTicks, subJsonPath);
    }

    private CachedAssetRecord? BuildRecordFromDisk(string fullSource, string rootDir, long srcTicks, long metaTicks, long subTicks, string? subJsonPath)
    {
        var metaPath = fullSource + ".meta";
        AssetMetadata? meta;
        try
        {
            meta = _projectService.LoadMetadata(metaPath);
        }
        catch
        {
            return null;
        }

        if (meta == null || meta.Id == Guid.Empty)
        {
            return null;
        }

        var ext = Path.GetExtension(fullSource);
        var relPath = Path.GetRelativePath(rootDir, fullSource).Replace('\\', '/');
        var subManifest = subTicks > 0 && !string.IsNullOrEmpty(subJsonPath) ? SubAssetManifest.Load(subJsonPath) : null;

        var subRecords = new List<CachedSubAssetRecord>();
        if (subManifest != null)
        {
            for (var s = 0; s < subManifest.SubAssets.Count; s++)
            {
                var sub = subManifest.SubAssets[s];
                subRecords.Add(new CachedSubAssetRecord
                {
                    SubPath = sub.SubPath,
                    Type = sub.Type,
                    DerivedGuid = GuidUtility.DeriveSubAssetGuid(meta.Id, sub.SubPath),
                });
            }
        }

        var referencedGuids = AssetReferenceExtractor.ExtractReferencedGuids(fullSource, meta, subManifest, meta.Id);

        return new CachedAssetRecord
        {
            FullSourcePath = fullSource,
            VirtualPath = relPath,
            Extension = ext,
            AssetType = meta.Type,
            Guid = meta.Id,
            SourceLastWriteTicks = srcTicks,
            MetaLastWriteTicks = metaTicks,
            SubJsonLastWriteTicks = subTicks,
            SubAssets = subRecords,
            ReferencedGuids = referencedGuids,
        };
    }

    private void AddRecordToMemoryLocked(CachedAssetRecord record)
    {
        _recordsBySourcePath[record.FullSourcePath] = record;

        var fileName = Path.GetFileName(record.FullSourcePath);
        var entry = new Entry(record.Guid, fileName, record.VirtualPath, record.Extension, record.AssetType, record.FullSourcePath, IsBuiltIn: false);
        _byGuid[record.Guid] = entry;
        _bySourcePath[record.FullSourcePath] = entry;
        _allEntries.Add(entry);

        for (var s = 0; s < record.SubAssets.Count; s++)
        {
            var sub = record.SubAssets[s];
            var subVirtual = $"{record.VirtualPath}#{sub.SubPath}";
            var subName = $"{fileName}#{sub.SubPath}";
            var subEntry = new Entry(sub.DerivedGuid, subName, subVirtual, record.Extension, sub.Type, record.FullSourcePath, IsBuiltIn: false);
            _byGuid[sub.DerivedGuid] = subEntry;
            _allEntries.Add(subEntry);
        }

        if (record.ReferencedGuids.Count > 0)
        {
            if (!_dependenciesByGuid.TryGetValue(record.Guid, out var deps))
            {
                deps = new HashSet<Guid>();
                _dependenciesByGuid[record.Guid] = deps;
            }

            for (var i = 0; i < record.ReferencedGuids.Count; i++)
            {
                var target = record.ReferencedGuids[i];
                if (target == Guid.Empty)
                {
                    continue;
                }

                deps.Add(target);
                if (!_dependentsByGuid.TryGetValue(target, out var reverse))
                {
                    reverse = new HashSet<Guid>();
                    _dependentsByGuid[target] = reverse;
                }

                reverse.Add(record.Guid);
            }
        }
    }

    private bool RemoveSourcePathLocked(string fullSource)
    {
        if (!_recordsBySourcePath.Remove(fullSource, out var existing))
        {
            return false;
        }

        var removedGuids = new HashSet<Guid> { existing.Guid };
        for (var s = 0; s < existing.SubAssets.Count; s++)
        {
            removedGuids.Add(existing.SubAssets[s].DerivedGuid);
        }

        foreach (var g in removedGuids)
        {
            _byGuid.Remove(g);
        }

        _bySourcePath.Remove(fullSource);

        for (var i = _allEntries.Count - 1; i >= 0; i--)
        {
            if (!_allEntries[i].IsBuiltIn && removedGuids.Contains(_allEntries[i].Guid))
            {
                _allEntries.RemoveAt(i);
            }
        }

        if (_dependenciesByGuid.Remove(existing.Guid, out var oldDeps))
        {
            foreach (var target in oldDeps)
            {
                if (_dependentsByGuid.TryGetValue(target, out var reverse))
                {
                    reverse.Remove(existing.Guid);
                    if (reverse.Count == 0)
                    {
                        _dependentsByGuid.Remove(target);
                    }
                }
            }
        }

        return true;
    }

    private string? ResolveSubManifestPath(string relPath)
    {
        var cacheDir = _projectService.CacheDirectory;
        if (string.IsNullOrWhiteSpace(cacheDir))
        {
            return null;
        }

        var keyDir = Path.GetDirectoryName(relPath)?.Replace('\\', '/') ?? string.Empty;
        var keyName = Path.GetFileNameWithoutExtension(relPath);
        var extlessKey = string.IsNullOrEmpty(keyDir) ? keyName : $"{keyDir}/{keyName}";
        return Path.Combine(cacheDir, extlessKey.Replace('/', Path.DirectorySeparatorChar)) + ".sub.json";
    }

    private string? FindOwningAssetDirectory(string fullSource)
    {
        var assetDirs = _projectService.AssetDirectories;
        for (var d = assetDirs.Count - 1; d >= 0; d--)
        {
            var dir = assetDirs[d];
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            var fullRoot = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullSource.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return fullRoot;
            }
        }

        return null;
    }

    private void PersistCacheLocked()
    {
        if (string.IsNullOrWhiteSpace(_projectService.CacheDirectory))
        {
            return;
        }

        var data = new AssetRegistryCacheData
        {
            Version = AssetRegistryCacheData.CURRENT_VERSION,
            Records = new List<CachedAssetRecord>(_recordsBySourcePath.Values),
        };
        AssetRegistryCache.Save(_projectService.CacheDirectory, data);
    }
}
