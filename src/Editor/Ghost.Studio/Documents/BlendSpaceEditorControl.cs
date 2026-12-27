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
/// Updates selected sample coordinates in-place during canvas drag without rebuilding the UI tree.
/// </summary>
public sealed class BlendSpaceEditorControl : AssetDocumentEditorBase
{
    private readonly TextBlock _previewWeightsText;
    private readonly BlendSpaceCanvas _canvas;
    private readonly StackPanel _bodyContent;

    private BlendSpaceDocument _doc = new();
    private int _selectedSampleIndex = -1;
    private ScrubInput? _selectedXScrub;
    private ScrubInput? _selectedYScrub;
    private readonly List<ArcButton> _sampleRowButtons = new();

    public BlendSpaceEditorControl(string assetPath, StudioWorkspaceContext workspace)
        : base(assetPath, workspace)
    {
        _previewWeightsText = new TextBlock
        {
            FontSize = 11.5,
            FontFamily = MonoFont,
            Margin = new Thickness(12, 6, 12, 4),
        };
        ArcTokens.Bind(_previewWeightsText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Accent);

        _canvas = new BlendSpaceCanvas { Margin = new Thickness(12, 0, 12, 8) };
        _canvas.SampleSelected += idx =>
        {
            _selectedSampleIndex = idx;
            RebuildBody();
        };
        _canvas.SampleMoved += (idx, newX, newY) =>
        {
            // Update selected sample scrubs and row text in-place instead of rebuilding the UI tree on every pointer move.
            if (idx == _selectedSampleIndex)
            {
                if (_selectedXScrub != null)
                {
                    _selectedXScrub.Value = newX;
                }
                if (_selectedYScrub != null)
                {
                    _selectedYScrub.Value = newY;
                }
            }
            if ((uint)idx < (uint)_sampleRowButtons.Count && idx < _doc.Samples.Count)
            {
                _sampleRowButtons[idx].Content = FormatSampleRowLabel(idx, _doc.Samples[idx]);
            }
            MarkDirty();
        };
        _canvas.PreviewWeightsUpdated += text => _previewWeightsText.Text = text;

        _bodyContent = new StackPanel { Spacing = 10, Margin = new Thickness(12, 0, 12, 12) };
        var bodyScroll = new ScrollViewer
        {
            Content = _bodyContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var mainDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(HeaderChrome, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(FooterChrome, global::Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(_previewWeightsText, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(_canvas, global::Avalonia.Controls.Dock.Top);
        mainDock.Children.Add(HeaderChrome);
        mainDock.Children.Add(FooterChrome);
        mainDock.Children.Add(_previewWeightsText);
        mainDock.Children.Add(_canvas);
        mainDock.Children.Add(bodyScroll);

        Content = mainDock;

        LoadFromDisk();
        RebuildBody();
    }

    public override bool Save()
    {
        try
        {
            var json = _doc.ToJson();
            _workspace.FileWatcher?.SuppressPath(_assetPath);
            File.WriteAllText(_assetPath, json);
            ClearDirty($"Saved '{Path.GetFileName(_assetPath)}'.");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save BlendSpace '{_assetPath}': {ex.Message}");
            StatusMessage = $"Save failed: {ex.Message}";
            return false;
        }
    }

    public override void Revert()
    {
        LoadFromDisk();
        StatusMessage = "Reverted unsaved changes.";
        RebuildBody();
    }

    protected override string GetDefaultStatusText()
    {
        return "Drag sample dots to move them; click empty space (or Shift+Drag) to scrub live blend weights.";
    }

    protected override void UpdateHeaderAndFooter()
    {
        HeaderTitle.Text = $"{_doc.Name}  ({_doc.Dimension})";
        base.UpdateHeaderAndFooter();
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
        _selectedSampleIndex = _doc.Samples.Count > 0 ? 0 : -1;
        ClearDirty();
    }

    private string FormatSampleRowLabel(int idx, BlendSpaceSampleEntry s)
    {
        var coords = _doc.Dimension == BlendSpaceDimension.OneD ? $"X={s.X:F2}" : $"({s.X:F2}, {s.Y:F2})";
        return $"{(string.IsNullOrWhiteSpace(s.ClipName) ? $"Sample {idx}" : s.ClipName)}   {coords}   rate={s.RateScale:F2}x";
    }

    private void NotifyDocMutated(bool refreshCanvas = true)
    {
        MarkDirty();
        if (refreshCanvas)
        {
            _canvas.Bind(_doc, _selectedSampleIndex);
        }
    }

    private void RebuildBody()
    {
        _bodyContent.Children.Clear();
        _sampleRowButtons.Clear();
        _selectedXScrub = null;
        _selectedYScrub = null;
        _canvas.Bind(_doc, _selectedSampleIndex);

        // Axis & Mode settings card.
        var settingsStack = new StackPanel { Spacing = 6 };
        var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var btn1D = new ArcButton { Content = "1D BlendSpace", Variant = _doc.Dimension == BlendSpaceDimension.OneD ? ButtonVariant.Primary : ButtonVariant.Secondary, Size = ControlSize.Small };
        var btn2D = new ArcButton { Content = "2D BlendSpace (Delaunay)", Variant = _doc.Dimension == BlendSpaceDimension.TwoD ? ButtonVariant.Primary : ButtonVariant.Secondary, Size = ControlSize.Small };
        btn1D.Click += (_, _) => { _doc.Dimension = BlendSpaceDimension.OneD; NotifyDocMutated(false); RebuildBody(); };
        btn2D.Click += (_, _) => { _doc.Dimension = BlendSpaceDimension.TwoD; NotifyDocMutated(false); RebuildBody(); };
        dimRow.Children.Add(btn1D);
        dimRow.Children.Add(btn2D);
        settingsStack.Children.Add(dimRow);

        var xAxisGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("34*,33*,33*"), ColumnSpacing = 8 };
        var paramX = CreateInput(_doc.ParameterXName, v => { _doc.ParameterXName = v; NotifyDocMutated(); });
        var minX = CreateScrub("Min X", _doc.MinX, v => { _doc.MinX = v; NotifyDocMutated(); });
        var maxX = CreateScrub("Max X", _doc.MaxX, v => { _doc.MaxX = v; NotifyDocMutated(); });
        Grid.SetColumn(paramX, 0); Grid.SetColumn(minX, 1); Grid.SetColumn(maxX, 2);
        xAxisGrid.Children.Add(paramX); xAxisGrid.Children.Add(minX); xAxisGrid.Children.Add(maxX);
        settingsStack.Children.Add(xAxisGrid);

        if (_doc.Dimension == BlendSpaceDimension.TwoD)
        {
            var yAxisGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("34*,33*,33*"), ColumnSpacing = 8 };
            var paramY = CreateInput(_doc.ParameterYName, v => { _doc.ParameterYName = v; NotifyDocMutated(); });
            var minY = CreateScrub("Min Y", _doc.MinY, v => { _doc.MinY = v; NotifyDocMutated(); });
            var maxY = CreateScrub("Max Y", _doc.MaxY, v => { _doc.MaxY = v; NotifyDocMutated(); });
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
            NotifyDocMutated(false);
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
            var row = new DockPanel();
            var selBtn = new ArcButton
            {
                Content = FormatSampleRowLabel(idx, s),
                Variant = idx == _selectedSampleIndex ? ButtonVariant.Primary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            selBtn.Click += (_, _) => { _selectedSampleIndex = idx; RebuildBody(); };
            _sampleRowButtons.Add(selBtn);

            var delBtn = new ArcButton { Content = "X", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Width = 28 };
            delBtn.Click += (_, _) =>
            {
                _doc.Samples.RemoveAt(idx);
                _selectedSampleIndex = Math.Min(_selectedSampleIndex, _doc.Samples.Count - 1);
                NotifyDocMutated(false);
                RebuildBody();
            };

            DockPanel.SetDock(delBtn, global::Avalonia.Controls.Dock.Right);
            row.Children.Add(delBtn);
            row.Children.Add(selBtn);
            samplesStack.Children.Add(row);
        }

        if (_selectedSampleIndex >= 0 && _selectedSampleIndex < _doc.Samples.Count)
        {
            var selIdx = _selectedSampleIndex;
            var s = _doc.Samples[selIdx];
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
                NotifyDocMutated(false);
                RebuildBody();
            };

            samplesStack.Children.Add(CreateRow("Animation Clip", picker));
            samplesStack.Children.Add(CreateRow("Display Label", CreateInput(s.ClipName, v => { s.ClipName = v; NotifyDocMutated(false); RebuildBody(); })));

            _selectedXScrub = CreateScrub("X", s.X, v =>
            {
                s.X = v;
                if ((uint)selIdx < (uint)_sampleRowButtons.Count)
                {
                    _sampleRowButtons[selIdx].Content = FormatSampleRowLabel(selIdx, s);
                }
                NotifyDocMutated();
            });
            samplesStack.Children.Add(CreateRow(_doc.ParameterXName, _selectedXScrub));

            if (_doc.Dimension == BlendSpaceDimension.TwoD)
            {
                _selectedYScrub = CreateScrub("Y", s.Y, v =>
                {
                    s.Y = v;
                    if ((uint)selIdx < (uint)_sampleRowButtons.Count)
                    {
                        _sampleRowButtons[selIdx].Content = FormatSampleRowLabel(selIdx, s);
                    }
                    NotifyDocMutated();
                });
                samplesStack.Children.Add(CreateRow(_doc.ParameterYName, _selectedYScrub));
            }

            samplesStack.Children.Add(CreateRow("Rate Scale", CreateScrub("Rate", s.RateScale, v =>
            {
                s.RateScale = MathF.Max(0.01f, v);
                if ((uint)selIdx < (uint)_sampleRowButtons.Count)
                {
                    _sampleRowButtons[selIdx].Content = FormatSampleRowLabel(selIdx, s);
                }
                NotifyDocMutated(false);
            })));
            samplesStack.Children.Add(CreateRow("Sync Phase Offset", CreateScrub("Phase", s.SyncPhaseOffset, v =>
            {
                s.SyncPhaseOffset = v;
                NotifyDocMutated(false);
            })));
        }

        _bodyContent.Children.Add(WrapCard(samplesStack));
        UpdateHeaderAndFooter();
    }
}
