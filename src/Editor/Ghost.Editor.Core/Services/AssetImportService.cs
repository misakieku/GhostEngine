using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Core.Utilities;
using System.Threading.Channels;

namespace Ghost.Editor.Core.Services;

/// <summary>
/// Asynchronous Explorer drag-and-drop asset importer backed by <see cref="ProjectService"/> and <see cref="BakeService"/>.
/// Files without a registered baker are still copied into the project folder so project panels display them,
/// while supported assets are baked in the background without stalling the render loop.
/// </summary>
public sealed class AssetImportService : IDisposable
{
    public readonly record struct ImportProgressSnapshot(bool IsImporting, int CompletedFiles, int TotalFiles, string CurrentItemName);

    private readonly record struct ImportRequest(string[] DroppedPaths, string TargetDirectory, bool IsReimport, bool ForceRebake, PendingImportItem[]? PrebuiltItems = null, PendingOrmPackGroup[]? OrmGroups = null);

    private readonly ProjectService _projectService;
    private readonly Channel<ImportRequest> _queue = Channel.CreateUnbounded<ImportRequest>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _statusLock = new();
    private readonly Task _workerTask;

    private bool _isImporting;
    private int _completedFiles;
    private int _totalFiles;
    private string _currentItemName = string.Empty;
    private int _importRevision;
    private bool _disposed;
    private ProjectFileWatcherService? _fileWatcher;

