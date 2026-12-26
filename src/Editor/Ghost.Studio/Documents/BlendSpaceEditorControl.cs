using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

/// <summary>
/// Multi-tab document editor for <c>.gblend</c> 1D/2D BlendSpace authoring assets.
/// </summary>
public sealed class BlendSpaceEditorControl : UserControl, IAssetDocumentTab
{
    private readonly string _assetPath;
    private readonly StudioWorkspaceContext _workspace;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerPath;
    private readonly TextBlock _previewWeightsText;
    private readonly BlendSpaceCanvas _canvas;
    private readonly StackPanel _bodyContent;
    private readonly ArcButton _revertBtn;
    private readonly ArcButton _saveBtn;
    private readonly TextBlock _statusText;

    private BlendSpaceDocument _doc = new();
    private string _baselineJson = string.Empty;
    private int _selectedSampleIndex = -1;
    private bool _isDirty;
    private string _statusMessage = string.Empty;

    public string AssetPath => _assetPath;
    public string DisplayTitle => Path.GetFileName(_assetPath);
    public bool IsDirty => _isDirty;

    public event Action? DirtyStateChanged;

    public BlendSpaceEditorControl(string assetPath, StudioWorkspaceContext workspace)
    {
        _assetPath = Path.GetFullPath(assetPath);
        _workspace = workspace;

        _headerTitle = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        _headerPath = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(_headerPath, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _previewWeightsText = new TextBlock
        {
            FontSize = 11.5,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            Margin = new Thickness(12, 6, 12, 4),
        };
        ArcTokens.Bind(_previewWeightsText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Accent);

        _canvas = new BlendSpaceCanvas { Margin = new Thickness(12, 0, 12, 8) };
        _canvas.SampleSelected += idx =>
        {
            _selectedSampleIndex = idx;
            RebuildBody();
        };
        _canvas.SampleMoved += (_, _, _) =>
        {
            UpdateDirtyState();
            RebuildBody();
        };
        _canvas.PreviewWeightsUpdated += text => _previewWeightsText.Text = text;

        _bodyContent = new StackPanel { Spacing = 10, Margin = new Thickness(12, 0, 12, 12) };
        var bodyScroll = new ScrollViewer
        {
            Content = _bodyContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        _revertBtn = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _revertBtn.Click += (_, _) => Revert();

        _saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
        _saveBtn.Click += (_, _) => Save();

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        footerButtons.Children.Add(_revertBtn);
        footerButtons.Children.Add(_saveBtn);

        _statusText = new TextBlock { FontSize = 11 };
        ArcTokens.Bind(_statusText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var footerStack = new StackPanel { Spacing = 4, Margin = new Thickness(12, 8) };
        footerStack.Children.Add(footerButtons);
        footerStack.Children.Add(_statusText);

        var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerStack };
        ArcTokens.Bind(footerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(footerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var mainDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerBorder, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(footerBorder, global::Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(_previewWeightsText, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(_canvas, global::Avalonia.Controls.Dock.Top);
        mainDock.Children.Add(headerBorder);
        mainDock.Children.Add(footerBorder);
        mainDock.Children.Add(_previewWeightsText);
        mainDock.Children.Add(_canvas);
        mainDock.Children.Add(bodyScroll);

        Content = mainDock;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        LoadFromDisk();
        RebuildBody();
    }

    public bool Save()
    {
        try
        {
            var json = _doc.ToJson();
            _workspace.FileWatcher?.SuppressPath(_assetPath);
            File.WriteAllText(_assetPath, json);
            _baselineJson = json;
            _statusMessage = $"Saved '{Path.GetFileName(_assetPath)}'.";
            UpdateDirtyState();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save BlendSpace '{_assetPath}': {ex.Message}");
            _statusMessage = $"Save failed: {ex.Message}";
            UpdateHeaderAndFooter();
            return false;
        }
    }

    public void Revert()
    {
        LoadFromDisk();
        _statusMessage = "Reverted unsaved changes.";
        RebuildBody();
    }

    private void LoadFromDisk()
    {
        if (File.Exists(_assetPath))
        {
            try
            {
                var json = File.ReadAllText(_assetPath);
                _doc = BlendSpaceDocument.FromJson(json) ?? new BlendSpaceDocument { Name = Path.GetFileNameWithoutExtension(_assetPath) };
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to parse BlendSpace '{_assetPath}': {ex.Message}");
                _doc = new BlendSpaceDocument { Name = Path.GetFileNameWithoutExtension(_assetPath) };
            }
        }
        else
        {
            _doc = new BlendSpaceDocument { Name = Path.GetFileNameWithoutExtension(_assetPath) };
        }

        _doc.Samples ??= new List<BlendSpaceSampleEntry>();
        _baselineJson = _doc.ToJson();
        _selectedSampleIndex = _doc.Samples.Count > 0 ? 0 : -1;
        UpdateDirtyState();
    }

    private void UpdateDirtyState()
    {
        var cur = _doc.ToJson();
        var nextDirty = !string.Equals(cur, _baselineJson, StringComparison.Ordinal);
        var changed = nextDirty != _isDirty;
        _isDirty = nextDirty;
        UpdateHeaderAndFooter();
        _canvas.Bind(_doc, _selectedSampleIndex);
        if (changed)
        {
            DirtyStateChanged?.Invoke();
        }
    }

    private void UpdateHeaderAndFooter()
    {
        _headerTitle.Text = $"{_doc.Name}  ({_doc.Dimension})";
        _headerPath.Text = _assetPath;
        _revertBtn.IsEnabled = _isDirty;
        _saveBtn.IsEnabled = _isDirty;
        _statusText.Text = string.IsNullOrEmpty(_statusMessage)
            ? "Drag sample dots to move them; click empty space (or Shift+Drag) to scrub live blend weights."
            : _statusMessage;
    }

    private void RebuildBody()
    {
        _bodyContent.Children.Clear();
        _canvas.Bind(_doc, _selectedSampleIndex);

        // Axis & Mode settings card.
        var settingsStack = new StackPanel { Spacing = 6 };
        var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var btn1D = new ArcButton { Content = "1D BlendSpace", Variant = _doc.Dimension == BlendSpaceDimension.OneD ? ButtonVariant.Primary : ButtonVariant.Secondary, Size = ControlSize.Small };
        var btn2D = new ArcButton { Content = "2D BlendSpace (Delaunay)", Variant = _doc.Dimension == BlendSpaceDimension.TwoD ? ButtonVariant.Primary : ButtonVariant.Secondary, Size = ControlSize.Small };
        btn1D.Click += (_, _) => { _doc.Dimension = BlendSpaceDimension.OneD; UpdateDirtyState(); RebuildBody(); };
        btn2D.Click += (_, _) => { _doc.Dimension = BlendSpaceDimension.TwoD; UpdateDirtyState(); RebuildBody(); };
        dimRow.Children.Add(btn1D);
        dimRow.Children.Add(btn2D);
        settingsStack.Children.Add(dimRow);

        var xAxisGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("34*,33*,33*"), ColumnSpacing = 8 };
        var paramX = CreateInput(_doc.ParameterXName, v => { _doc.ParameterXName = v; UpdateDirtyState(); });
        var minX = CreateScrub("Min X", _doc.MinX, v => { _doc.MinX = v; UpdateDirtyState(); });
        var maxX = CreateScrub("Max X", _doc.MaxX, v => { _doc.MaxX = v; UpdateDirtyState(); });
        Grid.SetColumn(paramX, 0); Grid.SetColumn(minX, 1); Grid.SetColumn(maxX, 2);
        xAxisGrid.Children.Add(paramX); xAxisGrid.Children.Add(minX); xAxisGrid.Children.Add(maxX);
        settingsStack.Children.Add(xAxisGrid);

        if (_doc.Dimension == BlendSpaceDimension.TwoD)
        {
            var yAxisGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("34*,33*,33*"), ColumnSpacing = 8 };
            var paramY = CreateInput(_doc.ParameterYName, v => { _doc.ParameterYName = v; UpdateDirtyState(); });
            var minY = CreateScrub("Min Y", _doc.MinY, v => { _doc.MinY = v; UpdateDirtyState(); });
            var maxY = CreateScrub("Max Y", _doc.MaxY, v => { _doc.MaxY = v; UpdateDirtyState(); });
            Grid.SetColumn(paramY, 0); Grid.SetColumn(minY, 1); Grid.SetColumn(maxY, 2);
            yAxisGrid.Children.Add(paramY); yAxisGrid.Children.Add(minY); yAxisGrid.Children.Add(maxY);
            settingsStack.Children.Add(yAxisGrid);
        }

        _bodyContent.Children.Add(WrapCard(settingsStack));

        // Samples card.
        var samplesStack = new StackPanel { Spacing = 6 };
        var hdr = new DockPanel();
        var title = new TextBlock { Text = $"Samples ({_doc.Samples.Count})", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var addBtn = new ArcButton { Content = "+ Add Sample", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        addBtn.Click += (_, _) =>
        {
            var t = _doc.Samples.Count == 0 ? _doc.MinX : Math.Clamp(_canvas.PreviewX, _doc.MinX, _doc.MaxX);
            var y = _doc.Dimension == BlendSpaceDimension.TwoD ? Math.Clamp(_canvas.PreviewY, _doc.MinY, _doc.MaxY) : 0.0f;
            _doc.Samples.Add(new BlendSpaceSampleEntry { ClipName = $"Sample_{_doc.Samples.Count + 1}", X = MathF.Round(t, 2), Y = MathF.Round(y, 2), RateScale = 1.0f });
            _selectedSampleIndex = _doc.Samples.Count - 1;
            UpdateDirtyState();
            RebuildBody();
        };
        DockPanel.SetDock(addBtn, global::Avalonia.Controls.Dock.Right);
        hdr.Children.Add(addBtn);
        hdr.Children.Add(title);
        samplesStack.Children.Add(hdr);

        for (var i = 0; i < _doc.Samples.Count; i++)
        {
            var idx = i;
            var s = _doc.Samples[idx];
            var coords = _doc.Dimension == BlendSpaceDimension.OneD ? $"X={s.X:F2}" : $"({s.X:F2}, {s.Y:F2})";
            var label = $"{(string.IsNullOrWhiteSpace(s.ClipName) ? $"Sample {idx}" : s.ClipName)}   {coords}   rate={s.RateScale:F2}x";

            var row = new DockPanel();
            var selBtn = new ArcButton
            {
                Content = label,
                Variant = idx == _selectedSampleIndex ? ButtonVariant.Primary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            selBtn.Click += (_, _) => { _selectedSampleIndex = idx; RebuildBody(); };

            var delBtn = new ArcButton { Content = "X", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Width = 28 };
            delBtn.Click += (_, _) =>
            {
                _doc.Samples.RemoveAt(idx);
                _selectedSampleIndex = Math.Min(_selectedSampleIndex, _doc.Samples.Count - 1);
                UpdateDirtyState();
                RebuildBody();
            };

            DockPanel.SetDock(delBtn, global::Avalonia.Controls.Dock.Right);
            row.Children.Add(delBtn);
            row.Children.Add(selBtn);
            samplesStack.Children.Add(row);
        }

        if (_selectedSampleIndex >= 0 && _selectedSampleIndex < _doc.Samples.Count)
        {
            var s = _doc.Samples[_selectedSampleIndex];
            samplesStack.Children.Add(new Separator());

            var picker = new AssetPickerControl
            {
                Workspace = _workspace,
                ExpectedAssetType = AssetType.AnimationClip,
                SelectedGuid = s.ClipGuid,
            };
            picker.AssetChanged += guid =>
            {
                s.ClipGuid = guid;
                if (guid != Guid.Empty && _workspace.AssetCatalog != null && _workspace.AssetCatalog.TryGetByGuid(guid, out var entry))
                {
                    s.ClipName = entry.DisplayName;
                }
                UpdateDirtyState();
                RebuildBody();
            };

            samplesStack.Children.Add(CreateRow("Animation Clip", picker));
            samplesStack.Children.Add(CreateRow("Display Label", CreateInput(s.ClipName, v => { s.ClipName = v; UpdateDirtyState(); RebuildBody(); })));
            samplesStack.Children.Add(CreateRow(_doc.ParameterXName, CreateScrub("X", s.X, v => { s.X = v; UpdateDirtyState(); })));
            if (_doc.Dimension == BlendSpaceDimension.TwoD)
            {
                samplesStack.Children.Add(CreateRow(_doc.ParameterYName, CreateScrub("Y", s.Y, v => { s.Y = v; UpdateDirtyState(); })));
            }
            samplesStack.Children.Add(CreateRow("Rate Scale", CreateScrub("Rate", s.RateScale, v => { s.RateScale = MathF.Max(0.01f, v); UpdateDirtyState(); })));
            samplesStack.Children.Add(CreateRow("Sync Phase Offset", CreateScrub("Phase", s.SyncPhaseOffset, v => { s.SyncPhaseOffset = v; UpdateDirtyState(); })));
        }

        _bodyContent.Children.Add(WrapCard(samplesStack));
        UpdateHeaderAndFooter();
    }

    private static Border WrapCard(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10), Child = child };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return border;
    }

    private static Control CreateRow(string label, Control editor)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("35*,65*"), ColumnSpacing = 8 };
        var lbl = new TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(lbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(lbl);
        row.Children.Add(editor);
        return row;
    }

    private static ArcInput CreateInput(string value, Action<string> onCommitted)
    {
        var input = new ArcInput { IsLabelVisible = false, Size = ControlSize.Small, Text = value };
        input.LostFocus += (_, _) =>
        {
            var next = input.Text ?? string.Empty;
            if (!string.Equals(next, value, StringComparison.Ordinal))
            {
                onCommitted(next);
            }
        };
        return input;
    }

    private static ScrubInput CreateScrub(string label, float value, Action<float> onChanged)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Label = label,
            Step = 0.05,
            FineStep = 0.005,
            CoarseStep = 0.5,
            Precision = 3,
            Value = value,
        };
        scrub.ValueChanged += (_, e) =>
        {
            if (e.ChangeSource != ScrubInputChangeSource.Programmatic)
            {
                onChanged((float)e.NewValue);
            }
        };
        return scrub;
    }
}
