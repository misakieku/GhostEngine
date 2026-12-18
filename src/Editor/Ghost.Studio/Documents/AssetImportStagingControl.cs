using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

public enum ImportStagingMode : byte
{
    EditExistingTab = 0,
    DragDropModal = 1,
}

/// <summary>
/// Unified two-pane asset import and staging editor: multi-select asset queue and ORM pack groups on the left,
/// multi-object <see cref="AssetImportSettingsControl"/> on the right.
/// </summary>
public sealed partial class AssetImportStagingControl : UserControl, IAssetDocumentTab
{
    private enum TypeFilterKind : byte
    {
        All = 0,
        Textures = 1,
        Meshes = 2,
        Other = 3,
    }

    private readonly StudioWorkspaceContext _workspace;
    private readonly ImportStagingMode _mode;
    private readonly List<PendingImportItem> _allItems = new();
    private readonly ObservableCollection<PendingImportItem> _displayedItems = new();
    private readonly List<PendingOrmPackGroup> _ormGroups = new();

    private readonly SearchField _searchField;
    private readonly StackPanel _filterButtons;
    private readonly Border _ormSectionBorder;
    private readonly StackPanel _ormGroupsStack;
    private readonly ListBox _itemListBox;
    private readonly EmptyState _listEmptyState;
    private readonly AssetImportSettingsControl _settingsEditor;

    private readonly ArcButton _resetBtn;
    private readonly ArcButton _revertBtn;
    private readonly ArcButton _clearOrCancelBtn;
    private readonly ArcButton _primaryActionBtn;
    private readonly TextBlock _statusText;
    private readonly TextBlock _targetDirText;

    private TypeFilterKind _activeFilter = TypeFilterKind.All;
    private string _searchQuery = string.Empty;
    private bool _useRegexSearch;
    private bool _suppressSelectionSync;

    public string AssetPath => string.Empty;

    public string DisplayTitle => _allItems.Count > 0 ? $"Import Settings ({_allItems.Count})" : "Import Settings";

