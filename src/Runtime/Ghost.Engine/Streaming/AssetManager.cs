using Ghost.Core;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Streaming;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class ResolveAssetAttribute : Attribute
{
    public string VirtualPath { get; }

    public ResolveAssetAttribute(string virtualPath)
    {
        VirtualPath = virtualPath;
    }
}

public interface IContentProvider : IDisposable
{
    IReadOnlyList<ShaderCatalogEntry> ShaderCatalog { get; }
    Guid VirtualPathToGuid(string path);
    string VirtualPathFromGuid(Guid guid);
    bool HasAsset(Guid guid);
    Guid[] GetDependencies(Guid guid);
    AssetType GetAssetType(Guid guid);
    ReadOnlySpan<byte> GetAssetHeader(Guid guid);
    Result<AssetPayload> OpenReadAsync(Guid guid, CancellationToken token = default);
    IAsyncPageReader? PageReader => null;
}

internal struct LoadAssetJob : IJob
{
    public AssetEntry entry;
    public AssetManager assetManager;

    public readonly void Execute(ref readonly JobExecutionContext ctx)
    {
        Logger.DebugAssert(assetManager is not null);
        Logger.DebugAssert(entry is not null);
        Logger.DebugAssert(entry.State == AssetState.Scheduled);

        entry.State = AssetState.Loading;

        if (entry is not ILoadableAssetEntry loadable)
        {
            entry.State = AssetState.Loaded;
            if (!assetManager.StreamingProcessor.EnqueueForProcess(entry))
            {
                CompleteLoadedImmediately();
            }

            return;
        }

        try
        {
            var openResult = assetManager.ContentProvider.OpenReadAsync(entry.AssetId);
            if (openResult.IsFailure)
            {
                FailLoad();
                Logger.Error($"Failed to open asset {entry.AssetId}: {openResult.Message}");
                return;
            }

            var payload = openResult.Value;
            var result = loadable.OnLoadContent(ref payload);
            if (result.IsFailure)
            {
                FailLoad();
                Logger.Error($"Failed to load asset {entry.AssetId}: {result.Message}");
                return;
            }

            entry.State = AssetState.Loaded;
            if (!assetManager.StreamingProcessor.EnqueueForProcess(entry))
            {
                CompleteLoadedImmediately();
            }
        }
        catch (Exception ex)
        {
            FailLoad();
            Logger.Error($"Failed to load asset {entry.AssetId}: {ex.Message}");
            return;
        }
    }

    private readonly void FailLoad()
    {
        if (entry.IsStaging)
        {
            assetManager.FailStagingEntry(entry);
        }
        else
        {
            entry.State = AssetState.Failed;
        }
    }

    private readonly void CompleteLoadedImmediately()
    {
        if (entry.IsStaging)
        {
            assetManager.CompleteStagingCommit(entry, default, commandBuffer: null);
        }
        else
        {
            assetManager.CompleteInitialLoad(entry);
        }
    }
}

public readonly record struct AssetCommittedEvent(Guid AssetId, AssetType AssetType, int ContentVersion, bool IdentityReplaced);

// TODO: Support DirectStorage.
public partial class AssetManager : IDisposable
{
    private readonly IResourceDatabase _resourceDatabase;
    private readonly IContentProvider _contentProvider;
    private readonly ResourceManager _resourceManager;
    private readonly ResourceStreamingProcessor _streamingProcessor;
    private readonly MeshletStreamingManager _meshletStreamingManager;
    private readonly VirtualTextureStreamingManager _virtualTextureStreamingManager;
    private readonly Animation.AnimationAssetStore _animationAssets;
    private readonly Audio.AudioAssetStore _audioAssets;
    private readonly JobScheduler _jobScheduler;
    private readonly ShaderVariantRegistry _shaderVariants;
    private readonly ShaderBytecodePool? _bytecodePool;
    private readonly Lock _scheduleLock = new();

