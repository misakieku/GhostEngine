using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Services;
using Ghost.Engine;
using Ghost.Studio.Controls;
using Ghost.Studio.Dialogs;
using Ghost.Studio.Docking;
using Ghost.Studio.Documents;
using Ghost.Studio.Host;
using Ghost.Studio.Panels;
using Ghost.Studio.Services;
using TKCode.Arc;

namespace Ghost.Studio;

public partial class MainWindow : ArcWindow
{
    private readonly ProjectService _projectService;
    private readonly StudioLaunchOptions _launchOptions;
    private readonly SceneViewportControl _viewport;
    private readonly StudioWorkspaceContext _workspace;
    private readonly HierarchyPanelControl _hierarchyPanel;
    private readonly InspectorPanelControl _inspectorPanel;
    private readonly ProjectBrowserPanelControl _projectPanel;
    private readonly ConsolePanelControl _consolePanel;
    private readonly StudioDockFactory _dockFactory;
    private readonly PlayModeService _playModeService = new PlayModeService();
    private readonly ProjectAssemblyLoader _assemblyLoader = new ProjectAssemblyLoader();

    private EditorEngineHost? _host;
    private StudioSplashWindow? _startupSplash;
    private DispatcherTimer? _smokeTimer;
    private string? _loadedProjectRootPath;
    private bool _isStartingPlayMode;
    private bool _shutdownStarted;
    private bool _shutdownCompleted;
    private bool _isExternalStagingOpen;

    private bool IsSmokeRun => _launchOptions.SmokeFrames.HasValue && _launchOptions.SmokeFrames.Value > 0;

    public MainWindow()
        : this(null!, new StudioLaunchOptions())
    {
    }

