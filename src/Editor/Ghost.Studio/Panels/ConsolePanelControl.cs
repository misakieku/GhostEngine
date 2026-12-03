using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Ghost.Core;
using Ghost.Editor.Core.Icons;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Ghost.Studio.Panels;

/// <summary>
/// Dockable, thread-safe, virtualized Console window subscribed to <see cref="Logger"/>
/// with batched UI draining, severity filtering, collapsing, and stack trace inspection.
/// </summary>
public sealed class ConsolePanelControl : UserControl
{
    private readonly struct CollapsedEntry
    {
        public LogMessage Message { get; }
        public int Count { get; }

        public CollapsedEntry(in LogMessage message, int count)
        {
            Message = message;
            Count = count;
        }
    }

    private static readonly FontFamily s_monoFont = new("avares://Ghost.Studio/Resources/Fonts/JetBrainsMonoNerdFontMono-Regular.ttf#JetBrainsMono NFM, Consolas, Monospace");

    private readonly Lock _queueLock = new();
    private readonly Queue<LogMessage> _pendingAdditions = new();
    private readonly List<LogMessage> _drainBuffer = new();
    private readonly List<LogMessage> _entries = new();
    private readonly ObservableCollection<CollapsedEntry> _filtered = new();

    private readonly Button _clearButton;
    private readonly ToggleButton _collapseButton;
    private readonly ToggleButton _autoScrollButton;
    private readonly TextBox _searchTextBox;
    private readonly Button _clearSearchButton;
    private readonly ToggleButton _infoToggleButton;
    private readonly TextBlock _infoLabel;
    private readonly ToggleButton _warnToggleButton;
    private readonly TextBlock _warnLabel;
    private readonly ToggleButton _errToggleButton;
    private readonly TextBlock _errLabel;
    private readonly ListBox _logListBox;
    private readonly TextBlock _detailHeaderLabel;
    private readonly Button _copyButton;
    private readonly TextBox _detailTextBox;

    private StudioWorkspaceContext? _workspace;
    private bool _isSubscribed;
    private bool _pendingClear;
    private bool _drainScheduled;
    private bool _showInfo = true;
    private bool _showWarning = true;
    private bool _showError = true;
    private bool _collapse;
    private bool _autoScroll = true;
    private string _searchQuery = string.Empty;
    private int _infoCount;
    private int _warnCount;
    private int _errCount;

