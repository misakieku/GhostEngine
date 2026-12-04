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
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Icons;
using Ghost.Editor.Core.Menus;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Sync;
using Ghost.Engine;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Numerics;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;
using ContextMenu = Avalonia.Controls.ContextMenu;
using MenuEntry = TKCode.Arc.MenuEntry;

namespace Ghost.Studio.Panels;

/// <summary>
/// Virtualized scene hierarchy tree panel supporting search filtering, expand/collapse,
/// drag-drop reparenting and prefab/scene instantiation, F2 inline rename, and dynamic context menus.
/// </summary>
public sealed class HierarchyPanelControl : UserControl
{
    private const double ROW_HEIGHT = 24.0;
    private const double INDENT_WIDTH = 16.0;
    private const double DRAG_THRESHOLD_DIP = 5.0;

    private sealed class HierarchyRowItem
    {
        public HierarchyNode Node { get; }
        public int Depth { get; }
        public bool HasChildren { get; }
        public bool IsExpanded { get; }
        public string DisplayLabel { get; }
        public Geometry IconGeometry { get; }
        public Color IconColor { get; }
        public Color? LabelColor { get; }
        public bool IsScene { get; }
        public bool IsPrefab { get; }

        public HierarchyRowItem(HierarchyNode node, int depth, bool hasChildren, bool isExpanded, string displayLabel, Geometry iconGeometry, Color iconColor, Color? labelColor, bool isScene, bool isPrefab)
        {
            Node = node;
            Depth = depth;
            HasChildren = hasChildren;
            IsExpanded = isExpanded;
            DisplayLabel = displayLabel;
            IconGeometry = iconGeometry;
            IconColor = iconColor;
            LabelColor = labelColor;
            IsScene = isScene;
            IsPrefab = isPrefab;
        }
    }

    private sealed class HierarchyRowView : Border
    {
        private readonly HierarchyPanelControl _owner;
        private readonly StackPanel _guidesPanel;
        private readonly Border _chevronButton;
        private readonly ArcGlyph _chevronGlyph;
        private readonly RotateTransform _chevronRotate;
        private readonly ArcGlyph _iconGlyph;
        private readonly TextBlock _labelText;
        private readonly TextBox _renameBox;
        private HierarchyRowItem? _currentItem;
        private bool _isPointerOverRow;
        private bool _isDropTarget;

        public HierarchyRowView(HierarchyPanelControl owner)
        {
            _owner = owner;
            Height = ROW_HEIGHT;
            Padding = new Thickness(4.0, 0.0, 6.0, 0.0);
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(1.0);
            BorderBrush = Brushes.Transparent;
            ArcTokens.Bind(this, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusStep15);
            DragDrop.SetAllowDrop(this, true);

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"),
                VerticalAlignment = VerticalAlignment.Center
            };

            _guidesPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(_guidesPanel, 0);

