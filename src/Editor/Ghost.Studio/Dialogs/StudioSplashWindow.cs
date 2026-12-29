using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Dialogs;

/// <summary>
/// Compact Arc splash window shown during project launch, switch, or assembly reload so the user
/// always sees clear progress instead of the editor disappearing silently.
/// </summary>
public sealed class StudioSplashWindow : Window
{
    private readonly TextBlock _titleText;
    private readonly TextBlock _statusText;

    public StudioSplashWindow(string title, string initialStatus)
    {
        Title = title;
        Width = 420;
        Height = 148;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;

        var eyebrow = new TextBlock
        {
            Text = "GHOSTENGINE STUDIO",
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = 0.9,
        };
        ArcTokens.Bind(eyebrow, TextBlock.ForegroundProperty, ArcDesignTokenKind.Accent);

        _titleText = new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(_titleText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        _statusText = new TextBlock
        {
            Text = initialStatus,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(_statusText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var progress = new ProgressBar
        {
            IsIndeterminate = true,
            Height = 3,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var card = new Border
        {
            Padding = new Thickness(24, 20),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { eyebrow, _titleText, _statusText, progress },
            },
        };
        ArcTokens.Bind(card, Border.BackgroundProperty, ArcDesignTokenKind.Surface);
        ArcTokens.Bind(card, Border.BorderBrushProperty, ArcDesignTokenKind.Border);

        Content = card;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);
    }

    public void UpdateStatus(string status)
    {
        _statusText.Text = status;
    }

    public void UpdateHeading(string title, string status)
    {
        _titleText.Text = title;
        _statusText.Text = status;
    }
}