    /// <summary>
    /// Initializes a new <see cref="ConsolePanelControl"/> without an attached workspace.
    /// </summary>
    public ConsolePanelControl()
    {
        this[!BackgroundProperty] = new DynamicResourceExtension("StudioPanelBrush");

        _clearButton = new Button
        {
            Content = "Clear",
            FontSize = 11.5,
            Padding = new Thickness(8, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _clearButton.Click += OnClearClicked;

        _collapseButton = new ToggleButton
        {
            Content = "Collapse",
            FontSize = 11.5,
            Padding = new Thickness(8, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
            IsChecked = false,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _collapseButton.IsCheckedChanged += OnCollapseChanged;

        _autoScrollButton = new ToggleButton
        {
            Content = "Auto-Scroll",
            FontSize = 11.5,
            Padding = new Thickness(8, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
            IsChecked = true,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _autoScrollButton.IsCheckedChanged += OnAutoScrollChanged;

        _searchTextBox = new TextBox
        {
            PlaceholderText = "Filter logs...",
            FontSize = 12,
            MinWidth = 120,
            MaxWidth = 240,
            MinHeight = 24,
            Padding = new Thickness(6, 3, 24, 3),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _searchTextBox.TextChanged += OnSearchTextChanged;

        _clearSearchButton = new Button
        {
            Content = EditorIcons.CLOSE,
            FontFamily = s_monoFont,
            FontSize = 11,
            Padding = new Thickness(4, 2),
            MinWidth = 20,
            MinHeight = 20,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
            IsVisible = false,
        };
        _clearSearchButton[!ForegroundProperty] = new DynamicResourceExtension("StudioTextSecondaryBrush");
        ToolTip.SetTip(_clearSearchButton, "Clear filter");
        _clearSearchButton.Click += OnClearSearchClicked;

        var searchContainer = new Grid
        {
            MinWidth = 120,
            MaxWidth = 240,
            VerticalAlignment = VerticalAlignment.Center,
        };
        searchContainer.Children.Add(_searchTextBox);
        searchContainer.Children.Add(_clearSearchButton);

        _infoToggleButton = CreateSeverityToggle(EditorIcons.INFO, "StudioTextSecondaryBrush", "Info (0)", out _infoLabel);
        _infoToggleButton.IsCheckedChanged += OnInfoToggleChanged;

        _warnToggleButton = CreateSeverityToggle(EditorIcons.WARNING, "StudioWarningBrush", "Warn (0)", out _warnLabel);
        _warnToggleButton.IsCheckedChanged += OnWarnToggleChanged;

        _errToggleButton = CreateSeverityToggle(EditorIcons.ERROR, "StudioErrorBrush", "Err (0)", out _errLabel);
        _errToggleButton.IsCheckedChanged += OnErrToggleChanged;

        var leftToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        leftToolbar.Children.Add(_clearButton);
        leftToolbar.Children.Add(_collapseButton);
        leftToolbar.Children.Add(_autoScrollButton);

        var rightToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        rightToolbar.Children.Add(_infoToggleButton);
        rightToolbar.Children.Add(_warnToggleButton);
        rightToolbar.Children.Add(_errToggleButton);

        var toolbarGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(6, 4),
        };
        Grid.SetColumn(leftToolbar, 0);
        Grid.SetColumn(searchContainer, 1);
        searchContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(rightToolbar, 2);
        toolbarGrid.Children.Add(leftToolbar);
        toolbarGrid.Children.Add(searchContainer);
        toolbarGrid.Children.Add(rightToolbar);

        var toolbarBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbarGrid,
        };
        toolbarBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioHeaderBarBrush");
        toolbarBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderBrush");

        _logListBox = new ListBox
        {
            ItemsSource = _filtered,
            SelectionMode = SelectionMode.Single,
            Padding = new Thickness(2),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<CollapsedEntry>(BuildLogRow, supportsRecycling: false),
        };
        _logListBox[!BackgroundProperty] = new DynamicResourceExtension("StudioRecessedBrush");
        ConfigureLogListStyles(_logListBox);
        _logListBox.SelectionChanged += OnLogSelectionChanged;

        var splitter = new GridSplitter
        {
            Height = 4,
            ResizeDirection = GridResizeDirection.Rows,
        };
        splitter[!BackgroundProperty] = new DynamicResourceExtension("StudioBorderBrush");

        _detailHeaderLabel = new TextBlock
        {
            Text = "Select a log entry to inspect details and stack trace.",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _detailHeaderLabel[!ForegroundProperty] = new DynamicResourceExtension("StudioTextSecondaryBrush");

        _copyButton = new Button
        {
            Content = "Copy",
            FontSize = 11.5,
            Padding = new Thickness(8, 2),
            MinHeight = 22,
            CornerRadius = new CornerRadius(4),
            IsEnabled = false,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _copyButton.Click += OnCopyClicked;

        var detailHeaderGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(8, 4),
        };
        Grid.SetColumn(_detailHeaderLabel, 0);
        Grid.SetColumn(_copyButton, 1);
        detailHeaderGrid.Children.Add(_detailHeaderLabel);
        detailHeaderGrid.Children.Add(_copyButton);

        var detailHeaderBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = detailHeaderGrid,
        };
        detailHeaderBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioHeaderBarBrush");
        detailHeaderBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderSubtleBrush");

        _detailTextBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = s_monoFont,
            FontSize = 12,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _detailTextBox[!BackgroundProperty] = new DynamicResourceExtension("StudioPanelBrush");
        _detailTextBox[!ForegroundProperty] = new DynamicResourceExtension("StudioTextPrimaryBrush");
        ScrollViewer.SetVerticalScrollBarVisibility(_detailTextBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_detailTextBox, ScrollBarVisibility.Disabled);

        var detailGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
        };
        Grid.SetRow(detailHeaderBorder, 0);
        Grid.SetRow(_detailTextBox, 1);
        detailGrid.Children.Add(detailHeaderBorder);
        detailGrid.Children.Add(_detailTextBox);

        var bodyGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,4,116"),
        };
        bodyGrid.RowDefinitions[0].MinHeight = 60;
        bodyGrid.RowDefinitions[2].MinHeight = 48;
        Grid.SetRow(_logListBox, 0);
        Grid.SetRow(splitter, 1);
        Grid.SetRow(detailGrid, 2);
        bodyGrid.Children.Add(_logListBox);
        bodyGrid.Children.Add(splitter);
        bodyGrid.Children.Add(detailGrid);

        var rootGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
        };
        Grid.SetRow(toolbarBorder, 0);
        Grid.SetRow(bodyGrid, 1);
        rootGrid.Children.Add(toolbarBorder);
        rootGrid.Children.Add(bodyGrid);

        Content = rootGrid;
    }

    /// <summary>
    /// Initializes a new <see cref="ConsolePanelControl"/> bound to <paramref name="workspace"/>.
    /// </summary>
    public ConsolePanelControl(StudioWorkspaceContext workspace)
        : this()
    {
        AttachWorkspace(workspace);
    }

    /// <summary>
    /// Attaches the panel to <paramref name="workspace"/>.
    /// </summary>
    public void AttachWorkspace(StudioWorkspaceContext workspace)
    {
        _workspace = workspace;
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SubscribeAndSyncLogs();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnsubscribeLogs();
        base.OnDetachedFromVisualTree(e);
    }

    private void SubscribeAndSyncLogs()
    {
        if (!_isSubscribed)
        {
            Logger.Impl.OnLogAdded += OnLogAdded;
            Logger.Impl.OnLogsCleared += OnLogsCleared;
            _isSubscribed = true;
        }

        lock (_queueLock)
        {
            _pendingAdditions.Clear();
            _pendingClear = false;
            _drainScheduled = false;
        }

        _entries.Clear();
        _infoCount = 0;
        _warnCount = 0;
        _errCount = 0;

        var snapshot = SnapshotLoggerLogs();
        for (var i = 0; i < snapshot.Length; i++)
        {
            _entries.Add(snapshot[i]);
            IncrementLevelCount(snapshot[i].Level);
        }

        UpdateSeverityLabels();
        RebuildFilteredList();
        UpdateDetailPane();

        if (_autoScroll && _filtered.Count > 0)
        {
            _logListBox.ScrollIntoView(_filtered.Count - 1);
        }
    }

    private void UnsubscribeLogs()
    {
        if (!_isSubscribed)
        {
            return;
        }

        Logger.Impl.OnLogAdded -= OnLogAdded;
        Logger.Impl.OnLogsCleared -= OnLogsCleared;
        _isSubscribed = false;
    }

    private static LogMessage[] SnapshotLoggerLogs()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return Logger.Logs.ToArray();
            }
            catch (InvalidOperationException)
            {
            }
        }

