using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Menus;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Engine;
using Ghost.Studio.Docking;
using Ghost.Studio.Services;
using System.Diagnostics;
using TKCode.Arc;

namespace Ghost.Studio;

public partial class MainWindow : ArcWindow
{
    private async void OnPlayClicked(object? sender, RoutedEventArgs e)
    {
        await StartPlayModeAsync();
    }

    private async void OnStopClicked(object? sender, RoutedEventArgs e)
    {
        await _playModeService.StopPlayAsync();
    }

    private void OnAudioMuteClicked(object? sender, RoutedEventArgs e)
    {
        var preview = _host?.AudioPreviewService;
        if (preview == null)
        {
            return;
        }

        preview.SetMuted(!preview.IsMuted);
        _audioMuteButton.Content = preview.IsMuted ? "Muted" : "Audio";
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
            _host?.FileWatcher.SuppressPath(existingPath);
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

        _host?.FileWatcher.SuppressPath(savePath);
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
                if (isTextInput)
                {
                    FocusManager?.Focus(null);
                }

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

    private async void OnOpenProjectHubClicked(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDirtyScenesAsync())
        {
            return;
        }

        await RelaunchStudioAsync(null, "Returning to Project Hub", "Restarting GhostEngine Studio to unload project assemblies...");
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
            if (_projectService.CurrentProject != null)
            {
                GhostEngineSettings.RecordRecentProject(_projectService.CurrentProject);
            }

            if (_assemblyLoader.HasLoadedProjectAssemblies)
            {
                var target = _projectService.CurrentProject?.ProjectFilePath ?? projectDir;
                await RelaunchStudioAsync(target, $"Opening {created.ProjectName}", "Restarting GhostEngine Studio to load the new project...");
            }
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
            if (_assemblyLoader.HasLoadedProjectAssemblies || ShouldRelaunchForProject(path))
            {
                var projName = Path.GetFileNameWithoutExtension(path);
                await RelaunchStudioAsync(path, $"Switching to {projName}", "Restarting GhostEngine Studio to load project assemblies cleanly...");
                return;
            }

            _projectService.OpenProject(path);
        }
    }

    private static bool ShouldRelaunchForProject(string path)
    {
        try
        {
            string? ghostProjPath = null;
            if (File.Exists(path) && path.EndsWith(Project.EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                ghostProjPath = path;
            }
            else if (Directory.Exists(path))
            {
                ghostProjPath = Directory.GetFiles(path, $"*{Project.EXTENSION}").FirstOrDefault();
            }

            if (string.IsNullOrEmpty(ghostProjPath))
            {
                return false;
            }

            var json = File.ReadAllText(ghostProjPath);
            return json.Contains("\"RuntimeCsprojPath\"", StringComparison.Ordinal) || json.Contains("\"EditorCsprojPath\"", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private async void OnReloadProjectAssembliesClicked(object? sender, RoutedEventArgs e)
    {
        var project = _projectService.CurrentProject;
        if (project == null)
        {
            return;
        }

        if (!await ConfirmDirtyScenesAsync())
        {
            return;
        }

        var targetPath = !string.IsNullOrWhiteSpace(project.ProjectFilePath) ? project.ProjectFilePath : project.RootPath;
        await RelaunchStudioAsync(targetPath, $"Reloading {project.Name}", "Restarting GhostEngine Studio to rebuild and load project assemblies...");
    }

    private async void OnProjectSettingsClicked(object? sender, RoutedEventArgs e)
    {
        var project = _projectService.CurrentProject;
        if (project == null)
        {
            return;
        }

        var launchProfiles = DiscoverLaunchProfileTypes();
        var pipelineTypes = DiscoverRenderPipelineSettingsTypes();
        var updated = await StudioDialogs.ShowProjectSettingsDialogAsync(this, project, launchProfiles, pipelineTypes);
        if (updated == null)
        {
            return;
        }

        _projectService.UpdateProject(updated);
        _projectService.SaveProject();

        var projectRoot = _projectService.CurrentProject?.RootPath;
        if (!string.IsNullOrEmpty(projectRoot))
        {
            var resolvedEngine = ResolveEngineRootForLocalProps();
            if (!string.IsNullOrEmpty(resolvedEngine))
            {
                ProjectService.WriteLocalEngineProps(projectRoot, resolvedEngine);
            }
        }

        TextureCompressorLoader.Configure(updated.TextureCompressor);

        var oldPipelineTypeName = project.Graphics?.RenderPipelineSettingsType ?? string.Empty;
        var newPipelineTypeName = updated.Graphics?.RenderPipelineSettingsType ?? string.Empty;
        var pipelineTypeChanged = !string.Equals(oldPipelineTypeName, newPipelineTypeName, StringComparison.Ordinal);

        var restartSettingsChanged = pipelineTypeChanged
            || !SettingsSectionEquals(project.Settings, updated.Settings, typeof(Ghost.Engine.Streaming.StreamingSettings))
            || !SettingsSectionEquals(project.Settings, updated.Settings, typeof(Ghost.Engine.Audio.AudioConfig))
            || !SettingsSectionEquals(project.Settings, updated.Settings, typeof(Ghost.Engine.Animation.AnimationConfig));

        var activePipelineKey = string.IsNullOrEmpty(newPipelineTypeName)
            ? typeof(Ghost.Engine.RenderPipeline.GhostRenderPipelineSettings).FullName!
            : newPipelineTypeName;
        var pipelineValuesChanged = !pipelineTypeChanged && !SettingsSectionEquals(project.Settings, updated.Settings, activePipelineKey);

        if (restartSettingsChanged)
        {
            var reason = pipelineTypeChanged
                ? "Switching the active render pipeline type requires restarting GhostEngine Studio to rebuild render systems."
                : "Changes to Streaming, Audio, or Animation settings require restarting GhostEngine Studio to take effect in the editor.";

            var shouldReload = await StudioDialogs.ShowConfirmActionAsync(this, "Restart Required", reason + " Restart now?", "Restart Now", "Later");
            if (shouldReload && await ConfirmDirtyScenesAsync())
            {
                var targetPath = !string.IsNullOrWhiteSpace(updated.ProjectFilePath) ? updated.ProjectFilePath : updated.RootPath;
                await RelaunchStudioAsync(targetPath, $"Applying settings to {updated.Name}", "Restarting GhostEngine Studio...");
                return;
            }
        }
        else if (pipelineValuesChanged && _host != null)
        {
            _host.SwapRenderPipeline(updated, _assemblyLoader.LoadedAssemblies);
            Logger.Info("Hot-swapped render pipeline with updated settings.");
        }

        Logger.Info($"Updated Project Settings: Pipeline={(string.IsNullOrEmpty(newPipelineTypeName) ? nameof(Ghost.Engine.RenderPipeline.GhostRenderPipelineSettings) : newPipelineTypeName)}, AudioBackend={updated.AudioBackend}, TextureCompressor={updated.TextureCompressor}.");
    }

    private static bool SettingsSectionEquals(IReadOnlyDictionary<string, Dictionary<string, System.Text.Json.JsonElement>>? a, IReadOnlyDictionary<string, Dictionary<string, System.Text.Json.JsonElement>>? b, Type type)
    {
        return SettingsSectionEquals(a, b, type.FullName ?? type.Name);
    }

    private static bool SettingsSectionEquals(IReadOnlyDictionary<string, Dictionary<string, System.Text.Json.JsonElement>>? a, IReadOnlyDictionary<string, Dictionary<string, System.Text.Json.JsonElement>>? b, string key)
    {
        var hasA = a != null && a.TryGetValue(key, out var dictA) && dictA.Count > 0;
        var hasB = b != null && b.TryGetValue(key, out var dictB) && dictB.Count > 0;
        if (!hasA && !hasB)
        {
            return true;
        }

        if (hasA != hasB)
        {
            return false;
        }

        var mapA = a![key];
        var mapB = b![key];
        if (mapA.Count != mapB.Count)
        {
            return false;
        }

        foreach (var kvp in mapA)
        {
            if (!mapB.TryGetValue(kvp.Key, out var other) || !string.Equals(kvp.Value.GetRawText(), other.GetRawText(), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private List<Type> DiscoverRenderPipelineSettingsTypes()
    {
        var search = _assemblyLoader.LoadedAssemblies.Append(typeof(Ghost.Engine.RenderPipeline.GhostRenderPipelineSettings).Assembly);
        var types = SettingsReflectionUtility.DiscoverTypesImplementing<Ghost.Engine.RenderPipeline.IRenderPipelineSettings>(search);
        return types.Count > 0 ? new List<Type>(types) : new List<Type> { typeof(Ghost.Engine.RenderPipeline.GhostRenderPipelineSettings) };
    }

    private List<string> DiscoverLaunchProfileTypes()
    {
        var results = new List<string>();
        var loaded = _assemblyLoader.LoadedAssemblies;
        for (var i = 0; i < loaded.Count; i++)
        {
            Type[] types;
            try
            {
                types = loaded[i].GetTypes();
            }
            catch (System.Reflection.ReflectionTypeLoadException ex)
            {
                types = Array.FindAll(ex.Types, static t => t != null)!;
            }

            for (var j = 0; j < types.Length; j++)
            {
                var t = types[j];
                if (t.IsClass && !t.IsAbstract && t.IsPublic && typeof(IEngineLaunchProfile).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null && !string.IsNullOrEmpty(t.FullName))
                {
                    results.Add(t.FullName);
                }
            }
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }

    private static string? ResolveEngineRootForLocalProps()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "GhostEngine.targets"))
                || (File.Exists(Path.Combine(dir.FullName, "engine.json")) && Directory.Exists(Path.Combine(dir.FullName, "SDK"))))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private async Task RelaunchStudioAsync(string? projectPath, string title, string message)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            Logger.Warning("Unable to relaunch Ghost.Studio automatically because Environment.ProcessPath could not be resolved.");
            return;
        }

        var splash = new Ghost.Studio.Dialogs.StudioSplashWindow(title, message);
        splash.Show();
        IsEnabled = false;
        await Task.Yield();

        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
            };
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                psi.ArgumentList.Add("--project");
                psi.ArgumentList.Add(projectPath);
            }

            Process.Start(psi);
            await Task.Delay(350);
            Close();
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            Logger.Error($"Failed to relaunch Ghost.Studio: {ex.Message}");
        }
        finally
        {
            splash.Close();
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
        var hasProject = _projectService.CurrentProject != null;
        _saveProjectMenuItem.IsEnabled = hasProject;
        _reloadAssembliesMenuItem.IsEnabled = hasProject;
        _projectSettingsMenuItem.IsEnabled = hasProject;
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
        Ghost.Studio.Dialogs.ProjectHubWindow.ApplyThemePreference("Dark");
        var settings = GhostEngineSettings.Load();
        settings.ThemePreference = "Dark";
        settings.Save();
    }

    private void OnLightThemeClicked(object? sender, RoutedEventArgs e)
    {
        Ghost.Studio.Dialogs.ProjectHubWindow.ApplyThemePreference("Light");
        var settings = GhostEngineSettings.Load();
        settings.ThemePreference = "Light";
        settings.Save();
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
}
