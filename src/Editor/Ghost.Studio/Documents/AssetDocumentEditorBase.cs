using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.Studio.Services;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

/// <summary>
/// Shared base class for file-backed Studio asset document editors (<c>.gblend</c>, <c>.gretarget</c>, rigged <c>.fbx</c> animation tabs).
/// Provides consistent themed header/footer chrome, explicit dirty tracking without reflection serialization, and reusable form builders.
/// </summary>
public abstract class AssetDocumentEditorBase : UserControl, IAssetDocumentTab
{
    protected static readonly FontFamily MonoFont = new("JetBrainsMono NFM, Consolas, Monospace");

    protected readonly string _assetPath;
    protected readonly StudioWorkspaceContext _workspace;
    protected readonly TextBlock HeaderTitle;
    protected readonly TextBlock HeaderPath;
    protected readonly StackPanel HeaderExtraPanel;
    protected readonly StackPanel FooterButtonsPanel;
    protected readonly ArcButton RevertButton;
    protected readonly ArcButton SaveButton;
    protected readonly TextBlock StatusText;

    private bool _isDirty;
    private string _statusMessage = string.Empty;

    public string AssetPath => _assetPath;
    public virtual string DisplayTitle => Path.GetFileName(_assetPath);
    public bool IsDirty => _isDirty;

    public event Action? DirtyStateChanged;

    protected string StatusMessage
    {
        get => _statusMessage;
        set
        {
            _statusMessage = value ?? string.Empty;
            UpdateHeaderAndFooter();
        }
    }

    protected AssetDocumentEditorBase(string assetPath, StudioWorkspaceContext workspace, ButtonVariant saveButtonVariant = ButtonVariant.Primary)
    {
        _assetPath = Path.GetFullPath(assetPath);
        _workspace = workspace;

        HeaderTitle = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        HeaderPath = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(HeaderPath, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        HeaderExtraPanel = new StackPanel { Spacing = 2 };

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(HeaderTitle);
        headerStack.Children.Add(HeaderPath);
        headerStack.Children.Add(HeaderExtraPanel);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        RevertButton = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        RevertButton.Click += (_, _) => Revert();

        SaveButton = new ArcButton { Content = "Save", Variant = saveButtonVariant, Size = ControlSize.Small };
        SaveButton.Click += (_, _) => Save();

        FooterButtonsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        FooterButtonsPanel.Children.Add(RevertButton);
        FooterButtonsPanel.Children.Add(SaveButton);

        StatusText = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(StatusText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var footerStack = new StackPanel { Spacing = 4, Margin = new Thickness(12, 8) };
        footerStack.Children.Add(FooterButtonsPanel);
        footerStack.Children.Add(StatusText);

        var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerStack };
        ArcTokens.Bind(footerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(footerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        HeaderChrome = headerBorder;
        FooterChrome = footerBorder;

        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);
    }

    protected Border HeaderChrome { get; }
    protected Border FooterChrome { get; }

    public abstract bool Save();
    public abstract void Revert();

    protected void MarkDirty(string? statusMessage = null)
    {
        if (statusMessage != null)
        {
            _statusMessage = statusMessage;
        }
        SetDirtyInternal(true);
    }

    protected void ClearDirty(string? statusMessage = null)
    {
        if (statusMessage != null)
        {
            _statusMessage = statusMessage;
        }
        SetDirtyInternal(false);
    }

    private void SetDirtyInternal(bool nextDirty)
    {
        var changed = nextDirty != _isDirty;
        _isDirty = nextDirty;
        UpdateHeaderAndFooter();
        if (changed)
        {
            DirtyStateChanged?.Invoke();
        }
    }

    protected virtual void UpdateHeaderAndFooter()
    {
        HeaderPath.Text = _assetPath;
        RevertButton.IsEnabled = _isDirty;
        SaveButton.IsEnabled = _isDirty;
        StatusText.Text = string.IsNullOrEmpty(_statusMessage) ? GetDefaultStatusText() : _statusMessage;
    }

    protected virtual string GetDefaultStatusText() => _isDirty ? "Unsaved changes." : "Up to date.";

    protected static Border WrapCard(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10), Child = child };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return border;
    }

    protected static Control CreateRow(string label, Control editor, string columnSpec = "35*,65*")
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columnSpec), ColumnSpacing = 8 };
        var lbl = new TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(lbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(lbl);
        row.Children.Add(editor);
        return row;
    }

    protected static Control CreateMonoRow(string label, string value, string columnSpec = "38*,62*")
    {
        var val = new TextBlock
        {
            Text = value,
            FontSize = 11.5,
            FontFamily = MonoFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return CreateRow(label, val, columnSpec);
    }

    protected static ArcInput CreateInput(string initialValue, Action<string> onCommitted, string? placeholder = null)
    {
        var lastCommitted = initialValue;
        var input = new ArcInput
        {
            IsLabelVisible = false,
            Size = ControlSize.Small,
            Text = initialValue,
            PlaceholderText = placeholder ?? string.Empty,
        };
        input.LostFocus += (_, _) =>
        {
            var next = input.Text ?? string.Empty;
            if (!string.Equals(next, lastCommitted, StringComparison.Ordinal))
            {
                lastCommitted = next;
                onCommitted(next);
            }
        };
        return input;
    }

    protected static Control CreateTextInputRow(string label, string initialValue, Action<string> onCommitted, string columnSpec = "38*,62*", string? placeholder = null)
    {
        return CreateRow(label, CreateInput(initialValue, onCommitted, placeholder), columnSpec);
    }

    protected static ScrubInput CreateScrub(string label, float value, Action<float> onChanged, double step = 0.05, double? min = null, double? max = null)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Label = label,
            Step = step,
            FineStep = step * 0.1,
            CoarseStep = step * 10.0,
            Precision = step >= 1.0 ? 0 : 3,
            Value = value,
        };
        if (min.HasValue)
        {
            scrub.Minimum = min.Value;
        }
        if (max.HasValue)
        {
            scrub.Maximum = max.Value;
        }
        scrub.ValueChanged += (_, e) =>
        {
            if (e.ChangeSource != ScrubInputChangeSource.Programmatic)
            {
                onChanged((float)e.NewValue);
            }
        };
        return scrub;
    }

    protected static Control CreateFloatScrubRow(string label, float value, double min, double max, double step, Action<float> onChanged, string columnSpec = "38*,62*")
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = min,
            Maximum = max,
            Step = step,
            FineStep = step * 0.1,
            CoarseStep = step * 10.0,
            Precision = step >= 1.0 ? 0 : 3,
            Value = value,
        };
        scrub.ValueChanged += (_, e) =>
        {
            if (e.ChangeSource != ScrubInputChangeSource.Programmatic)
            {
                onChanged((float)e.NewValue);
            }
        };
        return CreateRow(label, scrub, columnSpec);
    }

    internal static IBrush ResolveTokenBrush(Control control, ArcDesignTokenKind token, IBrush fallback)
    {
        if (control.TryFindResource(token, control.ActualThemeVariant, out var val) && val is IBrush brush)
        {
            return brush;
        }
        if (Application.Current != null && Application.Current.TryFindResource(token, control.ActualThemeVariant, out var appVal) && appVal is IBrush appBrush)
        {
            return appBrush;
        }
        return fallback;
    }

    internal static IBrush WithAlpha(IBrush source, byte alpha)
    {
        if (source is ISolidColorBrush solid)
        {
            var c = solid.Color;
            return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        }
        return source;
    }
}
