using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Editor.Core.Assets;
using Ghost.Editor.Core.Audio;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Menus;
using Ghost.Editor.Core.Rendering;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Serialization;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Editor.Core.Systems;
using Ghost.Engine;
using Ghost.Engine.Animation;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using Ghost.Studio.Rendering;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.Mathematics;
using System.Reflection;

namespace Ghost.Studio.Host;

/// <summary>
/// Headless-windowless engine host running <see cref="EngineCore"/> directly on the Avalonia UI thread via
/// <see cref="TryTickFrame"/> without SDL3 or an OS swapchain.
/// </summary>
public sealed class EditorEngineHost : IDisposable
{
    private const uint FRAME_BUFFER_COUNT = 3;

    private IRenderPipelineSettings _renderPipelineSettings;

    private readonly EditorContentProvider _contentProvider;
    private readonly Action<IReadOnlyList<Guid>> _assetsBakedHandler;
    private readonly Action<IReadOnlyList<string>> _sourcePathsUpdatedHandler;
    private readonly Action _projectLoadedHandler;
    private readonly Action<IEditorCommand> _commandAppliedHandler;
    private bool _started;
    private bool _disposed;

    public event Action<IReadOnlyList<string>>? NewExternalAssetsDetected;
    public event Action? ExternalDirectoryChanged;

    /// <summary>
    /// Gets the debounced project file system watcher.
    /// </summary>
    public ProjectFileWatcherService FileWatcher { get; }

    /// <summary>
    /// Gets the hosted <see cref="EngineCore"/> instance.
    /// </summary>
    public EngineCore Engine { get; }

    /// <summary>
    /// Gets the editor ECS <see cref="World"/>.
    /// </summary>
    public World EditorWorld { get; }

    /// <summary>
    /// Gets the active <see cref="ProjectService"/>.
    /// </summary>
    public ProjectService ProjectService { get; }

    /// <summary>
    /// Gets the unified editor asset catalog.
    /// </summary>
    public EditorAssetCatalog AssetCatalog { get; }

    /// <summary>
    /// Gets the active scene session coordinator.
    /// </summary>
    public EditorSceneSession SceneSession { get; }

    /// <summary>
    /// Gets the background asset import and bake service.
    /// </summary>
    public AssetImportService AssetImportService { get; }

    /// <summary>
    /// Gets the editor audio preview controller wrapping <see cref="EngineCore.AudioService"/>.
    /// </summary>
    public EditorAudioPreviewService AudioPreviewService { get; }

    /// <summary>
    /// Gets the shared scene viewport input state.
    /// </summary>
    public EditorViewportInputState ViewportInputState { get; }

    /// <summary>
    /// Gets the shared D3D12/Avalonia scene viewport render target.
    /// </summary>
    public SharedSceneViewportTarget ViewportTarget { get; }

    /// <summary>
    /// Gets the DXGI adapter LUID used by the engine's D3D12 device.
    /// </summary>
    public ulong AdapterLuid => Engine.RenderEngine.GraphicsEngine.Device.AdapterLuid;

    /// <summary>
    /// Gets the current engine logical frame index.
    /// </summary>
    public int FrameIndex => Engine.FrameIndex;

    /// <summary>
    /// Initializes a new <see cref="EditorEngineHost"/> targeting the specified adapter LUID and shared viewport target.
    /// </summary>
    public EditorEngineHost(ProjectService projectService, SharedSceneViewportTarget viewportTarget, EditorViewportInputState viewportInputState, ulong? preferredAdapterLuid, IReadOnlyList<Assembly>? loadedAssemblies = null)
    {
        ProjectService = projectService;
        ViewportTarget = viewportTarget;
        ViewportInputState = viewportInputState;

        AllocationManager.Initialize(AllocationManagerDesc.Default);

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041, 0))
        {
            throw new PlatformNotSupportedException("Direct3D 12 is only supported on Windows 10 version 19041 or later.");
        }

#if DEBUG
        const bool enableDebugLayer = true;
#else
        const bool enableDebugLayer = false;