    public bool IsDirty
    {
        get
        {
            if (_mode == ImportStagingMode.DragDropModal)
            {
                return false;
            }

            for (var i = 0; i < _allItems.Count; i++)
            {
                var item = _allItems[i];
                if (item.Metadata != null && !string.Equals(_workspace.ProjectService.SerializeMetadata(item.Metadata), item.BaselineJson, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public event Action? DirtyStateChanged;
    public event Action<bool>? CompletedModalRequested;

    public AssetImportStagingControl(StudioWorkspaceContext workspace, ImportStagingMode mode, string? targetDirectoryDisplay = null)
    {
        _workspace = workspace;
        _mode = mode;

        _searchField = new SearchField
        {
            IsLabelVisible = false,
            Placeholder = "Filter queue (/regex/)...",
            Size = ControlSize.Small,
        };
        _searchField.TextChanged += (_, _) =>
        {
            _searchQuery = _searchField.Text ?? string.Empty;
            RebuildFilteredList();
        };

        var regexToggle = StudioInspectorWidgets.CreateRegexToggleButton(false, enabled =>
        {
            _useRegexSearch = enabled;
            RebuildFilteredList();
        });

        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(_searchField, 0);
        Grid.SetColumn(regexToggle, 1);
        searchRow.Children.Add(_searchField);
        searchRow.Children.Add(regexToggle);

        _filterButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        BuildFilterButtons();

        var selectAllBtn = new ArcButton { Content = "Select All", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };
        selectAllBtn.Click += (_, _) => SelectAllDisplayed();

        var filterRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(_filterButtons, 0);
        Grid.SetColumn(selectAllBtn, 1);
        filterRow.Children.Add(_filterButtons);
        filterRow.Children.Add(selectAllBtn);

        var leftHeader = new StackPanel { Spacing = 6, Margin = new Thickness(8, 8, 8, 6) };
        leftHeader.Children.Add(searchRow);
        leftHeader.Children.Add(filterRow);

        var leftHeaderBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = leftHeader };
        ArcTokens.Bind(leftHeaderBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(leftHeaderBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _ormGroupsStack = new StackPanel { Spacing = 6, Margin = new Thickness(8, 6) };
        _ormSectionBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsVisible = false,
            Child = _ormGroupsStack,
        };
        ArcTokens.Bind(_ormSectionBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(_ormSectionBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _itemListBox = new ListBox
        {
            ItemsSource = _displayedItems,
            SelectionMode = SelectionMode.Multiple,
            Padding = new Thickness(4),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<PendingImportItem>(BuildQueueItemRow, supportsRecycling: false),
        };
        ArcTokens.Bind(_itemListBox, BackgroundProperty, ArcDesignTokenKind.Surface);
        _itemListBox.SelectionChanged += OnListSelectionChanged;
        _itemListBox.KeyDown += OnListKeyDown;

        _listEmptyState = new EmptyState
        {
            Size = ControlSize.Small,
            Icon = ArcIcons.Layers,
            Title = "Queue Empty",
            Description = _mode == ImportStagingMode.EditExistingTab
                ? "Right-click assets in Project Browser -> Import Settings... to queue them here."
                : "No importable files in this drop.",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            IsVisible = false,
        };

        var listHostGrid = new Grid();
        listHostGrid.Children.Add(_itemListBox);
        listHostGrid.Children.Add(_listEmptyState);

        var leftDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(leftHeaderBorder, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(_ormSectionBorder, global::Avalonia.Controls.Dock.Top);
        leftDock.Children.Add(leftHeaderBorder);
        leftDock.Children.Add(_ormSectionBorder);
        leftDock.Children.Add(listHostGrid);

        var leftPaneBorder = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = leftDock };
        ArcTokens.Bind(leftPaneBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var splitter = new GridSplitter { Width = 4, ResizeDirection = GridResizeDirection.Columns };
        ArcTokens.Bind(splitter, BackgroundProperty, ArcDesignTokenKind.Border);

        _settingsEditor = new AssetImportSettingsControl(workspace);
        _settingsEditor.SettingsMutated += HandleSettingsMutated;
        _settingsEditor.MeshExtractionRequested += () =>
        {
            if (_mode == ImportStagingMode.EditExistingTab)
            {
                ApplyAndReimport();
            }
        };

        var splitGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("300,4,*") };
        splitGrid.ColumnDefinitions[0].MinWidth = 220;
        splitGrid.ColumnDefinitions[2].MinWidth = 260;
        Grid.SetColumn(leftPaneBorder, 0);
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(_settingsEditor, 2);
        splitGrid.Children.Add(leftPaneBorder);
        splitGrid.Children.Add(splitter);
        splitGrid.Children.Add(_settingsEditor);

        _resetBtn = new ArcButton { Content = "Reset Defaults", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };
        _resetBtn.Click += (_, _) => _settingsEditor.ResetDefaults(applyNamingPresets: _mode == ImportStagingMode.DragDropModal);

        _revertBtn = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small, IsVisible = _mode == ImportStagingMode.EditExistingTab };
        _revertBtn.Click += (_, _) => _settingsEditor.RevertBound();

        _clearOrCancelBtn = new ArcButton
        {
            Content = _mode == ImportStagingMode.DragDropModal ? "Cancel" : "Clear Queue",
            Variant = _mode == ImportStagingMode.DragDropModal ? ButtonVariant.Ghost : ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        _clearOrCancelBtn.Click += (_, _) =>
        {
            if (_mode == ImportStagingMode.DragDropModal)
            {
                CompletedModalRequested?.Invoke(false);
            }
            else
            {
                ClearAll();
            }
        };

        _primaryActionBtn = new ArcButton
        {
            Content = _mode == ImportStagingMode.DragDropModal ? "Import & Bake" : "Apply & Reimport",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        _primaryActionBtn.Click += (_, _) =>
        {
            if (_mode == ImportStagingMode.DragDropModal)
            {
                CommitDragDropImport();
            }
            else
            {
                ApplyAndReimport();
            }
        };

        var leftFooterBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        leftFooterBtns.Children.Add(_resetBtn);
        leftFooterBtns.Children.Add(_revertBtn);

        var rightFooterBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        rightFooterBtns.Children.Add(_clearOrCancelBtn);
        rightFooterBtns.Children.Add(_primaryActionBtn);

        var footerBtnGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(leftFooterBtns, 0);
        Grid.SetColumn(rightFooterBtns, 2);
        footerBtnGrid.Children.Add(leftFooterBtns);
        footerBtnGrid.Children.Add(rightFooterBtns);

        _targetDirText = new TextBlock
        {
            Text = string.IsNullOrEmpty(targetDirectoryDisplay) ? string.Empty : $"Target: {targetDirectoryDisplay}",
            FontSize = 11,
            IsVisible = !string.IsNullOrEmpty(targetDirectoryDisplay),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(_targetDirText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        _statusText = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(_statusText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var footerStack = new StackPanel { Spacing = 4, Margin = new Thickness(12, 8) };
        if (!string.IsNullOrEmpty(targetDirectoryDisplay))
        {
            footerStack.Children.Add(_targetDirText);
        }
        footerStack.Children.Add(footerBtnGrid);
        footerStack.Children.Add(_statusText);

        var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerStack };
        ArcTokens.Bind(footerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(footerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var rootDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(footerBorder, global::Avalonia.Controls.Dock.Bottom);
        rootDock.Children.Add(footerBorder);
        rootDock.Children.Add(splitGrid);

        Content = rootDock;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        UpdateFooterState();
        RebuildFilteredList();
    }

    public void EnqueueOrAppendAssets(IReadOnlyList<string> existingAssetPaths)
    {
        if (existingAssetPaths.Count == 0)
        {
            return;
        }

        var newlyAdded = new List<PendingImportItem>(existingAssetPaths.Count);
        var primaryDir = _workspace.ProjectService.AssetDirectories.LastOrDefault() ?? string.Empty;

        for (var i = 0; i < existingAssetPaths.Count; i++)
        {
            var rawPath = existingAssetPaths[i];
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(rawPath);
            var existingIdx = FindItemIndexByPath(fullPath);
            if (existingIdx >= 0)
            {
                newlyAdded.Add(_allItems[existingIdx]);
                continue;
            }

            var loaded = _workspace.ProjectService.GetOrCreateMetadata(fullPath);
            if (loaded == null || loaded.Settings == null)
            {
                continue;
            }

            var json = _workspace.ProjectService.SerializeMetadata(loaded);
            var workingCopy = _workspace.ProjectService.DeserializeMetadata(json);
            if (workingCopy == null)
            {
                continue;
            }

            var dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
            var relDisplay = !string.IsNullOrEmpty(primaryDir)
                ? Path.GetRelativePath(Path.GetFullPath(primaryDir), fullPath).Replace('\\', '/')
                : Path.GetFileName(fullPath);
            var relDir = Path.GetDirectoryName(relDisplay)?.Replace('\\', '/') ?? string.Empty;

            var item = new PendingImportItem
            {
                SourcePath = fullPath,
                TargetDirectory = dir,
                TargetVirtualSubDir = relDir == "." ? string.Empty : relDir,
                DisplayRelativePath = relDisplay,
                IsNewImport = false,
                HasBaker = _workspace.ProjectService.BakerRegistry.HasBaker(Path.GetExtension(fullPath)),
                AlreadyExists = true,
                Included = true,
                Metadata = workingCopy,
                BaselineJson = json,
            };

            _allItems.Add(item);
            newlyAdded.Add(item);
        }

        RefreshDetectedOrmGroupsFromCurrentItems();
        RebuildFilteredList();
        SelectItems(newlyAdded);
        UpdateFooterState();
        DirtyStateChanged?.Invoke();
    }

    public void LoadDroppedBatch(IReadOnlyList<PendingImportItem> items, IReadOnlyList<PendingOrmPackGroup> ormGroups)
    {
        _allItems.Clear();
        _allItems.AddRange(items);
        _ormGroups.Clear();
        _ormGroups.AddRange(ormGroups);

        RebuildOrmGroupsSection();
        RebuildFilteredList();
        SelectAllDisplayed();
        UpdateFooterState();
        DirtyStateChanged?.Invoke();
    }

    public void RemovePaths(IReadOnlyList<string> deletedPaths)
    {
        if (deletedPaths.Count == 0 || _allItems.Count == 0)
        {
            return;
        }

        var removedAny = false;
        for (var i = _allItems.Count - 1; i >= 0; i--)
        {
            var itemPath = Path.GetFullPath(_allItems[i].SourcePath);
            for (var j = 0; j < deletedPaths.Count; j++)
            {
                var del = Path.GetFullPath(deletedPaths[j]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(itemPath, del, StringComparison.OrdinalIgnoreCase)
                    || itemPath.StartsWith(del + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    _allItems.RemoveAt(i);
                    removedAny = true;
                    break;
                }
            }
        }

        if (removedAny)
        {
            RefreshDetectedOrmGroupsFromCurrentItems();
            RebuildFilteredList();
            SyncSettingsEditorToListSelection();
            UpdateFooterState();
            DirtyStateChanged?.Invoke();
        }
    }

    public bool Save()
    {
        if (_allItems.Count == 0 || _mode != ImportStagingMode.EditExistingTab)
        {
            return false;
        }

        var savedCount = 0;
        for (var i = 0; i < _allItems.Count; i++)
        {
            var item = _allItems[i];
            if (item.Metadata == null)
            {
                continue;
            }

            var json = _workspace.ProjectService.SerializeMetadata(item.Metadata);
            if (!string.Equals(json, item.BaselineJson, StringComparison.Ordinal) || !File.Exists(item.SourcePath + ".meta"))
            {
                _workspace.FileWatcher?.SuppressPath(item.SourcePath);
                _workspace.ProjectService.SaveMetadata(item.SourcePath + ".meta", item.Metadata);
                item.BaselineJson = json;
                savedCount++;
            }
        }

        _statusText.Text = savedCount > 0 ? $"Saved {savedCount} .meta file(s)." : "No unsaved changes.";
        RefreshListRowVisuals();
        _settingsEditor.RefreshDisplay();
        UpdateFooterState();
        DirtyStateChanged?.Invoke();
        return true;
    }

    public void Revert()
    {
        if (_allItems.Count == 0 || _mode != ImportStagingMode.EditExistingTab)
        {
            return;
        }

        var revertedAny = false;
        for (var i = 0; i < _allItems.Count; i++)
        {
            var item = _allItems[i];
            if (string.IsNullOrEmpty(item.BaselineJson))
            {
                continue;
            }

            var reverted = _workspace.ProjectService.DeserializeMetadata(item.BaselineJson);
            if (reverted != null)
            {
                item.Metadata = reverted;
                revertedAny = true;
            }
        }

        if (revertedAny)
        {
            _statusText.Text = "Reverted unsaved changes.";
            RefreshListRowVisuals();
            _settingsEditor.RefreshDisplay();
            UpdateFooterState();
            DirtyStateChanged?.Invoke();
        }
    }

    public void ClearAll()
    {
        _allItems.Clear();
        _ormGroups.Clear();
        RebuildOrmGroupsSection();
        RebuildFilteredList();
        _settingsEditor.BindTargets(Array.Empty<PendingImportItem>());
        UpdateFooterState();
        DirtyStateChanged?.Invoke();
    }

    private void ApplyAndReimport()
    {
        if (_allItems.Count == 0 && _ormGroups.Count == 0)
        {
            return;
        }

        var reimportPaths = new List<string>(_allItems.Count);
        for (var i = 0; i < _allItems.Count; i++)
        {
            var item = _allItems[i];
            if (item.Metadata != null)
            {
                var json = _workspace.ProjectService.SerializeMetadata(item.Metadata);
                if (!string.Equals(json, item.BaselineJson, StringComparison.Ordinal) || !File.Exists(item.SourcePath + ".meta"))
                {
                    _workspace.FileWatcher?.SuppressPath(item.SourcePath);
                    _workspace.ProjectService.SaveMetadata(item.SourcePath + ".meta", item.Metadata);
                    item.BaselineJson = json;
                }
            }

            if (!IsSkippedByOrmGroup(item.SourcePath))
            {
                reimportPaths.Add(item.SourcePath);
            }
        }

        var enabledOrmGroups = GetEnabledOrmGroups();
        if (enabledOrmGroups.Count > 0)
        {
            _workspace.AssetImportService?.EnqueueImport(Array.Empty<PendingImportItem>(), enabledOrmGroups);
        }

        if (reimportPaths.Count > 0)
        {
            _workspace.AssetImportService?.EnqueueReimport(reimportPaths, forceRebake: true);
        }

        var totalDispatched = reimportPaths.Count + enabledOrmGroups.Count;
        ClearAll();
        _statusText.Text = $"Queued {totalDispatched} asset(s) for async reimport.";
    }

    private void CommitDragDropImport()
    {
        _workspace.AssetImportService?.EnqueueImport(_allItems, _ormGroups);
        CompletedModalRequested?.Invoke(true);
    }

    private void RefreshDetectedOrmGroupsFromCurrentItems()
    {
        if (_mode != ImportStagingMode.EditExistingTab)
        {
            return;
        }

        var pathsByDir = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _allItems.Count; i++)
        {
            var item = _allItems[i];
            if (!pathsByDir.TryGetValue(item.TargetDirectory, out var list))
            {
                list = new List<string>();
                pathsByDir[item.TargetDirectory] = list;
            }
            list.Add(item.SourcePath);
        }

        _ormGroups.Clear();
        var primaryDir = _workspace.ProjectService.AssetDirectories.LastOrDefault() ?? string.Empty;
        foreach (var (dir, paths) in pathsByDir)
        {
            var detected = OrmTexturePacker.DetectOrmGroups(paths);
            for (var i = 0; i < detected.Count; i++)
            {
                var g = detected[i];
                var virtualDir = !string.IsNullOrEmpty(primaryDir)
                    ? Path.GetRelativePath(Path.GetFullPath(primaryDir), Path.GetFullPath(dir)).Replace('\\', '/')
                    : string.Empty;
                if (virtualDir == ".")
                {
                    virtualDir = string.Empty;
                }

                _ormGroups.Add(new PendingOrmPackGroup
                {
                    Stem = g.Stem,
                    TargetDirectory = dir,
                    TargetVirtualSubDir = virtualDir,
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

        RebuildOrmGroupsSection();
    }

    private List<PendingOrmPackGroup> GetEnabledOrmGroups()
    {
        var enabled = new List<PendingOrmPackGroup>();
        for (var i = 0; i < _ormGroups.Count; i++)
        {
            if (_ormGroups[i].Enabled)
            {
                enabled.Add(_ormGroups[i]);
            }
        }

        return enabled;
    }

    private bool IsSkippedByOrmGroup(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        for (var i = 0; i < _ormGroups.Count; i++)
        {
            var g = _ormGroups[i];
            if (!g.Enabled || !g.SkipSourceFiles)
            {
                continue;
            }

            if ((!string.IsNullOrWhiteSpace(g.OcclusionPath) && string.Equals(Path.GetFullPath(g.OcclusionPath), full, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(g.RoughnessPath) && string.Equals(Path.GetFullPath(g.RoughnessPath), full, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(g.MetallicPath) && string.Equals(Path.GetFullPath(g.MetallicPath), full, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private int CountEffectiveImportItems()
    {
        var count = 0;
        for (var i = 0; i < _allItems.Count; i++)
        {
            var item = _allItems[i];
            if (!item.Included || IsSkippedByOrmGroup(item.SourcePath))
            {
                continue;
            }

            if (item.AlreadyExists && item.ConflictAction == ImportConflictAction.Skip)
            {
                continue;
            }

            count++;
        }

        count += GetEnabledOrmGroups().Count;
        return count;
    }

    private int FindItemIndexByPath(string fullPath)
    {
        for (var i = 0; i < _allItems.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(_allItems[i].SourcePath), fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
