using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.Graphics.Core;
using System.Globalization;
using System.Numerics;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;

namespace Ghost.Studio.Drawer;

[CustomPropertyDrawer(typeof(RenderingLayerMask))]
public class RenderingLayerMaskDrawer : PropertyDrawer
{
    private static RenderingLayerMask ReadLayerMask(object? raw)
    {
        return raw is RenderingLayerMask mask ? mask : RenderingLayerMask.All;
    }

    private static string FormatLayerMaskSummary(RenderingLayerMask mask)
    {
        var raw = (uint)mask;
        if (raw == 0)
        {
            return "Nothing";
        }

        if (raw == uint.MaxValue)
        {
            return "Everything";
        }

        var count = BitOperations.PopCount(raw);
        if (count == 1)
        {
            var bit = BitOperations.TrailingZeroCount(raw);
            return bit == 0 ? "Default (0)" : $"Layer {bit}";
        }

        if (count <= 2)
        {
            var parts = new List<string>(2);
            for (var bit = 0; bit < 32; bit++)
            {
                if ((raw & (1u << bit)) != 0)
                {
                    parts.Add(bit == 0 ? "Default" : $"L{bit}");
                }
            }

            return string.Join(", ", parts);
        }

        return $"Mixed ({count} layers)";
    }

    public override Control Draw(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, List<Action> liveRefreshers)
    {
        var summaryText = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chevronGlyph = new ArcGlyph
        {
            Data = ArcIcons.ChevronDown,
            Size = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        ArcTokens.Bind(chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var buttonContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetColumn(summaryText, 0);
        Grid.SetColumn(chevronGlyph, 1);
        buttonContent.Children.Add(summaryText);
        buttonContent.Children.Add(chevronGlyph);

        var triggerBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = buttonContent,
        };

        void UpdateSummary()
        {
            var mask = ReadLayerMask(getter());
            summaryText.Text = FormatLayerMaskSummary(mask);
            ToolTip.SetTip(triggerBtn, $"Bitmask: 0x{(uint)mask:X8}");
        }

        UpdateSummary();

        var layerChecks = new Checkbox[32];
        var suppressChecks = false;
        var hexReadout = new TextBlock
        {
            FontSize = 11,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(hexReadout, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        void SyncPopoverState()
        {
            suppressChecks = true;
            var raw = (uint)ReadLayerMask(getter());
            hexReadout.Text = $"0x{raw:X8}";
            for (var bit = 0; bit < 32; bit++)
            {
                layerChecks[bit].IsChecked = (raw & (1u << bit)) != 0;
            }

            suppressChecks = false;
        }

        var titleText = new TextBlock { Text = "Rendering Layers", FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var allBtn = new ArcButton { Content = "Everything", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };
        var noneBtn = new ArcButton { Content = "Nothing", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };

        allBtn.Click += (_, _) =>
        {
            var oldMask = ReadLayerMask(getter());
            if (oldMask != RenderingLayerMask.All)
            {
                commitChange(oldMask, RenderingLayerMask.All);
                UpdateSummary();
                SyncPopoverState();
            }
        };

        noneBtn.Click += (_, _) =>
        {
            var oldMask = ReadLayerMask(getter());
            if (oldMask != RenderingLayerMask.Empty)
            {
                commitChange(oldMask, RenderingLayerMask.Empty);
                UpdateSummary();
                SyncPopoverState();
            }
        };

        var headerBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 4,
        };
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(allBtn, 1);
        Grid.SetColumn(noneBtn, 2);
        headerBar.Children.Add(titleText);
        headerBar.Children.Add(allBtn);
        headerBar.Children.Add(noneBtn);

        var layerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            ColumnSpacing = 6,
            RowSpacing = 2,
        };
        for (var r = 0; r < 8; r++)
        {
            layerGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        for (var bit = 0; bit < 32; bit++)
        {
            var bitIdx = bit;
            var cb = new Checkbox
            {
                Content = bitIdx == 0 ? "0*" : bitIdx.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                MinHeight = 22,
            };
            if (bitIdx == 0)
            {
                ToolTip.SetTip(cb, "Layer 0 (Default)");
            }

            cb.IsCheckedChanged += (_, _) =>
            {
                if (suppressChecks)
                {
                    return;
                }

                var oldMask = ReadLayerMask(getter());
                var raw = (uint)oldMask;
                var nextRaw = cb.IsChecked == true ? (raw | (1u << bitIdx)) : (raw & ~(1u << bitIdx));
                var nextMask = new RenderingLayerMask(nextRaw);
                if (oldMask != nextMask)
                {
                    commitChange(oldMask, nextMask);
                    UpdateSummary();
                    hexReadout.Text = $"0x{nextRaw:X8}";
                }
            };

            layerChecks[bitIdx] = cb;
            Grid.SetRow(cb, bitIdx % 8);
            Grid.SetColumn(cb, bitIdx / 8);
            layerGrid.Children.Add(cb);
        }

        var divider = new Border { Height = 1, Margin = new Thickness(0, 2) };
        ArcTokens.Bind(divider, Border.BackgroundProperty, ArcDesignTokenKind.BorderSubtle);

        var footerBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var hintText = new TextBlock { Text = "* Layer 0 = Default", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(hintText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        Grid.SetColumn(hintText, 0);
        Grid.SetColumn(hexReadout, 1);
        footerBar.Children.Add(hintText);
        footerBar.Children.Add(hexReadout);

        var popBody = new StackPanel { Width = 264, Spacing = 6, Margin = new Thickness(4) };
        popBody.Children.Add(headerBar);
        popBody.Children.Add(divider);
        popBody.Children.Add(layerGrid);
        popBody.Children.Add(footerBar);

        var popover = new Popover
        {
            Placement = PopoverPlacement.Bottom,
            Alignment = PopoverAlignment.End,
            TriggerMode = PopoverTriggerMode.Manual,
            Content = popBody,
        };
        Popover.SetAttach(triggerBtn, popover);
        triggerBtn.Click += (_, _) =>
        {
            SyncPopoverState();
            popover.IsOpen = !popover.IsOpen;
        };

        liveRefreshers.Add(() =>
        {
            UpdateSummary();
            if (popover.IsOpen)
            {
                SyncPopoverState();
            }
        });

        return triggerBtn;
    }
}