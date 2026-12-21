using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;

namespace Ghost.AssetForge.Core.Services;

public struct BakeConfig()
{
    public bool ForceRebake
    {
        get; set;
    }

    public bool ForceShaderDebugInfo
    {
        get; set;
    }

    public string TargetGraphicsAPI
    {
        get; set;
    } = "DirectX";
}

public class BakeService
{
    private readonly ProjectContext _context;
    private readonly BakerRegistry _bakerRegistry;

    private enum BakeOutcome
    {
        Succeeded,
        Skipped,
        Failed
    }

    public BakeService(ProjectContext context, BakerRegistry bakerRegistry)
    {
        _context = context;
        _bakerRegistry = bakerRegistry;
    }

    public event Action<int, int>? OnProgress;

    /// <summary>
    /// Raised immediately before the baker creates or updates an asset's <c>.meta</c> file, passing the source asset path.
    /// </summary>
    public event Action<string>? OnMetadataWriting;

    /// <summary>
    /// Bakes every asset in the project's asset directories into the cache directory.
    /// Assets are baked in parallel (up to one task per CPU core); shader bakes are
    /// serialized internally by <see cref="ShaderBaker"/> because DXC is not
    /// thread-safe. Returns a <see cref="BakeResult"/> summarizing the run.
    /// </summary>
    public async Task<BakeResult> BakeProjectAsync(BakeConfig config, CancellationToken cancellationToken = default)
    {
        // Map VirtualPath -> AbsolutePath. Later directories overwrite earlier ones.
        var virtualPathToFile = _context.EnumerateAssetFiles(_bakerRegistry.AllSupportedExtensions);

        if (virtualPathToFile.Count == 0)
        {
            Logger.Error("No files found in any Asset directory.");
            return new BakeResult(0, 0, 0, 0, Array.Empty<string>());
        }

        // Duplicate check (by basename) as a pre-scan BEFORE any baking starts.
        // Collecting every duplicate up front avoids the old behaviour of throwing
        // mid-loop and leaving partially-written cache files behind.
        var duplicates = FindDuplicateBaseNames(virtualPathToFile);
        if (duplicates.Count > 0)
        {
            var duplicateFailedAssets = new List<string>();
            foreach (var (key, files) in duplicates)
            {
                Logger.Error($"Duplicate asset name '{key}' found in folder. Files: {string.Join(", ", files)}");
                duplicateFailedAssets.AddRange(files);
            }

            var duplicateFailedCount = duplicateFailedAssets.Count;
            return new BakeResult(virtualPathToFile.Count, 0, virtualPathToFile.Count - duplicateFailedCount, duplicateFailedCount, duplicateFailedAssets);
        }

        var total = virtualPathToFile.Count;
        return await ExecuteBakeTasksAsync(virtualPathToFile, total, config, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Bakes a targeted list of project-relative assets into the cache directory.
    /// Assets whose extension has no registered baker are counted as skipped without failing.
    /// </summary>
    public async Task<BakeResult> BakeAssetsAsync(IReadOnlyList<(string relativePath, string sourceFile)> assets, BakeConfig config, CancellationToken cancellationToken = default)
    {
        if (assets.Count == 0)
        {
            return new BakeResult(0, 0, 0, 0, Array.Empty<string>());
        }

        var pairs = new List<KeyValuePair<string, string>>(assets.Count);
        for (var i = 0; i < assets.Count; i++)
        {
            pairs.Add(new KeyValuePair<string, string>(assets[i].relativePath, assets[i].sourceFile));
        }

        return await ExecuteBakeTasksAsync(pairs, pairs.Count, config, cancellationToken).ConfigureAwait(false);
    }

    private async Task<BakeResult> ExecuteBakeTasksAsync(IEnumerable<KeyValuePair<string, string>> assets, int total, BakeConfig config, CancellationToken cancellationToken)
    {
        var completed = 0;
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;
        var failedAssets = new List<string>();
        var failedAssetsLock = new Lock();

        var processedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentWave = new List<KeyValuePair<string, string>>();

        foreach (var kvp in assets)
        {
            var normalizedRel = kvp.Key.Replace('\\', '/').TrimStart('/');
            if (processedPaths.Add(normalizedRel))
            {
                currentWave.Add(new KeyValuePair<string, string>(normalizedRel, kvp.Value));
            }
        }

        total = currentWave.Count;
        OnProgress?.Invoke(0, total);

        var waveConfig = config;
        while (currentWave.Count > 0)
        {
            var waveEmitted = new List<EmittedAssetEntry>();
            var waveEmittedLock = new Lock();
            var tasks = new List<Task>(currentWave.Count);
            var currentWaveConfig = waveConfig;

            foreach (var kvp in currentWave)
            {
                tasks.Add(Task.Run(async () =>
                {
                    var (outcome, emitted) = await BakeSingleAssetAsync(kvp.Key, kvp.Value, currentWaveConfig, cancellationToken).ConfigureAwait(false);
                    switch (outcome)
                    {
                        case BakeOutcome.Succeeded:
                            Interlocked.Increment(ref succeeded);
                            break;
                        case BakeOutcome.Skipped:
                            Interlocked.Increment(ref skipped);
                            break;
                        case BakeOutcome.Failed:
                            Interlocked.Increment(ref failed);
                            lock (failedAssetsLock)
                            {
                                failedAssets.Add(kvp.Key);
                            }
                            break;
                    }

                    if (emitted.Count > 0)
                    {
                        lock (waveEmittedLock)
                        {
                            waveEmitted.AddRange(emitted);
                        }
                    }

                    var current = Interlocked.Increment(ref completed);
                    OnProgress?.Invoke(current, Volatile.Read(ref total));
                }, cancellationToken));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            var nextWave = new List<KeyValuePair<string, string>>();
            for (var i = 0; i < waveEmitted.Count; i++)
            {
                var emitted = waveEmitted[i];
                var normalizedRel = emitted.RelativePath.Replace('\\', '/').TrimStart('/');
                if (processedPaths.Add(normalizedRel))
                {
                    nextWave.Add(new KeyValuePair<string, string>(normalizedRel, emitted.SourceFile));
                }
            }

            if (nextWave.Count > 0)
            {
                Interlocked.Add(ref total, nextWave.Count);
                OnProgress?.Invoke(Volatile.Read(ref completed), Volatile.Read(ref total));
            }

            currentWave = nextWave;
            // Follow-up emitted assets use incremental checks so reimporting a parent does not force-rebake unchanged dependencies.
            waveConfig.ForceRebake = false;
        }

        Logger.Info("Baking complete.");
        return new BakeResult(total, succeeded, skipped, failed, failedAssets);
    }

    public Task<BakeResult> BakeProjectAsync(CancellationToken cancellationToken = default)
    {
        return BakeProjectAsync(new BakeConfig(), cancellationToken);
    }

    private async Task<(BakeOutcome Outcome, IReadOnlyList<EmittedAssetEntry> EmittedAssets)> BakeSingleAssetAsync(string relativePath, string sourceFile, BakeConfig config, CancellationToken cancellationToken)
    {
        var cacheDir = _context.CacheDirectory;
        var destPath = Path.Combine(cacheDir, relativePath);
        var destDir = Path.GetDirectoryName(destPath);
        if (destDir != null && !Directory.Exists(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        // Path to cache file without extension (cache name = original name without extension)
        var ext = Path.GetExtension(sourceFile);
        var cacheFile = Path.Combine(destDir ?? cacheDir, Path.GetFileNameWithoutExtension(sourceFile));
        var metaFile = sourceFile + ".meta";
        var depsFile = cacheFile + ".deps";

        var baker = _bakerRegistry.GetBaker(ext);
        var settingsType = _bakerRegistry.GetSettingsType(ext);

        if (baker == null)
        {
            if (!string.Equals(ext, ".hlsl", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".h", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Warning($"No baker for {ext}. Skip.");
            }

            return (BakeOutcome.Skipped, Array.Empty<EmittedAssetEntry>());
        }

        var needsBake = true;
        if (!config.ForceRebake && settingsType != null && File.Exists(cacheFile) && File.Exists(metaFile))
        {
            var fileinfo = new FileInfo(cacheFile);
            if (fileinfo.Length > CacheFileHeader.SIZE)
            {
                var srcTime = File.GetLastWriteTimeUtc(sourceFile);
                var metaTime = File.GetLastWriteTimeUtc(metaFile);
                var cacheTime = File.GetLastWriteTimeUtc(cacheFile);

                if (cacheTime >= srcTime && cacheTime >= metaTime)
                {
                    var isUpToDate = true;

                    // If a .deps file exists, verify all dependencies are older than cacheTime
                    if (File.Exists(depsFile))
                    {
                        foreach (var depLine in File.ReadLines(depsFile))
                        {
                            var depPath = depLine.Trim();
                            if (string.IsNullOrEmpty(depPath))
                            {
                                continue;
                            }

                            if (!File.Exists(depPath) || File.GetLastWriteTimeUtc(depPath) > cacheTime)
                            {
                                isUpToDate = false;
                                break;
                            }
                        }
                    }
                    else if (baker is IAssetDependencyScanner)
                    {
                        // Baker declares dependencies, but .deps file does not exist yet -> must bake to create .deps
                        isUpToDate = false;
                    }

                    if (isUpToDate)
                    {
                        // Timestamps say the cache file is up to date, but it may have been
                        // produced by an older baker version or a different settings type.
                        // Validate the embedded CacheFileHeader (magic + baker version) and
                        // force a rebake on any mismatch; otherwise stale content could be
                        // packed silently and crash at runtime.
                        var expectedBakerVersion = CacheFileHeader.ComputeBakerVersion(baker.GetType(), settingsType);
                        using var headerFs = new FileStream(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (CacheFileHeader.TryReadFrom(headerFs, out var header)
                            && header.magic == CacheFileHeader.MAGIC
                            && header.bakerVersion == expectedBakerVersion)
                        {
                            needsBake = false;
                        }
                    }
                }
            }
        }

        if (!needsBake)
        {
            Logger.Info($"Skipping {relativePath} (Up to date)");
            return (BakeOutcome.Skipped, Array.Empty<EmittedAssetEntry>());
        }

        var metadata = ProjectContext.LoadMetadata(metaFile);

        Logger.Info($"Baking {relativePath}...");

        var createdMetadata = false;
        if (metadata == null)
        {
            metadata = new AssetMetadata
            {
                Id = Guid.NewGuid(),
                Type = AssetType.Unknown,
                Settings = _bakerRegistry.CreateDefaultSettings(ext)
            };
            createdMetadata = true;
        }

        if (metadata.Settings == null)
        {
            Logger.Error($"Missing settings in metadata for {sourceFile}. Skip.");
            return (BakeOutcome.Failed, Array.Empty<EmittedAssetEntry>());
        }

        var ctx = new AssetBakerContext
        {
            AssetId = metadata.Id,
            SourceFile = sourceFile,
            RelativePath = relativePath,
            AssetDirectories = _context.AssetDirectories,
            BakeConfig = config,
            BakerRegistry = _bakerRegistry,
            CompressOutput = baker.CompressOutput,
            OutputAssetType = AssetType.Unknown
        };

        var tempCacheFile = cacheFile + ".tmp";
        var subAssetStreams = new List<Stream>();
        var subAssetCacheDir = cacheFile + ".sub";
        ctx.SubAssetStreamFactory = subPath =>
        {
            var subCachePath = Path.Combine(subAssetCacheDir, subPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(subCachePath)!);
            var stream = new FileStream(subCachePath, FileMode.Create, FileAccess.Write);
            lock (subAssetStreams)
            {
                subAssetStreams.Add(stream);
            }
            return stream;
        };

        try
        {
            // TODO: In memory cache for small assets.
            await using (var fs = new FileStream(tempCacheFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                // Write the CacheFileHeader (magic + baker version) before the baker's payload
                // so future bakes can detect incompatible content formats and force a rebake.
                // settingsType is guaranteed non-null here: BakerRegistry registers the settings
                // type alongside the baker, and we returned Skipped above when the baker is null.
                var cacheHeader = new CacheFileHeader
                {
                    bakerVersion = CacheFileHeader.ComputeBakerVersion(baker.GetType(), settingsType!),
                    flags = baker.CompressOutput ? CacheFileFlags.None : CacheFileFlags.SkipPackCompression,
                    outputAssetType = AssetType.Unknown
                };
                cacheHeader.WriteTo(fs);

                await baker.BakeAssetAsync(sourceFile, fs, metadata.Settings, ctx, cancellationToken).ConfigureAwait(false);

                var finalFlags = ctx.CompressOutput ? CacheFileFlags.None : CacheFileFlags.SkipPackCompression;
                var finalOutputType = ctx.OutputAssetType;
                if (finalFlags != cacheHeader.flags || finalOutputType != cacheHeader.outputAssetType)
                {
                    cacheHeader.flags = finalFlags;
                    cacheHeader.outputAssetType = finalOutputType;
                    fs.Seek(0, SeekOrigin.Begin);
                    cacheHeader.WriteTo(fs);
                }
            }

            // Close any open sub-asset streams before moving files and saving manifests
            lock (subAssetStreams)
            {
                foreach (var stream in subAssetStreams)
                {
                    stream.Dispose();
                }

                subAssetStreams.Clear();
            }

            // Persist metadata before moving cacheFile so cacheTime >= metaTime for incremental builds.
            var resolvedOutputType = ctx.OutputAssetType;
            if (createdMetadata)
            {
                metadata = new AssetMetadata
                {
                    Id = metadata.Id,
                    Type = resolvedOutputType,
                    Settings = metadata.Settings,
                };
                OnMetadataWriting?.Invoke(sourceFile);
                ProjectContext.SaveMetadata(metaFile, metadata);
                Logger.Info($"Created default metadata for {relativePath}.");
            }
            else if (resolvedOutputType != AssetType.Unknown && metadata.Type != resolvedOutputType)
            {
                metadata = new AssetMetadata
                {
                    Id = metadata.Id,
                    Type = resolvedOutputType,
                    Settings = metadata.Settings,
                };
                OnMetadataWriting?.Invoke(sourceFile);
                ProjectContext.SaveMetadata(metaFile, metadata);
                Logger.Info($"Updated asset type metadata for {relativePath} to {resolvedOutputType}.");
            }

            File.Move(tempCacheFile, cacheFile, overwrite: true);

            var headerFile = cacheFile + ".header";
            var tempHeaderFile = headerFile + ".tmp";
            if (!ctx.AssetHeader.IsEmpty)
            {
                await using (var hdrFs = new FileStream(tempHeaderFile, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await hdrFs.WriteAsync(ctx.AssetHeader, cancellationToken).ConfigureAwait(false);
                }
                File.Move(tempHeaderFile, headerFile, overwrite: true);
            }
            else if (File.Exists(headerFile))
            {
                File.Delete(headerFile);
            }

            if (ctx.SubAssets.Count > 0 || ctx.AssetDependencies.Count > 0)
            {
                var subManifest = new SubAssetManifest();
                subManifest.Dependencies.AddRange(ctx.AssetDependencies);
                foreach (var sub in ctx.SubAssets)
                {
                    subManifest.SubAssets.Add(new SubAssetManifest.SubAssetRecord(sub.SubPath, sub.Type, new List<Guid>(sub.Dependencies), sub.CompressOutput));
                }
                subManifest.Save(cacheFile + ".sub.json");

                foreach (var sub in ctx.SubAssets)
                {
                    Logger.Info($"  Sub-asset: {relativePath}#{sub.SubPath} ({sub.Type})");
                }
            }

            // Write .deps file if dependencies were tracked or baker is a dependency scanner
            if (ctx.Dependencies.Count > 0 || baker is IAssetDependencyScanner)
            {
                await File.WriteAllLinesAsync(depsFile, ctx.Dependencies, cancellationToken).ConfigureAwait(false);
            }

            return (BakeOutcome.Succeeded, ctx.EmittedAssets);
        }
        catch (OperationCanceledException)
        {
            CleanupFailedBake(cacheFile, tempCacheFile, subAssetCacheDir, depsFile, subAssetStreams);
            throw;
        }
        catch (Exception ex)
        {
            CleanupFailedBake(cacheFile, tempCacheFile, subAssetCacheDir, depsFile, subAssetStreams);
            Logger.Error($"Failed to bake {relativePath}: {ex.Message}");
            return (BakeOutcome.Failed, Array.Empty<EmittedAssetEntry>());
        }
    }

    private static void CleanupFailedBake(string cacheFile, string tempCacheFile, string subAssetCacheDir, string depsFile, List<Stream> subAssetStreams)
    {
        lock (subAssetStreams)
        {
            foreach (var stream in subAssetStreams)
            {
                try
                {
                    stream.Dispose();
                }
                catch
                {
                }
            }
            subAssetStreams.Clear();
        }

        try
        {
            if (File.Exists(tempCacheFile))
            {
                File.Delete(tempCacheFile);
            }

            if (File.Exists(cacheFile))
            {
                File.Delete(cacheFile);
            }

            var headerFile = cacheFile + ".header";
            if (File.Exists(headerFile))
            {
                File.Delete(headerFile);
            }

            var tempHeaderFile = headerFile + ".tmp";
            if (File.Exists(tempHeaderFile))
            {
                File.Delete(tempHeaderFile);
            }

            var subJson = cacheFile + ".sub.json";
            if (File.Exists(subJson))
            {
                File.Delete(subJson);
            }

            if (File.Exists(depsFile))
            {
                File.Delete(depsFile);
            }

            if (Directory.Exists(subAssetCacheDir))
            {
                Directory.Delete(subAssetCacheDir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to cleanup artifacts after failed bake for {cacheFile}: {ex.Message}");
        }
    }

    private static List<KeyValuePair<string, List<string>>> FindDuplicateBaseNames(Dictionary<string, string> virtualPathToFile)
    {
        var baseNames = new Dictionary<string, List<string>>();
        foreach (var virtualPath in virtualPathToFile.Keys)
        {
            var dir = Path.GetDirectoryName(virtualPath) ?? string.Empty;
            var nameWithoutExt = Path.GetFileNameWithoutExtension(virtualPath);
            var key = Path.Combine(dir, nameWithoutExt).Replace('\\', '/');

            if (!baseNames.TryGetValue(key, out var files))
            {
                files = new List<string>();
                baseNames[key] = files;
            }

            files.Add(virtualPath);
        }

        return baseNames.Where(kvp => kvp.Value.Count > 1).ToList();
    }
}