    public AssetImportService(ProjectService projectService)
    {
        _projectService = projectService;
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    public void AttachFileWatcher(ProjectFileWatcherService? fileWatcher)
    {
        _fileWatcher = fileWatcher;
    }

    public int ImportRevision => Volatile.Read(ref _importRevision);

    public event Action? ProjectCacheUpdated;

    public event Action<IReadOnlyList<string>>? ProjectSourcePathsUpdated;

    public event Action<IReadOnlyList<Guid>>? ProjectAssetsBaked;

    public ImportProgressSnapshot GetProgress()
    {
        lock (_statusLock)
        {
            return new ImportProgressSnapshot(_isImporting, _completedFiles, _totalFiles, _currentItemName);
        }
    }

    public (List<PendingImportItem> Items, List<PendingOrmPackGroup> OrmGroups) BuildPendingImportItems(string[] droppedPaths, string targetDirectory, bool applyNamingPresets = true)
    {
        var items = new List<PendingImportItem>();
        var ormGroups = new List<PendingOrmPackGroup>();
        if (_projectService.CurrentProject == null || droppedPaths.Length == 0)
        {
            return (items, ormGroups);
        }

        var baseContext = _projectService.GetContext();
        var primaryAssetDir = baseContext.AssetDirectories.LastOrDefault();
        if (string.IsNullOrEmpty(primaryAssetDir))
        {
            return (items, ormGroups);
        }

        var fullPrimaryDir = Path.GetFullPath(primaryAssetDir);
        var baseTargetDir = ResolveTargetDirectory(fullPrimaryDir, targetDirectory);
        var baseVirtualDir = GetRelativeVirtualDirectory(fullPrimaryDir, baseTargetDir);
        var expanded = ExpandDroppedPaths(droppedPaths, baseVirtualDir);

        var pathsBySubDir = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < expanded.Count; i++)
        {
            var (sourceFile, virtualSubDir) = expanded[i];
            var destDir = string.IsNullOrEmpty(virtualSubDir) ? fullPrimaryDir : Path.Combine(fullPrimaryDir, virtualSubDir);
            var destFilePath = Path.GetFullPath(Path.Combine(destDir, Path.GetFileName(sourceFile)));
            var ext = Path.GetExtension(sourceFile);
            var hasBaker = _projectService.BakerRegistry.HasBaker(ext);
            var assetType = hasBaker ? _projectService.BakerRegistry.DetectAssetType(ext) : AssetType.Unknown;
            var alreadyExists = File.Exists(destFilePath);

            AssetMetadata? draftMeta = null;
            var baselineJson = string.Empty;
            if (hasBaker)
            {
                var existingId = alreadyExists ? (_projectService.LoadMetadata(destFilePath + ".meta")?.Id ?? Guid.Empty) : Guid.Empty;
                draftMeta = new AssetMetadata
                {
                    Id = existingId != Guid.Empty ? existingId : Guid.NewGuid(),
                    Type = assetType,
                    Settings = ImportPresetDetector.CreateDefaultSettings(sourceFile, _projectService.BakerRegistry, applyNamingPresets),
                };
                baselineJson = _projectService.SerializeMetadata(draftMeta);
            }

            var relDisplay = string.IsNullOrEmpty(virtualSubDir)
                ? Path.GetFileName(sourceFile)
                : $"{virtualSubDir.Replace('\\', '/')}/{Path.GetFileName(sourceFile)}";

            items.Add(new PendingImportItem
            {
                SourcePath = Path.GetFullPath(sourceFile),
                TargetVirtualSubDir = virtualSubDir,
                TargetDirectory = destDir,
                DisplayRelativePath = relDisplay,
                IsNewImport = true,
                HasBaker = hasBaker,
                AlreadyExists = alreadyExists,
                ConflictAction = ImportConflictAction.Overwrite,
                Included = true,
                Metadata = draftMeta,
                BaselineJson = baselineJson,
            });

            if (!pathsBySubDir.TryGetValue(virtualSubDir, out var subList))
            {
                subList = new List<string>();
                pathsBySubDir[virtualSubDir] = subList;
            }
            subList.Add(Path.GetFullPath(sourceFile));
        }

        foreach (var (virtualSubDir, groupPaths) in pathsBySubDir)
        {
            var destDir = string.IsNullOrEmpty(virtualSubDir) ? fullPrimaryDir : Path.Combine(fullPrimaryDir, virtualSubDir);
            var detected = OrmTexturePacker.DetectOrmGroups(groupPaths);
            for (var i = 0; i < detected.Count; i++)
            {
                var g = detected[i];
                ormGroups.Add(new PendingOrmPackGroup
                {
                    Stem = g.Stem,
                    TargetDirectory = destDir,
                    TargetVirtualSubDir = virtualSubDir,
                    OcclusionPath = g.OcclusionPath,
                    RoughnessPath = g.RoughnessPath,
                    InvertRoughness = g.InvertRoughness,
                    MetallicPath = g.MetallicPath,
                    OutputFileName = g.OutputFileName,
                    Enabled = false,
                    SkipSourceFiles = true,
                });
            }
        }

        return (items, ormGroups);
    }

