using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Engine;
using Ghost.Studio.Dialogs;
using Ghost.Studio.Services;
using System.Diagnostics;
using TKCode.Arc;

namespace Ghost.Studio.Panels;

/// <summary>
/// Dockable Project browser displaying the workspace folder hierarchy, virtualized list/grid asset browser,
/// Explorer drag-and-drop import, drag-out asset payloads, and background import progress.
/// </summary>
public sealed partial class ProjectBrowserPanelControl : UserControl
{
    private void OnUpClicked(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(CurrentDirectory) || string.IsNullOrEmpty(_rootDirectory))
        {
            return;
        }

        var parent = Directory.GetParent(CurrentDirectory)?.FullName;
        if (!string.IsNullOrEmpty(parent) && IsPathWithinRoot(parent))
        {
            NavigateToDirectory(parent);
        }
    }

    private void OnRefreshClicked(object? sender, RoutedEventArgs e)
    {
        _workspace?.AssetCatalog?.MarkDirty();
        _dirty = true;
        RefreshIfNeeded();
    }

    private void OnOptionsToggleChanged(object? sender, ToggleGroupValueChangedEventArgs e)
    {
        var values = _optionsToggleGroup.SelectedValues;
        var nextMeta = false;
        var nextGrid = false;
        for (var i = 0; i < values.Count; i++)
        {
            if (Equals(values[i], OPT_META))
            {
                nextMeta = true;
            }
            else if (Equals(values[i], OPT_GRID))
            {
                nextGrid = true;
            }
        }

        if (_showMetaFiles != nextMeta)
        {
            _showMetaFiles = nextMeta;
            _dirty = true;
            RefreshIfNeeded();
        }

        var nextViewMode = nextGrid ? AssetViewMode.Grid : AssetViewMode.List;
        if (_viewMode != nextViewMode)
        {
            _viewMode = nextViewMode;
            _assetListBox.Classes.Set("grid", _viewMode == AssetViewMode.Grid);

            if (_viewMode == AssetViewMode.Grid)
            {
                _assetListBox.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal });
                _assetListBox.ItemTemplate = _gridItemTemplate;
            }
            else
            {
                _assetListBox.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
                _assetListBox.ItemTemplate = _listItemTemplate;
            }

            SyncSelectionInAssetList();
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = _searchTextBox.Text ?? string.Empty;
        RebuildFilter();
    }

    private void OnFolderTreeItemExpanded(object? sender, TreeViewItemEventArgs e)
    {
        if (e.Item is FolderNode node)
        {
            _expandedDirectories.Add(node.FullPath);
        }
    }

    private void OnFolderTreeItemCollapsed(object? sender, TreeViewItemEventArgs e)
    {
        if (e.Item is FolderNode node)
        {
            _expandedDirectories.Remove(node.FullPath);
        }
    }

    private void OnFolderTreeSelectionChanged(object? sender, TreeViewSelectionChangedEventArgs e)
    {
        if (_suppressTreeSelection)
        {
            return;
        }

        if (_folderTree.SelectedItem is FolderNode node && !string.Equals(CurrentDirectory, node.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            CurrentDirectory = node.FullPath;
            _dirty = true;
            RefreshIfNeeded();
        }
    }

    private void OnFolderTreePointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_folderTree).Properties.IsRightButtonPressed)
        {
            return;
        }

        _contextTargetFolderNode = FindFolderNodeAtVisual(e.Source as Visual);
        if (_contextTargetFolderNode != null)
        {
            _folderTree.SelectedItem = _contextTargetFolderNode;
        }

        OpenTreeContextMenu(e.GetPosition(_folderTree));
        e.Handled = true;
    }

    private static FolderNode? FindFolderNodeAtVisual(Visual? visual)
    {
        for (var cur = visual; cur != null; cur = cur.GetVisualParent())
        {
            if (cur.DataContext is FolderNode node)
            {
                return node;
            }

            if (string.Equals(cur.GetType().Name, "TreeViewRow", StringComparison.Ordinal))
            {
                foreach (var child in cur.GetVisualChildren())
                {
                    if (child is Avalonia.Controls.Presenters.ContentPresenter cp && cp.Content is FolderNode contentNode)
                    {
                        return contentNode;
                    }
                }
            }
        }

        return null;
    }

    private void OpenTreeContextMenu(Point pointerPosition)
    {
        var targetDir = _contextTargetFolderNode?.FullPath ?? CurrentDirectory;
        if (string.IsNullOrEmpty(targetDir))
        {
            return;
        }

        var menu = new MenuSurface
        {
            Variant = MenuSurfaceVariant.Context,
            ClosesOnViewportChange = true,
        };

        var openItem = new MenuEntry { Header = "Open" };
        openItem.Click += (_, _) => NavigateToDirectory(targetDir);
        menu.Items.Add(openItem);

        var createSceneItem = new MenuEntry { Header = "Scene" };
        createSceneItem.Click += (_, _) => CreateSceneInDirectory(targetDir);
        var createBlendSpaceItem = new MenuEntry { Header = "BlendSpace (.gblend)" };
        createBlendSpaceItem.Click += (_, _) => CreateBlendSpaceInDirectory(targetDir);
        var createRetargetItem = new MenuEntry { Header = "Retarget Profile (.gretarget)" };
        createRetargetItem.Click += (_, _) => CreateRetargetProfileInDirectory(targetDir);
        var createMenu = new MenuEntry { Header = "Create" };
        createMenu.Items.Add(createSceneItem);
        createMenu.Items.Add(createBlendSpaceItem);
        createMenu.Items.Add(createRetargetItem);
        menu.Items.Add(createMenu);

        var refreshItem = new MenuEntry { Header = "Refresh" };
        refreshItem.Click += (_, _) =>
        {
            _workspace?.AssetCatalog?.MarkDirty();
            _dirty = true;
            RefreshIfNeeded();
        };
        menu.Items.Add(refreshItem);

        if (OperatingSystem.IsWindows())
        {
            menu.Items.Add(new MenuEntrySeparator());
            var revealItem = new MenuEntry { Header = "Show in Explorer" };
            revealItem.Click += (_, _) => OpenDirectoryInExplorer(targetDir);
            menu.Items.Add(revealItem);
        }

        var isRootFolder = string.Equals(Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(_rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

        menu.Items.Add(new MenuEntrySeparator());
        var deleteFolderItem = new MenuEntry
        {
            Header = "Delete",
            IsEnabled = !isRootFolder,
        };
        if (isRootFolder)
        {
            ToolTip.SetTip(deleteFolderItem, "Cannot delete the Assets root folder.");
        }
        deleteFolderItem.Click += (_, _) => _ = DeletePathsAsync(new[] { targetDir });
        menu.Items.Add(deleteFolderItem);

        menu.OpenAt(_folderTree, pointerPosition);
    }

    private void OnFolderTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete)
        {
            return;
        }

        if (_folderTree.SelectedItem is FolderNode node && !string.IsNullOrEmpty(_rootDirectory))
        {
            var isRoot = string.Equals(Path.GetFullPath(node.FullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(_rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
            if (!isRoot)
            {
                _ = DeletePathsAsync(new[] { node.FullPath });
                e.Handled = true;
            }
        }
    }

    private void OnAssetListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.A)
        {
            _suppressListSelection = true;
            try
            {
                _selectedPaths.Clear();
                _assetListBox.SelectedItems?.Clear();
                for (var i = 0; i < _displayedItems.Count; i++)
                {
                    _selectedPaths.Add(_displayedItems[i].FullPath);
                    _assetListBox.SelectedItems?.Add(_displayedItems[i]);
                }

                _selectedPath = _displayedItems.Count > 0 ? _displayedItems[0].FullPath : string.Empty;
            }
            finally
            {
                _suppressListSelection = false;
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            var paths = GetSelectedNonMetaPaths();
            if (paths.Count > 0)
            {
                _ = DeletePathsAsync(paths);
                e.Handled = true;
            }
        }
    }

    private void OnAssetListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressListSelection)
        {
            return;
        }

        _selectedPaths.Clear();
        var primary = string.Empty;
        if (_assetListBox.SelectedItems != null)
        {
            foreach (var obj in _assetListBox.SelectedItems)
            {
                if (obj is AssetEntryInfo item)
                {
                    _selectedPaths.Add(item.FullPath);
                    primary = item.FullPath;
                }
            }
        }

        _selectedPath = primary;
        UpdateAudioPreviewSelection(primary);
    }

    private void OnAssetListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual visual)
        {
            return;
        }

        var listBoxItem = visual.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (listBoxItem?.DataContext is not AssetEntryInfo item)
        {
            return;
        }

        _selectedPath = item.FullPath;
        if (item.IsDirectory)
        {
            NavigateToDirectory(item.FullPath);
            e.Handled = true;
            return;
        }

        if (IsAudioFileExtension(item.FullPath))
        {
            UpdateAudioPreviewSelection(item.FullPath);
            _workspace?.AudioPreviewService?.TogglePlayAsset(item.FullPath);
            UpdateAudioPreviewBar();
            e.Handled = true;
            return;
        }

        OpenAsset(item.FullPath);
        e.Handled = true;
    }

    private void OnAssetListPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(_assetListBox).Properties;
        var hitItem = FindAssetEntryAtVisual(e.Source as Visual);

        if (props.IsRightButtonPressed)
        {
            _contextTargetItem = hitItem;
            if (hitItem != null)
            {
                if (!_selectedPaths.Contains(hitItem.FullPath))
                {
                    _selectedPaths.Clear();
                    _selectedPaths.Add(hitItem.FullPath);
                    _selectedPath = hitItem.FullPath;
                    SyncSelectionInAssetList();
                }
            }
            else
            {
                _selectedPaths.Clear();
                _selectedPath = string.Empty;
                SyncSelectionInAssetList();
            }

            _pendingDragItem = null;
            _pendingDragPointerArgs = null;
            OpenAssetContextMenu(e.GetPosition(_assetListBox));
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed && hitItem != null && !hitItem.IsDirectory)
        {
            _dragStartPoint = e.GetPosition(_assetListBox);
            _pendingDragItem = hitItem;
            _pendingDragPointerArgs = e;
        }
        else
        {
            _pendingDragItem = null;
            _pendingDragPointerArgs = null;
        }
    }

    private void OnAssetListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pendingDragItem == null || _pendingDragPointerArgs == null)
        {
            return;
        }

        if (!e.GetCurrentPoint(_assetListBox).Properties.IsLeftButtonPressed)
        {
            _pendingDragItem = null;
            _pendingDragPointerArgs = null;
            return;
        }

        var pos = e.GetPosition(_assetListBox);
        var dx = pos.X - _dragStartPoint.X;
        var dy = pos.Y - _dragStartPoint.Y;
        if (dx * dx + dy * dy < DRAG_START_THRESHOLD_DIP * DRAG_START_THRESHOLD_DIP)
        {
            return;
        }

        var item = _pendingDragItem;
        var triggerArgs = _pendingDragPointerArgs;
        _pendingDragItem = null;
        _pendingDragPointerArgs = null;

        _ = StartAssetDragAsync(triggerArgs, item.FullPath);
    }

    private void OnAssetListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pendingDragItem = null;
        _pendingDragPointerArgs = null;
    }

    private static async Task StartAssetDragAsync(PointerPressedEventArgs triggerArgs, string fullPath)
    {
        try
        {
            var dataTransfer = new DataTransfer();
            dataTransfer.Add(DataTransferItem.Create(StudioWorkspaceContext.AssetPathDataFormat, fullPath));
            await DragDrop.DoDragDropAsync(triggerArgs, dataTransfer, DragDropEffects.Copy | DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Asset drag operation failed: {ex.Message}");
        }
    }

    private void OpenAssetContextMenu(Point pointerPosition)
    {
        var menu = new MenuSurface
        {
            Variant = MenuSurfaceVariant.Context,
            ClosesOnViewportChange = true,
        };

        if (_contextTargetItem is { } item)
        {
            var selectedEntries = GetSelectedEntries();
            if (selectedEntries.Count == 0)
            {
                selectedEntries.Add(item);
            }

            if (selectedEntries.Count == 1 && item.IsDirectory)
            {
                var openItem = new MenuEntry { Header = "Open" };
                openItem.Click += (_, _) => NavigateToDirectory(item.FullPath);
                menu.Items.Add(openItem);

                var refreshItem = new MenuEntry { Header = "Refresh" };
                refreshItem.Click += (_, _) =>
                {
                    _workspace?.AssetCatalog?.MarkDirty();
                    _dirty = true;
                    RefreshIfNeeded();
                };
                menu.Items.Add(refreshItem);
            }
            else
            {
                var bakeablePaths = new List<string>(selectedEntries.Count);
                var texturePaths = new List<string>(selectedEntries.Count);

                for (var i = 0; i < selectedEntries.Count; i++)
                {
                    var entry = selectedEntries[i];
                    if (entry.IsDirectory)
                    {
                        continue;
                    }

                    if (_workspace?.ProjectService.BakerRegistry.HasBaker(entry.Extension) == true)
                    {
                        bakeablePaths.Add(entry.FullPath);
                        if (_workspace?.AssetCatalog != null && _workspace.AssetCatalog.TryGetBySourcePath(entry.FullPath, out var catalogEntry) && catalogEntry.AssetType is AssetType.Texture or AssetType.VirtualTexture)
                        {
                            texturePaths.Add(entry.FullPath);
                        }
                    }
                }

                if (selectedEntries.Count == 1 && string.Equals(item.Extension, ".fbx", StringComparison.OrdinalIgnoreCase))
                {
                    var animEditorItem = new MenuEntry { Header = "Open Animation Editor" };
                    animEditorItem.Click += (_, _) => _workspace?.OpenAnimationEditor?.Invoke(item.FullPath);
                    menu.Items.Add(animEditorItem);
                }

                var hasAnyBakeable = bakeablePaths.Count > 0;
                var importSettingsHeader = bakeablePaths.Count > 1 ? $"Import Settings ({bakeablePaths.Count})..." : "Import Settings...";
                var importSettingsItem = new MenuEntry
                {
                    Header = importSettingsHeader,
                    IsEnabled = hasAnyBakeable,
                };
                if (!hasAnyBakeable)
                {
                    ToolTip.SetTip(importSettingsItem, $"No baker registered for '{item.Extension}'.");
                }
                importSettingsItem.Click += (_, _) => _workspace?.OpenImportSettings?.Invoke(bakeablePaths);
                menu.Items.Add(importSettingsItem);

                var reimportHeader = bakeablePaths.Count > 1 ? $"Reimport ({bakeablePaths.Count})" : "Reimport";
                var reimportItem = new MenuEntry
                {
                    Header = reimportHeader,
                    IsEnabled = hasAnyBakeable,
                };
                if (!hasAnyBakeable)
                {
                    ToolTip.SetTip(reimportItem, $"No baker registered for '{item.Extension}'.");
                }
                reimportItem.Click += (_, _) => _workspace?.RequestReimportAssets?.Invoke(bakeablePaths);
                menu.Items.Add(reimportItem);

                if (texturePaths.Count > 0)
                {
                    var presetMenu = new MenuEntry { Header = "Apply Texture Preset" };
                    var presets = new[]
                    {
                        TextureImportPreset.NormalMap,
                        TextureImportPreset.NormalMapOpenGL,
                        TextureImportPreset.LinearMask,
                        TextureImportPreset.SingleChannelLinear,
                        TextureImportPreset.DefaultSrgb,
                    };
                    for (var p = 0; p < presets.Length; p++)
                    {
                        var preset = presets[p];
                        var pItem = new MenuEntry { Header = ImportPresetDetector.GetPresetDisplayName(preset) };
                        pItem.Click += (_, _) => ApplyTexturePresetAndReimport(texturePaths, preset);
                        presetMenu.Items.Add(pItem);
                    }
                    menu.Items.Add(presetMenu);

                    var packOrmItem = new MenuEntry { Header = "Pack ORM Texture..." };
                    packOrmItem.Click += (_, _) =>
                    {
                        if (_workspace != null)
                        {
                            _ = OrmPackerDialog.ShowAsync(_workspace.OwnerWindow, _workspace, texturePaths, CurrentDirectory ?? _rootDirectory);
                        }
                    };
                    menu.Items.Add(packOrmItem);
                }
            }

            if (OperatingSystem.IsWindows() && selectedEntries.Count == 1)
            {
                menu.Items.Add(new MenuEntrySeparator());
                var revealItem = new MenuEntry { Header = "Show in Explorer" };
                revealItem.Click += (_, _) => RevealInExplorer(item.FullPath);
                menu.Items.Add(revealItem);
            }

            var deletePaths = GetSelectedNonMetaPaths();
            if (deletePaths.Count == 0 && !string.Equals(item.Extension, ".meta", StringComparison.OrdinalIgnoreCase))
            {
                deletePaths.Add(item.FullPath);
            }

            if (deletePaths.Count > 0)
            {
                menu.Items.Add(new MenuEntrySeparator());
                var deleteItem = new MenuEntry
                {
                    Header = deletePaths.Count > 1 ? $"Delete ({deletePaths.Count})" : "Delete",
                };
                deleteItem.Click += (_, _) => _ = DeletePathsAsync(deletePaths);
                menu.Items.Add(deleteItem);
            }

            menu.OpenAt(_assetListBox, pointerPosition);
            return;
        }

        if (string.IsNullOrEmpty(CurrentDirectory))
        {
            return;
        }

        var createSceneMenuItem = new MenuEntry { Header = "Scene" };
        var targetDirectory = CurrentDirectory;
        createSceneMenuItem.Click += (_, _) => CreateSceneInDirectory(targetDirectory);
        var createBlendSpaceMenuItem = new MenuEntry { Header = "BlendSpace (.gblend)" };
        createBlendSpaceMenuItem.Click += (_, _) => CreateBlendSpaceInDirectory(targetDirectory);
        var createRetargetMenuItem = new MenuEntry { Header = "Retarget Profile (.gretarget)" };
        createRetargetMenuItem.Click += (_, _) => CreateRetargetProfileInDirectory(targetDirectory);

        var createSubMenu = new MenuEntry { Header = "Create" };
        createSubMenu.Items.Add(createSceneMenuItem);
        createSubMenu.Items.Add(createBlendSpaceMenuItem);
        createSubMenu.Items.Add(createRetargetMenuItem);
        menu.Items.Add(createSubMenu);

        var bgRefreshItem = new MenuEntry { Header = "Refresh" };
        bgRefreshItem.Click += (_, _) =>
        {
            _workspace?.AssetCatalog?.MarkDirty();
            _dirty = true;
            RefreshIfNeeded();
        };
        menu.Items.Add(bgRefreshItem);

        if (OperatingSystem.IsWindows())
        {
            menu.Items.Add(new MenuEntrySeparator());
            var bgRevealItem = new MenuEntry { Header = "Show in Explorer" };
            bgRevealItem.Click += (_, _) => OpenDirectoryInExplorer(targetDirectory);
            menu.Items.Add(bgRevealItem);
        }

        menu.OpenAt(_assetListBox, pointerPosition);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        e.DragEffects = files != null && files.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var importService = _workspace?.AssetImportService;
        if (importService == null || string.IsNullOrEmpty(CurrentDirectory))
        {
            return;
        }

        var files = e.DataTransfer.TryGetFiles();
        if (files == null || files.Length == 0)
        {
            return;
        }

        var localPaths = new List<string>(files.Length);
        for (var i = 0; i < files.Length; i++)
        {
            var localPath = files[i].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                localPaths.Add(localPath);
            }
        }

        if (localPaths.Count == 0)
        {
            return;
        }

        var (items, ormGroups) = importService.BuildPendingImportItems(localPaths.ToArray(), CurrentDirectory, applyNamingPresets: true);
        if (items.Count == 0)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            importService.EnqueueImport(items, ormGroups);
        }
        else if (_workspace != null)
        {
            var displayTarget = CurrentDirectory;
            var primaryDir = _workspace.ProjectService.AssetDirectories.LastOrDefault();
            if (!string.IsNullOrEmpty(primaryDir))
            {
                var rel = Path.GetRelativePath(Path.GetFullPath(primaryDir), Path.GetFullPath(CurrentDirectory));
                displayTarget = rel == "." ? "Assets" : $"Assets/{rel.Replace('\\', '/')}";
            }

            _ = ImportStagingWindow.ShowAsync(_workspace.OwnerWindow, _workspace, items, ormGroups, displayTarget);
        }

        e.Handled = true;
    }

    private List<AssetEntryInfo> GetSelectedEntries()
    {
        var result = new List<AssetEntryInfo>();
        for (var i = 0; i < _displayedItems.Count; i++)
        {
            if (_selectedPaths.Contains(_displayedItems[i].FullPath))
            {
                result.Add(_displayedItems[i]);
            }
        }

        return result;
    }

    private List<string> GetSelectedNonMetaPaths()
    {
        var entries = GetSelectedEntries();
        var paths = new List<string>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            if (!string.Equals(entries[i].Extension, ".meta", StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(entries[i].FullPath);
            }
        }

        return paths;
    }

    private void ApplyTexturePresetAndReimport(IReadOnlyList<string> texturePaths, TextureImportPreset preset)
    {
        if (_workspace == null || texturePaths.Count == 0)
        {
            return;
        }

        var changedPaths = new List<string>(texturePaths.Count);
        for (var i = 0; i < texturePaths.Count; i++)
        {
            var fullPath = Path.GetFullPath(texturePaths[i]);
            var meta = _workspace.ProjectService.GetOrCreateMetadata(fullPath);
            if (meta?.Settings == null)
            {
                continue;
            }

            if (ImportPresetDetector.ApplyPreset(meta.Settings, preset))
            {
                _workspace.FileWatcher?.SuppressPath(fullPath);
                _workspace.ProjectService.SaveMetadata(fullPath + ".meta", meta);
                changedPaths.Add(fullPath);
            }
        }

        if (changedPaths.Count > 0)
        {
            _workspace.AssetImportService?.EnqueueReimport(changedPaths, forceRebake: true);
        }
    }

    private async Task DeletePathsAsync(IReadOnlyList<string> paths)
    {
        if (_workspace?.DeleteAssetsAsync == null || paths.Count == 0)
        {
            return;
        }

        var deleted = await _workspace.DeleteAssetsAsync(paths);
        if (deleted)
        {
            for (var i = 0; i < paths.Count; i++)
            {
                _selectedPaths.Remove(paths[i]);
            }

            if (!string.IsNullOrEmpty(_selectedPath) && !_selectedPaths.Contains(_selectedPath))
            {
                _selectedPath = _selectedPaths.FirstOrDefault() ?? string.Empty;
            }

            _dirty = true;
            RefreshIfNeeded();
        }
    }

    private void OpenAsset(string fullPath)
    {
        if (string.Equals(Path.GetExtension(fullPath), SceneAssetDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
        {
            _ = OpenSceneSafeAsync(fullPath);
            return;
        }

        _workspace?.OpenAssetInEditor?.Invoke(fullPath);
    }

    private async Task OpenSceneSafeAsync(string fullPath)
    {
        try
        {
            if (_workspace?.OpenSceneAsync != null)
            {
                await _workspace.OpenSceneAsync(fullPath, SceneLoadingType.Single);
            }
            else if (_workspace?.SceneSession != null)
            {
                _workspace.SceneSession.OpenScene(fullPath, SceneLoadingType.Single);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to open scene '{fullPath}': {ex.Message}");
        }
    }

    private void CreateSceneInDirectory(string targetDirectory)
    {
        _ = CreateSceneSafeAsync(targetDirectory);
    }

    private void CreateBlendSpaceInDirectory(string targetDirectory)
    {
        try
        {
            var path = AllocateUniqueAssetPath(targetDirectory, "NewBlendSpace", BlendSpaceDocument.EXTENSION);
            var doc = new BlendSpaceDocument { Name = Path.GetFileNameWithoutExtension(path) };
            File.WriteAllText(path, doc.ToJson());
            _workspace?.AssetCatalog?.MarkDirty();
            _dirty = true;
            RefreshIfNeeded();
            SelectAndRevealAsset(path);
            _workspace?.OpenAssetInEditor?.Invoke(path);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to create BlendSpace in '{targetDirectory}': {ex.Message}");
        }
    }

    private void CreateRetargetProfileInDirectory(string targetDirectory)
    {
        try
        {
            var path = AllocateUniqueAssetPath(targetDirectory, "NewRetargetProfile", Ghost.Core.Animation.RetargetProfile.EXTENSION);
            var profile = new Ghost.Core.Animation.RetargetProfile { Name = Path.GetFileNameWithoutExtension(path) };
            File.WriteAllText(path, profile.ToJson());
            _workspace?.AssetCatalog?.MarkDirty();
            _dirty = true;
            RefreshIfNeeded();
            SelectAndRevealAsset(path);
            _workspace?.OpenAssetInEditor?.Invoke(path);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to create RetargetProfile in '{targetDirectory}': {ex.Message}");
        }
    }

    private static string AllocateUniqueAssetPath(string directory, string baseName, string extension)
    {
        var candidate = Path.Combine(directory, baseName + extension);
        if (!File.Exists(candidate))
        {
            return candidate;
        }
        for (var i = 1; ; i++)
        {
            candidate = Path.Combine(directory, $"{baseName}_{i}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private async Task CreateSceneSafeAsync(string targetDirectory)
    {
        try
        {
            if (_workspace?.CreateSceneInDirectoryAsync != null)
            {
                await _workspace.CreateSceneInDirectoryAsync(targetDirectory);
            }
            else if (_workspace?.SceneSession != null)
            {
                var created = _workspace.SceneSession.CreateEmptySceneAsset(targetDirectory);
                SelectAndRevealAsset(created);
            }

            _dirty = true;
            RefreshIfNeeded();
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to create scene in '{targetDirectory}': {ex.Message}");
        }
    }

    private static AssetEntryInfo? FindAssetEntryAtVisual(Visual? visual)
    {
        var listBoxItem = visual?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        return listBoxItem?.DataContext is AssetEntryInfo entry ? entry : null;
    }

    private static void RevealInExplorer(string fullPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }

    private static void OpenDirectoryInExplorer(string directoryPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{directoryPath}\"",
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }
}
