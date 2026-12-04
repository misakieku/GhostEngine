using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Ghost.Core;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;

namespace Ghost.Studio.Panels;

/// <summary>
/// Dockable, thread-safe, virtualized Console window subscribed to <see cref="Logger"/>
/// with batched UI draining, severity filtering, collapsing, and stack trace inspection.
/// </summary>
public sealed class ConsolePanelControl : UserControl
{
    private const string OPT_COLLAPSE = "collapse";
    private const string OPT_AUTO_SCROLL = "autoscroll";
    private const string SEV_INFO = "info";
    private const string SEV_WARN = "warn";
    private const string SEV_ERR = "err";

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

    private readonly ArcButton _clearButton;
    private readonly ToggleGroup _optionsToggleGroup;
    private readonly SearchField _searchField;
    private readonly ToggleGroup _severityToggleGroup;
    private readonly TextBlock _infoLabel;
    private readonly TextBlock _warnLabel;
    private readonly TextBlock _errLabel;
    private readonly ListBox _logListBox;
    private readonly TextBlock _detailHeaderLabel;
    private readonly CopyButton _copyButton;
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
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        _clearButton = new ArcButton
        {
            Content = "Clear",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _clearButton.Click += OnClearClicked;

        _optionsToggleGroup = new ToggleGroup
        {
            Label = "Console options",
            Mode = ToggleGroupMode.Multiple,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            SelectedValues = new object?[] { OPT_AUTO_SCROLL },
        };
        _optionsToggleGroup.Items.Add(new ToggleGroupOption(OPT_COLLAPSE, "Collapse duplicates", ArcIcons.Layers) { Content = "Collapse" });
        _optionsToggleGroup.Items.Add(new ToggleGroupOption(OPT_AUTO_SCROLL, "Auto-scroll to newest", ArcIcons.ArrowDown) { Content = "Auto-Scroll" });
        _optionsToggleGroup.ValueChanged += OnOptionsToggleChanged;

        _searchField = new SearchField
        {
            IsLabelVisible = false,
            Placeholder = "Filter logs...",
            Size = ControlSize.Small,
            MinWidth = 140,
            MaxWidth = 280,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _searchField.TextChanged += OnSearchTextChanged;

        var infoOption = CreateSeverityOption(SEV_INFO, "Toggle info logs", ArcIcons.Info, ArcDesignTokenKind.TextSecondary, "Info (0)", out _infoLabel);
        var warnOption = CreateSeverityOption(SEV_WARN, "Toggle warning logs", ArcIcons.TriangleAlert, ArcDesignTokenKind.Warning, "Warn (0)", out _warnLabel);
        var errOption = CreateSeverityOption(SEV_ERR, "Toggle error logs", ArcIcons.CircleAlert, ArcDesignTokenKind.Danger, "Err (0)", out _errLabel);

        _severityToggleGroup = new ToggleGroup
        {
            Label = "Log severity filters",
            Mode = ToggleGroupMode.Multiple,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            SelectedValues = new object?[] { SEV_INFO, SEV_WARN, SEV_ERR },
        };
        _severityToggleGroup.Items.Add(infoOption);
        _severityToggleGroup.Items.Add(warnOption);
        _severityToggleGroup.Items.Add(errOption);
        _severityToggleGroup.ValueChanged += OnSeverityToggleChanged;

        var leftToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        leftToolbar.Children.Add(_clearButton);
        leftToolbar.Children.Add(_optionsToggleGroup);

        var toolbarGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(6, 4),
        };
        Grid.SetColumn(leftToolbar, 0);
        Grid.SetColumn(_searchField, 1);
        Grid.SetColumn(_severityToggleGroup, 2);
        toolbarGrid.Children.Add(leftToolbar);
        toolbarGrid.Children.Add(_searchField);
        toolbarGrid.Children.Add(_severityToggleGroup);

        var toolbarBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbarGrid,
        };
        ArcTokens.Bind(toolbarBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(toolbarBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _logListBox = new ListBox
        {
            ItemsSource = _filtered,
            SelectionMode = SelectionMode.Single,
            Padding = new Thickness(2),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<CollapsedEntry>(BuildLogRow, supportsRecycling: false),
        };
        ArcTokens.Bind(_logListBox, BackgroundProperty, ArcDesignTokenKind.Background);
        ConfigureLogListStyles(_logListBox);
        _logListBox.SelectionChanged += OnLogSelectionChanged;

        var splitter = new GridSplitter
        {
            Height = 3,
            ResizeDirection = GridResizeDirection.Rows,
        };
        ArcTokens.Bind(splitter, BackgroundProperty, ArcDesignTokenKind.BorderSubtle);

        _detailHeaderLabel = new TextBlock
        {
            Text = "Select a log entry to inspect details and stack trace.",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(_detailHeaderLabel, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        _copyButton = new CopyButton
        {
            Variant = CopyButtonVariant.Outline,
            IsEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };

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
        ArcTokens.Bind(detailHeaderBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(detailHeaderBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _detailTextBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = s_monoFont,
            FontSize = 11.5,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ArcTokens.Bind(_detailTextBox, BackgroundProperty, ArcDesignTokenKind.Surface);
        ArcTokens.Bind(_detailTextBox, ForegroundProperty, ArcDesignTokenKind.Foreground);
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
            RowDefinitions = new RowDefinitions("*,3,116"),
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
            _copyButton.Value = null;
            _copyButton.IsEnabled = false;
            return;
        }

        var entry = _filtered[idx];
        var msg = entry.Message;
        var countSuffix = entry.Count > 1 ? $" ({entry.Count}x)" : string.Empty;
        _detailHeaderLabel.Text = $"{msg.Timestamp:HH:mm:ss.fff} {GetLogTag(msg.Level)}{countSuffix}";
        var detailText = string.IsNullOrEmpty(msg.StackTrace) ? msg.Message : $"{msg.Message}\n{msg.StackTrace}";
        _detailTextBox.Text = detailText;
        _copyButton.Value = detailText;
        _copyButton.IsEnabled = !string.IsNullOrEmpty(detailText);
    }

    private Control BuildLogRow(CollapsedEntry entry, INameScope scope)
    {
        var msg = entry.Message;
        var severityToken = GetSeverityToken(msg.Level);

        var glyph = new ArcGlyph
        {
            Data = GetSeverityIcon(msg.Level),
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(glyph, ArcGlyph.ForegroundProperty, severityToken);

        var timeBlock = new TextBlock
        {
            Text = msg.Timestamp.ToString("HH:mm:ss"),
            FontFamily = s_monoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(timeBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var tagBlock = new TextBlock
        {
            Text = GetLogTag(msg.Level),
            FontFamily = s_monoFont,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 44,
        };
        ArcTokens.Bind(tagBlock, TextBlock.ForegroundProperty, severityToken);

        var previewBlock = new TextBlock
        {
            Text = SingleLinePreview(msg.Message),
            FontFamily = s_monoFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(previewBlock, TextBlock.ForegroundProperty, msg.Level == LogLevel.Debug ? ArcDesignTokenKind.TextSecondary : ArcDesignTokenKind.Foreground);

        var countBadge = new Badge
        {
            Size = BadgeSize.Small,
            Tone = BadgeTone.Neutral,
            Content = $"{entry.Count}x",
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = entry.Count > 1,
        };

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto"),
            ColumnSpacing = 6,
            MinHeight = 22,
            Margin = new Thickness(4, 0),
        };
        Grid.SetColumn(glyph, 0);
        Grid.SetColumn(timeBlock, 1);
        Grid.SetColumn(tagBlock, 2);
        Grid.SetColumn(previewBlock, 3);
        Grid.SetColumn(countBadge, 4);
        rowGrid.Children.Add(glyph);
        rowGrid.Children.Add(timeBlock);
        rowGrid.Children.Add(tagBlock);
        rowGrid.Children.Add(previewBlock);
        rowGrid.Children.Add(countBadge);
        return rowGrid;
    }

    private static ToggleGroupOption CreateSeverityOption(string value, string tooltip, Geometry icon, ArcDesignTokenKind iconToken, string initialLabel, out TextBlock labelBlock)
    {
        var glyph = new ArcGlyph
        {
            Data = icon,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(glyph, ArcGlyph.ForegroundProperty, iconToken);

        labelBlock = new TextBlock
        {
            Text = initialLabel,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(glyph);
        content.Children.Add(labelBlock);

        return new ToggleGroupOption
        {
            Value = value,
            Label = tooltip,
            Content = content,
        };
    }

    private static void ConfigureLogListStyles(ListBox listBox)
    {
        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(0)));
        itemStyle.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(2, 1)));
        itemStyle.Setters.Add(new Setter(Layoutable.MinHeightProperty, 22.0));

        var selectedStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected"));
        selectedStyle.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension(ArcDesignTokenKind.AccentSubtle)));

        listBox.Styles.Add(itemStyle);
        listBox.Styles.Add(selectedStyle);
    }

    private void OnClearClicked(object? sender, RoutedEventArgs e)
    {
        Logger.Impl.Clear();
    }

    private void OnOptionsToggleChanged(object? sender, ToggleGroupValueChangedEventArgs e)
    {
        if (Equals(e.Value, OPT_COLLAPSE))
        {
            _collapse = e.IsPressed;
            RebuildFilteredList();
            UpdateDetailPane();
        }
        else if (Equals(e.Value, OPT_AUTO_SCROLL))
        {
            _autoScroll = e.IsPressed;
            if (_autoScroll && _filtered.Count > 0)
            {
                _logListBox.ScrollIntoView(_filtered.Count - 1);
            }
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = _searchField.Text ?? string.Empty;
        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnSeverityToggleChanged(object? sender, ToggleGroupValueChangedEventArgs e)
    {
        if (Equals(e.Value, SEV_INFO))
        {
            _showInfo = e.IsPressed;
        }
        else if (Equals(e.Value, SEV_WARN))
        {
            _showWarning = e.IsPressed;
        }
        else if (Equals(e.Value, SEV_ERR))
        {
            _showError = e.IsPressed;
        }
        else
        {
            return;
        }

        RebuildFilteredList();
        UpdateDetailPane();
    }

    private void OnLogSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateDetailPane();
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

    private static ArcDesignTokenKind GetSeverityToken(LogLevel level)
    {
        return level switch
        {
            LogLevel.Warning => ArcDesignTokenKind.Warning,
            LogLevel.Error or LogLevel.Fatal => ArcDesignTokenKind.Danger,
            LogLevel.Debug => ArcDesignTokenKind.TextMuted,
            _ => ArcDesignTokenKind.TextSecondary,
        };
    }

    private static Geometry GetSeverityIcon(LogLevel level)
    {
        return level switch
        {
            LogLevel.Warning => ArcIcons.TriangleAlert,
            LogLevel.Error or LogLevel.Fatal => ArcIcons.CircleAlert,
            _ => ArcIcons.Info,
        };
    }

    private static string SingleLinePreview(string text)
    {
        var newlineIdx = text.IndexOfAny(new char[] { '\r', '\n' });
        return newlineIdx >= 0 ? text[..newlineIdx] : text;
    }
}