    private readonly ConcurrentDictionary<Guid, AssetEntry> _entries;
    private readonly ConcurrentDictionary<Guid, AssetEntry> _stagingEntries;

    public event Action<AssetCommittedEvent>? AssetCommitted;

    internal IContentProvider ContentProvider => _contentProvider;
    internal ResourceStreamingProcessor StreamingProcessor => _streamingProcessor;
    internal ResourceManager ResourceManager => _resourceManager;

    /// <summary>
    /// Dense metadata registry for graphics shader variants.
    /// </summary>
    public ShaderVariantRegistry ShaderVariants => _shaderVariants;

    /// <summary>
    /// Coordinates meshlet/page-level streaming into the GPU page pool.
    /// Owned and managed by AssetManager.
    /// </summary>
    public MeshletStreamingManager MeshletStreamingManager => _meshletStreamingManager;

    /// <summary>
    /// Coordinates virtual texture tile streaming and sampler feedback resolution.
    /// Owned and managed by AssetManager.
    /// </summary>
    public VirtualTextureStreamingManager VirtualTextureStreamingManager => _virtualTextureStreamingManager;

    /// <summary>
    /// Stores loaded unmanaged <see cref="Animation.Skeleton"/> and <see cref="Animation.AnimationClip"/> assets.
    /// </summary>
    public Animation.AnimationAssetStore AnimationAssets => _animationAssets;

    /// <summary>
    /// Stores loaded unmanaged <see cref="Audio.AudioClipData"/> assets.
    /// </summary>
    public Audio.AudioAssetStore AudioAssets => _audioAssets;

    internal AssetManager(RenderEngine renderEngine, IContentProvider contentProvider, ResourceStreamingProcessor streamingProcessor, JobScheduler jobScheduler, uint frameBufferCount, StreamingSettings? streamingSettings = null)
        : this(renderEngine.GraphicsEngine.ResourceDatabase, renderEngine.ResourceManager, contentProvider, streamingProcessor, jobScheduler, renderEngine.GraphicsEngine, renderEngine.ShaderLibrary, frameBufferCount, streamingSettings)
    {
    }