    /// <summary>
    /// Builds pending in-place import items for brand-new external files already located under <see cref="ProjectService.AssetDirectories"/>.
    /// </summary>
    public (List<PendingImportItem> Items, List<PendingOrmPackGroup> OrmGroups) BuildPendingInPlaceImportItems(IReadOnlyList<string> assetFilePaths, bool applyNamingPresets = true)
    {
        var items = new List<PendingImportItem>();
        var ormGroups = new List<PendingOrmPackGroup>();
        if (_projectService.CurrentProject == null || assetFilePaths.Count == 0)
        {
            return (items, ormGroups);
        }

        var baseContext = _projectService.GetContext();
        var primaryAssetDir = baseContext.AssetDirectories.LastOrDefault();
        if (string.IsNullOrEmpty(primaryAssetDir))
        {
            return (items, ormGroups);
        }

        var fullPrimaryDir = Path.GetFullPath(primaryAssetDir);
        var pathsBySubDir = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < assetFilePaths.Count; i++)
        {
            var raw = assetFilePaths[i];
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(raw);
            var ext = Path.GetExtension(fullPath);
            var hasBaker = _projectService.BakerRegistry.HasBaker(ext);
            var assetType = hasBaker ? _projectService.BakerRegistry.DetectAssetType(ext) : AssetType.Unknown;

            var dir = Path.GetDirectoryName(fullPath) ?? fullPrimaryDir;
            var virtualSubDir = Path.GetRelativePath(fullPrimaryDir, dir);
            if (virtualSubDir == ".")
            {
                virtualSubDir = string.Empty;
            }

            AssetMetadata? draftMeta = null;
            var baselineJson = string.Empty;
            if (hasBaker)
            {
                draftMeta = new AssetMetadata
                {
                    Id = Guid.NewGuid(),
                    Type = assetType,
                    Settings = ImportPresetDetector.CreateDefaultSettings(fullPath, _projectService.BakerRegistry, applyNamingPresets),
                };
                baselineJson = _projectService.SerializeMetadata(draftMeta);
            }

            var relDisplay = string.IsNullOrEmpty(virtualSubDir)
                ? Path.GetFileName(fullPath)
                : $"{virtualSubDir.Replace('\\', '/')}/{Path.GetFileName(fullPath)}";

            items.Add(new PendingImportItem
            {
                SourcePath = fullPath,
                TargetVirtualSubDir = virtualSubDir,
                TargetDirectory = dir,
                DisplayRelativePath = relDisplay,
                IsNewImport = true,
                IsAlreadyInAssets = true,
                HasBaker = hasBaker,
                AlreadyExists = false,
                ConflictAction = ImportConflictAction.Overwrite,
                Included = true,
                Metadata = draftMeta,
                BaselineJson = baselineJson,
            });

            if (!pathsBySubDir.TryGetValue(virtualSubDir, out var subList))
            {
                subList = new List<string>();
                pathsBySubDir[virtualSubDir] = subList;
            }
            subList.Add(fullPath);
        }

        foreach (var (virtualSubDir, groupPaths) in pathsBySubDir)
        {
            var destDir = string.IsNullOrEmpty(virtualSubDir) ? fullPrimaryDir : Path.Combine(fullPrimaryDir, virtualSubDir);
            var detected = OrmTexturePacker.DetectOrmGroups(groupPaths);
            for (var i = 0; i < detected.Count; i++)
            {
                var g = detected[i];
                ormGroups.Add(new PendingOrmPackGroup
                {
                    Stem = g.Stem,
                    TargetDirectory = destDir,
                    TargetVirtualSubDir = virtualSubDir,
                    OcclusionPath = g.OcclusionPath,
                    RoughnessPath = g.RoughnessPath,
                    InvertRoughness = g.InvertRoughness,
                    MetallicPath = g.MetallicPath,
                    OutputFileName = g.OutputFileName,
                    Enabled = false,
                    SkipSourceFiles = false,
                });
            }
        }