        return Array.Empty<LogMessage>();
    }

    private void OnLogAdded(LogMessage message)
    {
        bool scheduleDrain;
        lock (_queueLock)
        {
            _pendingAdditions.Enqueue(message);
            scheduleDrain = !_drainScheduled;
            _drainScheduled = true;
        }

        if (scheduleDrain)
        {
            Dispatcher.UIThread.Post(DrainPendingLogs, DispatcherPriority.Background);
        }
    }

    private void OnLogsCleared()
    {
        bool scheduleDrain;
        lock (_queueLock)
        {
            _pendingAdditions.Clear();
            _pendingClear = true;
            scheduleDrain = !_drainScheduled;
            _drainScheduled = true;
        }

        if (scheduleDrain)
        {
            Dispatcher.UIThread.Post(DrainPendingLogs, DispatcherPriority.Background);
        }
    }

    private void DrainPendingLogs()
    {
        bool cleared;
        _drainBuffer.Clear();

        lock (_queueLock)
        {
            cleared = _pendingClear;
            _pendingClear = false;

            while (_pendingAdditions.Count > 0)
            {
                _drainBuffer.Add(_pendingAdditions.Dequeue());
            }

            _drainScheduled = false;
        }

        if (!cleared && _drainBuffer.Count == 0)
        {
            return;
        }

        if (cleared)
        {
            _entries.Clear();
            _infoCount = 0;
            _warnCount = 0;
            _errCount = 0;
            _logListBox.SelectedIndex = -1;
        }

        for (var i = 0; i < _drainBuffer.Count; i++)
        {
            var msg = _drainBuffer[i];
            _entries.Add(msg);
            IncrementLevelCount(msg.Level);
        }

        var hadAdditions = _drainBuffer.Count > 0;
        _drainBuffer.Clear();

        UpdateSeverityLabels();
        RebuildFilteredList();
        UpdateDetailPane();

        if (_autoScroll && hadAdditions && _filtered.Count > 0)
        {
            _logListBox.ScrollIntoView(_filtered.Count - 1);
        }
    }

    private void IncrementLevelCount(LogLevel level)
    {
        switch (level)
        {
            case LogLevel.Warning:
                _warnCount++;
                break;
            case LogLevel.Error:
            case LogLevel.Fatal:
                _errCount++;
                break;
            default:
                _infoCount++;
                break;
        }
    }

    private void UpdateSeverityLabels()
    {
        _infoLabel.Text = $"Info ({_infoCount})";
        _warnLabel.Text = $"Warn ({_warnCount})";
        _errLabel.Text = $"Err ({_errCount})";
    }

    private void RebuildFilteredList()
    {
        var previousSelected = _logListBox.SelectedIndex >= 0 && _logListBox.SelectedIndex < _filtered.Count
            ? _filtered[_logListBox.SelectedIndex]
            : (CollapsedEntry?)null;

        _filtered.Clear();

        var collapseMap = _collapse ? new Dictionary<(LogLevel, string), int>() : null;
        for (var i = 0; i < _entries.Count; i++)
        {
            var msg = _entries[i];
            if (!MatchesFilter(in msg))
            {
                continue;
            }

            if (collapseMap != null)
            {
                var key = (msg.Level, msg.Message);
                if (collapseMap.TryGetValue(key, out var idx))
                {
                    _filtered[idx] = new CollapsedEntry(_filtered[idx].Message, _filtered[idx].Count + 1);
                    continue;
                }

                collapseMap[key] = _filtered.Count;
            }

            _filtered.Add(new CollapsedEntry(in msg, 1));
        }

        if (previousSelected.HasValue)
        {
            var target = previousSelected.Value.Message;
            for (var i = 0; i < _filtered.Count; i++)
            {
                var candidate = _filtered[i].Message;
                if (candidate.Timestamp == target.Timestamp
                    && candidate.Level == target.Level
                    && string.Equals(candidate.Message, target.Message, StringComparison.Ordinal))
                {
                    _logListBox.SelectedIndex = i;
                    return;
                }
            }
        }

        if (_logListBox.SelectedIndex >= _filtered.Count)
        {
            _logListBox.SelectedIndex = -1;
        }
    }

    private bool MatchesFilter(in LogMessage msg)
    {
        var levelOk = msg.Level switch
        {
            LogLevel.Warning => _showWarning,
            LogLevel.Error or LogLevel.Fatal => _showError,
            _ => _showInfo,
        };

        if (!levelOk)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(_searchQuery) || msg.Message.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateDetailPane()
    {
        var idx = _logListBox.SelectedIndex;
        if (idx < 0 || idx >= _filtered.Count)
        {
            _detailHeaderLabel.Text = "Select a log entry to inspect details and stack trace.";
            _detailTextBox.Text = string.Empty;
            _copyButton.IsEnabled = false;
            return;
        }

        var entry = _filtered[idx];
        var msg = entry.Message;
        var countSuffix = entry.Count > 1 ? $" ({entry.Count}x)" : string.Empty;
        _detailHeaderLabel.Text = $"{msg.Timestamp:HH:mm:ss.fff} {GetLogTag(msg.Level)}{countSuffix}";
        _detailTextBox.Text = string.IsNullOrEmpty(msg.StackTrace) ? msg.Message : $"{msg.Message}\n{msg.StackTrace}";
        _copyButton.IsEnabled = !string.IsNullOrEmpty(_detailTextBox.Text);
    }

    private Control BuildLogRow(CollapsedEntry entry, INameScope scope)
    {
        var msg = entry.Message;
        var severityBrushKey = GetSeverityBrushKey(msg.Level);

        var timeBlock = new TextBlock
        {
            Text = msg.Timestamp.ToString("HH:mm:ss"),
            FontFamily = s_monoFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        timeBlock[!ForegroundProperty] = new DynamicResourceExtension("StudioTextDisabledBrush");

        var tagBlock = new TextBlock
        {
            Text = GetLogTag(msg.Level),
            FontFamily = s_monoFont,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 48,
        };
        tagBlock[!ForegroundProperty] = new DynamicResourceExtension(severityBrushKey);

        var previewBlock = new TextBlock
        {
            Text = SingleLinePreview(msg.Message),
            FontFamily = s_monoFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        previewBlock[!ForegroundProperty] = new DynamicResourceExtension(msg.Level == LogLevel.Debug ? "StudioTextSecondaryBrush" : "StudioTextPrimaryBrush");

        var countText = new TextBlock
        {
            Text = $"{entry.Count}x",
            FontFamily = s_monoFont,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        countText[!ForegroundProperty] = new DynamicResourceExtension("StudioTextPrimaryBrush");

        var countBadge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = entry.Count > 1,
            Child = countText,
        };
        countBadge[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioControlBrush");

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            ColumnSpacing = 6,
            Height = 20,
            Margin = new Thickness(4, 0),
        };
        Grid.SetColumn(timeBlock, 0);
        Grid.SetColumn(tagBlock, 1);
        Grid.SetColumn(previewBlock, 2);
        Grid.SetColumn(countBadge, 3);
        rowGrid.Children.Add(timeBlock);
        rowGrid.Children.Add(tagBlock);
        rowGrid.Children.Add(previewBlock);
        rowGrid.Children.Add(countBadge);
        return rowGrid;
    }

    private static ToggleButton CreateSeverityToggle(string iconGlyph, string iconBrushKey, string initialLabel, out TextBlock labelBlock)
    {
        var iconBlock = new TextBlock
        {
            Text = iconGlyph,
            FontFamily = s_monoFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconBlock[!ForegroundProperty] = new DynamicResourceExtension(iconBrushKey);

        labelBlock = new TextBlock
        {
            Text = initialLabel,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(iconBlock);
        content.Children.Add(labelBlock);

        return new ToggleButton
        {
            Content = content,
            IsChecked = true,
            Padding = new Thickness(7, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
    }

    private static void ConfigureLogListStyles(ListBox listBox)
    {
        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(0)));
        itemStyle.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(2, 1)));
        itemStyle.Setters.Add(new Setter(Layoutable.MinHeightProperty, 20.0));

        var selectedStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected"));
        selectedStyle.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("StudioAccentSubtleBrush")));

        listBox.Styles.Add(itemStyle);
        listBox.Styles.Add(selectedStyle);
    }

    private void OnClearClicked(object? sender, RoutedEventArgs e)
    {
        Logger.Impl.Clear();
    }

    private void OnCollapseChanged(object? sender, RoutedEventArgs e)
    {
        _collapse = _collapseButton.IsChecked == true;
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnAutoScrollChanged(object? sender, RoutedEventArgs e)
    {
        _autoScroll = _autoScrollButton.IsChecked == true;
        if (_autoScroll && _filtered.Count > 0)
        {
            _logListBox.ScrollIntoView(_filtered.Count - 1);
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = _searchTextBox.Text ?? string.Empty;
        _clearSearchButton.IsVisible = !string.IsNullOrEmpty(_searchQuery);
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnClearSearchClicked(object? sender, RoutedEventArgs e)
    {
        _searchTextBox.Text = string.Empty;
        _searchQuery = string.Empty;
        _clearSearchButton.IsVisible = false;
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnInfoToggleChanged(object? sender, RoutedEventArgs e)
    {
        _showInfo = _infoToggleButton.IsChecked == true;
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnWarnToggleChanged(object? sender, RoutedEventArgs e)
    {
        _showWarning = _warnToggleButton.IsChecked == true;
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnErrToggleChanged(object? sender, RoutedEventArgs e)
    {
        _showError = _errToggleButton.IsChecked == true;
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnLogSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateDetailPane();
    }

    private void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        _ = CopySelectedDetailAsync();
    }

    private async Task CopySelectedDetailAsync()
    {
        var text = _detailTextBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard != null)
        {
            await topLevel.Clipboard.SetTextAsync(text);
        }
    }

    private static string GetLogTag(LogLevel level)
    {
        return level switch
        {
            LogLevel.Info => "[INFO]",
            LogLevel.Warning => "[WARN]",
            LogLevel.Error => "[ERR]",
            LogLevel.Fatal => "[FATAL]",
            LogLevel.Debug => "[DBG]",
            _ => "[LOG]",
        };
    }

    private static string GetSeverityBrushKey(LogLevel level)
    {
        return level switch
        {
            LogLevel.Warning => "StudioWarningBrush",
            LogLevel.Error or LogLevel.Fatal => "StudioErrorBrush",
            LogLevel.Debug => "StudioTextDisabledBrush",
            _ => "StudioTextPrimaryBrush",
        };
    }

    private static string SingleLinePreview(string text)
    {
        var newlineIdx = text.IndexOfAny(new char[] { '\r', '\n' });
        return newlineIdx >= 0 ? text[..newlineIdx] : text;
    }
}
