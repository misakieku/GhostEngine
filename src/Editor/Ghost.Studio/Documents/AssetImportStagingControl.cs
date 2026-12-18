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
public sealed class AssetImportStagingControl : UserControl, IAssetDocumentTab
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

    private void RebuildOrmGroupsSection()
    {
        _ormGroupsStack.Children.Clear();
        _ormSectionBorder.IsVisible = _ormGroups.Count > 0;
        if (_ormGroups.Count == 0)
        {
            return;
        }

        var header = new TextBlock
        {
            Text = $"Detected PBR ORM Sets ({_ormGroups.Count})",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
        };
        ArcTokens.Bind(header, TextBlock.ForegroundProperty, ArcDesignTokenKind.Accent);
        _ormGroupsStack.Children.Add(header);

        for (var i = 0; i < _ormGroups.Count; i++)
        {
            var group = _ormGroups[i];
            var card = new Border
            {
                Padding = new Thickness(6, 5),
                BorderThickness = new Thickness(1),
            };
            ArcTokens.Bind(card, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
            ArcTokens.Bind(card, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
            ArcTokens.Bind(card, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);

            var stack = new StackPanel { Spacing = 3 };

            var packCb = new Checkbox
            {
                Content = $"Pack -> {group.OutputFileName}",
                IsChecked = group.Enabled,
                FontSize = 11.5,
            };
            packCb.IsCheckedChanged += (_, _) =>
            {
                group.Enabled = packCb.IsChecked == true;
                RefreshListRowVisuals();
                UpdateFooterState();
            };

            var channelsSummary = $"R:{NameOrDash(group.OcclusionPath)}  G:{NameOrDash(group.RoughnessPath)}  B:{NameOrDash(group.MetallicPath)}";
            var channelsText = new TextBlock
            {
                Text = channelsSummary,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ArcTokens.Bind(channelsText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            var optsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var invertCb = new Checkbox
            {
                Content = "Invert G",
                IsChecked = group.InvertRoughness,
                FontSize = 11,
            };
            invertCb.IsCheckedChanged += (_, _) => group.InvertRoughness = invertCb.IsChecked == true;
            optsRow.Children.Add(invertCb);

            if (_mode == ImportStagingMode.DragDropModal)
            {
                var skipCb = new Checkbox
                {
                    Content = "Skip source maps",
                    IsChecked = group.SkipSourceFiles,
                    FontSize = 11,
                };
                skipCb.IsCheckedChanged += (_, _) =>
                {
                    group.SkipSourceFiles = skipCb.IsChecked == true;
                    RefreshListRowVisuals();
                    UpdateFooterState();
                };
                optsRow.Children.Add(skipCb);
            }

            stack.Children.Add(packCb);
            stack.Children.Add(channelsText);
            stack.Children.Add(optsRow);
            card.Child = stack;
            _ormGroupsStack.Children.Add(card);
        }
    }

    private static string NameOrDash(string? path) => string.IsNullOrWhiteSpace(path) ? "default" : Path.GetFileName(path);

    private void BuildFilterButtons()
    {
        _filterButtons.Children.Clear();
        AddFilterButton("All", TypeFilterKind.All);
        AddFilterButton("Tex", TypeFilterKind.Textures);
        AddFilterButton("Mesh", TypeFilterKind.Meshes);
        AddFilterButton("Other", TypeFilterKind.Other);
    }

    private void AddFilterButton(string label, TypeFilterKind kind)
    {
        var btn = new ArcButton
        {
            Content = label,
            Variant = _activeFilter == kind ? ButtonVariant.Primary : ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        btn.Click += (_, _) =>
        {
            _activeFilter = kind;
            BuildFilterButtons();
            RebuildFilteredList();
        };
        _filterButtons.Children.Add(btn);
    }

    private void RebuildFilteredList()
    {
        var selectedSet = new HashSet<PendingImportItem>();
        if (_itemListBox.SelectedItems != null)
        {
            foreach (var obj in _itemListBox.SelectedItems)
            {
                if (obj is PendingImportItem item)
                {
                    selectedSet.Add(item);
                }
            }
        }

        var matcher = SearchQueryMatcher.Create(_searchQuery, _useRegexSearch);
        _suppressSelectionSync = true;
        try
        {
            _displayedItems.Clear();
            for (var i = 0; i < _allItems.Count; i++)
            {
                var item = _allItems[i];
                if (!MatchesFilter(item, in matcher))
                {
                    continue;
                }

                _displayedItems.Add(item);
            }

            _itemListBox.SelectedItems?.Clear();
            for (var i = 0; i < _displayedItems.Count; i++)
            {
                if (selectedSet.Contains(_displayedItems[i]))
                {
                    _itemListBox.SelectedItems?.Add(_displayedItems[i]);
                }
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        _listEmptyState.IsVisible = _displayedItems.Count == 0;
        SyncSettingsEditorToListSelection();
    }

    private bool MatchesFilter(PendingImportItem item, in SearchQueryMatcher matcher)
    {
        if (!matcher.IsEmpty && !matcher.IsMatch(item.DisplayName) && !matcher.IsMatch(item.DisplayRelativePath))
        {
            return false;
        }

        var assetType = item.Metadata?.Type ?? AssetType.Unknown;
        return _activeFilter switch
        {
            TypeFilterKind.Textures => assetType == AssetType.Texture,
            TypeFilterKind.Meshes => assetType == AssetType.Mesh,
            TypeFilterKind.Other => assetType != AssetType.Texture && assetType != AssetType.Mesh,
            _ => true,
        };
    }

    private void SelectAllDisplayed()
    {
        _suppressSelectionSync = true;
        try
        {
            _itemListBox.SelectedItems?.Clear();
            for (var i = 0; i < _displayedItems.Count; i++)
            {
                _itemListBox.SelectedItems?.Add(_displayedItems[i]);
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        SyncSettingsEditorToListSelection();
    }

    private void SelectItems(IReadOnlyList<PendingImportItem> targets)
    {
        _suppressSelectionSync = true;
        try
        {
            _itemListBox.SelectedItems?.Clear();
            var targetSet = new HashSet<PendingImportItem>(targets);
            for (var i = 0; i < _displayedItems.Count; i++)
            {
                if (targetSet.Contains(_displayedItems[i]))
                {
                    _itemListBox.SelectedItems?.Add(_displayedItems[i]);
                }
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        SyncSettingsEditorToListSelection();
    }

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionSync)
        {
            return;
        }

        SyncSettingsEditorToListSelection();
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.A)
        {
            SelectAllDisplayed();
            e.Handled = true;
        }
    }

    private void SyncSettingsEditorToListSelection()
    {
        var selected = new List<PendingImportItem>();
        if (_itemListBox.SelectedItems != null)
        {
            foreach (var obj in _itemListBox.SelectedItems)
            {
                if (obj is PendingImportItem item)
                {
                    selected.Add(item);
                }
            }
        }

        _settingsEditor.BindTargets(selected);
        UpdateFooterState();
    }

    private Control BuildQueueItemRow(PendingImportItem item, INameScope scope)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(2, 2),
        };

        if (_mode == ImportStagingMode.DragDropModal)
        {
            var includeCb = new Checkbox { IsChecked = item.Included, VerticalAlignment = VerticalAlignment.Center };
            includeCb.IsCheckedChanged += (_, _) =>
            {
                item.Included = includeCb.IsChecked == true;
                UpdateFooterState();
            };
            Grid.SetColumn(includeCb, 0);
            rowGrid.Children.Add(includeCb);
        }

        var skippedByOrm = IsSkippedByOrmGroup(item.SourcePath);
        var isDirty = !item.IsNewImport && item.Metadata != null
            && !string.Equals(_workspace.ProjectService.SerializeMetadata(item.Metadata), item.BaselineJson, StringComparison.Ordinal);

        var titleText = new TextBlock
        {
            Text = isDirty ? $"{item.DisplayName} *" : item.DisplayName,
            FontSize = 12,
            Opacity = skippedByOrm || !item.Included ? 0.45 : 1.0,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(titleText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var badgeText = skippedByOrm
            ? "Packed -> ORM"
            : ImportPresetDetector.GetSettingsBadge(item.Metadata?.Settings);

        var subtitleStr = string.IsNullOrEmpty(badgeText)
            ? item.DisplayRelativePath
            : $"{badgeText} · {item.DisplayRelativePath}";

        var subText = new TextBlock
        {
            Text = subtitleStr,
            FontSize = 10.5,
            Opacity = skippedByOrm || !item.Included ? 0.45 : 0.85,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(subText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var infoStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(titleText);
        infoStack.Children.Add(subText);
        Grid.SetColumn(infoStack, 1);
        rowGrid.Children.Add(infoStack);

        if (_mode == ImportStagingMode.DragDropModal && item.AlreadyExists)
        {
            var conflictSelect = new Select
            {
                ItemsSource = new[] { ImportConflictAction.Overwrite, ImportConflictAction.Skip, ImportConflictAction.KeepBoth },
                SelectedItem = item.ConflictAction,
                Size = ControlSize.Small,
                Width = 96,
                VerticalAlignment = VerticalAlignment.Center,
            };
            conflictSelect.SelectionChanged += (_, _) =>
            {
                if (conflictSelect.SelectedItem is ImportConflictAction action)
                {
                    item.ConflictAction = action;
                    UpdateFooterState();
                }
            };
            ToolTip.SetTip(conflictSelect, "File already exists in destination");
            Grid.SetColumn(conflictSelect, 2);
            rowGrid.Children.Add(conflictSelect);
        }

        var removeBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new ArcGlyph { Data = ArcIcons.X, Size = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTip.SetTip(removeBtn, "Remove from queue");
        removeBtn.Click += (_, _) =>
        {
            _allItems.Remove(item);
            RefreshDetectedOrmGroupsFromCurrentItems();
            RebuildFilteredList();
            UpdateFooterState();
            DirtyStateChanged?.Invoke();
        };
        Grid.SetColumn(removeBtn, 3);
        rowGrid.Children.Add(removeBtn);

        return rowGrid;
    }

    private void HandleSettingsMutated()
    {
        RefreshListRowVisuals();
        UpdateFooterState();
        DirtyStateChanged?.Invoke();
    }

    private void RefreshListRowVisuals()
    {
        RebuildFilteredList();
    }

    private void UpdateFooterState()
    {
        var hasItems = _allItems.Count > 0;
        var hasSelection = _itemListBox.SelectedItems != null && _itemListBox.SelectedItems.Count > 0;
        _resetBtn.IsEnabled = hasSelection;
        _revertBtn.IsEnabled = _mode == ImportStagingMode.EditExistingTab && IsDirty;

        if (_mode == ImportStagingMode.DragDropModal)
        {
            var activeCount = CountEffectiveImportItems();
            _primaryActionBtn.Content = activeCount > 0 ? $"Import & Bake ({activeCount})" : "Import & Bake";
            _primaryActionBtn.IsEnabled = activeCount > 0;
            _clearOrCancelBtn.IsEnabled = true;
            _statusText.Text = $"{activeCount} asset(s) queued for import.";
        }
        else
        {
            _clearOrCancelBtn.IsEnabled = hasItems || _ormGroups.Count > 0;
            _primaryActionBtn.IsEnabled = hasItems || GetEnabledOrmGroups().Count > 0;
            if (!hasItems)
            {
                _statusText.Text = "Queue empty.";
            }
            else
            {
                _statusText.Text = IsDirty
                    ? $"{_allItems.Count} asset(s) in queue (unsaved changes)."
                    : $"{_allItems.Count} asset(s) in queue.";
            }
        }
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
