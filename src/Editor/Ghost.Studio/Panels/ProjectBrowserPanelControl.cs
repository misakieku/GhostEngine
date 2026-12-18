using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Icons;
using Ghost.Editor.Core.Services;
using Ghost.Engine;
using Ghost.Studio.Controls;
using Ghost.Studio.Dialogs;
using Ghost.Studio.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Panels;

/// <summary>
/// Dockable Project browser displaying the workspace folder hierarchy, virtualized list/grid asset browser,
/// Explorer drag-and-drop import, drag-out asset payloads, and background import progress.
/// </summary>
public sealed class ProjectBrowserPanelControl : UserControl
{
    private enum AssetViewMode : byte
    {
        List = 0,
        Grid = 1,
    }

    private sealed class AssetEntryInfo
    {
        public string Name { get; }
        public string FullPath { get; }
        public bool IsDirectory { get; }
        public string Extension { get; }
        public long SizeBytes { get; }
        public Geometry IconGeometry { get; }
        public ArcDesignTokenKind IconToken { get; }
        public string TypeLabel { get; }

        public AssetEntryInfo(string name, string fullPath, bool isDirectory, string extension, long sizeBytes, Geometry iconGeometry, ArcDesignTokenKind iconToken, string typeLabel)
        {
            Name = name;
            FullPath = fullPath;
            IsDirectory = isDirectory;
            Extension = extension;
            SizeBytes = sizeBytes;
            IconGeometry = iconGeometry;
            IconToken = iconToken;
            TypeLabel = typeLabel;
        }
    }

    private sealed class FolderNode : IEquatable<FolderNode>
    {
        public string Name { get; }
        public string FullPath { get; }
        public ObservableCollection<FolderNode> Children { get; } = new();

        public FolderNode(string name, string fullPath)
        {
            Name = name;
            FullPath = fullPath;
        }

        public bool Equals(FolderNode? other) => other is not null && string.Equals(FullPath, other.FullPath, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object? obj) => obj is FolderNode other && Equals(other);

        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(FullPath);
    }

    private const double DRAG_START_THRESHOLD_DIP = 5.0;