    internal AssetManager(IResourceDatabase resourceDatabase, ResourceManager resourceManager, IContentProvider contentProvider, ResourceStreamingProcessor streamingProcessor, JobScheduler jobScheduler,
        IGraphicsEngine graphicsEngine, ShaderLibrary shaderLibrary, uint frameBufferCount, StreamingSettings? streamingSettings = null)
    {
        _resourceDatabase = resourceDatabase;
        _resourceManager = resourceManager;
        _contentProvider = contentProvider;
        _streamingProcessor = streamingProcessor;
        _jobScheduler = jobScheduler;

        if (streamingSettings != null)
        {
            contentProvider.PageReader?.SetCacheBudget(streamingSettings.GetPageCacheBudgetBytes());
        }

        _shaderVariants = new ShaderVariantRegistry(graphicsEngine, graphicsEngine.PipelineLibrary,
            shaderLibrary, resourceManager, contentProvider.ShaderCatalog);

        var pagePoolSlots = streamingSettings?.GetPagePoolSlotCount() ?? MeshletStreamingManager.DEFAULT_PAGE_POOL_SLOTS;
        var maxRequestsPerFrame = streamingSettings?.MaxStreamingRequestsPerFrame ?? MeshletStreamingManager.DEFAULT_MAX_REQUESTS_PER_FRAME;
        var maxPagesPerFrame = streamingSettings?.MaxStreamingPagesPerFrame ?? MeshletStreamingManager.DEFAULT_MAX_PAGES_PER_FRAME;
        var pagePoolMappingFence = graphicsEngine.Device.DeviceFeture.TiledResourcesTier >= TiledResourcesTier.Tier1 ? graphicsEngine.CreateFence(0ul) : null;
        _meshletStreamingManager = new MeshletStreamingManager(graphicsEngine.ResourceAllocator, resourceDatabase, frameBufferCount, pagePoolSlots,
            maxRequestsPerFrame: maxRequestsPerFrame, maxPagesPerFrame: maxPagesPerFrame, jobScheduler: jobScheduler, assetManager: this,
            renderDevice: graphicsEngine.Device, pagePoolMappingFence: pagePoolMappingFence, pageReader: contentProvider.PageReader);

        var vtPoolSlots = streamingSettings?.GetVirtualTextureTilePoolSlotCount() ?? VirtualTextureStreamingManager.DEFAULT_TILE_POOL_SLOTS;
        var vtMaxTilesPerFrame = streamingSettings?.MaxVirtualTextureTilesPerFrame ?? VirtualTextureStreamingManager.DEFAULT_MAX_TILES_PER_FRAME;
        var vtMaxResolvesPerFrame = streamingSettings?.MaxVirtualTextureResolvesPerFrame ?? VirtualTextureStreamingManager.DEFAULT_MAX_RESOLVES_PER_FRAME;
        _virtualTextureStreamingManager = new VirtualTextureStreamingManager(graphicsEngine.Device, graphicsEngine.ResourceAllocator, resourceDatabase, frameBufferCount,
            vtPoolSlots, maxTilesPerFrame: vtMaxTilesPerFrame, maxResolvesPerFrame: vtMaxResolvesPerFrame, jobScheduler: jobScheduler, pageReader: contentProvider.PageReader);

        if (contentProvider.HasAsset(ShaderBytecodePool.POOL_ASSET_ID))
        {
            var readResult = contentProvider.OpenReadAsync(ShaderBytecodePool.POOL_ASSET_ID);
            if (readResult.IsSuccess && readResult.Value.IsValid)
            {
                try
                {
                    var payload = readResult.Value;
                    _bytecodePool = new ShaderBytecodePool(ref payload);
                }
                catch (Exception ex)
                {
                    Logger.Warning($"Failed to initialize shader bytecode pool: {ex.Message}");
                }
            }
        }

        _entries = new ConcurrentDictionary<Guid, AssetEntry>();
        _stagingEntries = new ConcurrentDictionary<Guid, AssetEntry>();
        _animationAssets = new Animation.AnimationAssetStore();
        _audioAssets = new Audio.AudioAssetStore();
    }

    internal bool TryGetPooledBytecode(ulong hash, out ShaderByteCode byteCode)
    {
        if (_bytecodePool != null)
        {
            return _bytecodePool.TryGetBytecode(hash, out byteCode);
        }

        byteCode = default;
        return false;
    }

    internal bool TryGetEntry(Guid guid, [NotNullWhen(true)] out AssetEntry? entry)
    {
        return _entries.TryGetValue(guid, out entry);
    }

    internal bool TryGetStagingEntry(Guid guid, [NotNullWhen(true)] out AssetEntry? entry)
    {
        return _stagingEntries.TryGetValue(guid, out entry);
    }

