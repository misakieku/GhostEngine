using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Menus;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Engine;
using Ghost.Studio.Controls;
using Ghost.Studio.Docking;
using Ghost.Studio.Documents;
using Ghost.Studio.Host;
using Ghost.Studio.Panels;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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

    private EditorEngineHost? _host;
    private DispatcherTimer? _smokeTimer;
    private string? _loadedProjectRootPath;
    private bool _isStartingPlayMode;
    private bool _shutdownStarted;
    private bool _shutdownCompleted;

    private bool IsSmokeRun => _launchOptions.SmokeFrames.HasValue && _launchOptions.SmokeFrames.Value > 0;

    public MainWindow()
        : this(null!, new StudioLaunchOptions())
    {
    }

    public MainWindow(ProjectService projectService, StudioLaunchOptions launchOptions)
    {
        InitializeComponent();
        _projectService = projectService;
        _launchOptions = launchOptions;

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
            var referencing = AssetReferenceScanner.FindReferencingFiles(_projectService, targetGuids, sourceFiles);
            var recycleAvailable = RecycleBinUtility.IsRecycleBinSupported;

            var confirmed = await StudioDialogs.ShowConfirmDeleteAssetsAsync(this, paths, referencing, recycleAvailable);
            if (!confirmed)
            {
                return false;
            }

            _dockFactory.CloseDocumentsForPaths(paths);
            _dockFactory.FindDocumentControl<AssetImportStagingControl>("ImportSettings")?.RemovePaths(paths);

            var delRes = _projectService.DeleteAssets(paths, preferRecycleBin: recycleAvailable);
            if (delRes.IsFailure)
            {
                Logger.Error($"Asset deletion failed: {delRes.Message}");
                return false;
            }

            _host?.NotifyAssetsDeleted(delRes.Value.DeletedGuids);
            _projectPanel.MarkDirty();
            _workspace.AssetCatalog?.MarkDirty();
            Logger.Info($"Deleted {delRes.Value.DeletedItemCount} item(s) and purged {delRes.Value.DeletedCacheCount} cache artifact(s).");
            return true;
        };
        _workspace.CreateSceneInDirectoryAsync = dir =>
        {
            if (_workspace.SceneSession != null)
            {
                var createdPath = _workspace.SceneSession.CreateEmptySceneAsset(dir);
                _projectPanel.MarkDirty();
                _workspace.AssetCatalog?.MarkDirty();
                if (!string.IsNullOrEmpty(createdPath))
                {
                    _projectPanel.SelectAndRevealAsset(createdPath);
                }
            }

            return Task.CompletedTask;
        };
        _workspace.RefreshAfterSceneWrite = () =>
        {
            _projectPanel.MarkDirty();
            _workspace.AssetCatalog?.MarkDirty();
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

    private void HandleInteropReady(ulong? preferredAdapterLuid)
    {
        try
        {
            _host = new EditorEngineHost(_projectService, _viewport.ViewportTarget, _viewport.InputState, preferredAdapterLuid);
            _host.AssetImportService.ProjectAssetsBaked += HandleProjectAssetsBaked;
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
    }

    private void HandleProjectLoaded()
    {
        Dispatcher.UIThread.Post(() =>
        {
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

    private async void OnPlayClicked(object? sender, RoutedEventArgs e)
    {
        await StartPlayModeAsync();
    }

    private async void OnStopClicked(object? sender, RoutedEventArgs e)
    {
        await _playModeService.StopPlayAsync();
    }

    private async Task StartPlayModeAsync()
    {
        if (_isStartingPlayMode || _playModeService.IsActive)
        {
            return;
        }

        if (_projectService.CurrentProject == null)
        {
            Logger.Warning("Open or create a project before entering Play Mode.");
            return;
        }

        _isStartingPlayMode = true;
        try
        {
            var dirtyDocs = _dockFactory.GetDirtyAssetDocumentTabs();
            for (var i = 0; i < dirtyDocs.Count; i++)
            {
                if (!dirtyDocs[i].Save())
                {
                    Logger.Warning($"Play Mode aborted because '{dirtyDocs[i].DisplayTitle}' could not be saved.");
                    return;
                }
            }

            var dirtySceneIds = new List<ushort>();
            var scenes = EditorSyncBridge.Instance.GetSceneNodes();
            for (var i = 0; i < scenes.Count; i++)
            {
                if (scenes[i].IsDirty)
                {
                    dirtySceneIds.Add(scenes[i].SceneId);
                }
            }

            for (var i = 0; i < dirtySceneIds.Count; i++)
            {
                if (!await SaveSceneWithFallbackAsync(dirtySceneIds[i], false))
                {
                    return;
                }
            }

            await _playModeService.StartPlayAsync(_projectService);
        }
        finally
        {
            _isStartingPlayMode = false;
        }
    }

    private async Task<bool> SaveSceneWithFallbackAsync(ushort sceneId, bool forceSaveAs)
    {
        var session = _workspace.SceneSession;
        if (session == null)
        {
            return false;
        }

        if (!forceSaveAs && EditorSyncBridge.Instance.TryGetScenePath(sceneId, out var existingPath) && !string.IsNullOrWhiteSpace(existingPath))
        {
            if (session.SaveScene(sceneId, existingPath))
            {
                _workspace.RefreshAfterSceneWrite?.Invoke();
                return true;
            }

            return false;
        }

        var initialDir = _projectService.AssetDirectories.FirstOrDefault();
        var suggestedName = "Untitled" + SceneAssetDocument.EXTENSION;
        var scenes = EditorSyncBridge.Instance.GetSceneNodes();
        for (var i = 0; i < scenes.Count; i++)
        {
            if (scenes[i].SceneId == sceneId)
            {
                suggestedName = scenes[i].Name + SceneAssetDocument.EXTENSION;
                break;
            }
        }

        var savePath = await StudioDialogs.ShowSaveSceneDialogAsync(this, initialDir, suggestedName);
        if (string.IsNullOrWhiteSpace(savePath))
        {
            return false;
        }

        if (session.SaveScene(sceneId, savePath))
        {
            _workspace.RefreshAfterSceneWrite?.Invoke();
            return true;
        }

        return false;
    }

    private async Task<bool> ConfirmDirtyScenesAsync()
    {
        var dirtyDocs = _dockFactory.GetDirtyAssetDocumentTabs();
        if (!EditorSyncBridge.Instance.AnySceneDirty && dirtyDocs.Count == 0)
        {
            return true;
        }

        var scenes = EditorSyncBridge.Instance.GetSceneNodes();
        var dirtyScenes = new List<SceneNode>();
        for (var i = 0; i < scenes.Count; i++)
        {
            if (scenes[i].IsDirty)
            {
                dirtyScenes.Add(scenes[i]);
            }
        }

        if (dirtyScenes.Count == 0 && dirtyDocs.Count == 0)
        {
            return true;
        }

        var itemNames = new List<string>(dirtyScenes.Count + dirtyDocs.Count);
        for (var i = 0; i < dirtyScenes.Count; i++)
        {
            itemNames.Add(dirtyScenes[i].Name);
        }

        for (var i = 0; i < dirtyDocs.Count; i++)
        {
            itemNames.Add(dirtyDocs[i].DisplayTitle);
        }

        var names = string.Join(", ", itemNames);
        var choice = await StudioDialogs.ShowConfirmUnsavedChangesAsync(this, "Unsaved Changes", $"Save changes to {names} before continuing?");
        if (choice == UnsavedPromptResult.Cancel)
        {
            return false;
        }

        if (choice == UnsavedPromptResult.Save)
        {
            for (var i = 0; i < dirtyScenes.Count; i++)
            {
                if (!await SaveSceneWithFallbackAsync(dirtyScenes[i].SceneId, false))
                {
                    return false;
                }
            }

            for (var i = 0; i < dirtyDocs.Count; i++)
            {
                if (!dirtyDocs[i].Save())
                {
                    return false;
                }
            }
        }

        return true;
    }

    private async Task HandleOpenSceneAsync(string path, SceneLoadingType loadingType)
    {
        var session = _workspace.SceneSession;
        if (session == null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (loadingType == SceneLoadingType.Single && !await ConfirmDirtyScenesAsync())
        {
            return;
        }

        session.OpenScene(path, loadingType);
    }

    private async Task HandleUnloadSceneAsync(SceneNode sceneNode)
    {
        var session = _workspace.SceneSession;
        if (session == null)
        {
            return;
        }

        if (sceneNode.IsDirty)
        {
            var choice = await StudioDialogs.ShowConfirmUnsavedChangesAsync(this, "Unload Scene", $"Save changes to '{sceneNode.Name}' before unloading?");
            if (choice == UnsavedPromptResult.Cancel)
            {
                return;
            }

            if (choice == UnsavedPromptResult.Save && !await SaveSceneWithFallbackAsync(sceneNode.SceneId, false))
            {
                return;
            }
        }

        session.UnloadScene(sceneNode.SceneId);
    }

    private void HandleGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var isTextInput = FocusManager?.GetFocusedElement() is TextBox;

        if (ctrl && e.Key == Key.S)
        {
            if (shift)
            {
                if (_projectService.CurrentProject != null)
                {
                    _projectService.SaveProject();
                }
            }
            else
            {
                var activeAssetTab = _dockFactory.GetActiveAssetDocumentTab();
                if (activeAssetTab != null)
                {
                    activeAssetTab.Save();
                }
                else
                {
                    _ = SaveSceneWithFallbackAsync(EditorSyncBridge.Instance.ActiveSceneId, false);
                }
            }

            e.Handled = true;
            return;
        }

        if (!ctrl && e.Key == Key.F5)
        {
            if (shift)
            {
                if (_playModeService.IsActive)
                {
                    _ = _playModeService.StopPlayAsync();
                    e.Handled = true;
                }
            }
            else if (_playModeService.State == PlayModeState.Stopped)
            {
                _ = StartPlayModeAsync();
                e.Handled = true;
            }

            if (e.Handled)
            {
                return;
            }
        }

        if (isTextInput)
        {
            return;
        }

        if (ctrl && e.Key == Key.Z)
        {
            if (shift)
            {
                if (CommandHistory.Instance.CanRedo)
                {
                    CommandHistory.Instance.Redo();
                }
            }
            else if (CommandHistory.Instance.CanUndo)
            {
                CommandHistory.Instance.Undo();
            }

            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.Y)
        {
            if (CommandHistory.Instance.CanRedo)
            {
                CommandHistory.Instance.Redo();
            }

            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.D)
        {
            if (EditorSelection.Instance.ActiveEntity is { } active)
            {
                EntityMenuActions.DuplicateEntity(new MenuContext(active));
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Delete)
        {
            if (EditorSelection.Instance.ActiveEntity is { } active)
            {
                EntityMenuActions.DeleteEntity(new MenuContext(active));
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F2)
        {
            if (EditorSelection.Instance.ActiveEntity is { } active)
            {
                EditorSelection.Instance.RequestRename(active);
                e.Handled = true;
            }
        }
    }

    private async void OnNewSceneClicked(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmDirtyScenesAsync())
        {
            _workspace.SceneSession?.NewScene();
        }
    }

    private async void OnOpenSceneClicked(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDirtyScenesAsync())
        {
            return;
        }

        var path = await StudioDialogs.ShowOpenSceneDialogAsync(this, _projectService.AssetDirectories.FirstOrDefault());
        if (!string.IsNullOrWhiteSpace(path))
        {
            _workspace.SceneSession?.OpenScene(path, SceneLoadingType.Single);
        }
    }

    private async void OnOpenSceneAdditiveClicked(object? sender, RoutedEventArgs e)
    {
        var path = await StudioDialogs.ShowOpenSceneDialogAsync(this, _projectService.AssetDirectories.FirstOrDefault());
        if (!string.IsNullOrWhiteSpace(path))
        {
            _workspace.SceneSession?.OpenScene(path, SceneLoadingType.Additive);
        }
    }

    private async void OnSaveSceneClicked(object? sender, RoutedEventArgs e)
    {
        await SaveSceneWithFallbackAsync(EditorSyncBridge.Instance.ActiveSceneId, false);
    }

    private async void OnSaveSceneAsClicked(object? sender, RoutedEventArgs e)
    {
        await SaveSceneWithFallbackAsync(EditorSyncBridge.Instance.ActiveSceneId, true);
    }

    private async void OnNewProjectClicked(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDirtyScenesAsync())
        {
            return;
        }

        var result = await StudioDialogs.ShowCreateProjectDialogAsync(this);
        if (result is { } created)
        {
            var projectDir = Path.Combine(created.ParentDirectory, created.ProjectName);
            _projectService.CreateProject(projectDir, created.ProjectName);
        }
    }

    private async void OnOpenProjectClicked(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDirtyScenesAsync())
        {
            return;
        }

        var path = await StudioDialogs.ShowOpenProjectDialogAsync(this);
        if (!string.IsNullOrWhiteSpace(path))
        {
            _projectService.OpenProject(path);
        }
    }

    private void OnSaveProjectClicked(object? sender, RoutedEventArgs e)
    {
        if (_projectService.CurrentProject != null)
        {
            _projectService.SaveProject();
        }
    }

    private void OnResetLayoutClicked(object? sender, RoutedEventArgs e)
    {
        ResetDefaultLayout();
        if (!IsSmokeRun)
        {
            StudioLayoutService.SaveProjectLayout(_loadedProjectRootPath ?? _projectService.CurrentProject?.RootPath, _dockLayout);
        }
    }

    private void OnWindowMenuOpened(object? sender, RoutedEventArgs e)
    {
        RefreshLayoutsSubmenu();
    }

    private void RefreshLayoutsSubmenu()
    {
        _layoutsMenuItem.Items.Clear();

        var saveItem = new ArcMenuEntry { Header = "Save Layout..." };
        saveItem.Click += async (_, _) => await SaveCurrentLayoutAsPresetAsync();
        _layoutsMenuItem.Items.Add(saveItem);

        _layoutsMenuItem.Items.Add(new MenuEntrySeparator());

        AddBuiltInLayoutItem("Default", StudioLayoutPreset.Default);
        AddBuiltInLayoutItem("2 by 3", StudioLayoutPreset.TwoByThree);
        AddBuiltInLayoutItem("Wide", StudioLayoutPreset.Wide);
        AddBuiltInLayoutItem("Tall", StudioLayoutPreset.Tall);

        var presets = StudioLayoutService.ListPresetNames();
        if (presets.Count > 0)
        {
            _layoutsMenuItem.Items.Add(new MenuEntrySeparator());
            for (var i = 0; i < presets.Count; i++)
            {
                var presetName = presets[i];
                var item = new ArcMenuEntry { Header = presetName };
                item.Click += (_, _) => ApplySavedLayoutPreset(presetName);
                _layoutsMenuItem.Items.Add(item);
            }

            var deleteSubmenu = new ArcMenuEntry { Header = "Delete Layout", HasSeparatorBefore = true };
            for (var i = 0; i < presets.Count; i++)
            {
                var presetName = presets[i];
                var delItem = new ArcMenuEntry { Header = presetName, IsDestructive = true };
                delItem.Click += (_, _) => StudioLayoutService.DeletePreset(presetName);
                deleteSubmenu.Items.Add(delItem);
            }

            _layoutsMenuItem.Items.Add(deleteSubmenu);
        }

        var openFolderItem = new ArcMenuEntry { Header = "Open Presets Folder...", HasSeparatorBefore = presets.Count == 0 };
        openFolderItem.Click += (_, _) => StudioLayoutService.OpenPresetsFolder();
        _layoutsMenuItem.Items.Add(openFolderItem);
    }

    private void AddBuiltInLayoutItem(string label, StudioLayoutPreset preset)
    {
        var item = new ArcMenuEntry { Header = label };
        item.Click += (_, _) =>
        {
            _dockFactory.CreatePresetLayout(preset);
            if (!IsSmokeRun)
            {
                StudioLayoutService.SaveProjectLayout(_loadedProjectRootPath ?? _projectService.CurrentProject?.RootPath, _dockLayout);
            }
        };
        _layoutsMenuItem.Items.Add(item);
    }

    private void ApplySavedLayoutPreset(string presetName)
    {
        if (StudioLayoutService.TryLoadPreset(presetName, _dockLayout, _dockFactory) && !IsSmokeRun)
        {
            StudioLayoutService.SaveProjectLayout(_loadedProjectRootPath ?? _projectService.CurrentProject?.RootPath, _dockLayout);
        }
    }

    private async Task SaveCurrentLayoutAsPresetAsync()
    {
        var presetName = await StudioDialogs.ShowSaveLayoutPresetDialogAsync(this);
        if (!string.IsNullOrWhiteSpace(presetName))
        {
            StudioLayoutService.SavePreset(presetName, _dockLayout);
        }
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnFileMenuOpened(object? sender, RoutedEventArgs e)
    {
        RefreshFileMenuState();
    }

    private void OnEditMenuOpened(object? sender, RoutedEventArgs e)
    {
        RefreshEditMenuState();
    }

    private void OnEntityMenuOpened(object? sender, RoutedEventArgs e)
    {
        RefreshEntityMenuItems();
    }

    private void RefreshFileMenuState()
    {
        _saveProjectMenuItem.IsEnabled = _projectService.CurrentProject != null;
    }

    private void RefreshEditMenuState()
    {
        var history = CommandHistory.Instance;
        _undoMenuItem.Header = history.CanUndo ? $"Undo {history.NextUndoName}" : "Undo";
        _undoMenuItem.IsEnabled = history.CanUndo;
        _redoMenuItem.Header = history.CanRedo ? $"Redo {history.NextRedoName}" : "Redo";
        _redoMenuItem.IsEnabled = history.CanRedo;

        var hasEntity = EditorSelection.Instance.ActiveEntity != null;
        _duplicateMenuItem.IsEnabled = hasEntity;
        _renameMenuItem.IsEnabled = hasEntity;
        _deleteMenuItem.IsEnabled = hasEntity;
    }

    private void RefreshEntityMenuItems()
    {
        _entityMenuSurface.Items.Clear();
        var nodes = EditorMenuRegistry.Default.BuildMenu("Entity", new MenuContext(EditorSelection.Instance.ActiveEntity));
        StudioMenuBuilder.PopulateArcMenuEntries(_entityMenuSurface.Items, nodes);
    }

    private void OnUndoClicked(object? sender, RoutedEventArgs e)
    {
        if (CommandHistory.Instance.CanUndo)
        {
            CommandHistory.Instance.Undo();
        }
    }

    private void OnRedoClicked(object? sender, RoutedEventArgs e)
    {
        if (CommandHistory.Instance.CanRedo)
        {
            CommandHistory.Instance.Redo();
        }
    }

    private void OnDuplicateClicked(object? sender, RoutedEventArgs e)
    {
        if (EditorSelection.Instance.ActiveEntity is { } active)
        {
            EntityMenuActions.DuplicateEntity(new MenuContext(active));
        }
    }

    private void OnRenameClicked(object? sender, RoutedEventArgs e)
    {
        if (EditorSelection.Instance.ActiveEntity is { } active)
        {
            EditorSelection.Instance.RequestRename(active);
        }
    }

    private void OnDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (EditorSelection.Instance.ActiveEntity is { } active)
        {
            EntityMenuActions.DeleteEntity(new MenuContext(active));
        }
    }

    private void OnDarkThemeClicked(object? sender, RoutedEventArgs e)
    {
        ArcTheme.Apply(t => t.Appearance(ArcAppearance.Dark));
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        }
    }

    private void OnLightThemeClicked(object? sender, RoutedEventArgs e)
    {
        ArcTheme.Apply(t => t.Appearance(ArcAppearance.Light));
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        }
    }

    private void OnFocusSceneClicked(object? sender, RoutedEventArgs e)
    {
        _dockFactory.FocusDockable(StudioDockFactory.SCENE_ID);
    }

    private void OnToggleHierarchyClicked(object? sender, RoutedEventArgs e)
    {
        _dockFactory.ToggleDockable(StudioDockFactory.HIERARCHY_ID);
    }

    private void OnToggleInspectorClicked(object? sender, RoutedEventArgs e)
    {
        _dockFactory.ToggleDockable(StudioDockFactory.INSPECTOR_ID);
    }

    private void OnToggleProjectClicked(object? sender, RoutedEventArgs e)
    {
        _dockFactory.ToggleDockable(StudioDockFactory.PROJECT_ID);
    }

    private void OnToggleConsoleClicked(object? sender, RoutedEventArgs e)
    {
        _dockFactory.ToggleDockable(StudioDockFactory.CONSOLE_ID);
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
            _shutdownCompleted = true;
            Close();
        }
    }
}