            _chevronRotate = new RotateTransform(0.0);
            _chevronGlyph = new ArcGlyph
            {
                Data = ArcIcons.ChevronRight,
                Size = 11.0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _chevronRotate,
                RenderTransformOrigin = RelativePoint.Center
            };
            ArcTokens.Bind(_chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            _chevronButton = new Border
            {
                Width = 16.0,
                Height = 20.0,
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _chevronGlyph
            };
            Grid.SetColumn(_chevronButton, 1);

            _iconGlyph = new ArcGlyph
            {
                Size = 14.0,
                Margin = new Thickness(2.0, 0.0, 6.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_iconGlyph, 2);

            _labelText = new TextBlock
            {
                FontSize = 12.0,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_labelText, 3);

            _renameBox = new TextBox
            {
                IsVisible = false,
                FontSize = 12.0,
                MinHeight = 20.0,
                Height = 20.0,
                Padding = new Thickness(5.0, 1.0),
                BorderThickness = new Thickness(1.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ArcTokens.Bind(_renameBox, BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
            ArcTokens.Bind(_renameBox, BorderBrushProperty, ArcDesignTokenKind.FocusRing);
            ArcTokens.Bind(_renameBox, ForegroundProperty, ArcDesignTokenKind.Foreground);
            ArcTokens.Bind(_renameBox, CornerRadiusProperty, ArcDesignTokenKind.RadiusStep15);
            Grid.SetColumn(_renameBox, 3);

            grid.Children.Add(_guidesPanel);
            grid.Children.Add(_chevronButton);
            grid.Children.Add(_iconGlyph);
            grid.Children.Add(_labelText);
            grid.Children.Add(_renameBox);
            Child = grid;

            _chevronButton.PointerPressed += OnChevronPointerPressed;
            PointerEntered += OnRowPointerEntered;
            PointerExited += OnRowPointerExited;
            PointerPressed += OnRowPointerPressed;
            PointerMoved += OnRowPointerMoved;
            PointerReleased += OnRowPointerReleased;
            DoubleTapped += OnRowDoubleTapped;

            _renameBox.AddHandler(KeyDownEvent, OnRenameBoxKeyDown, RoutingStrategies.Tunnel);
            _renameBox.LostFocus += OnRenameBoxLostFocus;

            AddHandler(DragDrop.DragOverEvent, OnRowDragOver);
            AddHandler(DragDrop.DragLeaveEvent, OnRowDragLeave);
            AddHandler(DragDrop.DropEvent, OnRowDrop);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _owner.RegisterRealizedRow(this);
            RefreshVisualState();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _owner.UnregisterRealizedRow(this);
            _isPointerOverRow = false;
            SetDropHighlight(false);
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            _currentItem = DataContext as HierarchyRowItem;
            _isDropTarget = false;
            ApplyItemData();
        }

        public void RefreshVisualState()
        {
            if (_currentItem == null)
            {
                return;
            }

            var node = _currentItem.Node;
            var isSelected = IsNodeSelected(node);
            var isRenaming = node is EntityNode && _owner._renamingEntityId == node.Id;

            if (_isDropTarget)
            {
                ArcTokens.Bind(this, BorderBrushProperty, ArcDesignTokenKind.Accent);
                this[!BackgroundProperty] = new DynamicResourceExtension("StudioSelectionBrush");
            }
            else if (isSelected)
            {
                this[!BorderBrushProperty] = new DynamicResourceExtension("StudioSelectionBorderBrush");
                this[!BackgroundProperty] = new DynamicResourceExtension("StudioSelectionBrush");
            }
            else if (_isPointerOverRow)
            {
                BorderBrush = Brushes.Transparent;
                ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
            }
            else
            {
                BorderBrush = Brushes.Transparent;
                Background = Brushes.Transparent;
            }

            if (isRenaming)
            {
                _labelText.IsVisible = false;
                if (!_renameBox.IsVisible)
                {
                    _renameBox.Text = _owner._renameBuffer;
                    _renameBox.IsVisible = true;
                }

                if (_owner._focusRenameInput)
                {
                    _owner._focusRenameInput = false;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_renameBox.IsVisible)
                        {
                            _renameBox.Focus();
                            _renameBox.SelectAll();
                        }
                    }, DispatcherPriority.Input);
                }
            }
            else
            {
                _renameBox.IsVisible = false;
                _labelText.IsVisible = true;
            }
        }

        private void ApplyItemData()
        {
            if (_currentItem == null)
            {
                _labelText.Text = string.Empty;
                _iconGlyph.ClearValue(ArcGlyph.DataProperty);
                _guidesPanel.Children.Clear();
                _chevronButton.Opacity = 0.0;
                _chevronButton.IsHitTestVisible = false;
                _renameBox.IsVisible = false;
                return;
            }

            SyncIndentGuides(_currentItem.Depth);
            _chevronButton.Opacity = _currentItem.HasChildren ? 1.0 : 0.0;
            _chevronButton.IsHitTestVisible = _currentItem.HasChildren;
            _chevronRotate.Angle = _currentItem.IsExpanded ? 90.0 : 0.0;

            _iconGlyph.Data = _currentItem.IconGeometry;
            _iconGlyph.Foreground = _owner.GetCachedBrush(_currentItem.IconColor);

            _labelText.Text = _currentItem.DisplayLabel;
            _labelText.FontWeight = _currentItem.IsScene ? FontWeight.SemiBold : FontWeight.Normal;
            if (_currentItem.LabelColor.HasValue)
            {
                _labelText.Foreground = _owner.GetCachedBrush(_currentItem.LabelColor.Value);
            }
            else
            {
                ArcTokens.Bind(_labelText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
            }

            RefreshVisualState();
        }

        private void SyncIndentGuides(int depth)
        {
            while (_guidesPanel.Children.Count > depth)
            {
                _guidesPanel.Children.RemoveAt(_guidesPanel.Children.Count - 1);
            }

            while (_guidesPanel.Children.Count < depth)
            {
                var line = new Border
                {
                    Width = 1.0,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(7.0, 3.0, 0.0, 3.0),
                };
                ArcTokens.Bind(line, Border.BackgroundProperty, ArcDesignTokenKind.Border);

                var slot = new Border
                {
                    Width = INDENT_WIDTH,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Child = line
                };
                _guidesPanel.Children.Add(slot);
            }
        }

        private void SetDropHighlight(bool active)
        {
            if (_isDropTarget == active)
            {
                return;
            }

            _isDropTarget = active;
            RefreshVisualState();
        }

        private void OnChevronPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_currentItem == null || !_currentItem.HasChildren)
            {
                return;
            }

            if (e.GetCurrentPoint(_chevronButton).Properties.IsLeftButtonPressed)
            {
                _owner.ToggleExpand(_currentItem.Node.Id, _currentItem.IsExpanded);
                e.Handled = true;
            }
        }

        private void OnRowPointerEntered(object? sender, PointerEventArgs e)
        {
            _isPointerOverRow = true;
            RefreshVisualState();
        }

        private void OnRowPointerExited(object? sender, PointerEventArgs e)
        {
            _isPointerOverRow = false;
            RefreshVisualState();
        }

        private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_currentItem == null)
            {
                return;
            }

            if (_owner._renamingEntityId == _currentItem.Node.Id)
            {
                e.Handled = true;
                return;
            }

            var props = e.GetCurrentPoint(this).Properties;
            var node = _currentItem.Node;

            if (props.IsRightButtonPressed)
            {
                if (!IsNodeSelected(node))
                {
                    EditorSelection.Instance.Select(node);
                }

                _owner.OpenRowContextMenu(node, this, e.GetPosition(this));
                e.Handled = true;
                return;
            }

            if (!props.IsLeftButtonPressed)
            {
                return;
            }

            if ((e.KeyModifiers & KeyModifiers.Control) != 0 && node is EntityNode)
            {
                EditorSelection.Instance.ToggleSelection(node);
            }
            else
            {
                EditorSelection.Instance.Select(node);
            }

            _owner._treeListBox.Focus();

            if (node is EntityNode entityNode)
            {
                _owner.BeginDragCandidate(entityNode, e);
            }

