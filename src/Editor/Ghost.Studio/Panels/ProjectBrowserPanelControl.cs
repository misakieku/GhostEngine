using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using System.Collections.ObjectModel;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Panels;

/// <summary>
/// Dockable Project browser displaying the workspace folder hierarchy, virtualized list/grid asset browser,
/// Explorer drag-and-drop import, drag-out asset payloads, and background import progress.
/// </summary>
public sealed partial class ProjectBrowserPanelControl : UserControl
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
    private readonly ArcButton _searchAllToggleButton;
    private readonly List<EditorAssetCatalog.Entry> _catalogSearchScratch = new();
    private readonly ArcTreeView _folderTree;
    private readonly ListBox _assetListBox;
    private readonly EmptyState _emptyState;
    private readonly Border _importProgressBorder;
    private readonly ArcProgress _importProgressBar;
    private readonly TextBlock _importProgressText;
    private readonly Border _audioPreviewBorder;
    private readonly ArcButton _audioPlayPauseButton;
    private readonly ArcButton _audioStopButton;
    private readonly ArcButton _audioLoopButton;
    private readonly TextBlock _audioPreviewTitleText;
    private readonly TextBlock _audioPreviewTimeText;
    private readonly TKCode.Arc.Slider _audioSeekSlider;
    private readonly TKCode.Arc.Slider _audioVolumeSlider;
    private string _selectedAudioPath = string.Empty;
    private bool _suppressAudioSeek;
    private bool _audioLoopEnabled;
    private readonly IDataTemplate _listItemTemplate;
    private readonly IDataTemplate _gridItemTemplate;

    private StudioWorkspaceContext? _workspace;
    private bool _isWorkspaceSubscribed;
    private string _rootDirectory = string.Empty;
    private string _searchQuery = string.Empty;
    private bool _useRegexSearch;
    private bool _searchAllFolders;
    private string _selectedPath = string.Empty;
    private AssetViewMode _viewMode = AssetViewMode.List;
    private bool _showMetaFiles;
    private bool _dirty = true;
    private bool _suppressTreeSelection;
    private bool _suppressListSelection;
    private int _lastObservedImportRevision;
    private int _lastObservedCatalogRevision;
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

        _searchAllToggleButton = new ArcButton
        {
            Content = "All",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 24,
            Padding = new Thickness(7, 0),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(_searchAllToggleButton, "Toggle search scope: Current Folder vs All Project Assets");
        _searchAllToggleButton.Click += (_, _) =>
        {
            _searchAllFolders = !_searchAllFolders;
            _searchAllToggleButton.Variant = _searchAllFolders ? ButtonVariant.Primary : ButtonVariant.Secondary;
            RebuildFilter();
        };

        var searchGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        searchGroup.Children.Add(_searchTextBox);
        searchGroup.Children.Add(_regexSearchButton);
        searchGroup.Children.Add(_searchAllToggleButton);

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
            ItemTemplate = new FuncDataTemplate<FolderNode>((_, _) =>
            {
                var tb = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                tb.DataContextChanged += static (s, _) =>
                {
                    var textBlock = (TextBlock)s!;
                    textBlock.Text = (textBlock.DataContext as FolderNode)?.Name ?? string.Empty;
                };
                return tb;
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

        _audioPlayPauseButton = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "Play",
            MinWidth = 50,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _audioPlayPauseButton.Click += OnAudioPreviewPlayPauseClicked;

        _audioStopButton = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "Stop",
            VerticalAlignment = VerticalAlignment.Center,
        };
        _audioStopButton.Click += OnAudioPreviewStopClicked;

        _audioLoopButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "Loop",
            VerticalAlignment = VerticalAlignment.Center,
        };
        _audioLoopButton.Click += OnAudioPreviewLoopClicked;

        _audioPreviewTitleText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
        };

        _audioSeekSlider = new TKCode.Arc.Slider
        {
            Minimum = 0.0,
            Maximum = 1.0,
            Value = 0.0,
            MinWidth = 90,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _audioSeekSlider.PropertyChanged += OnAudioSeekSliderPropertyChanged;

        _audioPreviewTimeText = new TextBlock
        {
            FontSize = 11,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            VerticalAlignment = VerticalAlignment.Center,
            Text = "0:00 / 0:00",
        };
        ArcTokens.Bind(_audioPreviewTimeText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        _audioVolumeSlider = new TKCode.Arc.Slider
        {
            Minimum = 0.0,
            Maximum = 1.0,
            Value = 0.85,
            Width = 70,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(_audioVolumeSlider, "Preview Volume");
        _audioVolumeSlider.PropertyChanged += OnAudioVolumeSliderPropertyChanged;

        var audioGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(8, 5),
        };
        Grid.SetColumn(_audioPlayPauseButton, 0);
        Grid.SetColumn(_audioStopButton, 1);
        Grid.SetColumn(_audioLoopButton, 2);
        Grid.SetColumn(_audioPreviewTitleText, 3);
        Grid.SetColumn(_audioSeekSlider, 4);
        Grid.SetColumn(_audioPreviewTimeText, 5);
        Grid.SetColumn(_audioVolumeSlider, 6);
        audioGrid.Children.Add(_audioPlayPauseButton);
        audioGrid.Children.Add(_audioStopButton);
        audioGrid.Children.Add(_audioLoopButton);
        audioGrid.Children.Add(_audioPreviewTitleText);
        audioGrid.Children.Add(_audioSeekSlider);
        audioGrid.Children.Add(_audioPreviewTimeText);
        audioGrid.Children.Add(_audioVolumeSlider);

        _audioPreviewBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            IsVisible = false,
            Child = audioGrid,
        };
        _audioPreviewBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioHeaderBarBrush");
        _audioPreviewBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderBrush");

        var rootGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
        };
        Grid.SetRow(toolbarBorder, 0);
        Grid.SetRow(splitGrid, 1);
        Grid.SetRow(_audioPreviewBorder, 2);
        Grid.SetRow(_importProgressBorder, 3);
        rootGrid.Children.Add(toolbarBorder);
        rootGrid.Children.Add(splitGrid);
        rootGrid.Children.Add(_audioPreviewBorder);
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

        if (workspace.AssetCatalog != null)
        {
            _lastObservedCatalogRevision = workspace.AssetCatalog.CatalogRevision;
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
        if (_workspace.Host != null)
        {
            _workspace.Host.ExternalDirectoryChanged += OnExternalDirectoryChanged;
        }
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
        if (_workspace.Host != null)
        {
            _workspace.Host.ExternalDirectoryChanged -= OnExternalDirectoryChanged;
        }
        _isWorkspaceSubscribed = false;
    }

    private void OnHostReady(Host.EditorEngineHost host)
    {
        host.ExternalDirectoryChanged -= OnExternalDirectoryChanged;
        host.ExternalDirectoryChanged += OnExternalDirectoryChanged;
        _lastObservedImportRevision = host.AssetImportService.ImportRevision;
        _lastObservedCatalogRevision = host.AssetCatalog.CatalogRevision;
        _dirty = true;
        RefreshIfNeeded();
        UpdateImportProgressStrip();
        UpdateAudioPreviewBar();
    }

    private void OnExternalDirectoryChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _dirty = true;
            RefreshIfNeeded();
        });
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
                _dirty = true;
            }
        }

        var catalog = _workspace?.AssetCatalog;
        if (catalog != null)
        {
            var catRev = catalog.CatalogRevision;
            if (catRev != _lastObservedCatalogRevision)
            {
                _lastObservedCatalogRevision = catRev;
                _dirty = true;
            }
        }

        RefreshIfNeeded();
        UpdateImportProgressStrip();
        UpdateAudioPreviewBar();
    }

    private static bool IsAudioFileExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".flac", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateAudioPreviewSelection(string path)
    {
        if (!string.IsNullOrEmpty(path) && IsAudioFileExtension(path))
        {
            _selectedAudioPath = path;
            _audioPreviewTitleText.Text = Path.GetFileName(path);
            _audioPreviewBorder.IsVisible = true;
            UpdateAudioPreviewBar();
        }
        else
        {
            _selectedAudioPath = string.Empty;
            var preview = _workspace?.AudioPreviewService;
            _audioPreviewBorder.IsVisible = preview != null && preview.HasActiveVoice && !string.IsNullOrEmpty(preview.CurrentSourcePath);
        }
    }

    private void UpdateAudioPreviewBar()
    {
        var preview = _workspace?.AudioPreviewService;
        if (preview == null || !_audioPreviewBorder.IsVisible)
        {
            return;
        }

        var isThisActive = !string.IsNullOrEmpty(_selectedAudioPath)
            && string.Equals(preview.CurrentSourcePath, _selectedAudioPath, StringComparison.OrdinalIgnoreCase)
            && preview.HasActiveVoice;

        _audioPlayPauseButton.Content = isThisActive && preview.IsPlaying ? "Pause" : "Play";
        _audioLoopButton.Variant = preview.Loop ? ButtonVariant.Secondary : ButtonVariant.Ghost;

        var duration = isThisActive ? preview.Duration : 0.0f;
        var current = isThisActive ? preview.CurrentTime : 0.0f;

        _suppressAudioSeek = true;
        _audioSeekSlider.Maximum = Math.Max(0.1, duration);
        _audioSeekSlider.Value = Math.Clamp(current, 0.0, _audioSeekSlider.Maximum);
        _suppressAudioSeek = false;

        _audioPreviewTimeText.Text = $"{FormatAudioTime(current)} / {FormatAudioTime(duration)}";
    }

    private static string FormatAudioTime(float seconds)
    {
        var clamped = Math.Max(0, (int)MathF.Floor(seconds));
        return $"{clamped / 60}:{clamped % 60:00}";
    }

    private void OnAudioPreviewPlayPauseClicked(object? sender, RoutedEventArgs e)
    {
        var preview = _workspace?.AudioPreviewService;
        if (preview == null || string.IsNullOrEmpty(_selectedAudioPath))
        {
            return;
        }

        preview.SetLooping(_audioLoopEnabled);
        preview.TogglePlayAsset(_selectedAudioPath);
        UpdateAudioPreviewBar();
    }

    private void OnAudioPreviewStopClicked(object? sender, RoutedEventArgs e)
    {
        _workspace?.AudioPreviewService?.Stop();
        UpdateAudioPreviewBar();
    }

    private void OnAudioPreviewLoopClicked(object? sender, RoutedEventArgs e)
    {
        _audioLoopEnabled = !_audioLoopEnabled;
        _workspace?.AudioPreviewService?.SetLooping(_audioLoopEnabled);
        UpdateAudioPreviewBar();
    }

    private void OnAudioSeekSliderPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_suppressAudioSeek || e.Property != RangeBase.ValueProperty)
        {
            return;
        }

        var preview = _workspace?.AudioPreviewService;
        if (preview != null && preview.HasActiveVoice && string.Equals(preview.CurrentSourcePath, _selectedAudioPath, StringComparison.OrdinalIgnoreCase))
        {
            preview.Seek((float)_audioSeekSlider.Value);
        }
    }

    private void OnAudioVolumeSliderPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty)
        {
            return;
        }

        _workspace?.AudioPreviewService?.SetVolume((float)_audioVolumeSlider.Value);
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
}