#endif

        var graphicsEngine = D3D12GraphicsEngineFactory.Create(new GraphicsEngineDesc { PreferredAdapterLuid = preferredAdapterLuid }, enableDebugLayer);
        var builtInManifest = Path.Combine(AppContext.BaseDirectory, "BuiltInAssets", "manifest.json");
        _contentProvider = new EditorContentProvider(projectService, builtInManifest);

        var jobSchedulerDesc = new JobSchedulerDesc
        {
            ThreadCount = Math.Max(2, Environment.ProcessorCount - 2),
            ThreadPriority = ThreadPriority.Normal,
            DependencyChainCapacity = 16384,
        };

        var projSettings = projectService.CurrentProject?.Settings;
        var configuredPipelineTypeName = projectService.CurrentProject?.Graphics?.RenderPipelineSettingsType;
        _renderPipelineSettings = CreatePipelineSettingsInstance(configuredPipelineTypeName, loadedAssemblies);
        if (_renderPipelineSettings is GhostRenderPipelineSettings ghostPipeline)
        {
            ghostPipeline.DebugMode = RenderPipelineDebugMode.None;
            typeof(GhostRenderPipelineSettings).GetProperty(nameof(GhostRenderPipelineSettings.IncludeStaticTransforms))?.SetValue(ghostPipeline, true);
        }

        SettingsReflectionUtility.ApplyOverrides(_renderPipelineSettings, SettingsReflectionUtility.GetOverrides(projSettings, _renderPipelineSettings.GetType()));

        var streamingSettings = new StreamingSettings();
        SettingsReflectionUtility.ApplyOverrides(streamingSettings, SettingsReflectionUtility.GetOverrides(projSettings, typeof(StreamingSettings)));

        object boxedAnimationConfig = AnimationConfig.Default;
        SettingsReflectionUtility.ApplyOverrides(boxedAnimationConfig, SettingsReflectionUtility.GetOverrides(projSettings, typeof(AnimationConfig)));

        var graphicsDesc = new GraphicsDesc
        {
            FrameBufferCount = FRAME_BUFFER_COUNT,
            GraphicsEngine = graphicsEngine,
            RenderPipelineSettings = _renderPipelineSettings,
            StreamingSettings = streamingSettings,
        };

        Engine = new EngineCore(in jobSchedulerDesc, in graphicsDesc, _contentProvider, (AnimationConfig)boxedAnimationConfig);
        Engine.InputManager.RelativeMouseMode = false;

        EditorWorld = World.Create(Engine.JobScheduler, 1024);
        EditorWorld.AddService(Engine.RenderEngine);
        EditorWorld.AddService(Engine.AssetManager);
        EditorWorld.AddService(ViewportInputState);

        EditorSyncBridge.Instance.World = EditorWorld;
        EditorSyncBridge.Instance.AssetManager = Engine.AssetManager;
        EditorSyncBridge.Instance.ResourceManager = Engine.RenderEngine.ResourceManager;

        AssetCatalog = new EditorAssetCatalog(projectService, _contentProvider);
        SceneSession = new EditorSceneSession(projectService, AssetCatalog);
        AssetImportService = new AssetImportService(projectService);
        FileWatcher = new ProjectFileWatcherService(projectService.AssetDirectories);
        AssetImportService.AttachFileWatcher(FileWatcher);

        AssetImportService.ProjectCacheUpdated += _contentProvider.RefreshProjectIndex;
        _sourcePathsUpdatedHandler = HandleProjectSourcePathsUpdated;
        AssetImportService.ProjectSourcePathsUpdated += _sourcePathsUpdatedHandler;
        _assetsBakedHandler = HandleProjectAssetsBaked;
        AssetImportService.ProjectAssetsBaked += _assetsBakedHandler;

        FileWatcher.BatchReady += HandleFileWatcherBatch;
        FileWatcher.OverflowOccurred += HandleFileWatcherOverflow;
        _projectLoadedHandler = () => FileWatcher.UpdateWatchedDirectories(ProjectService.AssetDirectories);
        ProjectService.OnProjectLoaded += _projectLoadedHandler;
        _commandAppliedHandler = static cmd => EditorSyncBridge.Instance.MarkCommandScenesDirty(cmd);
        CommandHistory.Instance.CommandApplied += _commandAppliedHandler;

        if (!SceneSession.TryLoadDefaultSceneOnStartup(EditorWorld))
        {
            EditorSyncBridge.Instance.RegisterScene(0, null);
        }

        object boxedAudioConfig = AudioConfig.Default;
        SettingsReflectionUtility.ApplyOverrides(boxedAudioConfig, SettingsReflectionUtility.GetOverrides(projSettings, typeof(AudioConfig)));
        Engine.SetupDefaultSystemGroups(EditorWorld, includeStaticTransforms: true, audioConfig: (AudioConfig)boxedAudioConfig);
        AudioPreviewService = new EditorAudioPreviewService(Engine.AudioService, Engine.AssetManager, AssetCatalog);
        EditorWorld.SystemManager.GetSystem<SimulationSystemGroup>().AddSystem(new EditorCameraControllerSystem(ViewportInputState));
        EditorWorld.SystemManager.GetSystem<RenderSystemGroup>().AddSystem(new EditorCameraRenderSystem(ViewportTarget));

        ViewportTarget.AttachRenderEngine(Engine.RenderEngine);
    }

    /// <summary>
    /// Starts the render thread and initializes all ECS systems in <see cref="EditorWorld"/>.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        Engine.Start();
    }

    /// <summary>
    /// Stops the engine render loop early so compositor interop resources can be asynchronously released on the UI thread before <see cref="Dispose"/>.
    /// </summary>
    public void StopRenderLoop()
    {
        if (_disposed || !_started)
        {
            return;
        }

        _started = false;
        Engine.Stop();
    }

    /// <summary>
    /// Drains main-thread editor bridge work, checks viewport slot availability, and attempts a non-blocking engine tick.
    /// </summary>
    /// <returns>True if the engine ticked this frame; false if the GPU or compositor slot is still busy.</returns>
    public bool TryTickFrame()
    {
        if (_disposed || !_started)
        {
            return false;
        }

        var bridge = EditorSyncBridge.Instance;
        bridge.World ??= EditorWorld;
        bridge.DrainMainThreadActions(EditorWorld);
        bridge.PumpPendingPropertyResolutions();

        if (!ViewportTarget.IsSlotAvailable(Engine.FrameIndex) || !Engine.RenderEngine.IsFrameSlotReady(Engine.FrameIndex))
        {
            return false;
        }

        ViewportTarget.EnsureTexture(Engine.RenderEngine, Engine.FrameIndex);

        var ticked = Engine.TryTick();
        ViewportInputState.PickingCoordinator.PollCompletedResults(Engine.RenderEngine, EditorWorld.EntityManager);
        return ticked;
    }

    /// <summary>
    /// Spawns a default directional light and built-in <c>EngineResources/Meshes/cube</c> mesh entity when the scene is empty
    /// (used for automated smoke verification on fresh temporary projects).
    /// </summary>
    public void EnsureDemoCubeIfEmpty()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var bridge = EditorSyncBridge.Instance;
        if (bridge.Entities.Count > 0)
        {
            return;
        }

        var menuCtx = new MenuContext(null, bridge, CommandHistory.Instance, EditorSelection.Instance);
        EngineEntityMenuActions.CreateDirectionalLight(menuCtx);

        var lightNode = bridge.Entities.LastOrDefault();
        if (lightNode != null)
        {
            var lightTransform = FindComponentNode(lightNode, typeof(LocalTransform));
            var rotProp = FindPropertyNode(lightTransform, nameof(LocalTransform.rotation));
            rotProp?.ApplyValue(quaternion.EulerXYZ(math.radians(50.0f), math.radians(-30.0f), 0.0f));
        }

        EngineEntityMenuActions.CreateMesh(menuCtx);
        var cubeNode = bridge.Entities.LastOrDefault();
        if (cubeNode != null)
        {
            cubeNode.Name = "Cube";
            if (cubeNode.EcsEntity.IsValid)
            {
                bridge.SetEntityName(cubeNode.EcsEntity, "Cube");
            }

            var meshGuid = _contentProvider.VirtualPathToGuid("EngineResources/Meshes/cube#Cube");
            if (meshGuid == Guid.Empty)
            {
                meshGuid = FindBuiltInAssetGuid(AssetType.Mesh, "EngineResources/Meshes/cube");
            }

            var matGuid = _contentProvider.VirtualPathToGuid("EngineResources/Meshes/cube#Materials/Material_0");
            if (matGuid == Guid.Empty)
            {
                matGuid = FindBuiltInAssetGuid(AssetType.Material, "EngineResources/Meshes/cube");
            }

            var meshComp = FindComponentNode(cubeNode, typeof(MeshInstance));
            if (meshComp != null)
            {
                if (meshGuid != Guid.Empty)
                {
                    FindPropertyNode(meshComp, nameof(MeshInstance.mesh))?.ApplyValue(meshGuid);
                }

                if (matGuid != Guid.Empty)
                {
                    FindPropertyNode(meshComp, nameof(MeshInstance.materialPalette))?.ApplyValue(new Guid[] { matGuid });
                }
            }
        }

        CommandHistory.Instance.Clear();
        bridge.SetSceneDirty(bridge.ActiveSceneId, false);
        bridge.PumpPendingPropertyResolutions();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        ProjectService.OnProjectLoaded -= _projectLoadedHandler;
        CommandHistory.Instance.CommandApplied -= _commandAppliedHandler;
        FileWatcher.BatchReady -= HandleFileWatcherBatch;
        FileWatcher.OverflowOccurred -= HandleFileWatcherOverflow;
        FileWatcher.Dispose();

        AssetImportService.ProjectCacheUpdated -= _contentProvider.RefreshProjectIndex;
        AssetImportService.ProjectSourcePathsUpdated -= _sourcePathsUpdatedHandler;
        AssetImportService.ProjectAssetsBaked -= _assetsBakedHandler;
        AssetImportService.Dispose();
        AssetCatalog.SaveCacheSnapshot();

        AudioPreviewService.Dispose();
        SceneSerializer.UnloadCurrentScene(EditorWorld, EditorSyncBridge.Instance, EditorSelection.Instance, CommandHistory.Instance);
        EditorSyncBridge.Instance.ReleaseAllTrackedResources();
        EditorSyncBridge.Instance.World = null;
        EditorSyncBridge.Instance.AssetManager = null;
        EditorSyncBridge.Instance.ResourceManager = null;

        EditorSelection.Instance.Clear();
        CommandHistory.Instance.Clear();

        if (_started)
        {
            Engine.Stop();
            _started = false;
        }

        ViewportTarget.Dispose();
        EditorWorld.Dispose();
        Engine.Dispose();
        _contentProvider.Dispose();
        AllocationManager.Dispose();
    }

    /// <summary>
    /// Hot-swaps the active render pipeline in place (same <see cref="IRenderPipelineSettings"/> type)
    /// without closing the project or destroying open scenes.
    /// </summary>
    public void SwapRenderPipeline(Ghost.AssetForge.Core.Models.Project project, IReadOnlyList<Assembly>? loadedAssemblies = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var nextSettings = CreatePipelineSettingsInstance(project.Graphics?.RenderPipelineSettingsType, loadedAssemblies);
        if (nextSettings is GhostRenderPipelineSettings ghostPipeline)
        {
            ghostPipeline.DebugMode = RenderPipelineDebugMode.None;
            typeof(GhostRenderPipelineSettings).GetProperty(nameof(GhostRenderPipelineSettings.IncludeStaticTransforms))?.SetValue(ghostPipeline, true);
        }

        SettingsReflectionUtility.ApplyOverrides(nextSettings, SettingsReflectionUtility.GetOverrides(project.Settings, nextSettings.GetType()));

        Engine.SwapRenderPipeline(nextSettings);
        _renderPipelineSettings = nextSettings;

        var em = EditorWorld.EntityManager;
        ref var editorCam = ref em.GetOrCreateSingleton(EditorCamera.Default);
        editorCam.viewId = uint.MaxValue;
    }

    private static IRenderPipelineSettings CreatePipelineSettingsInstance(string? typeFullName, IReadOnlyList<Assembly>? loadedAssemblies)
    {
        if (!string.IsNullOrWhiteSpace(typeFullName) && !string.Equals(typeFullName, typeof(GhostRenderPipelineSettings).FullName, StringComparison.Ordinal))
        {
            var search = loadedAssemblies != null
                ? loadedAssemblies.Append(typeof(GhostRenderPipelineSettings).Assembly)
                : AppDomain.CurrentDomain.GetAssemblies();
            var candidates = SettingsReflectionUtility.DiscoverTypesImplementing<IRenderPipelineSettings>(search);
            for (var i = 0; i < candidates.Count; i++)
            {
                if (string.Equals(candidates[i].FullName, typeFullName, StringComparison.Ordinal))
                {
                    if (Activator.CreateInstance(candidates[i]) is IRenderPipelineSettings custom)
                    {
                        return custom;
                    }
                }
            }

            Logger.Warning($"Configured render pipeline settings type '{typeFullName}' was not found; falling back to GhostRenderPipelineSettings.");
        }

        return new GhostRenderPipelineSettings();
    }

    private Guid FindBuiltInAssetGuid(AssetType assetType, string virtualPrefix)
    {
        var entries = new List<EditorAssetCatalog.Entry>();
        AssetCatalog.GetAssets(assetType, entries);
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].IsBuiltIn && entries[i].VirtualPath.StartsWith(virtualPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return entries[i].Guid;
            }
        }

        return Guid.Empty;
    }

    private static ComponentNode? FindComponentNode(EntityNode entity, Type componentType)
    {
        for (var i = 0; i < entity.Components.Count; i++)
        {
            if (entity.Components[i].ComponentType == componentType)
            {
                return entity.Components[i];
            }
        }

        return null;
    }

    private static PropertyNode? FindPropertyNode(ComponentNode? component, string propertyName)
    {
        if (component == null)
        {
            return null;
        }

        for (var i = 0; i < component.Properties.Count; i++)
        {
            if (string.Equals(component.Properties[i].Name, propertyName, StringComparison.Ordinal))
            {
                return component.Properties[i];
            }
        }

        return null;
    }

    public void NotifyAssetsDeleted(IReadOnlyList<Guid> deletedGuids, IReadOnlyList<string>? deletedPaths = null)
    {
        if (deletedPaths != null)
        {
            for (var i = 0; i < deletedPaths.Count; i++)
            {
                AssetCatalog.RemovePath(deletedPaths[i], Directory.Exists(deletedPaths[i]));
            }
        }
        else
        {
            AssetCatalog.MarkDirty();
        }

        _contentProvider.RefreshProjectIndex();
        AssetCatalog.SaveCacheSnapshot();

        if (deletedGuids == null || deletedGuids.Count == 0)
        {
            return;
        }

        var guidsCopy = deletedGuids is Guid[] arr ? arr : deletedGuids.ToArray();
        EditorSyncBridge.Instance.EnqueueMainThreadAction(world =>
        {
            if (world.TryGetService<AssetManager>(out var assetManager))
            {
                assetManager.InvalidateDeletedAssets(guidsCopy);
            }
        });
    }

    private void HandleProjectSourcePathsUpdated(IReadOnlyList<string> paths)
    {
        for (var i = 0; i < paths.Count; i++)
        {
            AssetCatalog.UpsertAsset(paths[i], persistCache: false);
        }

        AssetCatalog.SaveCacheSnapshot();
    }

    private void HandleFileWatcherOverflow()
    {
        AssetCatalog.MarkDirty();
        _contentProvider.RefreshProjectIndex();
        ExternalDirectoryChanged?.Invoke();
    }

    private void HandleFileWatcherBatch(IReadOnlyList<WatchedAssetChange> batch)
    {
        var reimportPaths = new List<string>();
        var newExternalPaths = new List<string>();
        var deletedGuids = new List<Guid>();
        var deletedAny = false;
        var directoryChanged = false;

        for (var i = 0; i < batch.Count; i++)
        {
            var change = batch[i];
            if (change.Kind == WatchedChangeKind.Deleted)
            {
                if (!change.IsMetaFile)
                {
                    if (AssetCatalog.TryGetBySourcePath(change.FullPath, out var existingEntry) && existingEntry.Guid != Guid.Empty)
                    {
                        deletedGuids.Add(existingEntry.Guid);
                    }

                    AssetCatalog.RemovePath(change.FullPath, change.IsDirectory);
                    deletedAny = true;
                    directoryChanged = true;
                }
                else
                {
                    AssetCatalog.UpsertAsset(change.FullPath[..^5]);
                }

                continue;
            }

            if (change.Kind == WatchedChangeKind.Renamed)
            {
                if (!change.IsMetaFile)
                {
                    if (!string.IsNullOrEmpty(change.OldFullPath))
                    {
                        AssetCatalog.RemovePath(change.OldFullPath, change.IsDirectory);
                    }

                    if (!change.IsDirectory && File.Exists(change.FullPath))
                    {
                        if (File.Exists(change.FullPath + ".meta"))
                        {
                            AssetCatalog.UpsertAsset(change.FullPath);
                            if (ProjectService.BakerRegistry.HasBaker(Path.GetExtension(change.FullPath)))
                            {
                                reimportPaths.Add(change.FullPath);
                            }
                        }
                        else if (ProjectService.BakerRegistry.HasBaker(Path.GetExtension(change.FullPath)))
                        {
                            newExternalPaths.Add(change.FullPath);
                        }
                    }

                    directoryChanged = true;
                }

                continue;
            }

            if (change.IsDirectory)
            {
                directoryChanged = true;
                continue;
            }

            if (change.IsMetaFile)
            {
                var owner = change.FullPath[..^5];
                if (File.Exists(owner))
                {
                    AssetCatalog.UpsertAsset(owner);
                    if (ProjectService.BakerRegistry.HasBaker(Path.GetExtension(owner)))
                    {
                        reimportPaths.Add(owner);
                    }
                }

                continue;
            }

            var ext = Path.GetExtension(change.FullPath);
            var hasBaker = ProjectService.BakerRegistry.HasBaker(ext);
            var hasMeta = File.Exists(change.FullPath + ".meta");

            if (hasMeta)
            {
                AssetCatalog.UpsertAsset(change.FullPath);
                if (hasBaker)
                {
                    reimportPaths.Add(change.FullPath);
                }

                directoryChanged = true;
            }
            else if (hasBaker && change.Kind == WatchedChangeKind.Created)
            {
                newExternalPaths.Add(change.FullPath);
                directoryChanged = true;
            }
            else
            {
                directoryChanged = true;
            }
        }

        if (deletedAny)
        {
            _contentProvider.RefreshProjectIndex();
            if (deletedGuids.Count > 0)
            {
                var guidsCopy = deletedGuids.ToArray();
                EditorSyncBridge.Instance.EnqueueMainThreadAction(world =>
                {
                    if (world.TryGetService<AssetManager>(out var assetManager))
                    {
                        assetManager.InvalidateDeletedAssets(guidsCopy);
                    }
                });
            }
        }

        if (reimportPaths.Count > 0)
        {
            AssetImportService.EnqueueReimport(reimportPaths, forceRebake: true);
        }

        if (newExternalPaths.Count > 0)
        {
            NewExternalAssetsDetected?.Invoke(newExternalPaths);
        }

        if (directoryChanged)
        {
            AssetCatalog.SaveCacheSnapshot();
            ExternalDirectoryChanged?.Invoke();
        }
    }

    private static void HandleProjectAssetsBaked(IReadOnlyList<Guid> bakedGuids)
    {
        if (bakedGuids.Count == 0)
        {
            return;
        }

        var guidsCopy = bakedGuids is Guid[] arr ? arr : bakedGuids.ToArray();
        EditorSyncBridge.Instance.EnqueueMainThreadAction(world =>
        {
            if (!world.TryGetService<AssetManager>(out var assetManager))
            {
                return;
            }

            for (var i = 0; i < guidsCopy.Length; i++)
            {
                assetManager.ReimportAsset(guidsCopy[i]);
            }
        });
    }
}