            e.Handled = true;
        }

        private void OnRowPointerMoved(object? sender, PointerEventArgs e)
        {
            _owner.UpdateDragCandidate(e);
        }

        private void OnRowPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            _owner.ClearDragCandidate();
        }

        private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_currentItem == null)
            {
                return;
            }

            if (_currentItem.Node is EntityNode)
            {
                if (_owner._workspace != null)
                {
                    _owner._workspace.ViewportInputState.FocusRequested = true;
                }

                e.Handled = true;
            }
            else if (_currentItem.HasChildren)
            {
                _owner.ToggleExpand(_currentItem.Node.Id, _currentItem.IsExpanded);
                e.Handled = true;
            }
        }

        private void OnRenameBoxKeyDown(object? sender, KeyEventArgs e)
        {
            if (_currentItem?.Node is not EntityNode entity)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                _owner.CommitRename(entity, _renameBox.Text ?? string.Empty, restoreFocus: true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _owner.CancelRename(restoreFocus: true);
                e.Handled = true;
            }
        }

        private void OnRenameBoxLostFocus(object? sender, RoutedEventArgs e)
        {
            if (_currentItem?.Node is EntityNode entity && _owner._renamingEntityId == entity.Id)
            {
                _owner.CommitRename(entity, _renameBox.Text ?? string.Empty, restoreFocus: false);
            }
        }

        private void OnRowDragOver(object? sender, DragEventArgs e)
        {
            if (_currentItem == null)
            {
                e.DragEffects = DragDropEffects.None;
                SetDropHighlight(false);
                e.Handled = true;
                return;
            }

            var effect = _owner.EvaluateDropEffect(e.DataTransfer, _currentItem.Node);
            e.DragEffects = effect;
            SetDropHighlight(effect != DragDropEffects.None);
            e.Handled = true;
        }

        private void OnRowDragLeave(object? sender, DragEventArgs e)
        {
            SetDropHighlight(false);
        }

        private void OnRowDrop(object? sender, DragEventArgs e)
        {
            SetDropHighlight(false);
            if (_currentItem == null)
            {
                return;
            }

            if (_owner.HandleDrop(e.DataTransfer, _currentItem.Node))
            {
                e.Handled = true;
            }
        }
    }

    private readonly ObservableCollection<HierarchyRowItem> _visibleRows = new();
    private readonly List<HierarchyRowView> _realizedRows = new();
    private readonly HashSet<int> _expandedIds = new();
    private readonly HashSet<int> _seenSceneIds = new();
    private readonly Dictionary<int, List<HierarchyNode>> _childrenMap = new();
    private readonly List<List<HierarchyNode>> _listPool = new();
    private readonly Dictionary<Color, SolidColorBrush> _brushCache = new();

    private readonly ArcButton _createButton;
    private readonly SearchField _searchBox;
    private readonly ListBox _treeListBox;
    private readonly EmptyState _emptyState;
    private readonly FontFamily _iconFontFamily;

    private StudioWorkspaceContext? _workspace;
    private HierarchyThemeColors _themeColors;
    private string _searchQuery = string.Empty;
    private long _builtRevision = -1;
    private string _builtSearchQuery = string.Empty;
    private bool _rowsDirty = true;
    private int _sceneCount = 1;
    private bool _isAttached;

    private int _renamingEntityId = -1;
    private string _renameBuffer = string.Empty;
    private bool _focusRenameInput;
    private bool _isCommittingOrCancelingRename;

    private EntityNode? _dragCandidateNode;
    private PointerPressedEventArgs? _dragPressedArgs;
    private Point _dragPressPoint;

    /// <summary>
    /// Initializes a new instance of <see cref="HierarchyPanelControl"/>.
    /// </summary>
    public HierarchyPanelControl()
    {
        _iconFontFamily = ResolveIconFontFamily();
        _themeColors = ResolveThemeColors();
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        var rootGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };

        var toolbarBorder = new Border
        {
            Padding = new Thickness(6.0, 4.0),
            BorderThickness = new Thickness(0.0, 0.0, 0.0, 1.0)
        };
        ArcTokens.Bind(toolbarBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(toolbarBorder, Border.BorderBrushProperty, ArcDesignTokenKind.Border);
        Grid.SetRow(toolbarBorder, 0);

        var toolbarGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 6.0
        };

        _createButton = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Width = 26.0,
            Height = 24.0,
            Padding = new Thickness(0.0),
            Content = new ArcGlyph
            {
                Data = ArcIcons.Plus,
                Size = 13.0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ToolTip.SetTip(_createButton, "Create Entity");
        _createButton.Click += OnCreateButtonClicked;
        Grid.SetColumn(_createButton, 0);

        _searchBox = new SearchField
        {
            IsLabelVisible = false,
            Placeholder = "Search hierarchy...",
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center
        };
        _searchBox.TextChanged += OnSearchTextChanged;
        Grid.SetColumn(_searchBox, 1);

        toolbarGrid.Children.Add(_createButton);
        toolbarGrid.Children.Add(_searchBox);
        toolbarBorder.Child = toolbarGrid;

        var treeContainer = new Grid();
        Grid.SetRow(treeContainer, 1);
        DragDrop.SetAllowDrop(treeContainer, true);
        treeContainer.AddHandler(DragDrop.DragOverEvent, OnBackgroundDragOver);
        treeContainer.AddHandler(DragDrop.DropEvent, OnBackgroundDrop);
        treeContainer.PointerPressed += OnBackgroundPointerPressed;

        _treeListBox = new ListBox
        {
            ItemsSource = _visibleRows,
            SelectionMode = SelectionMode.Single,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0.0),
            Padding = new Thickness(2.0),
            Focusable = true,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<HierarchyRowItem>((_, _) => new HierarchyRowView(this), supportsRecycling: true)
        };

        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(0.0)));
        itemStyle.Setters.Add(new Setter(MarginProperty, new Thickness(0.0)));
        itemStyle.Setters.Add(new Setter(MinHeightProperty, ROW_HEIGHT));
        itemStyle.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        itemStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0.0)));
        itemStyle.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(FocusableProperty, false));
        _treeListBox.Styles.Add(itemStyle);

        var itemStateStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>());
        itemStateStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent));
        _treeListBox.Styles.Add(itemStateStyle);

        var itemHoverStyle = new Style(x => x.OfType<ListBoxItem>().Class(":pointerover").Template().OfType<ContentPresenter>());
        itemHoverStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent));
        _treeListBox.Styles.Add(itemHoverStyle);

        DragDrop.SetAllowDrop(_treeListBox, true);
        _treeListBox.AddHandler(DragDrop.DragOverEvent, OnBackgroundDragOver);
        _treeListBox.AddHandler(DragDrop.DropEvent, OnBackgroundDrop);
        _treeListBox.PointerPressed += OnBackgroundPointerPressed;

        _emptyState = new EmptyState
        {
            Size = ControlSize.Small,
            Icon = ArcIcons.Layers,
            Title = "No entities in scene",
            Description = "Click + above to create an entity",
            IsHitTestVisible = false,
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        treeContainer.Children.Add(_treeListBox);
        treeContainer.Children.Add(_emptyState);

        rootGrid.Children.Add(toolbarBorder);
        rootGrid.Children.Add(treeContainer);
        Content = rootGrid;

        AddHandler(KeyDownEvent, OnPanelKeyDown, RoutingStrategies.Bubble);
    }

    /// <summary>
    /// Initializes a new instance of <see cref="HierarchyPanelControl"/> and attaches the specified <paramref name="workspace"/>.
    /// </summary>
    public HierarchyPanelControl(StudioWorkspaceContext workspace) : this()
    {
        AttachWorkspace(workspace);
    }

    /// <summary>
    /// Attaches a <see cref="StudioWorkspaceContext"/> to drive engine sync ticks, scene operations, and asset resolution.
    /// </summary>
    public void AttachWorkspace(StudioWorkspaceContext workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        if (_workspace != null && _isAttached)
        {
            _workspace.SyncTick -= OnSyncTick;
        }

        _workspace = workspace;
        if (_isAttached)
        {
            _workspace.SyncTick += OnSyncTick;
        }

        _rowsDirty = true;
        SyncRowsIfNeeded();
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;

        EditorSelection.Instance.SelectionChanged += OnSelectionChanged;
        EditorSelection.Instance.RenameRequested += OnRenameRequested;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        if (_workspace != null)
        {
            _workspace.SyncTick += OnSyncTick;
        }

        _themeColors = ResolveThemeColors();
        _rowsDirty = true;
        SyncRowsIfNeeded();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        EditorSelection.Instance.SelectionChanged -= OnSelectionChanged;
        EditorSelection.Instance.RenameRequested -= OnRenameRequested;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        if (_workspace != null)
        {
            _workspace.SyncTick -= OnSyncTick;
        }

        ClearDragCandidate();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _themeColors = ResolveThemeColors();
        _rowsDirty = true;
        SyncRowsIfNeeded();
    }

    private void OnSyncTick()
    {
        SyncRowsIfNeeded();
    }

    private void OnSelectionChanged()
    {
        RefreshRealizedRowStates();
    }

    private void OnRenameRequested(EntityNode entity)
    {
        StartRename(entity);
    }

    private void OnCreateButtonClicked(object? sender, RoutedEventArgs e)
    {
        var context = new MenuContext(EditorSelection.Instance.ActiveEntity);
        var nodes = EditorMenuRegistry.Default.BuildMenu("Hierarchy", context);
        var menu = StudioMenuBuilder.BuildArcContextMenu(nodes);
        menu.OpenAt(_createButton, new Point(0.0, _createButton.Bounds.Height + 4.0));
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        var next = _searchBox.Text ?? string.Empty;
        if (!string.Equals(_searchQuery, next, StringComparison.Ordinal))
        {
            _searchQuery = next;
            _rowsDirty = true;
            SyncRowsIfNeeded();
        }
    }

    private void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && _renamingEntityId < 0 && EditorSelection.Instance.ActiveEntity != null)
        {
            StartRename(EditorSelection.Instance.ActiveEntity);
            e.Handled = true;
        }
    }

    private void OnBackgroundPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            var nodes = EditorMenuRegistry.Default.BuildMenu("Hierarchy", new MenuContext(null));
            var menu = StudioMenuBuilder.BuildArcContextMenu(nodes);
            menu.OpenAt(_treeListBox, e.GetPosition(_treeListBox));
            e.Handled = true;
        }
        else if (props.IsLeftButtonPressed)
        {
            _treeListBox.Focus();
        }
    }

    private void OnBackgroundDragOver(object? sender, DragEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        e.DragEffects = EvaluateDropEffect(e.DataTransfer, null);
        e.Handled = true;
    }

    private void OnBackgroundDrop(object? sender, DragEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (HandleDrop(e.DataTransfer, null))
        {
            e.Handled = true;
        }
    }

    private void SyncRowsIfNeeded()
    {
        var bridge = EditorSyncBridge.Instance;
        if (_renamingEntityId >= 0 && bridge.FindEntityNode(_renamingEntityId) == null)
        {
            _renamingEntityId = -1;
        }

        var revision = bridge.Revision;
        if (!_rowsDirty && _builtRevision == revision && string.Equals(_builtSearchQuery, _searchQuery, StringComparison.Ordinal))
        {
            return;
        }

        RebuildVisibleRows(bridge);
        _builtRevision = revision;
        _builtSearchQuery = _searchQuery;
        _rowsDirty = false;
    }

    private void RebuildVisibleRows(EditorSyncBridge bridge)
    {
        _visibleRows.Clear();
        RecycleChildrenBuckets();

        var scenes = bridge.GetSceneNodes();
        var entities = bridge.Entities;
        _sceneCount = scenes.Count;

        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            for (var i = 0; i < scenes.Count; i++)
            {
                if (scenes[i].Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
                {
                    _visibleRows.Add(CreateRowItem(scenes[i], 0, false, false, bridge.ActiveSceneId));
                }
            }

            for (var i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                if (entity.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
                {
                    _visibleRows.Add(CreateRowItem(entity, 0, false, false, bridge.ActiveSceneId));
                }
            }

            UpdateEmptyStateLabel();
            return;
        }

        var validIds = new HashSet<int>(entities.Count);
        for (var i = 0; i < entities.Count; i++)
        {
            validIds.Add(entities[i].Id);
        }

        var sceneById = new Dictionary<ushort, SceneNode>(scenes.Count);
        for (var i = 0; i < scenes.Count; i++)
        {
            var scene = scenes[i];
            sceneById[scene.SceneId] = scene;
            if (_seenSceneIds.Add(scene.Id))
            {
                _expandedIds.Add(scene.Id);
            }
        }

        var roots = new List<HierarchyNode>(scenes.Count);
        for (var i = 0; i < scenes.Count; i++)
        {
            roots.Add(scenes[i]);
        }

        for (var i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];
            if (entity.ParentId.HasValue && validIds.Contains(entity.ParentId.Value))
            {
                AddChild(entity.ParentId.Value, entity);
            }
            else if (sceneById.TryGetValue(entity.SceneId, out var ownerScene))
            {
                AddChild(ownerScene.Id, entity);
            }
            else if (scenes.Count > 0)
            {
                AddChild(scenes[0].Id, entity);
            }
            else
            {
                roots.Add(entity);
            }
        }

        for (var i = 0; i < roots.Count; i++)
        {
            AppendNodeRecursive(roots[i], 0, bridge.ActiveSceneId);
        }

        UpdateEmptyStateLabel();
    }

    private void UpdateEmptyStateLabel()
    {
        _emptyState.IsVisible = _visibleRows.Count == 0;
        _emptyState.Title = string.IsNullOrEmpty(_searchQuery) ? "No entities in scene" : "No matching entities";
        _emptyState.Description = string.IsNullOrEmpty(_searchQuery) ? "Click + above to create an entity" : "Try a different search term";
    }

    private void RecycleChildrenBuckets()
    {
        foreach (var list in _childrenMap.Values)
        {
            list.Clear();
            _listPool.Add(list);
        }

        _childrenMap.Clear();
    }

    private void AddChild(int parentId, HierarchyNode child)
    {
        if (!_childrenMap.TryGetValue(parentId, out var list))
        {
            if (_listPool.Count > 0)
            {
                var lastIndex = _listPool.Count - 1;
                list = _listPool[lastIndex];
                _listPool.RemoveAt(lastIndex);
            }
            else
            {
                list = new List<HierarchyNode>();
            }

            _childrenMap[parentId] = list;
        }

        list.Add(child);
    }

    private void AppendNodeRecursive(HierarchyNode node, int depth, ushort activeSceneId)
    {
        var hasChildren = _childrenMap.TryGetValue(node.Id, out var children) && children.Count > 0;
        var expanded = hasChildren && _expandedIds.Contains(node.Id);
        _visibleRows.Add(CreateRowItem(node, depth, hasChildren, expanded, activeSceneId));

        if (!expanded || children == null)
        {
            return;
        }

        for (var i = 0; i < children.Count; i++)
        {
            AppendNodeRecursive(children[i], depth + 1, activeSceneId);
        }
    }

    private HierarchyRowItem CreateRowItem(HierarchyNode node, int depth, bool hasChildren, bool isExpanded, ushort activeSceneId)
    {
        var visual = HierarchyVisualRegistry.Default.Resolve(node, in _themeColors);
        var isScene = node is SceneNode;
        var isPrefab = node is EntityNode entityNode && entityNode.PrefabLink != null;

        string displayLabel;
        if (node is SceneNode sceneNode)
        {
            var dirtySuffix = sceneNode.IsDirty ? "*" : string.Empty;
            var activeSuffix = _sceneCount > 1 && sceneNode.SceneId == activeSceneId ? " (Active)" : string.Empty;
            displayLabel = $"{sceneNode.Name}{dirtySuffix}{activeSuffix}";
        }
        else
        {
            displayLabel = node.Name;
        }

        var iconGeometry = ResolveArcIcon(isScene, isPrefab, visual.IconGlyph);
        var iconColor = ToAvaloniaColor(visual.IconColor);
        Color? labelColor = visual.LabelColor.HasValue ? ToAvaloniaColor(visual.LabelColor.Value) : null;

        return new HierarchyRowItem(node, depth, hasChildren, isExpanded, displayLabel, iconGeometry, iconColor, labelColor, isScene, isPrefab);
    }

    private static Geometry ResolveArcIcon(bool isScene, bool isPrefab, string legacyGlyph)
    {
        if (isScene)
        {
            return ArcIcons.Layers;
        }

        if (isPrefab)
        {
            return ArcIcons.Package;
        }

        return legacyGlyph switch
        {
            EditorIcons.CAMERA => ArcIcons.Camera,
            EditorIcons.DIRECTIONAL_LIGHT => ArcIcons.Sun,
            EditorIcons.PUNCTUAL_LIGHT => ArcIcons.Lightbulb,
            _ => ArcIcons.Box,
        };
    }

    private void ToggleExpand(int nodeId, bool isExpanded)
    {
        if (isExpanded)
        {
            _expandedIds.Remove(nodeId);
        }
        else
        {
            _expandedIds.Add(nodeId);
        }

        _rowsDirty = true;
        SyncRowsIfNeeded();
    }

    private void RegisterRealizedRow(HierarchyRowView row)
    {
        if (!_realizedRows.Contains(row))
        {
            _realizedRows.Add(row);
        }
    }

    private void UnregisterRealizedRow(HierarchyRowView row)
    {
        _realizedRows.Remove(row);
    }

    private void RefreshRealizedRowStates()
    {
        for (var i = 0; i < _realizedRows.Count; i++)
        {
            _realizedRows[i].RefreshVisualState();
        }
    }

    private void StartRename(EntityNode entity)
    {
        _renamingEntityId = entity.Id;
        _renameBuffer = entity.Name;
        _focusRenameInput = true;

        var bridge = EditorSyncBridge.Instance;
        var expandedAny = ExpandAncestors(bridge, entity);
        if (expandedAny || _rowsDirty || _builtRevision != bridge.Revision)
        {
            _rowsDirty = true;
            SyncRowsIfNeeded();
        }

        HierarchyRowItem? targetRow = null;
        for (var i = 0; i < _visibleRows.Count; i++)
        {
            if (_visibleRows[i].Node.Id == entity.Id)
            {
                targetRow = _visibleRows[i];
                break;
            }
        }

        if (targetRow != null)
        {
            _treeListBox.ScrollIntoView(targetRow);
        }

        RefreshRealizedRowStates();
    }

    private bool ExpandAncestors(EditorSyncBridge bridge, EntityNode entity)
    {
        var changed = false;
        var scenes = bridge.GetSceneNodes();
        for (var i = 0; i < scenes.Count; i++)
        {
            if (scenes[i].SceneId == entity.SceneId && _expandedIds.Add(scenes[i].Id))
            {
                changed = true;
            }
        }

        var parentId = entity.ParentId;
        var guard = 0;
        while (parentId.HasValue && guard++ < 256)
        {
            if (_expandedIds.Add(parentId.Value))
            {
                changed = true;
            }

            var parent = bridge.FindEntityNode(parentId.Value);
            parentId = parent?.ParentId;
        }

        return changed;
    }

    private void CommitRename(EntityNode entity, string newText, bool restoreFocus)
    {
        if (_isCommittingOrCancelingRename || _renamingEntityId != entity.Id)
        {
            return;
        }

        _isCommittingOrCancelingRename = true;
        try
        {
            _renamingEntityId = -1;
            var trimmed = newText.Trim();
            RefreshRealizedRowStates();

            if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, entity.Name, StringComparison.Ordinal))
            {
                CommandHistory.Instance.Execute(new RenameEntityCommand(entity, trimmed));
                SyncRowsIfNeeded();
            }

            if (restoreFocus)
            {
                _treeListBox.Focus();
            }
        }
        finally
        {
            _isCommittingOrCancelingRename = false;
        }
    }

    private void CancelRename(bool restoreFocus)
    {
        if (_isCommittingOrCancelingRename || _renamingEntityId < 0)
        {
            return;
        }

        _isCommittingOrCancelingRename = true;
        try
        {
            _renamingEntityId = -1;
            RefreshRealizedRowStates();
            if (restoreFocus)
            {
                _treeListBox.Focus();
            }
        }
        finally
        {
            _isCommittingOrCancelingRename = false;
        }
    }

    private void BeginDragCandidate(EntityNode entityNode, PointerPressedEventArgs e)
    {
        _dragCandidateNode = entityNode;
        _dragPressedArgs = e;
        _dragPressPoint = e.GetPosition(this);
    }

    private void UpdateDragCandidate(PointerEventArgs e)
    {
        if (_dragCandidateNode == null || _dragPressedArgs == null)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClearDragCandidate();
            return;
        }

        var currentPos = e.GetPosition(this);
        var dx = currentPos.X - _dragPressPoint.X;
        var dy = currentPos.Y - _dragPressPoint.Y;
        if (dx * dx + dy * dy < DRAG_THRESHOLD_DIP * DRAG_THRESHOLD_DIP)
        {
            return;
        }

        var node = _dragCandidateNode;
        var pressedArgs = _dragPressedArgs;
        ClearDragCandidate();
        BeginEntityDragAsync(node, pressedArgs);
    }

    private void ClearDragCandidate()
    {
        _dragCandidateNode = null;
        _dragPressedArgs = null;
    }

    private async void BeginEntityDragAsync(EntityNode entityNode, PointerPressedEventArgs triggerArgs)
    {
        try
        {
            var dataTransfer = new DataTransfer();
            dataTransfer.Add(DataTransferItem.Create(StudioWorkspaceContext.HierarchyEntityDataFormat, entityNode.Id.ToString(CultureInfo.InvariantCulture)));
            await DragDrop.DoDragDropAsync(triggerArgs, dataTransfer, DragDropEffects.Move);
        }
        catch
        {
            // Ignore canceled drag operations.
        }
    }

    private DragDropEffects EvaluateDropEffect(IDataTransfer dataTransfer, HierarchyNode? targetNode)
    {
        var entityPayload = dataTransfer.TryGetValue(StudioWorkspaceContext.HierarchyEntityDataFormat);
        if (!string.IsNullOrEmpty(entityPayload) && int.TryParse(entityPayload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var droppedEntityId))
        {
            var droppedNode = EditorSyncBridge.Instance.FindEntityNode(droppedEntityId);
            if (droppedNode == null)
            {
                return DragDropEffects.None;
            }

            if (targetNode is EntityNode targetEntity)
            {
                if (droppedNode.Id == targetEntity.Id || droppedNode.ParentId == targetEntity.Id || IsDescendantOf(targetEntity, droppedNode.Id))
                {
                    return DragDropEffects.None;
                }

                return DragDropEffects.Move;
            }

            return droppedNode.ParentId.HasValue ? DragDropEffects.Move : DragDropEffects.None;
        }

        var assetPath = dataTransfer.TryGetValue(StudioWorkspaceContext.AssetPathDataFormat);
        if (!string.IsNullOrWhiteSpace(assetPath))
        {
            if (_workspace?.AssetCatalog != null && _workspace.AssetCatalog.TryGetBySourcePath(assetPath, out var entry))
            {
                if (entry.AssetType == AssetType.EntityPrefab || (entry.AssetType == AssetType.Scene && _workspace.OpenSceneAsync != null))
                {
                    return DragDropEffects.Copy;
                }
            }
            else if (_workspace?.OpenSceneAsync != null && string.Equals(Path.GetExtension(assetPath), SceneAssetDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
            {
                return DragDropEffects.Copy;
            }
        }

        return DragDropEffects.None;
    }

    private bool HandleDrop(IDataTransfer dataTransfer, HierarchyNode? targetNode)
    {
        var bridge = EditorSyncBridge.Instance;
        var entityPayload = dataTransfer.TryGetValue(StudioWorkspaceContext.HierarchyEntityDataFormat);
        if (!string.IsNullOrEmpty(entityPayload) && int.TryParse(entityPayload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var droppedEntityId))
        {
            var droppedNode = bridge.FindEntityNode(droppedEntityId);
            if (droppedNode == null)
            {
                return false;
            }

            if (targetNode is EntityNode targetEntity)
            {
                if (droppedNode.Id == targetEntity.Id || IsDescendantOf(targetEntity, droppedNode.Id))
                {
                    return false;
                }

                _expandedIds.Add(targetEntity.Id);
                _rowsDirty = true;
                CommandHistory.Instance.Execute(new ReparentEntityCommand(droppedNode, targetEntity.Id));
                SyncRowsIfNeeded();
                return true;
            }

            if (droppedNode.ParentId.HasValue)
            {
                _rowsDirty = true;
                CommandHistory.Instance.Execute(new ReparentEntityCommand(droppedNode, null));
                SyncRowsIfNeeded();
                return true;
            }

            return false;
        }

        var assetPath = dataTransfer.TryGetValue(StudioWorkspaceContext.AssetPathDataFormat);
        if (string.IsNullOrWhiteSpace(assetPath))
        {
            return false;
        }

        int? parentNodeId = targetNode is EntityNode parentEntity ? parentEntity.Id : null;
        ushort? targetSceneId = targetNode switch
        {
            EntityNode e => e.SceneId,
            SceneNode s => s.SceneId,
            _ => null
        };

        if (TryAcceptAssetDrop(assetPath, parentNodeId, targetSceneId))
        {
            if (targetNode != null)
            {
                _expandedIds.Add(targetNode.Id);
            }

            _rowsDirty = true;
            SyncRowsIfNeeded();
            return true;
        }

        return false;
    }

    private bool TryAcceptAssetDrop(string droppedPath, int? parentNodeId, ushort? targetSceneId)
    {
        var catalog = _workspace?.AssetCatalog;
        if (catalog != null && catalog.TryGetBySourcePath(droppedPath, out var entry))
        {
            if (entry.AssetType == AssetType.EntityPrefab)
            {
                var cmd = new InstantiatePrefabCommand(entry.Guid, Path.GetFileNameWithoutExtension(entry.DisplayName), float3.zero, quaternion.identity, float3.one, parentNodeId, targetSceneId: targetSceneId);
                CommandHistory.Instance.Execute(cmd);
                return true;
            }

            if (entry.AssetType == AssetType.Scene && _workspace?.OpenSceneAsync != null)
            {
                _ = _workspace.OpenSceneAsync.Invoke(droppedPath, SceneLoadingType.Additive);
                return true;
            }

            return false;
        }

        if (_workspace?.OpenSceneAsync != null && string.Equals(Path.GetExtension(droppedPath), SceneAssetDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
        {
            _ = _workspace.OpenSceneAsync.Invoke(droppedPath, SceneLoadingType.Additive);
            return true;
        }

        return false;
    }

    private void OpenRowContextMenu(HierarchyNode node, Control placementTarget, Point pointerPosition)
    {
        var menu = new MenuSurface
        {
            Variant = MenuSurfaceVariant.Context,
            ClosesOnViewportChange = true,
        };

        if (node is EntityNode entityNode)
        {
            var menuNodes = EditorMenuRegistry.Default.BuildMenu("Hierarchy", new MenuContext(entityNode));
            StudioMenuBuilder.PopulateArcMenuEntries(menu.Items, menuNodes);

            if (entityNode.PrefabLink != null)
            {
                menu.Items.Add(new MenuEntrySeparator());

                var selectPrefabItem = new MenuEntry
                {
                    Header = "Select Prefab Asset",
                    IsEnabled = _workspace?.AssetCatalog != null && _workspace.PingAssetInProject != null
                };
                selectPrefabItem.Click += (_, _) =>
                {
                    if (_workspace?.AssetCatalog != null && _workspace.AssetCatalog.TryGetByGuid(entityNode.PrefabLink.PrefabAssetGuid, out var entry) && !string.IsNullOrEmpty(entry.FullSourcePath))
                    {
                        _workspace.PingAssetInProject?.Invoke(entry.FullSourcePath);
                    }
                };

                var unpackPrefabItem = new MenuEntry { Header = "Unpack Prefab" };
                unpackPrefabItem.Click += (_, _) => CommandHistory.Instance.Execute(new UnpackPrefabCommand(entityNode.PrefabLink.InstanceGuid));

                var prefabMenu = new MenuEntry { Header = "Prefab" };
                prefabMenu.Items.Add(selectPrefabItem);
                prefabMenu.Items.Add(unpackPrefabItem);
                menu.Items.Add(prefabMenu);
            }
        }
        else if (node is SceneNode sceneNode)
        {
            var isActiveScene = sceneNode.SceneId == EditorSyncBridge.Instance.ActiveSceneId;

            if (_workspace?.SceneSession != null)
            {
                var setActiveItem = new MenuEntry
                {
                    Header = "Set Active Scene",
                    IsEnabled = !isActiveScene
                };
                setActiveItem.Click += (_, _) => _workspace.SceneSession.SetActiveScene(sceneNode.SceneId);
                menu.Items.Add(setActiveItem);
            }

            if (_workspace?.SaveSceneAsync != null)
            {
                var saveItem = new MenuEntry { Header = "Save Scene" };
                saveItem.Click += (_, _) => _ = _workspace.SaveSceneAsync.Invoke(sceneNode.SceneId, false);
                menu.Items.Add(saveItem);

                var saveAsItem = new MenuEntry { Header = "Save Scene As..." };
                saveAsItem.Click += (_, _) => _ = _workspace.SaveSceneAsync.Invoke(sceneNode.SceneId, true);
                menu.Items.Add(saveAsItem);
            }

            if (_workspace?.UnloadSceneAsync != null)
            {
                var unloadItem = new MenuEntry
                {
                    Header = "Unload Scene",
                    IsEnabled = _sceneCount > 1 || sceneNode.IsDirty
                };
                unloadItem.Click += (_, _) => _ = _workspace.UnloadSceneAsync.Invoke(sceneNode);
                menu.Items.Add(unloadItem);
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuEntrySeparator());
            }

            var createNodes = EditorMenuRegistry.Default.BuildMenu("Hierarchy", new MenuContext(null));
            StudioMenuBuilder.PopulateArcMenuEntries(menu.Items, createNodes);
        }

        menu.OpenAt(placementTarget, pointerPosition);
    }

    private static bool IsDescendantOf(EntityNode candidate, int potentialAncestorId)
    {
        var bridge = EditorSyncBridge.Instance;
        var parentId = candidate.ParentId;
        var guard = 0;
        while (parentId.HasValue && guard++ < 256)
        {
            if (parentId.Value == potentialAncestorId)
            {
                return true;
            }

            var parent = bridge.FindEntityNode(parentId.Value);
            parentId = parent?.ParentId;
        }

        return false;
    }

    private static bool IsNodeSelected(HierarchyNode node)
    {
        var selection = EditorSelection.Instance;
        if (selection.SelectedObjects.Contains(node) || ReferenceEquals(selection.ActiveObject, node))
        {
            return true;
        }

        if (node is SceneNode sceneNode && selection.ActiveObject is SceneNode activeScene)
        {
            return activeScene.SceneId == sceneNode.SceneId;
        }

        return false;
    }

    private FontFamily ResolveIconFontFamily()
    {
        if (this.TryFindResource("NerdIconFont", ActualThemeVariant, out var res) && res is FontFamily font)
        {
            return font;
        }

        if (Application.Current != null && Application.Current.TryFindResource("NerdIconFont", ActualThemeVariant, out var appRes) && appRes is FontFamily appFont)
        {
            return appFont;
        }

        return FontFamily.Default;
    }

    private HierarchyThemeColors ResolveThemeColors()
    {
        var textPrimary = ResolveBrushVector("StudioTextPrimaryBrush", new Vector4(0.89f, 0.89f, 0.89f, 1.0f));
        var textSecondary = ResolveBrushVector("StudioTextSecondaryBrush", new Vector4(0.65f, 0.65f, 0.65f, 1.0f));
        var accent = ResolveBrushVector("StudioAccentBrush", new Vector4(0.18f, 0.44f, 0.78f, 1.0f));
        var accentHovered = ResolveBrushVector("StudioAccentHoveredBrush", new Vector4(0.25f, 0.51f, 0.87f, 1.0f));
        var warning = ResolveBrushVector("StudioWarningBrush", new Vector4(0.90f, 0.72f, 0.23f, 1.0f));
        var success = ResolveBrushVector("StudioSuccessBrush", new Vector4(0.35f, 0.75f, 0.42f, 1.0f));
        return new HierarchyThemeColors(textPrimary, textSecondary, accent, accentHovered, warning, success);
    }

    private Vector4 ResolveBrushVector(string resourceKey, Vector4 fallback)
    {
        object? res = null;
        if (!this.TryFindResource(resourceKey, ActualThemeVariant, out res) && Application.Current != null)
        {
            Application.Current.TryFindResource(resourceKey, ActualThemeVariant, out res);
        }

        if (res is ISolidColorBrush brush)
        {
            var c = brush.Color;
            return new Vector4(c.R / 255.0f, c.G / 255.0f, c.B / 255.0f, c.A / 255.0f);
        }

        return fallback;
    }

    private static Color ToAvaloniaColor(Vector4 rgba)
    {
        var r = (byte)Math.Clamp((int)MathF.Round(rgba.X * 255.0f), 0, 255);
        var g = (byte)Math.Clamp((int)MathF.Round(rgba.Y * 255.0f), 0, 255);
        var b = (byte)Math.Clamp((int)MathF.Round(rgba.Z * 255.0f), 0, 255);
        var a = (byte)Math.Clamp((int)MathF.Round(rgba.W * 255.0f), 0, 255);
        return Color.FromArgb(a, r, g, b);
    }

    private SolidColorBrush GetCachedBrush(Color color)
    {
        if (!_brushCache.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            _brushCache[color] = brush;
        }

        return brush;
    }
}