    internal void RegisterEntryForTesting(Guid guid, AssetEntry entry)
    {
        _entries[guid] = entry;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool RemoveEntry(Guid guid)
    {
        return _entries.TryRemove(guid, out var _);
    }

    internal bool TryUnloadIfZero(AssetEntry entry)
    {
        lock (_scheduleLock)
        {
            if (entry.RefCount != 0 || entry.State is not (AssetState.Ready or AssetState.Failed) || !entry.TryMarkUnloaded())
            {
                return false;
            }

            _entries.TryRemove(entry.AssetId, out _);
            return true;
        }
    }

    internal bool TryForceUnloadZeroRefOnDispose(AssetEntry entry)
    {
        lock (_scheduleLock)
        {
            if (entry.RefCount != 0 || !entry.TryMarkUnloaded())
            {
                return false;
            }

            _entries.TryRemove(entry.AssetId, out _);
            return true;
        }
    }

    private readonly struct ScheduleFrame(AssetEntry entry, bool childrenVisited)
    {
        public readonly AssetEntry Entry = entry;
        public readonly bool ChildrenVisited = childrenVisited;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetOrCreateEntry(Guid guid, [NotNullWhen(true)] out AssetEntry? entry)
    {
        lock (_scheduleLock)
        {
            if (!TryGetOrCreateUnscheduled(guid, out entry, out var needsSchedule))
            {
                return false;
            }

            if (needsSchedule)
            {
                ScheduleEntryGraph(entry);
            }

            return true;
        }
    }

    private bool TryGetOrCreateUnscheduled(Guid guid, [NotNullWhen(true)] out AssetEntry? entry, out bool needsSchedule)
    {
        if (!_entries.TryGetValue(guid, out entry))
        {
            if (!_contentProvider.HasAsset(guid))
            {
                Logger.Warning($"Asset '{guid}' does not exist in content provider.");
                needsSchedule = false;
                return false;
            }

            var type = _contentProvider.GetAssetType(guid);
            if (type == AssetType.Unknown)
            {
                Logger.Warning($"Asset '{guid}' resolved to AssetType.Unknown and cannot be loaded.");
                needsSchedule = false;
                return false;
            }

            var deps = _contentProvider.GetDependencies(guid);
            var name = _contentProvider.VirtualPathFromGuid(guid);
            var header = _contentProvider.GetAssetHeader(guid);

            var newEntry = AssetEntryFactory.CreateNewEntry(this, _resourceDatabase, _resourceManager, guid, type, deps, name, header);
            entry = _entries.GetOrAdd(guid, newEntry);
        }

        entry.AddRef();
        needsSchedule = entry.State == AssetState.Unloaded;
        return true;
    }

    private void ScheduleEntryGraph(AssetEntry root)
    {
        if (root.State != AssetState.Unloaded)
        {
            return;
        }

        using var scope = AllocationManager.CreateStackScope();
        var stack = new Stack<ScheduleFrame>();
        var expandedSet = new HashSet<Guid>();
        var scheduledInCall = new HashSet<Guid>();

        stack.Push(new ScheduleFrame(root, false));

        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            var entry = frame.Entry;

            if (frame.ChildrenVisited)
            {
                if (!scheduledInCall.Add(entry.AssetId))
                {
                    continue;
                }

                var prev = Interlocked.CompareExchange(ref entry.StateValue, (int)AssetState.Scheduled, (int)AssetState.Unloaded);
                if (prev != (int)AssetState.Unloaded)
                {
                    continue;
                }

                var directDeps = entry.Dependencies;
                using var depHandles = new UnsafeList<JobHandle>(Math.Max(directDeps.Length, 1), scope.AllocationHandle);
                for (var i = 0; i < directDeps.Length; i++)
                {
                    var depGuid = directDeps[i];
                    if (depGuid == Guid.Empty)
                    {
                        continue;
                    }

                    if (_entries.TryGetValue(depGuid, out var depEntry) && depEntry.State != AssetState.Ready && depEntry.LoadJobHandle.IsValid)
                    {
                        depHandles.Add(depEntry.LoadJobHandle);
                    }
                }

                var dependency = depHandles.Count > 0 ? _jobScheduler.CombineDependencies(depHandles) : default;
                entry.SetCombinedDependencyJobHandle(dependency);

                if (!dependency.IsValid && entry is not ILoadableAssetEntry)
                {
                    entry.State = AssetState.Loaded;
                    if (!StreamingProcessor.EnqueueForProcess(entry))
                    {
                        if (entry.IsStaging)
                        {
                            CompleteStagingCommit(entry, default, commandBuffer: null);
                        }
                        else
                        {
                            CompleteInitialLoad(entry);
                        }
                    }

                    continue;
                }

                var job = new LoadAssetJob
                {
                    entry = entry,
                    assetManager = this,
                };

                // Use low priority to avoid blocking main thread critical tasks like rendering and physics.
                var handle = _jobScheduler.Schedule(ref job, JobPriority.Low, dependency);
                entry.SetLoadJobHandle(handle);
                continue;
            }

            if (scheduledInCall.Contains(entry.AssetId) || !expandedSet.Add(entry.AssetId))
            {
                continue;
            }

            stack.Push(new ScheduleFrame(entry, true));

            var deps = entry.Dependencies;
            for (var i = 0; i < deps.Length; i++)
            {
                var depGuid = deps[i];
                if (depGuid == Guid.Empty || depGuid == entry.AssetId)
                {
                    continue;
                }

                if (TryGetOrCreateUnscheduled(depGuid, out var depEntry, out var depNeedsSchedule) && depNeedsSchedule && !expandedSet.Contains(depGuid))
                {
                    stack.Push(new ScheduleFrame(depEntry, false));
                }
            }
        }
    }

    internal Guid[] CollectUniqueTransitiveDependencies(Guid rootId)
    {
        var queue = new Queue<Guid>();
        var visited = new HashSet<Guid> { rootId };
        var result = new List<Guid>();

        EnqueueDirectDeps(rootId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            result.Add(current);
            EnqueueDirectDeps(current);
        }

        return result.Count == 0 ? Array.Empty<Guid>() : result.ToArray();

        void EnqueueDirectDeps(Guid id)
        {
            var deps = _entries.TryGetValue(id, out var existing)
                ? existing.Dependencies
                : _contentProvider.GetDependencies(id);

            for (var i = 0; i < deps.Length; i++)
            {
                var dep = deps[i];
                if (dep != Guid.Empty && visited.Add(dep))
                {
                    queue.Enqueue(dep);
                }
            }
        }
    }

    /// <summary>
    /// Unloads zero-ref entries or marks active entries for deleted asset GUIDs so stale content is invalidated.
    /// </summary>
    public void InvalidateDeletedAssets(IReadOnlyList<Guid> deletedGuids)
    {
        if (deletedGuids == null || deletedGuids.Count == 0)
        {
            return;
        }

        for (var i = 0; i < deletedGuids.Count; i++)
        {
            var guid = deletedGuids[i];
            if (guid == Guid.Empty || !_entries.TryGetValue(guid, out var entry))
            {
                continue;
            }

            if (entry.RefCount == 0 && TryUnloadIfZero(entry))
            {
                continue;
            }

            ReimportAsset(guid);
        }
    }

    /// <summary>
    /// Schedules a fresh staging entry for a loaded asset so its baked content and updated dependencies
    /// are validated and uploaded without mutating the live entry until commit.
    /// </summary>
    public void ReimportAsset(Guid guid)
    {
        lock (_scheduleLock)
        {
            if (!_entries.TryGetValue(guid, out var liveEntry))
            {
                return;
            }

            if (liveEntry.State != AssetState.Ready || _stagingEntries.ContainsKey(guid))
            {
                liveEntry.SetPendingReimport();
                return;
            }

            var newType = _contentProvider.GetAssetType(guid);
            if (newType == AssetType.Unknown)
            {
                Logger.Warning($"Cannot reimport '{guid}': content provider returned AssetType.Unknown.");
                return;
            }

            var updatedDeps = _contentProvider.GetDependencies(guid);
            var name = _contentProvider.VirtualPathFromGuid(guid);
            var header = _contentProvider.GetAssetHeader(guid);

            var stagingEntry = AssetEntryFactory.CreateNewEntry(this, _resourceDatabase, _resourceManager, guid, newType, updatedDeps, name, header);
            stagingEntry.IsStaging = true;
            stagingEntry.StagingTarget = liveEntry;
            stagingEntry.AddRef();
            _stagingEntries[guid] = stagingEntry;

            ScheduleEntryGraph(stagingEntry);
        }
    }

    internal void CompleteInitialLoad(AssetEntry entry)
    {
        entry.IncrementContentVersion();
        entry.State = AssetState.Ready;
        AssetCommitted?.Invoke(new AssetCommittedEvent(entry.AssetId, entry.AssetType, entry.ContentVersion, IdentityReplaced: false));
    }

    internal void CompleteStagingCommit(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var guid = stagingEntry.AssetId;
        AssetEntry? liveEntry = null;
        AssetEntry? supersededLiveEntry = null;
        Guid[]? oldDepsToRelease = null;
        List<Guid>? dependentsToReimport = null;
        AssetCommittedEvent committedEvent = default;
        var shouldRequeue = false;
        var committed = false;

        lock (_scheduleLock)
        {
            if (!_stagingEntries.TryGetValue(guid, out var active) || !ReferenceEquals(active, stagingEntry))
            {
                return;
            }

            _stagingEntries.TryRemove(guid, out _);
            var target = stagingEntry.StagingTarget;
            stagingEntry.StagingTarget = null;

            if (target != null && _entries.TryGetValue(guid, out var currentLive) && ReferenceEquals(currentLive, target))
            {
                liveEntry = currentLive;
                if (stagingEntry.AssetType == liveEntry.AssetType)
                {
                    var replaceResult = liveEntry.ReplaceFrom(stagingEntry, in context, commandBuffer);
                    if (replaceResult.IsSuccess)
                    {
                        oldDepsToRelease = liveEntry.Dependencies.ToArray();
                        liveEntry.UpdateDependencies(stagingEntry.DetachDependencies());
                        liveEntry.IncrementContentVersion();

                        committedEvent = new AssetCommittedEvent(guid, liveEntry.AssetType, liveEntry.ContentVersion, IdentityReplaced: false);
                        shouldRequeue = liveEntry.TryConsumePendingReimport();
                        committed = true;
                    }
                    else
                    {
                        Logger.Error($"Failed to replace asset '{guid}': {replaceResult.Message}");
                        oldDepsToRelease = stagingEntry.DetachDependencies();
                        shouldRequeue = liveEntry.TryConsumePendingReimport();
                    }
                }
                else
                {
                    // Cross-type replacement: finalize stagingEntry as its own live entry before swapping _entries[guid].
                    var finalizeResult = Result.Success();
                    if (stagingEntry is IUploadableAssetEntry uploadable)
                    {
                        Logger.DebugAssert(commandBuffer != null);
                        uploadable.OnUploadComplete(in context, commandBuffer!);
                    }
                    else if (stagingEntry is ICommitableAssetEntry commitable)
                    {
                        finalizeResult = commitable.OnCommit(in context);
                    }

                    if (finalizeResult.IsSuccess)
                    {
                        stagingEntry.AdoptSupersededLiveState(liveEntry);
                        liveEntry.MarkSuperseded();
                        _entries[guid] = stagingEntry;
                        supersededLiveEntry = liveEntry;
                        oldDepsToRelease = liveEntry.DetachDependencies();
                        dependentsToReimport = CollectDirectDependentsLocked(guid);

                        committedEvent = new AssetCommittedEvent(guid, stagingEntry.AssetType, stagingEntry.ContentVersion, IdentityReplaced: true);
                        shouldRequeue = liveEntry.TryConsumePendingReimport();
                        committed = true;
                    }
                    else
                    {
                        Logger.Error($"Failed to finalize cross-type replacement for asset '{guid}' ({liveEntry.AssetType} -> {stagingEntry.AssetType}): {finalizeResult.Message}");
                        oldDepsToRelease = stagingEntry.DetachDependencies();
                        shouldRequeue = liveEntry.TryConsumePendingReimport();
                    }
                }
            }
            else
            {
                oldDepsToRelease = stagingEntry.DetachDependencies();
            }
        }

        if (supersededLiveEntry != null)
        {
            supersededLiveEntry.ReleaseResourcesForDiscard();
        }
        else
        {
            stagingEntry.ReleaseResourcesForDiscard();
        }

        ReleaseDependencyArray(oldDepsToRelease);

        if (committed)
        {
            AssetCommitted?.Invoke(committedEvent);
            if (dependentsToReimport != null)
            {
                for (var i = 0; i < dependentsToReimport.Count; i++)
                {
                    ReimportAsset(dependentsToReimport[i]);
                }
            }

            if (shouldRequeue)
            {
                ReimportAsset(guid);
            }
        }
    }

    private List<Guid>? CollectDirectDependentsLocked(Guid assetGuid)
    {
        List<Guid>? dependents = null;
        foreach (var kvp in _entries)
        {
            if (kvp.Key == assetGuid)
            {
                continue;
            }

            var deps = kvp.Value.Dependencies;
            for (var i = 0; i < deps.Length; i++)
            {
                if (deps[i] == assetGuid)
                {
                    dependents ??= new List<Guid>();
                    dependents.Add(kvp.Key);
                    break;
                }
            }
        }

        return dependents;
    }

    internal void FailStagingEntry(AssetEntry stagingEntry)
    {
        var guid = stagingEntry.AssetId;
        Guid[] depsToRelease;
        var shouldRequeue = false;

        lock (_scheduleLock)
        {
            if (!_stagingEntries.TryGetValue(guid, out var active) || !ReferenceEquals(active, stagingEntry))
            {
                return;
            }

            _stagingEntries.TryRemove(guid, out _);
            var target = stagingEntry.StagingTarget;
            stagingEntry.StagingTarget = null;
            depsToRelease = stagingEntry.DetachDependencies();

            if (target != null && _entries.TryGetValue(guid, out var currentLive) && ReferenceEquals(currentLive, target))
            {
                shouldRequeue = currentLive.TryConsumePendingReimport();
            }
        }

        stagingEntry.ReleaseResourcesForDiscard();
        ReleaseDependencyArray(depsToRelease);

        if (shouldRequeue)
        {
            ReimportAsset(guid);
        }
    }

    private void ReleaseDependencyArray(Guid[]? deps)
    {
        if (deps == null || deps.Length == 0)
        {
            return;
        }

        for (var i = 0; i < deps.Length; i++)
        {
            var depGuid = deps[i];
            if (depGuid != Guid.Empty && _entries.TryGetValue(depGuid, out var depEntry))
            {
                depEntry.Release();
            }
        }
    }

    /// <summary>
    /// Resolve the asset ID from the virtual path.
    /// </summary>
    /// <param name="virtualPath">The virtual path of the asset.</param>
    /// <returns>The asset ID, or Guid.Empty if the asset is not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Guid ResolveAssetID(string virtualPath)
    {
        return _contentProvider.VirtualPathToGuid(virtualPath);
    }

    /// <summary>
    /// Try to resolve the asset entry from the virtual path.
    /// </summary>
    /// <param name="virtualPath">The virtual path of the asset.</param>
    /// <param name="asset">The resolved asset entry, or null if the asset is not found.</param>
    /// <returns>true if the asset is found, false otherwise.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryResolveAsset(string virtualPath, [NotNullWhen(true)] out IAssetEntry? asset)
    {
        var guid = _contentProvider.VirtualPathToGuid(virtualPath);
        if (guid == Guid.Empty)
        {
            asset = null;
            return false;
        }

        if (!TryGetOrCreateEntry(guid, out var entry))
        {
            asset = null;
            return false;
        }

        asset = entry;
        return true;
    }

    /// <summary>
    /// Gets an already-loaded asset entry without modifying its reference count.
    /// Intended for refreshing a superseded <see cref="IAssetEntry"/> reference whose count was transferred on cross-type replacement.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLoadedAsset(Guid assetID, [NotNullWhen(true)] out IAssetEntry? asset)
    {
        if (assetID != Guid.Empty && _entries.TryGetValue(assetID, out var entry))
        {
            asset = entry;
            return true;
        }

        asset = null;
        return false;
    }

    /// <summary>
    /// Try to resolve the asset entry from the asset ID.
    /// </summary>
    /// <param name="assetID">The ID of the asset to resolve.</param>
    /// <param name="asset">The resolved asset entry, or null if the asset is not found.</param>
    /// <returns>true if the asset is found, false otherwise.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryResolveAsset(Guid assetID, [NotNullWhen(true)] out IAssetEntry? asset)
    {
        if (assetID == Guid.Empty)
        {
            asset = null;
            return false;
        }

        if (!TryGetOrCreateEntry(assetID, out var entry))
        {
            asset = null;
            return false;
        }

        asset = entry;
        return true;
    }

    /// <summary>
    /// Resolve the asset entry from the asset ID.
    /// </summary>
    /// <param name="assetID">The ID of the asset to resolve.</param>
    /// <returns>The resolved asset entry.</returns>
    /// <exception cref="ArgumentException">Thrown when the asset is not found.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public IAssetEntry ResolveAsset(Guid assetID)
    {
        if (!TryResolveAsset(assetID, out var asset))
        {
            throw new ArgumentException($"Asset not found for ID: {assetID}", nameof(assetID));
        }

        return asset;
    }

    /// <summary>
    /// Resolve the asset entry from the virtual path.
    /// </summary>
    /// <param name="virtualPath">The virtual path of the asset to resolve.</param>
    /// <returns>The resolved asset entry.</returns>
    /// <exception cref="ArgumentException">Thrown when the asset is not found.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public IAssetEntry ResolveAsset(string virtualPath)
    {
        if (!TryResolveAsset(virtualPath, out var asset))
        {
            throw new ArgumentException($"Asset not found for virtual path: {virtualPath}", nameof(virtualPath));
        }

        return asset;
    }

    /// <summary>
    /// Release the asset entry from the asset ID. This will decrease the reference count of the asset entry, and if the reference count reaches zero, the asset entry will be removed from the manager.
    /// </summary>
    /// <param name="assetID">The ID of the asset to release.</param>
    /// <returns>The new reference count of the asset entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReleaseAsset(Guid assetID)
    {
        if (assetID == Guid.Empty)
        {
            return 0;
        }

        if (!_entries.TryGetValue(assetID, out var entry))
        {
            return 0;
        }

        Logger.DebugAssert(entry.AssetType != AssetType.Unknown);
        return entry.Release();
    }

    /// <summary>
    /// Release the asset entry from the virtual path. This will decrease the reference count of the asset entry, and if the reference count reaches zero, the asset entry will be removed from the manager.
    /// </summary>
    /// <param name="virtualPath">The virtual path of the asset to release.</param>
    /// <returns>The new reference count of the asset entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReleaseAsset(string virtualPath)
    {
        var assetID = _contentProvider.VirtualPathToGuid(virtualPath);
        if (assetID == Guid.Empty)
        {
            return 0;
        }

        return ReleaseAsset(assetID);
    }

    public void Dispose()
    {
        _meshletStreamingManager.ReleaseTranscodeShaderAsset();

        foreach (var kvp in _stagingEntries)
        {
            var handle = kvp.Value.LoadJobHandle;
            if (handle.IsValid)
            {
                _jobScheduler.Wait(handle);
            }

            FailStagingEntry(kvp.Value);
        }

        foreach (var kvp in _entries)
        {
            var handle = kvp.Value.LoadJobHandle;
            if (handle.IsValid)
            {
                _jobScheduler.Wait(handle);
            }
        }

        bool drainedAny;
        do
        {
            drainedAny = false;
            foreach (var kvp in _entries)
            {
                if (kvp.Value.RefCount == 0 && kvp.Value.TryForceUnloadOnDispose())
                {
                    drainedAny = true;
                }
            }
        }
        while (drainedAny);

        Logger.DebugAssert(_entries.IsEmpty, $"There are still {_entries.Count} assets in the manager. Make sure to release all assets before disposing the manager.");

        _entries.Clear();
        _shaderVariants.Dispose();
        _bytecodePool?.Dispose();
        _contentProvider.Dispose();
        _meshletStreamingManager.Dispose();
        _virtualTextureStreamingManager.Dispose();
        _animationAssets.Dispose();
        _audioAssets.Dispose();

        GC.SuppressFinalize(this);
    }
}