        return (items, ormGroups);
    }

    public void EnqueueImport(string[] droppedPaths, string targetDirectory)
    {
        if (_disposed || droppedPaths.Length == 0 || _projectService.CurrentProject == null)
        {
            return;
        }

        _queue.Writer.TryWrite(new ImportRequest(droppedPaths, targetDirectory, IsReimport: false, ForceRebake: false));
    }

    public void EnqueueImport(IReadOnlyList<PendingImportItem> items, IReadOnlyList<PendingOrmPackGroup>? ormGroups = null)
    {
        if (_disposed || _projectService.CurrentProject == null)
        {
            return;
        }

        var itemsCopy = items.Count == 0 ? Array.Empty<PendingImportItem>() : items.ToArray();
        var groupsCopy = ormGroups is { Count: > 0 } ? ormGroups.ToArray() : null;
        if (itemsCopy.Length == 0 && groupsCopy == null)
        {
            return;
        }

        _queue.Writer.TryWrite(new ImportRequest(Array.Empty<string>(), string.Empty, IsReimport: false, ForceRebake: false, itemsCopy, groupsCopy));
    }

    public void EnqueueReimport(string assetFilePath, bool forceRebake = true)
    {
        if (_disposed || string.IsNullOrWhiteSpace(assetFilePath) || _projectService.CurrentProject == null)
        {
            return;
        }

        _queue.Writer.TryWrite(new ImportRequest(new[] { assetFilePath }, string.Empty, IsReimport: true, ForceRebake: forceRebake));
    }

    public void EnqueueReimport(IReadOnlyList<string> assetFilePaths, bool forceRebake = true)
    {
        if (_disposed || assetFilePaths.Count == 0 || _projectService.CurrentProject == null)
        {
            return;
        }

        var copy = new string[assetFilePaths.Count];
        for (var i = 0; i < assetFilePaths.Count; i++)
        {
            copy[i] = assetFilePaths[i];
        }

        _queue.Writer.TryWrite(new ImportRequest(copy, string.Empty, IsReimport: true, ForceRebake: forceRebake));
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var request in _queue.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                try
                {
                    if (request.IsReimport)
                    {
                        await ReimportBatchAsync(request.DroppedPaths, request.ForceRebake, _cts.Token).ConfigureAwait(false);
                    }
                    else if (request.PrebuiltItems != null)
                    {
                        await ImportPrebuiltBatchAsync(request.PrebuiltItems, request.OrmGroups, request.ForceRebake, _cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await ImportBatchAsync(request, _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Asset import failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            SetProgress(false, 0, 0, string.Empty);
        }
    }

    private async Task ReimportBatchAsync(string[] assetFilePaths, bool forceRebake, CancellationToken cancellationToken)
    {
        if (assetFilePaths.Length == 0)
        {
            return;
        }

        var baseContext = _projectService.GetContext();
        var primaryAssetDir = baseContext.AssetDirectories.LastOrDefault();
        if (string.IsNullOrEmpty(primaryAssetDir))
        {
            return;
        }

        var fullPrimaryDir = Path.GetFullPath(primaryAssetDir);
        var targets = new List<(string relativePath, string sourceFile)>(assetFilePaths.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < assetFilePaths.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawPath = assetFilePaths[i];
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
            {
                Logger.Warning($"Cannot reimport missing asset: {rawPath}");
                continue;
            }

            var fullAssetPath = Path.GetFullPath(rawPath);
            if (!seen.Add(fullAssetPath))
            {
                continue;
            }

            var ext = Path.GetExtension(fullAssetPath);
            if (!_projectService.BakerRegistry.HasBaker(ext))
            {
                Logger.Info($"Skipped reimport for '{Path.GetFileName(fullAssetPath)}' (no baker for '{ext}').");
                continue;
            }

            var metaFilePath = fullAssetPath + ".meta";
            if (!File.Exists(metaFilePath))
            {
                var defaultMeta = _projectService.GetOrCreateMetadata(fullAssetPath);
                if (defaultMeta != null)
                {
                    _fileWatcher?.SuppressPath(fullAssetPath);
                    _projectService.SaveMetadata(metaFilePath, defaultMeta);
                    Interlocked.Increment(ref _importRevision);
                }
            }

            var relativePath = Path.GetRelativePath(fullPrimaryDir, fullAssetPath).Replace('\\', '/');
            targets.Add((relativePath, fullAssetPath));
        }

        if (targets.Count == 0)
        {
            return;
        }

        var result = await RunBakeTargetsAsync(baseContext, targets, forceRebake, cancellationToken).ConfigureAwait(false);
        SetProgress(false, 0, 0, string.Empty);
        NotifyBakedAssets(baseContext, targets, result);
        Interlocked.Increment(ref _importRevision);

        Logger.Info($"Reimport finished ({targets.Count} asset(s)): {result.Succeeded} baked, {result.Skipped} skipped, {result.Failed} failed.");
    }

    private async Task ImportPrebuiltBatchAsync(PendingImportItem[] items, PendingOrmPackGroup[]? ormGroups, bool forceRebake, CancellationToken cancellationToken)
    {
        var baseContext = _projectService.GetContext();
        var primaryAssetDir = baseContext.AssetDirectories.LastOrDefault();
        if (string.IsNullOrEmpty(primaryAssetDir))
        {
            return;
        }

        var skippedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bakeTargets = new List<(string relativePath, string sourceFile)>();
        var copiedCount = 0;
        var skippedNoBakerCount = 0;

        if (ormGroups != null)
        {
            for (var i = 0; i < ormGroups.Length; i++)
            {
                var group = ormGroups[i];
                if (!group.Enabled || !group.SkipSourceFiles)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(group.OcclusionPath)) skippedSources.Add(Path.GetFullPath(group.OcclusionPath));
                if (!string.IsNullOrWhiteSpace(group.RoughnessPath)) skippedSources.Add(Path.GetFullPath(group.RoughnessPath));
                if (!string.IsNullOrWhiteSpace(group.MetallicPath)) skippedSources.Add(Path.GetFullPath(group.MetallicPath));
            }
        }

        var totalWork = items.Length + (ormGroups?.Length ?? 0);
        SetProgress(true, 0, Math.Max(1, totalWork), "Preparing import...");

        if (ormGroups != null)
        {
            for (var i = 0; i < ormGroups.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group = ormGroups[i];
                if (!group.Enabled)
                {
                    continue;
                }

                SetProgress(true, i, Math.Max(1, totalWork), $"Packing {group.OutputFileName}");
                var tempOrmPath = Path.Combine(Path.GetTempPath(), $"ghost_orm_stage_{Guid.NewGuid():N}.png");
                try
                {
                    var req = new OrmPackRequest(
                        new OrmChannelInput(group.OcclusionPath, null, 0, false, 255),
                        new OrmChannelInput(group.RoughnessPath, null, 0, group.InvertRoughness, 128),
                        new OrmChannelInput(group.MetallicPath, null, 0, false, 0),
                        tempOrmPath);

                    var packRes = OrmTexturePacker.PackToPngFile(req);
                    if (packRes.IsFailure)
                    {
                        Logger.Error(packRes.Message);
                        continue;
                    }

                    var ormMeta = new AssetMetadata
                    {
                        Id = Guid.NewGuid(),
                        Type = AssetType.Texture,
                        Settings = ImportPresetDetector.CreateDefaultSettings(group.OutputFileName, _projectService.BakerRegistry, applyNamingRules: false),
                    };
                    ImportPresetDetector.ApplyPreset(ormMeta.Settings, TextureImportPreset.OrmPacked);

                    var ormDestPath = Path.Combine(group.TargetDirectory, group.OutputFileName);
                    _fileWatcher?.SuppressPath(ormDestPath);
                    var importedOrm = _projectService.ImportAssetFile(tempOrmPath, group.TargetVirtualSubDir, ormMeta, overwrite: true, targetFileNameOverride: group.OutputFileName);
                    if (importedOrm != null)
                    {
                        copiedCount++;
                        Interlocked.Increment(ref _importRevision);
                        if (importedOrm.Value.HasBaker)
                        {
                            bakeTargets.Add((importedOrm.Value.RelativePath, importedOrm.Value.DestinationPath));
                        }
                    }
                }
                finally
                {
                    if (File.Exists(tempOrmPath))
                    {
                        try
                        {
                            File.Delete(tempOrmPath);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }

        for (var i = 0; i < items.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[i];
            if (!item.Included || skippedSources.Contains(Path.GetFullPath(item.SourcePath)))
            {
                continue;
            }

            if (item.AlreadyExists && item.ConflictAction == ImportConflictAction.Skip)
            {
                continue;
            }

            string? fileNameOverride = null;
            if (item.AlreadyExists && item.ConflictAction == ImportConflictAction.KeepBoth)
            {
                fileNameOverride = ResolveUniqueFileName(item.TargetDirectory, Path.GetFileName(item.SourcePath));
            }

            SetProgress(true, (ormGroups?.Length ?? 0) + i, Math.Max(1, totalWork), $"Importing {fileNameOverride ?? item.DisplayName}");

            var targetName = fileNameOverride ?? Path.GetFileName(item.SourcePath);
            _fileWatcher?.SuppressPath(Path.Combine(item.TargetDirectory, targetName));

            var imported = _projectService.ImportAssetFile(item.SourcePath, item.TargetVirtualSubDir, item.Metadata, overwrite: true, targetFileNameOverride: fileNameOverride);
            if (imported == null)
            {
                continue;
            }

            copiedCount++;
            Interlocked.Increment(ref _importRevision);

            if (imported.Value.HasBaker)
            {
                bakeTargets.Add((imported.Value.RelativePath, imported.Value.DestinationPath));
            }
            else
            {
                skippedNoBakerCount++;
            }
        }

        var bakedSucceeded = 0;
        var bakedSkipped = 0;
        var bakedFailed = 0;

        if (bakeTargets.Count > 0)
        {
            var bakeResult = await RunBakeTargetsAsync(baseContext, bakeTargets, forceRebake, cancellationToken).ConfigureAwait(false);
            bakedSucceeded = bakeResult.Succeeded;
            bakedSkipped = bakeResult.Skipped;
            bakedFailed = bakeResult.Failed;
            NotifyBakedAssets(baseContext, bakeTargets, bakeResult);
            Interlocked.Increment(ref _importRevision);
        }

        SetProgress(false, 0, 0, string.Empty);
        var totalSkipped = skippedNoBakerCount + bakedSkipped;
        Logger.Info($"Import finished: {copiedCount} file(s) added ({bakedSucceeded} baked, {totalSkipped} skipped, {bakedFailed} failed).");
    }

    private static string ResolveUniqueFileName(string targetDirectory, string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var index = 1;
        while (true)
        {
            var candidate = $"{stem}_{index}{ext}";
            if (!File.Exists(Path.Combine(targetDirectory, candidate)))
            {
                return candidate;
            }

            index++;
        }
    }

    private async Task ImportBatchAsync(ImportRequest request, CancellationToken cancellationToken)
    {
        var baseContext = _projectService.GetContext();
        var primaryAssetDir = baseContext.AssetDirectories.LastOrDefault();
        if (string.IsNullOrEmpty(primaryAssetDir))
        {
            return;
        }

        var fullPrimaryDir = Path.GetFullPath(primaryAssetDir);
        var baseTargetDir = ResolveTargetDirectory(fullPrimaryDir, request.TargetDirectory);
        var baseVirtualDir = GetRelativeVirtualDirectory(fullPrimaryDir, baseTargetDir);

        var itemsToImport = ExpandDroppedPaths(request.DroppedPaths, baseVirtualDir);
        if (itemsToImport.Count == 0)
        {
            return;
        }

        SetProgress(true, 0, itemsToImport.Count, "Copying files...");

        var bakeTargets = new List<(string relativePath, string sourceFile)>();
        var copiedCount = 0;
        var skippedNoBakerCount = 0;

        for (var i = 0; i < itemsToImport.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (sourceFile, virtualSubDir) = itemsToImport[i];
            var fileName = Path.GetFileName(sourceFile);

            SetProgress(true, i, itemsToImport.Count, $"Importing {fileName}");

            var targetDest = Path.Combine(fullPrimaryDir, virtualSubDir, fileName);
            _fileWatcher?.SuppressPath(targetDest);
            var imported = _projectService.ImportAssetFile(sourceFile, virtualSubDir);
            if (imported == null)
            {
                continue;
            }

            copiedCount++;
            Interlocked.Increment(ref _importRevision);

            if (imported.Value.HasBaker)
            {
                bakeTargets.Add((imported.Value.RelativePath, imported.Value.DestinationPath));
            }
            else
            {
                skippedNoBakerCount++;
                var ext = Path.GetExtension(fileName);
                Logger.Info($"Imported '{imported.Value.RelativePath}' (no baker for '{ext}'; skipped baking).");
            }
        }

        var bakedSucceeded = 0;
        var bakedSkipped = 0;
        var bakedFailed = 0;

        if (bakeTargets.Count > 0)
        {
            var bakeResult = await RunBakeTargetsAsync(baseContext, bakeTargets, request.ForceRebake, cancellationToken).ConfigureAwait(false);
            bakedSucceeded = bakeResult.Succeeded;
            bakedSkipped = bakeResult.Skipped;
            bakedFailed = bakeResult.Failed;
            NotifyBakedAssets(baseContext, bakeTargets, bakeResult);
            Interlocked.Increment(ref _importRevision);
        }

        SetProgress(false, 0, 0, string.Empty);

        var totalSkipped = skippedNoBakerCount + bakedSkipped;
        Logger.Info($"Import finished: {copiedCount} file(s) added ({bakedSucceeded} baked, {totalSkipped} skipped, {bakedFailed} failed).");
    }

    private async Task<BakeResult> RunBakeTargetsAsync(ProjectContext baseContext, IReadOnlyList<(string relativePath, string sourceFile)> bakeTargets, bool forceRebake, CancellationToken cancellationToken)
    {
        await WaitForFilesReadableAsync(bakeTargets, cancellationToken).ConfigureAwait(false);

        var bakeContext = BuildBakeContext(baseContext);
        var bakeService = new BakeService(bakeContext, _projectService.BakerRegistry);
        bakeService.OnProgress += (done, total) => SetProgress(true, done, total, total == 1 ? $"Baking {Path.GetFileName(bakeTargets[0].relativePath)}" : $"Baking assets ({done}/{total})");

        var bakeConfig = new BakeConfig
        {
            ForceRebake = forceRebake,
            ForceShaderDebugInfo = true,
            TargetGraphicsAPI = "DirectX",
        };

        var bakeResult = await bakeService.BakeAssetsAsync(bakeTargets, bakeConfig, cancellationToken).ConfigureAwait(false);
        if (bakeResult.Failed > 0)
        {
            foreach (var failedAsset in bakeResult.FailedAssets)
            {
                Logger.Error($"Failed to bake asset: {failedAsset}");
            }
        }

        return bakeResult;
    }

    private static async Task WaitForFilesReadableAsync(IReadOnlyList<(string relativePath, string sourceFile)> targets, CancellationToken cancellationToken)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            var path = targets[i].sourceFile;
            if (!File.Exists(path))
            {
                continue;
            }

            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    break;
                }
                catch (IOException) when (attempt < 4)
                {
                    await Task.Delay(80, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private void NotifyBakedAssets(ProjectContext baseContext, IReadOnlyList<(string relativePath, string sourceFile)> targets, BakeResult bakeResult)
    {
        ProjectCacheUpdated?.Invoke();

        if (targets.Count > 0 && ProjectSourcePathsUpdated != null)
        {
            var paths = new string[targets.Count];
            for (var i = 0; i < targets.Count; i++)
            {
                paths[i] = targets[i].sourceFile;
            }
            ProjectSourcePathsUpdated.Invoke(paths);
        }

        if (bakeResult.Succeeded <= 0 || ProjectAssetsBaked == null)
        {
            return;
        }

        var bakedGuids = new List<Guid>(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            var meta = _projectService.LoadMetadata(targets[i].sourceFile + ".meta");
            if (meta == null || meta.Id == Guid.Empty)
            {
                continue;
            }

            bakedGuids.Add(meta.Id);

            if (!string.IsNullOrWhiteSpace(baseContext.CacheDirectory))
            {
                var relDir = Path.GetDirectoryName(targets[i].relativePath)?.Replace('\\', '/') ?? string.Empty;
                var stem = Path.GetFileNameWithoutExtension(targets[i].relativePath);
                var extKey = string.IsNullOrEmpty(relDir) ? stem : $"{relDir}/{stem}";
                var cacheFile = Path.Combine(baseContext.CacheDirectory, extKey.Replace('/', Path.DirectorySeparatorChar));
                var subManifest = SubAssetManifest.Load(cacheFile + ".sub.json");
                if (subManifest != null)
                {
                    for (var s = 0; s < subManifest.SubAssets.Count; s++)
                    {
                        bakedGuids.Add(GuidUtility.DeriveSubAssetGuid(meta.Id, subManifest.SubAssets[s].SubPath));
                    }
                }
            }
        }

        if (bakedGuids.Count > 0)
        {
            ProjectAssetsBaked.Invoke(bakedGuids);
        }
    }

    private void SetProgress(bool isImporting, int completed, int total, string currentItem)
    {
        lock (_statusLock)
        {
            _isImporting = isImporting;
            _completedFiles = completed;
            _totalFiles = total;
            _currentItemName = currentItem;
        }
    }

    private static string ResolveTargetDirectory(string fullPrimaryAssetDir, string requestedTargetDir)
    {
        if (string.IsNullOrWhiteSpace(requestedTargetDir) || !Directory.Exists(requestedTargetDir))
        {
            return fullPrimaryAssetDir;
        }

        var fullTarget = Path.GetFullPath(requestedTargetDir);
        var rel = Path.GetRelativePath(fullPrimaryAssetDir, fullTarget);
        if (rel == "." || (!rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel)))
        {
            return fullTarget;
        }

        return fullPrimaryAssetDir;
    }

    private static string GetRelativeVirtualDirectory(string fullPrimaryAssetDir, string targetDirectory)
    {
        var rel = Path.GetRelativePath(fullPrimaryAssetDir, targetDirectory);
        return rel == "." ? string.Empty : rel;
    }

    private static List<(string sourceFile, string virtualSubDir)> ExpandDroppedPaths(string[] droppedPaths, string baseVirtualDir)
    {
        var results = new List<(string sourceFile, string virtualSubDir)>();

        for (var i = 0; i < droppedPaths.Length; i++)
        {
            var rawPath = droppedPaths[i];
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            if (File.Exists(rawPath))
            {
                if (!rawPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add((rawPath, baseVirtualDir));
                }
            }
            else if (Directory.Exists(rawPath))
            {
                var rootFolderName = Path.GetFileName(rawPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var folderVirtualBase = string.IsNullOrEmpty(baseVirtualDir) ? rootFolderName : Path.Combine(baseVirtualDir, rootFolderName);

                foreach (var file in Directory.EnumerateFiles(rawPath, "*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relDir = Path.GetDirectoryName(Path.GetRelativePath(rawPath, file));
                    var subDir = string.IsNullOrEmpty(relDir) || relDir == "." ? folderVirtualBase : Path.Combine(folderVirtualBase, relDir);
                    results.Add((file, subDir));
                }
            }
        }

        return results;
    }

    private static ProjectContext BuildBakeContext(ProjectContext baseContext)
    {
        var engineAssetDir = ProjectService.ResolveEngineAssetDirectory();
        if (string.IsNullOrEmpty(engineAssetDir))
        {
            return baseContext;
        }

        for (var i = 0; i < baseContext.AssetDirectories.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(baseContext.AssetDirectories[i]), engineAssetDir, StringComparison.OrdinalIgnoreCase))
            {
                return baseContext;
            }
        }

        var combinedDirs = new string[baseContext.AssetDirectories.Count + 1];
        combinedDirs[0] = engineAssetDir;
        for (var i = 0; i < baseContext.AssetDirectories.Count; i++)
        {
            combinedDirs[i + 1] = baseContext.AssetDirectories[i];
        }

        return new ProjectContext(baseContext.Project, combinedDirs, baseContext.CacheDirectory, baseContext.BuildDirectory);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.Writer.TryComplete();
        _cts.Cancel();

        try
        {
            _workerTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _cts.Dispose();
    }
}