    public MainWindow(ProjectService projectService, StudioLaunchOptions launchOptions, StudioSplashWindow? startupSplash = null)
    {
        InitializeComponent();
        _projectService = projectService;
        _launchOptions = launchOptions;
        _startupSplash = startupSplash;

        _viewport = new SceneViewportControl();
        _workspace = new StudioWorkspaceContext(_projectService, _viewport.InputState, this);

        _hierarchyPanel = new HierarchyPanelControl(_workspace);
        _inspectorPanel = new InspectorPanelControl(_workspace);
        _projectPanel = new ProjectBrowserPanelControl(_workspace);
        _consolePanel = new ConsolePanelControl(_workspace);

        WireWorkspaceCallbacks();

        var views = new Dictionary<string, Control>
        {
            [StudioDockFactory.SCENE_ID] = _viewport,
            [StudioDockFactory.HIERARCHY_ID] = _hierarchyPanel,
            [StudioDockFactory.INSPECTOR_ID] = _inspectorPanel,
            [StudioDockFactory.PROJECT_ID] = _projectPanel,
            [StudioDockFactory.CONSOLE_ID] = _consolePanel,
        };

        _dockFactory = new StudioDockFactory(views, _dockLayout);
        _loadedProjectRootPath = _projectService.CurrentProject?.RootPath;
        ResetDefaultLayout();
        if (!IsSmokeRun)
        {
            StudioLayoutService.TryLoadProjectLayout(_loadedProjectRootPath, _dockLayout, _dockFactory);
        }

        _viewport.InteropReady += HandleInteropReady;
        _viewport.FrameTicked += () => _workspace.NotifySyncTick();
        _viewport.OpenSceneAdditiveRequested += path =>
        {
            if (_workspace.OpenSceneAsync != null)
            {
                _ = _workspace.OpenSceneAsync(path, SceneLoadingType.Additive);
            }
        };

        _projectService.OnProjectLoaded += HandleProjectLoaded;
        _playModeService.StateChanged += HandlePlayModeStateChanged;
        _playModeService.GameLogReceived += HandleGameLogReceived;
        _fileMenuButton.AddHandler(PointerPressedEvent, (_, _) => RefreshFileMenuState(), RoutingStrategies.Tunnel);
        _editMenuButton.AddHandler(PointerPressedEvent, (_, _) => RefreshEditMenuState(), RoutingStrategies.Tunnel);
        _entityMenuButton.AddHandler(PointerPressedEvent, (_, _) => RefreshEntityMenuItems(), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, HandleGlobalKeyDown, RoutingStrategies.Tunnel);

        UpdateWindowTitle();
        UpdatePlayToolbarState(_playModeService.State, _playModeService.StatusText);

        if (_launchOptions.SmokeFrames.HasValue && _launchOptions.SmokeFrames > 0)
        {
            _smokeTimer = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Normal, (_, _) =>
            {
                Console.WriteLine("[SMOKE] Timeout reached without presenting frames.");
                Console.Out.Flush();
                App.ExitCode = 2;
                Close();
            });
            _smokeTimer.Start();
        }
    }

    private void WireWorkspaceCallbacks()
    {
        _workspace.SaveSceneAsync = SaveSceneWithFallbackAsync;
        _workspace.UnloadSceneAsync = HandleUnloadSceneAsync;
        _workspace.OpenSceneAsync = HandleOpenSceneAsync;
        _workspace.PingAssetInProject = path =>
        {
            _dockFactory.FocusDockable(StudioDockFactory.PROJECT_ID);
            _projectPanel.SelectAndRevealAsset(path);
        };
        _workspace.OpenAnimationEditor = path =>
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var fullPath = Path.GetFullPath(path);
            var docId = $"AnimDoc:{fullPath.ToLowerInvariant()}";
            if (!_dockFactory.IsDockableOpen(docId))
            {
                var editor = new AnimationAssetEditorControl(fullPath, _workspace);
                _dockFactory.OpenOrFocusDocument(docId, editor.DisplayTitle, editor);
            }
            else
            {
                _dockFactory.FocusDockable(docId);
            }
        };
        _workspace.OpenAssetInEditor = path =>
        {
            if (path.EndsWith(SceneAssetDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                _ = HandleOpenSceneAsync(path, SceneLoadingType.Single);
                return;
            }

            if (path.EndsWith(".gmat", StringComparison.OrdinalIgnoreCase))
            {
                var fullPath = Path.GetFullPath(path);
                var docId = $"AssetDoc:{fullPath.ToLowerInvariant()}";
                if (!_dockFactory.IsDockableOpen(docId))
                {
                    var editor = new MaterialEditorControl(fullPath, _workspace);
                    _dockFactory.OpenOrFocusDocument(docId, editor.DisplayTitle, editor);
                }
                else
                {
                    _dockFactory.FocusDockable(docId);
                }

                return;
            }

            if (path.EndsWith(BlendSpaceDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                var fullPath = Path.GetFullPath(path);
                var docId = $"AssetDoc:{fullPath.ToLowerInvariant()}";
                if (!_dockFactory.IsDockableOpen(docId))
                {
                    var editor = new BlendSpaceEditorControl(fullPath, _workspace);
                    _dockFactory.OpenOrFocusDocument(docId, editor.DisplayTitle, editor);
                }
                else
                {
                    _dockFactory.FocusDockable(docId);
                }

                return;
            }

            if (path.EndsWith(Ghost.Core.Animation.RetargetProfile.EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                var fullPath = Path.GetFullPath(path);
                var docId = $"AssetDoc:{fullPath.ToLowerInvariant()}";
                if (!_dockFactory.IsDockableOpen(docId))
                {
                    var editor = new RetargetProfileEditorControl(fullPath, _workspace);
                    _dockFactory.OpenOrFocusDocument(docId, editor.DisplayTitle, editor);
                }
                else
                {
                    _dockFactory.FocusDockable(docId);
                }

                return;
            }

            if (path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            {
                _workspace.OpenAnimationEditor?.Invoke(path);
                return;
            }

            Logger.Info($"No dedicated asset editor registered for '{Path.GetFileName(path)}'.");
        };
        _workspace.OpenImportSettings = paths =>
        {
            if (paths == null || paths.Count == 0)
            {
                return;
            }

            const string docId = "ImportSettings";
            var existingControl = _dockFactory.FindDocumentControl<AssetImportStagingControl>(docId);
            if (existingControl != null)
            {
                existingControl.EnqueueOrAppendAssets(paths);
                _dockFactory.FocusDockable(docId);
                return;
            }

            var control = new AssetImportStagingControl(_workspace, ImportStagingMode.EditExistingTab);
            control.EnqueueOrAppendAssets(paths);
            _dockFactory.OpenOrFocusDocument(docId, control.DisplayTitle, control);
        };
        _workspace.RequestReimportAssets = paths =>
        {
            if (paths != null && paths.Count > 0)
            {
                _workspace.AssetImportService?.EnqueueReimport(paths, forceRebake: true);
            }
        };
        _workspace.DeleteAssetsAsync = async paths =>
        {
            if (paths == null || paths.Count == 0)
            {
                return false;
            }

            var (sourceFiles, targetGuids) = _projectService.CollectDeletionTargets(paths);
            var referencing = _workspace.AssetCatalog != null
                ? _workspace.AssetCatalog.GetReferencingRelativePaths(targetGuids, sourceFiles)
                : AssetReferenceScanner.FindReferencingFiles(_projectService, targetGuids, sourceFiles);
            var recycleAvailable = RecycleBinUtility.IsRecycleBinSupported;

            var confirmed = await StudioDialogs.ShowConfirmDeleteAssetsAsync(this, paths, referencing, recycleAvailable);
            if (!confirmed)
            {
                return false;
            }

            _dockFactory.CloseDocumentsForPaths(paths);
            _dockFactory.FindDocumentControl<AssetImportStagingControl>("ImportSettings")?.RemovePaths(paths);
            _host?.FileWatcher.SuppressPaths(paths);

            var delRes = _projectService.DeleteAssets(paths, preferRecycleBin: recycleAvailable);
            if (delRes.IsFailure)
            {
                Logger.Error($"Asset deletion failed: {delRes.Message}");
                return false;
            }

            _host?.NotifyAssetsDeleted(delRes.Value.DeletedGuids, paths);
            _projectPanel.MarkDirty();
            Logger.Info($"Deleted {delRes.Value.DeletedItemCount} item(s) and purged {delRes.Value.DeletedCacheCount} cache artifact(s).");
            return true;
        };
        _workspace.CreateSceneInDirectoryAsync = dir =>
        {
            if (_workspace.SceneSession != null)
            {
                var createdPath = _workspace.SceneSession.CreateEmptySceneAsset(dir);
                if (!string.IsNullOrEmpty(createdPath))
                {
                    _host?.FileWatcher.SuppressPath(createdPath);
                    _workspace.AssetCatalog?.UpsertAsset(createdPath, persistCache: true);
                    _projectPanel.SelectAndRevealAsset(createdPath);
                }
                _projectPanel.MarkDirty();
            }

            return Task.CompletedTask;
        };
        _workspace.RefreshAfterSceneWrite = () =>
        {
            _projectPanel.MarkDirty();
            if (_workspace.SceneSession?.CurrentScenePath is { Length: > 0 } scenePath)
            {
                _host?.FileWatcher.SuppressPath(scenePath);
                _workspace.AssetCatalog?.UpsertAsset(scenePath, persistCache: true);
            }
        };
    }

    private void ResetDefaultLayout()
    {
        _dockFactory.CreateLayout();
    }

    private void UpdateWindowTitle()
    {
        var projectName = _projectService.CurrentProject?.Name;
        Title = string.IsNullOrWhiteSpace(projectName) ? "GhostEngine Studio" : $"GhostEngine Studio - {projectName}";
        ProjectNameText.Text = string.IsNullOrWhiteSpace(projectName) ? "No Project" : projectName;
    }

    private async void HandleInteropReady(ulong? preferredAdapterLuid)
    {
        try
        {
            _startupSplash?.UpdateStatus("Configuring texture compressor...");
            TextureCompressorLoader.Configure(_projectService.CurrentProject?.TextureCompressor);
            if (!(_launchOptions.AutoCreateTempSmokeProject && IsSmokeRun))
            {
                await _assemblyLoader.LoadProjectAssembliesAsync(
                    _projectService.CurrentProject,
                    status => Dispatcher.UIThread.Post(() => _startupSplash?.UpdateStatus(status)));
            }

            if (_shutdownStarted)
            {
                return;
            }

            _startupSplash?.UpdateStatus("Initializing D3D12 viewport...");
            _host = new EditorEngineHost(_projectService, _viewport.ViewportTarget, _viewport.InputState, preferredAdapterLuid, _assemblyLoader.LoadedAssemblies);
            _host.AssetImportService.ProjectAssetsBaked += HandleProjectAssetsBaked;
            _host.NewExternalAssetsDetected += HandleNewExternalAssetsDetected;
            _host.Start();

            if (_launchOptions.AutoCreateTempSmokeProject)
            {
                _host.EnsureDemoCubeIfEmpty();
            }

            _workspace.SetHost(_host);
            _viewport.AttachHost(_host);

            if (_launchOptions.SmokeFrames.HasValue && _launchOptions.SmokeFrames > 0)
            {
                var target = _launchOptions.SmokeFrames.Value;
                _viewport.FramePresented += count =>
                {
                    if (count >= target && !_shutdownStarted)
                    {
                        Console.WriteLine($"[SMOKE] Presented {count} frames cleanly via {_viewport.InteropStatusSummary} (Engine LUID 0x{_host.AdapterLuid:X16})");
                        Console.Out.Flush();
                        App.ExitCode = 0;
                        _smokeTimer?.Stop();
                        Close();
                    }
                };
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FATAL] HandleInteropReady failed: {ex}");
            Console.Out.Flush();
            App.ExitCode = 1;
            _smokeTimer?.Stop();
            Close();
        }
        finally
        {
            _startupSplash?.Close();
            _startupSplash = null;
        }
    }

    private void HandleProjectLoaded()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsSmokeRun && _projectService.CurrentProject != null)
            {
                GhostEngineSettings.RecordRecentProject(_projectService.CurrentProject);
            }

            var nextProjectRoot = _projectService.CurrentProject?.RootPath;
            if (!IsSmokeRun && !string.IsNullOrEmpty(_loadedProjectRootPath) && !string.Equals(_loadedProjectRootPath, nextProjectRoot, StringComparison.OrdinalIgnoreCase))
            {
                StudioLayoutService.SaveProjectLayout(_loadedProjectRootPath, _dockLayout);
            }

            _dockFactory.CloseAllAssetDocuments();
            _loadedProjectRootPath = nextProjectRoot;
            ResetDefaultLayout();
            if (!IsSmokeRun)
            {
                StudioLayoutService.TryLoadProjectLayout(_loadedProjectRootPath, _dockLayout, _dockFactory);
            }

            UpdateWindowTitle();
            TextureCompressorLoader.Configure(_projectService.CurrentProject?.TextureCompressor);
            var rootAssetDir = _projectService.AssetDirectories.FirstOrDefault();
            _projectPanel.SetRootDirectory(rootAssetDir);
            _workspace.AssetCatalog?.MarkDirty();
            if (_host != null)
            {
                _host.SceneSession.HandleProjectSwitched(_host.EditorWorld);
            }

            _workspace.NotifyProjectSwitched();
            UpdatePlayToolbarState(_playModeService.State, _playModeService.StatusText);
        });
    }

    private void HandlePlayModeStateChanged(PlayModeState state, string status)
    {
        Dispatcher.UIThread.Post(() => UpdatePlayToolbarState(state, status));
    }

    private void UpdatePlayToolbarState(PlayModeState state, string status)
    {
        _playButton.IsEnabled = state == PlayModeState.Stopped && _projectService?.CurrentProject != null;
        _stopButton.IsEnabled = state != PlayModeState.Stopped;
        _playStatusText.Text = status;
        _playStatusText.IsVisible = state != PlayModeState.Stopped;
        _viewport.IsRenderingPaused = state == PlayModeState.Running;
        _host?.AudioPreviewService.SetSuspendedForPlayMode(state != PlayModeState.Stopped);
    }

    private static void HandleGameLogReceived(LogLevel level, string message, string? stackTrace)
    {
        var formatted = string.IsNullOrEmpty(stackTrace) ? $"[Game] {message}" : $"[Game] {message}\n{stackTrace}";
        Logger.Impl.Log(formatted, level);
    }

    private void HandleProjectAssetsBaked(IReadOnlyList<Guid> bakedGuids)
    {
        if (_playModeService.State != PlayModeState.Running)
        {
            return;
        }

        for (var i = 0; i < bakedGuids.Count; i++)
        {
            _playModeService.NotifyAssetReimported(bakedGuids[i]);
        }
    }
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_shutdownCompleted)
        {
            e.Cancel = true;
            if (!_shutdownStarted)
            {
                _shutdownStarted = true;
                _ = ShutdownAndCloseAsync();
            }

            return;
        }

        base.OnClosing(e);
    }

    private async Task ShutdownAndCloseAsync()
    {
        var isSmoke = IsSmokeRun;
        if (!isSmoke && !await ConfirmDirtyScenesAsync())
        {
            _shutdownStarted = false;
            return;
        }

        try
        {
            if (!isSmoke)
            {
                StudioLayoutService.SaveProjectLayout(_loadedProjectRootPath ?? _projectService.CurrentProject?.RootPath, _dockLayout);
            }

            _playModeService.StateChanged -= HandlePlayModeStateChanged;
            _playModeService.GameLogReceived -= HandleGameLogReceived;
            await _playModeService.StopPlayAsync();
            _playModeService.Dispose();

            _projectService.OnProjectLoaded -= HandleProjectLoaded;
            _smokeTimer?.Stop();
            _viewport.DetachHost();

            if (_host != null)
            {
                _host.NewExternalAssetsDetected -= HandleNewExternalAssetsDetected;
                _host.AssetImportService.ProjectAssetsBaked -= HandleProjectAssetsBaked;
                _host.StopRenderLoop();
            }

            await _viewport.ViewportTarget.DisposeAsync();
            _viewport.DisposeSurface();
            _host?.Dispose();
            _host = null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] ShutdownAndCloseAsync failed: {ex}");
            Console.Out.Flush();
            App.ExitCode = 1;
        }
        finally
        {
            _startupSplash?.Close();
            _startupSplash = null;
            _shutdownCompleted = true;
            Close();
        }
    }

    private void HandleNewExternalAssetsDetected(IReadOnlyList<string> newAssetPaths)
    {
        if (newAssetPaths.Count == 0 || _host == null || _shutdownStarted)
        {
            return;
        }

        var pathsCopy = newAssetPaths is string[] arr ? arr : newAssetPaths.ToArray();
        Dispatcher.UIThread.Post(async () =>
        {
            if (_isExternalStagingOpen || _host == null || _shutdownStarted)
            {
                return;
            }

            var (items, ormGroups) = _host.AssetImportService.BuildPendingInPlaceImportItems(pathsCopy, applyNamingPresets: true);
            if (items.Count == 0)
            {
                return;
            }

            _isExternalStagingOpen = true;
            try
            {
                await ImportStagingWindow.ShowAsync(this, _workspace, items, ormGroups, "Assets (Detected on Disk)");
            }
            finally
            {
                _isExternalStagingOpen = false;
            }
        });
    }
}