    private readonly List<AssetEntryInfo> _currentItems = new();
    private readonly ObservableCollection<AssetEntryInfo> _displayedItems = new();
    private readonly ObservableCollection<FolderNode> _rootFolderNodes = new();
    private readonly HashSet<string> _expandedDirectories = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);

    private const string OPT_META = "meta";
    private const string OPT_GRID = "grid";

    private readonly ArcButton _upButton;
    private readonly ArcButton _refreshButton;
    private readonly ToggleGroup _optionsToggleGroup;
    private readonly StackPanel _breadcrumbPanel;
    private readonly SearchField _searchTextBox;
    private readonly ArcButton _regexSearchButton;
    private readonly ArcTreeView _folderTree;
    private readonly ListBox _assetListBox;
    private readonly EmptyState _emptyState;
    private readonly Border _importProgressBorder;
    private readonly ArcProgress _importProgressBar;
    private readonly TextBlock _importProgressText;
    private readonly IDataTemplate _listItemTemplate;
    private readonly IDataTemplate _gridItemTemplate;

    private StudioWorkspaceContext? _workspace;
    private bool _isWorkspaceSubscribed;
    private string _rootDirectory = string.Empty;
    private string _searchQuery = string.Empty;
    private bool _useRegexSearch;
    private string _selectedPath = string.Empty;
    private AssetViewMode _viewMode = AssetViewMode.List;
    private bool _showMetaFiles;
    private bool _dirty = true;
    private bool _suppressTreeSelection;
    private bool _suppressListSelection;
    private int _lastObservedImportRevision;
    private AssetImportService.ImportProgressSnapshot _lastProgress;

    private Point _dragStartPoint;
    private AssetEntryInfo? _pendingDragItem;
    private PointerPressedEventArgs? _pendingDragPointerArgs;
    private AssetEntryInfo? _contextTargetItem;
    private FolderNode? _contextTargetFolderNode;

    /// <summary>
    /// Gets the currently browsed directory path inside the workspace.
    /// </summary>
    public string? CurrentDirectory { get; private set; }

    /// <summary>
    /// Initializes a new <see cref="ProjectBrowserPanelControl"/> without an attached workspace.
    /// </summary>
    public ProjectBrowserPanelControl()
    {
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        _upButton = CreateToolbarIconButton(ArcIcons.ArrowUp, "Parent Folder");
        _upButton.Click += OnUpClicked;

        _refreshButton = CreateToolbarIconButton(ArcIcons.RefreshCw, "Refresh");
        _refreshButton.Click += OnRefreshClicked;

        _optionsToggleGroup = new ToggleGroup
        {
            Label = "Project browser options",
            Mode = ToggleGroupMode.Multiple,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _optionsToggleGroup.Items.Add(new ToggleGroupOption(OPT_META, "Show .meta files", ArcIcons.Eye) { Content = ".meta" });
        _optionsToggleGroup.Items.Add(new ToggleGroupOption(OPT_GRID, "Toggle List / Grid view", ArcIcons.LayoutGrid) { Content = "Grid" });
        _optionsToggleGroup.ValueChanged += OnOptionsToggleChanged;

        _breadcrumbPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var breadcrumbScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
            Content = _breadcrumbPanel,
        };

        _searchTextBox = new SearchField
        {
            IsLabelVisible = false,
            Placeholder = "Search assets (/regex/)...",
            Size = ControlSize.Small,
            MinWidth = 130,
            MaxWidth = 220,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _searchTextBox.TextChanged += OnSearchTextChanged;

        _regexSearchButton = StudioInspectorWidgets.CreateRegexToggleButton(false, enabled =>
        {
            _useRegexSearch = enabled;
            RebuildFilter();
        });

        var searchGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        searchGroup.Children.Add(_searchTextBox);
        searchGroup.Children.Add(_regexSearchButton);

        var toolbarGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*,Auto"),
            Margin = new Thickness(6, 4),
        };

        var leftButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        leftButtons.Children.Add(_upButton);
        leftButtons.Children.Add(_refreshButton);
        leftButtons.Children.Add(_optionsToggleGroup);

        Grid.SetColumn(leftButtons, 0);
        Grid.SetColumn(breadcrumbScroll, 4);
        breadcrumbScroll.Margin = new Thickness(8, 0);
        Grid.SetColumn(searchGroup, 5);

        toolbarGrid.Children.Add(leftButtons);
        toolbarGrid.Children.Add(breadcrumbScroll);
        toolbarGrid.Children.Add(searchGroup);

        var toolbarBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbarGrid,
        };
        ArcTokens.Bind(toolbarBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(toolbarBorder, Border.BorderBrushProperty, ArcDesignTokenKind.Border);

        _folderTree = new ArcTreeView
        {
            ItemsSource = _rootFolderNodes,
            ChildrenSelector = static item => ((FolderNode)item).Children,
            HeaderSelector = static item => ((FolderNode)item).Name,
            ItemTemplate = new FuncDataTemplate<FolderNode>((node, _) => new TextBlock
            {
                Text = node?.Name ?? string.Empty,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }, supportsRecycling: true),
            RowHeight = 24,
            ShowIndentGuides = true,
            ShowIcons = true,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        };
        ArcTokens.Bind(_folderTree, BackgroundProperty, ArcDesignTokenKind.Background);
        _folderTree.SelectionChanged += OnFolderTreeSelectionChanged;
        _folderTree.ItemExpanded += OnFolderTreeItemExpanded;
        _folderTree.ItemCollapsed += OnFolderTreeItemCollapsed;
        _folderTree.KeyDown += OnFolderTreeKeyDown;
        _folderTree.AddHandler(PointerPressedEvent, OnFolderTreePointerPressedTunnel, RoutingStrategies.Tunnel);

        var treeBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = _folderTree,
        };
        ArcTokens.Bind(treeBorder, Border.BorderBrushProperty, ArcDesignTokenKind.Border);

        var splitter = new GridSplitter
        {
            Width = 4,
            ResizeDirection = GridResizeDirection.Columns,
        };
        ArcTokens.Bind(splitter, BackgroundProperty, ArcDesignTokenKind.Border);

        _listItemTemplate = new FuncDataTemplate<AssetEntryInfo>(BuildAssetListRow, supportsRecycling: false);
        _gridItemTemplate = new FuncDataTemplate<AssetEntryInfo>(BuildAssetGridTile, supportsRecycling: false);

        _assetListBox = new ListBox
        {
            ItemsSource = _displayedItems,
            SelectionMode = SelectionMode.Multiple,
            Padding = new Thickness(4),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = _listItemTemplate,
        };
        ArcTokens.Bind(_assetListBox, BackgroundProperty, ArcDesignTokenKind.Surface);
        ConfigureAssetListStyles(_assetListBox);
        _assetListBox.SelectionChanged += OnAssetListSelectionChanged;
        _assetListBox.DoubleTapped += OnAssetListDoubleTapped;
        _assetListBox.KeyDown += OnAssetListKeyDown;
        _assetListBox.AddHandler(PointerPressedEvent, OnAssetListPointerPressedTunnel, RoutingStrategies.Tunnel);
        _assetListBox.AddHandler(PointerMovedEvent, OnAssetListPointerMoved, RoutingStrategies.Bubble | RoutingStrategies.Tunnel);
        _assetListBox.AddHandler(PointerReleasedEvent, OnAssetListPointerReleased, RoutingStrategies.Bubble | RoutingStrategies.Tunnel);

        _emptyState = new EmptyState
        {
            Size = ControlSize.Small,
            Icon = ArcIcons.FolderOpen,
            Title = "Empty folder",
            Description = "Drop files anywhere to import",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            IsVisible = false,
        };

        var rightPaneGrid = new Grid();
        rightPaneGrid.Children.Add(_assetListBox);
        rightPaneGrid.Children.Add(_emptyState);

        var splitGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("190,4,*"),
        };
        splitGrid.ColumnDefinitions[0].MinWidth = 110;
        splitGrid.ColumnDefinitions[2].MinWidth = 140;
        Grid.SetColumn(treeBorder, 0);
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(rightPaneGrid, 2);
        splitGrid.Children.Add(treeBorder);
        splitGrid.Children.Add(splitter);
        splitGrid.Children.Add(rightPaneGrid);

        _importProgressBar = new ArcProgress
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            MinWidth = 120,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _importProgressText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _importProgressText[!ForegroundProperty] = new DynamicResourceExtension("StudioTextSecondaryBrush");

        var progressGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(8, 4),
        };
        Grid.SetColumn(_importProgressBar, 0);
        Grid.SetColumn(_importProgressText, 1);
        progressGrid.Children.Add(_importProgressBar);
        progressGrid.Children.Add(_importProgressText);

        _importProgressBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            IsVisible = false,
            Child = progressGrid,
        };
        _importProgressBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioHeaderBarBrush");
        _importProgressBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderBrush");

        var rootGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
        };
        Grid.SetRow(toolbarBorder, 0);
        Grid.SetRow(splitGrid, 1);
        Grid.SetRow(_importProgressBorder, 2);
        rootGrid.Children.Add(toolbarBorder);
        rootGrid.Children.Add(splitGrid);
        rootGrid.Children.Add(_importProgressBorder);

        Content = rootGrid;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        SetRootDirectory(null);
    }

    /// <summary>
    /// Initializes a new <see cref="ProjectBrowserPanelControl"/> bound to <paramref name="workspace"/>.
    /// </summary>
    public ProjectBrowserPanelControl(StudioWorkspaceContext workspace)
        : this()
    {
        AttachWorkspace(workspace);
    }

    /// <summary>
    /// Attaches a <see cref="StudioWorkspaceContext"/> to drive asset operations, import monitoring, and project switching.
    /// </summary>
    public void AttachWorkspace(StudioWorkspaceContext workspace)
    {
        UnsubscribeWorkspace();
        _workspace = workspace;
        SubscribeWorkspace();

        if (workspace.AssetImportService != null)
        {
            _lastObservedImportRevision = workspace.AssetImportService.ImportRevision;
        }

        SetRootDirectory(workspace.ProjectService.AssetDirectories.FirstOrDefault());
        UpdateImportProgressStrip();
    }

    /// <summary>
    /// Navigates to the directory containing <paramref name="fullPath"/>, expands ancestors, and selects the asset.
    /// </summary>
    public void SelectAndRevealAsset(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        var canonical = Path.GetFullPath(fullPath);
        var dir = Path.GetDirectoryName(canonical);
        if (!string.IsNullOrEmpty(dir) && IsPathWithinRoot(dir) && Directory.Exists(dir))
        {
            CurrentDirectory = dir;
            ExpandDirectoryAncestors(dir);
            _dirty = true;
        }

        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            var matcher = SearchQueryMatcher.Create(_searchQuery, _useRegexSearch);
            if (!matcher.IsMatch(Path.GetFileName(canonical)))
            {
                _searchQuery = string.Empty;
                _searchTextBox.Text = string.Empty;
            }
        }

        _selectedPath = canonical;
        _selectedPaths.Clear();
        _selectedPaths.Add(canonical);
        RefreshIfNeeded();
        SyncSelectionInAssetList();

        Dispatcher.UIThread.Post(() =>
        {
            SyncSelectionInAssetList();
            _assetListBox.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Marks the directory tree and file listing as dirty so the next refresh reloads from disk.
    /// </summary>
    public void MarkDirty()
    {
        _dirty = true;
    }

    /// <summary>
    /// Resets the browser root directory and reloads the folder tree and asset list.
    /// </summary>
    public void SetRootDirectory(string? rootDirectory)
    {
        _rootDirectory = ResolveAssetRoot(rootDirectory);
        CurrentDirectory = _rootDirectory;
        _selectedPath = string.Empty;
        _selectedPaths.Clear();
        _expandedDirectories.Clear();
        _expandedDirectories.Add(_rootDirectory);
        _dirty = true;
        RefreshIfNeeded();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SubscribeWorkspace();
        RefreshIfNeeded();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnsubscribeWorkspace();
        base.OnDetachedFromVisualTree(e);
    }

    private void SubscribeWorkspace()
    {
        if (_workspace == null || _isWorkspaceSubscribed)
        {
            return;
        }

        _workspace.SyncTick += OnSyncTick;
        _workspace.ProjectSwitched += OnProjectSwitched;
        _workspace.HostReady += OnHostReady;
        _workspace.ProjectService.OnProjectLoaded += OnProjectLoaded;
        _isWorkspaceSubscribed = true;
    }

    private void UnsubscribeWorkspace()
    {
        if (_workspace == null || !_isWorkspaceSubscribed)
        {
            return;
        }

        _workspace.SyncTick -= OnSyncTick;
        _workspace.ProjectSwitched -= OnProjectSwitched;
        _workspace.HostReady -= OnHostReady;
        _workspace.ProjectService.OnProjectLoaded -= OnProjectLoaded;
        _isWorkspaceSubscribed = false;
    }

    private void OnHostReady(Host.EditorEngineHost host)
    {
        _lastObservedImportRevision = host.AssetImportService.ImportRevision;
        _dirty = true;
        RefreshIfNeeded();
        UpdateImportProgressStrip();
    }

    private void OnProjectSwitched()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            SetRootDirectory(_workspace?.ProjectService.AssetDirectories.FirstOrDefault());
        }
        else
        {
            Dispatcher.UIThread.Post(() => SetRootDirectory(_workspace?.ProjectService.AssetDirectories.FirstOrDefault()));
        }
    }

    private void OnProjectLoaded()
    {
        OnProjectSwitched();
    }

    private void OnSyncTick()
    {
        var importService = _workspace?.AssetImportService;
        if (importService != null)
        {
            var revision = importService.ImportRevision;
            if (revision != _lastObservedImportRevision)
            {
                _lastObservedImportRevision = revision;
                _workspace?.AssetCatalog?.MarkDirty();
                _dirty = true;
            }
        }

        RefreshIfNeeded();
        UpdateImportProgressStrip();
    }

    private void RefreshIfNeeded()
    {
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        RebuildFolderTree();
        RefreshCurrentDirectory();
        SyncTreeSelectionToCurrentDirectory();
        UpdateBreadcrumbs();
        UpdateUpButtonState();
    }

    private void RebuildFolderTree()
    {
        _rootFolderNodes.Clear();
        if (string.IsNullOrEmpty(_rootDirectory) || !Directory.Exists(_rootDirectory))
        {
            return;
        }

        var rootNode = BuildFolderNodeRecursive(_rootDirectory, "Assets");
        _rootFolderNodes.Add(rootNode);
        SyncFolderTreeExpansion(rootNode);
    }

    private void SyncFolderTreeExpansion(FolderNode node)
    {
        if (_expandedDirectories.Contains(node.FullPath) && !_folderTree.IsItemExpanded(node))
        {
            _folderTree.Expand(node);
        }

        for (var i = 0; i < node.Children.Count; i++)
        {
            SyncFolderTreeExpansion(node.Children[i]);
        }
    }

    private FolderNode BuildFolderNodeRecursive(string directoryPath, string label)
    {
        var node = new FolderNode(label, directoryPath);

        try
        {
            var subDirs = Directory.GetDirectories(directoryPath);
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < subDirs.Length; i++)
            {
                var sub = subDirs[i];
                node.Children.Add(BuildFolderNodeRecursive(sub, Path.GetFileName(sub)));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to enumerate directory '{directoryPath}': {ex.Message}");
        }

        return node;
    }

    private void RefreshCurrentDirectory()
    {
        _currentItems.Clear();

        if (string.IsNullOrEmpty(CurrentDirectory) || !Directory.Exists(CurrentDirectory))
        {
            RebuildFilter();
            return;
        }

        try
        {
            var dirs = Directory.GetDirectories(CurrentDirectory);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < dirs.Length; i++)
            {
                var dir = dirs[i];
                ResolveVisual(dir, string.Empty, isDirectory: true, out var iconGeom, out var iconToken, out var typeLabel);
                _currentItems.Add(new AssetEntryInfo(Path.GetFileName(dir), dir, isDirectory: true, string.Empty, 0, iconGeom, iconToken, typeLabel));
            }

            var files = Directory.GetFiles(CurrentDirectory);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < files.Length; i++)
            {
                var file = files[i];
                var ext = Path.GetExtension(file);
                if (!_showMetaFiles && string.Equals(ext, ".meta", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var length = new FileInfo(file).Length;
                ResolveVisual(file, ext, isDirectory: false, out var iconGeom, out var iconToken, out var typeLabel);
                _currentItems.Add(new AssetEntryInfo(Path.GetFileName(file), file, isDirectory: false, ext, length, iconGeom, iconToken, typeLabel));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to read directory '{CurrentDirectory}': {ex.Message}");
        }

        RebuildFilter();
    }

    private void RebuildFilter()
    {
        var matcher = SearchQueryMatcher.Create(_searchQuery, _useRegexSearch);

        _suppressListSelection = true;
        try
        {
            _displayedItems.Clear();
            for (var i = 0; i < _currentItems.Count; i++)
            {
                var item = _currentItems[i];
                if (matcher.IsMatch(item.Name))
                {
                    _displayedItems.Add(item);
                }
            }
        }
        finally
        {
            _suppressListSelection = false;
        }

        if (matcher.IsInvalidRegex)
        {
            _emptyState.IsVisible = true;
            _emptyState.Title = "Invalid regex pattern";
            _emptyState.Description = "Check your regular expression syntax";
        }
        else
        {
            _emptyState.IsVisible = _displayedItems.Count == 0;
            _emptyState.Title = string.IsNullOrWhiteSpace(_searchQuery) ? "Empty folder" : "No matching assets";
            _emptyState.Description = string.IsNullOrWhiteSpace(_searchQuery) ? "Drop files anywhere to import" : "Try a different search query";
        }

        SyncSelectionInAssetList();
    }

    private void SyncSelectionInAssetList()
    {
        _suppressListSelection = true;
        try
        {
            if (_selectedPaths.Count == 0 && !string.IsNullOrEmpty(_selectedPath))
            {
                _selectedPaths.Add(_selectedPath);
            }

            var firstSelectedIndex = -1;
            _assetListBox.Selection.BeginBatchUpdate();
            try
            {
                _assetListBox.Selection.Clear();
                if (_selectedPaths.Count > 0)
                {
                    for (var i = 0; i < _displayedItems.Count; i++)
                    {
                        if (_selectedPaths.Contains(_displayedItems[i].FullPath))
                        {
                            _assetListBox.Selection.Select(i);
                            if (firstSelectedIndex < 0 || string.Equals(_displayedItems[i].FullPath, _selectedPath, StringComparison.OrdinalIgnoreCase))
                            {
                                firstSelectedIndex = i;
                            }
                        }
                    }
                }
            }
            finally
            {
                _assetListBox.Selection.EndBatchUpdate();
            }

            if (firstSelectedIndex >= 0)
            {
                _assetListBox.ScrollIntoView(firstSelectedIndex);
            }
        }
        finally
        {
            _suppressListSelection = false;
        }
    }

    private void SyncTreeSelectionToCurrentDirectory()
    {
        if (string.IsNullOrEmpty(CurrentDirectory) || _rootFolderNodes.Count == 0)
        {
            return;
        }

        var match = FindFolderNode(_rootFolderNodes[0], CurrentDirectory);
        _suppressTreeSelection = true;
        try
        {
            _folderTree.SelectedItem = match;
        }
        finally
        {
            _suppressTreeSelection = false;
        }
    }

    private static FolderNode? FindFolderNode(FolderNode root, string fullPath)
    {
        if (string.Equals(root.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        for (var i = 0; i < root.Children.Count; i++)
        {
            var found = FindFolderNode(root.Children[i], fullPath);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private void ExpandDirectoryAncestors(string directoryPath)
    {
        var current = Path.GetFullPath(directoryPath);
        while (!string.IsNullOrEmpty(current) && IsPathWithinRoot(current))
        {
            _expandedDirectories.Add(current);
            if (string.Equals(current, _rootDirectory, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = Directory.GetParent(current)?.FullName;
        }
    }

    private bool IsPathWithinRoot(string path)
    {
        if (string.IsNullOrEmpty(_rootDirectory))
        {
            return false;
        }

        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = _rootDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private void NavigateToDirectory(string directoryPath)
    {
        if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        CurrentDirectory = Path.GetFullPath(directoryPath);
        ExpandDirectoryAncestors(CurrentDirectory);
        _dirty = true;
        RefreshIfNeeded();
    }

    private void UpdateUpButtonState()
    {
        var atRoot = string.IsNullOrEmpty(CurrentDirectory)
            || string.IsNullOrEmpty(_rootDirectory)
            || string.Equals(CurrentDirectory, _rootDirectory, StringComparison.OrdinalIgnoreCase);
        _upButton.IsEnabled = !atRoot;
    }

    private void UpdateBreadcrumbs()
    {
        _breadcrumbPanel.Children.Clear();
        if (string.IsNullOrEmpty(_rootDirectory) || string.IsNullOrEmpty(CurrentDirectory))
        {
            return;
        }

        var segments = new List<(string Label, string FullPath)>();
        var current = Path.GetFullPath(CurrentDirectory);
        while (!string.IsNullOrEmpty(current) && IsPathWithinRoot(current))
        {
            if (string.Equals(current, _rootDirectory, StringComparison.OrdinalIgnoreCase))
            {
                segments.Add(("Assets", current));
                break;
            }

            segments.Add((Path.GetFileName(current), current));
            current = Directory.GetParent(current)?.FullName;
        }

        segments.Reverse();

        for (var i = 0; i < segments.Count; i++)
        {
            if (i > 0)
            {
                var sep = new TextBlock
                {
                    Text = "/",
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(1, 0),
                };
                sep[!ForegroundProperty] = new DynamicResourceExtension("StudioTextDisabledBrush");
                _breadcrumbPanel.Children.Add(sep);
            }

            var (label, targetPath) = segments[i];
            var isLast = i == segments.Count - 1;
            var crumbButton = new ArcButton
            {
                Content = label,
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                FontWeight = isLast ? FontWeight.SemiBold : FontWeight.Normal,
                Padding = new Thickness(6, 0),
                MinHeight = 22,
                Height = 22,
            };
            ArcTokens.Bind(crumbButton, ForegroundProperty, isLast ? ArcDesignTokenKind.Foreground : ArcDesignTokenKind.TextSecondary);
            crumbButton.Click += (_, _) => NavigateToDirectory(targetPath);
            _breadcrumbPanel.Children.Add(crumbButton);
        }
    }

    private void UpdateImportProgressStrip()
    {
        var importService = _workspace?.AssetImportService;
        var progress = importService?.GetProgress() ?? default;
        if (progress == _lastProgress)
        {
            return;
        }

        _lastProgress = progress;
        _importProgressBorder.IsVisible = progress.IsImporting;
        if (!progress.IsImporting)
        {
            return;
        }

        _importProgressBar.Maximum = Math.Max(1, progress.TotalFiles);
        _importProgressBar.Value = Math.Clamp(progress.CompletedFiles, 0, Math.Max(1, progress.TotalFiles));
        _importProgressText.Text = string.IsNullOrEmpty(progress.CurrentItemName)
            ? $"Importing ({progress.CompletedFiles}/{progress.TotalFiles})..."
            : $"{progress.CurrentItemName} ({progress.CompletedFiles}/{progress.TotalFiles})";
    }

    private void ResolveVisual(string fullPath, string extension, bool isDirectory, out Geometry iconGeometry, out ArcDesignTokenKind iconToken, out string typeLabel)
    {
        if (isDirectory)
        {
            iconGeometry = ArcIcons.Folder;
            iconToken = ArcDesignTokenKind.Warning;
            typeLabel = "Folder";
            return;
        }

        var assetType = AssetType.Unknown;
        if (_workspace?.AssetCatalog != null && _workspace.AssetCatalog.TryGetBySourcePath(fullPath, out var catalogEntry))
        {
            assetType = catalogEntry.AssetType;
        }
        else if (_workspace?.ProjectService != null && !string.IsNullOrEmpty(extension))
        {
            assetType = _workspace.ProjectService.BakerRegistry.DetectAssetType(extension);
        }

        switch (extension.ToLowerInvariant())
        {
            case ".gmat":
                iconGeometry = ArcIcons.SlidersHorizontal;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Material";
                return;
            case ".gscene":
                iconGeometry = ArcIcons.Layers;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Scene";
                return;
            case ".gshdr":
            case ".gcomp":
            case ".ggraph":
            case ".hlsl":
                iconGeometry = ArcIcons.FileCode2;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Shader";
                return;
            case ".obj":
            case ".fbx":
            case ".gltf":
            case ".glb":
                iconGeometry = ArcIcons.Box;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Mesh";
                return;
            case ".png":
            case ".jpg":
            case ".jpeg":
            case ".tga":
            case ".dds":
            case ".hdr":
            case ".exr":
                iconGeometry = ArcIcons.FileImage;
                iconToken = ArcDesignTokenKind.Success;
                typeLabel = "Texture";
                return;
            case ".wav":
            case ".ogg":
            case ".mp3":
            case ".bank":
                iconGeometry = ArcIcons.Volume2;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Audio";
                return;
            case ".json":
            case ".xml":
                iconGeometry = ArcIcons.FileText;
                iconToken = ArcDesignTokenKind.TextSecondary;
                typeLabel = "Config";
                return;
            case ".meta":
                iconGeometry = ArcIcons.FileText;
                iconToken = ArcDesignTokenKind.TextMuted;
                typeLabel = "Meta";
                return;
        }

        switch (assetType)
        {
            case AssetType.Material:
                iconGeometry = ArcIcons.SlidersHorizontal;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Material";
                return;
            case AssetType.Scene:
                iconGeometry = ArcIcons.Layers;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Scene";
                return;
            case AssetType.Shader:
            case AssetType.ComputeShader:
            case AssetType.WorkGraph:
                iconGeometry = ArcIcons.FileCode2;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Shader";
                return;
            case AssetType.Mesh:
                iconGeometry = ArcIcons.Box;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Mesh";
                return;
            case AssetType.Texture:
                iconGeometry = ArcIcons.FileImage;
                iconToken = ArcDesignTokenKind.Success;
                typeLabel = "Texture";
                return;
            case AssetType.Audio:
                iconGeometry = ArcIcons.Volume2;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Audio";
                return;
            case AssetType.EntityPrefab:
                iconGeometry = ArcIcons.Package;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Prefab";
                return;
            default:
                iconGeometry = ArcIcons.File;
                iconToken = ArcDesignTokenKind.TextSecondary;
                typeLabel = "Asset";
                return;
        }
    }

    private Control BuildAssetListRow(AssetEntryInfo item, INameScope scope)
    {
        var iconGlyph = new ArcGlyph
        {
            Data = item.IconGeometry,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(iconGlyph, ArcGlyph.ForegroundProperty, item.IconToken);

        var nameBlock = new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(nameBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var metaBlock = new TextBlock
        {
            Text = item.IsDirectory ? "Folder" : $"{item.TypeLabel} · {FormatSize(item.SizeBytes)}",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        ArcTokens.Bind(metaBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Height = 24,
            Margin = new Thickness(4, 0),
        };
        Grid.SetColumn(iconGlyph, 0);
        Grid.SetColumn(nameBlock, 1);
        Grid.SetColumn(metaBlock, 2);
        grid.Children.Add(iconGlyph);
        grid.Children.Add(nameBlock);
        grid.Children.Add(metaBlock);
        return grid;
    }

    private Control BuildAssetGridTile(AssetEntryInfo item, INameScope scope)
    {
        var iconGlyph = new ArcGlyph
        {
            Data = item.IconGeometry,
            Size = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(iconGlyph, ArcGlyph.ForegroundProperty, item.IconToken);

        var iconFrame = new Border
        {
            Width = 44,
            Height = 44,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
            Child = iconGlyph,
        };
        ArcTokens.Bind(iconFrame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(iconFrame, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        ArcTokens.Bind(iconFrame, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);

        var nameBlock = new TextBlock
        {
            Text = item.Name,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(nameBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Width = 82,
            Height = 84,
            Margin = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stack.Children.Add(iconFrame);
        stack.Children.Add(nameBlock);
        return stack;
    }

    private static void ConfigureAssetListStyles(ListBox listBox)
    {
        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(0, 1)));
        itemStyle.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 1)));
        itemStyle.Setters.Add(new Setter(TemplatedControl.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusStep15)));

        var hoverContentStyle = new Style(x => x.OfType<ListBoxItem>().Class(":pointerover").Template().OfType<ContentPresenter>());
        hoverContentStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension(ArcDesignTokenKind.SurfaceMuted)));
        hoverContentStyle.Setters.Add(new Setter(ContentPresenter.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusStep15)));

        var selectedContentStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>());
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("StudioSelectionBrush")));
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, new DynamicResourceExtension("StudioSelectionBorderBrush")));
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.BorderThicknessProperty, new Thickness(1)));
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusStep15)));

        var selectedHoverContentStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected").Class(":pointerover").Template().OfType<ContentPresenter>());
        selectedHoverContentStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("StudioSelectionBrush")));

        var gridItemStyle = new Style(x => x.OfType<ListBox>().Class("grid").Descendant().OfType<ListBoxItem>());
        gridItemStyle.Setters.Add(new Setter(Layoutable.WidthProperty, 92.0));
        gridItemStyle.Setters.Add(new Setter(Layoutable.HeightProperty, 94.0));
        gridItemStyle.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(3)));
        gridItemStyle.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4)));
        gridItemStyle.Setters.Add(new Setter(TemplatedControl.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusControl)));

        listBox.Styles.Add(itemStyle);
        listBox.Styles.Add(hoverContentStyle);
        listBox.Styles.Add(selectedContentStyle);
        listBox.Styles.Add(selectedHoverContentStyle);
        listBox.Styles.Add(gridItemStyle);
    }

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
        var createMenu = new MenuEntry { Header = "Create" };
        createMenu.Items.Add(createSceneItem);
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
        string primary = string.Empty;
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
                        if (_workspace.ProjectService.BakerRegistry.DetectAssetType(entry.Extension) == AssetType.Texture)
                        {
                            texturePaths.Add(entry.FullPath);
                        }
                    }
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

        var createSubMenu = new MenuEntry { Header = "Create" };
        createSubMenu.Items.Add(createSceneMenuItem);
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

    private static ArcButton CreateToolbarIconButton(Geometry glyph, string tooltip)
    {
        var button = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Width = 26,
            Height = 24,
            Padding = new Thickness(0),
            Content = new ArcGlyph
            {
                Data = glyph,
                Size = 13,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    private static string ResolveAssetRoot(string? customRoot)
    {
        if (!string.IsNullOrWhiteSpace(customRoot) && Directory.Exists(customRoot))
        {
            return Path.GetFullPath(customRoot);
        }

        var builtIn = Path.Combine(AppContext.BaseDirectory, "BuiltInAssets");
        var sourceAssets = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Editor", "Ghost.Studio", "Assets"));
        if (Directory.Exists(sourceAssets))
        {
            return sourceAssets;
        }

        return Directory.Exists(builtIn) ? builtIn : AppContext.BaseDirectory;
    }

    private static string FormatSize(long sizeBytes)
    {
        if (sizeBytes < 1024)
        {
            return $"{sizeBytes} B";
        }

        if (sizeBytes < 1024 * 1024)
        {
            return $"{sizeBytes / 1024.0:0.#} KB";
        }

        return $"{sizeBytes / (1024.0 * 1024.0):0.#} MB";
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
