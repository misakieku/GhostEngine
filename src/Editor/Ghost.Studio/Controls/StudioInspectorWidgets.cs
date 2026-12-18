using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Text;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Primitives;

namespace Ghost.Studio.Controls;

/// <summary>
/// Shared modern Arc widgets and typography helpers used across Inspector, Asset Import Settings, and Material Editor.
/// </summary>
internal static class StudioInspectorWidgets
{
    public static readonly Color AxisXColor = Color.Parse("#E5534B");
    public static readonly Color AxisYColor = Color.Parse("#57AB5A");
    public static readonly Color AxisZColor = Color.Parse("#539BF5");
    public static readonly Color AxisWColor = Color.Parse("#9EA7B3");

    /// <summary>
    /// Configures an <see cref="ArcButton"/> hosting a <see cref="TextBlock"/> pill label so long names clip and
    /// ellipsize cleanly inside the button border instead of overflowing via <see cref="SpringSizeDecorator"/>.
    /// </summary>
    public static void ConfigureEllipsisPillButton(ArcButton button, TextBlock labelText)
    {
        labelText.TextTrimming = TextTrimming.CharacterEllipsis;
        labelText.HorizontalAlignment = HorizontalAlignment.Stretch;

        button.MinWidth = 0;
        button.ClipToBounds = true;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;

        button.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<SpringSizeDecorator>("PART_LabelSlot") is { } labelSlot)
            {
                labelSlot.CapsToAvailable = true;
            }

            if (e.NameScope.Find<Border>("PART_Frame") is { } frame)
            {
                frame.ClipToBounds = true;
            }
        };
    }

    public static ArcButton CreateRegexToggleButton(bool initialEnabled, Action<bool> onToggled)
    {
        var state = initialEnabled;
        var btn = new ArcButton
        {
            Content = ".*",
            Variant = state ? ButtonVariant.Primary : ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Width = 28,
            Height = 24,
            Padding = new Thickness(0),
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, "Use Regular Expression (or wrap query in /pattern/)");
        btn.Click += (_, _) =>
        {
            state = !state;
            btn.Variant = state ? ButtonVariant.Primary : ButtonVariant.Secondary;
            onToggled(state);
        };
        return btn;
    }

    public static ArcColorPicker CreateCompactColorPicker(Color initialColor)
    {
        var picker = new ArcColorPicker
        {
            Size = ControlSize.Small,
            Label = null,
            Color = initialColor,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        picker.Classes.Add("compact-swatch");
        return picker;
    }

    public static Control CreateVectorOrColorRow(float[] values, string[] labels, bool isColor, bool hasAlpha, Action<float[]> onChanged, bool isHdr = false, bool showAlphaChannel = true, bool isByteColor = false, bool isDelayed = false)
    {
        var axisColors = new[] { AxisXColor, AxisYColor, AxisZColor, AxisWColor };
        var effectiveHasAlpha = hasAlpha && (!isColor || showAlphaChannel);
        var channelCount = isColor ? (effectiveHasAlpha ? Math.Min(4, values.Length) : Math.Min(3, values.Length)) : labels.Length;
        var effectiveLabels = isColor ? (channelCount >= 4 ? new[] { "R", "G", "B", "A" } : new[] { "R", "G", "B" }) : labels;

        var vectorGrid = new Grid { ColumnSpacing = 4 };
        var scrubs = new ScrubInput[channelCount];
        for (var i = 0; i < channelCount; i++)
        {
            vectorGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var idx = i;
            var scrub = new ScrubInput
            {
                Size = ControlSize.Small,
                Minimum = isColor ? 0.0 : double.NegativeInfinity,
                Maximum = isColor && !isHdr ? (isByteColor ? 255.0 : 1.0) : double.PositiveInfinity,
                Step = isByteColor ? 1.0 : 0.05,
                FineStep = isByteColor ? 1.0 : 0.005,
                CoarseStep = isByteColor ? 10.0 : 0.5,
                Precision = isByteColor ? 0 : 3,
                PixelsPerStep = isByteColor ? 4 : 2,
                Value = values[idx],
                Label = CreateAxisHandleContent(effectiveLabels[idx], axisColors[idx]),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            if (isDelayed)
            {
                scrub.ValueCommitted += (_, e) =>
                {
                    values[idx] = (float)e.NewValue;
                    onChanged(values);
                };
            }
            else
            {
                scrub.ValueChanged += (_, e) =>
                {
                    if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
                    {
                        return;
                    }

                    values[idx] = (float)e.NewValue;
                    onChanged(values);
                };
            }

            scrubs[idx] = scrub;
            Grid.SetColumn(scrub, idx);
            vectorGrid.Children.Add(scrub);
        }

        if (!isColor)
        {
            return vectorGrid;
        }

        var scaleToByte = isByteColor ? 1.0f : 255.0f;
        var scaleFromByte = isByteColor ? 1.0f : (1.0f / 255.0f);

        Color ReadColor() => Color.FromArgb(
            effectiveHasAlpha && values.Length >= 4 ? (byte)Math.Clamp(MathF.Round(values[3] * scaleToByte), 0.0f, 255.0f) : (byte)255,
            (byte)Math.Clamp(MathF.Round(values[0] * scaleToByte), 0.0f, 255.0f),
            (byte)Math.Clamp(MathF.Round(values[1] * scaleToByte), 0.0f, 255.0f),
            (byte)Math.Clamp(MathF.Round(values[2] * scaleToByte), 0.0f, 255.0f));

        var colorPicker = CreateCompactColorPicker(ReadColor());
        void UpdateSwatchTooltip()
        {
            var hdrActive = isHdr && !isByteColor && (values[0] > 1.0f || values[1] > 1.0f || values[2] > 1.0f || (effectiveHasAlpha && values.Length >= 4 && values[3] > 1.0f));
            ToolTip.SetTip(colorPicker, hdrActive ? $"{colorPicker.HexValue} (HDR)" : colorPicker.HexValue);
        }

        UpdateSwatchTooltip();
        var suppressPicker = false;

        colorPicker.ColorChanged += (_, e) =>
        {
            if (suppressPicker)
            {
                return;
            }

            values[0] = e.NewColor.R * scaleFromByte;
            values[1] = e.NewColor.G * scaleFromByte;
            values[2] = e.NewColor.B * scaleFromByte;
            if (effectiveHasAlpha && values.Length >= 4)
            {
                values[3] = e.NewColor.A * scaleFromByte;
            }

            for (var k = 0; k < scrubs.Length; k++)
            {
                scrubs[k].Value = values[k];
            }

            UpdateSwatchTooltip();
            onChanged(values);
        };

        for (var i = 0; i < scrubs.Length; i++)
        {
            scrubs[i].ValueChanged += (_, e) =>
            {
                if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
                {
                    return;
                }

                if (isDelayed)
                {
                    return;
                }

                suppressPicker = true;
                colorPicker.Color = ReadColor();
                suppressPicker = false;
                UpdateSwatchTooltip();
            };
            if (isDelayed)
            {
                scrubs[i].ValueCommitted += (_, _) =>
                {
                    suppressPicker = true;
                    colorPicker.Color = ReadColor();
                    suppressPicker = false;
                    UpdateSwatchTooltip();
                };
            }
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(vectorGrid, 0);
        Grid.SetColumn(colorPicker, 1);
        row.Children.Add(vectorGrid);
        row.Children.Add(colorPicker);
        return row;
    }

    public static Control CreateBoundedSliderControl(double initialValue, double min, double max, bool isInteger, bool isDelayed, double? resetValue, Action<double> applyLive, Action<double, double> commitChange, Action<Action>? registerLiveRefresher = null, Func<double>? externalGetter = null)
    {
        var span = max - min;
        var step = isInteger ? 1.0 : Math.Max(0.0001, span / 200.0);
        var clampedInit = Math.Clamp(isInteger ? Math.Round(initialValue) : initialValue, min, max);

        var slider = new ArcSlider
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            Value = clampedInit,
            IsValueVisible = false,
            ThumbDiameter = 14,
            TrackThickness = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = min,
            Maximum = max,
            Step = step,
            FineStep = isInteger ? 1.0 : step * 0.1,
            CoarseStep = step * 10.0,
            Precision = isInteger ? 0 : 4,
            PixelsPerStep = isInteger ? 4 : 2,
            Value = clampedInit,
            ResetValue = resetValue,
            Label = CreateAxisHandleContent(null, null),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var updating = false;
        var sliderDragStart = clampedInit;
        var hasSliderDragStart = false;

        slider.AddHandler(InputElement.PointerPressedEvent, (_, _) =>
        {
            sliderDragStart = Math.Clamp(isInteger ? Math.Round(slider.Value) : slider.Value, min, max);
            hasSliderDragStart = true;
        }, RoutingStrategies.Tunnel);

        slider.PropertyChanged += (_, a) =>
        {
            if (updating || a.Property != RangeBase.ValueProperty)
            {
                return;
            }

            updating = true;
            var val = Math.Clamp(isInteger ? Math.Round(slider.Value) : slider.Value, min, max);
            scrub.Value = val;
            if (!isDelayed)
            {
                applyLive(val);
            }
            updating = false;
        };

        slider.ValueCommitted += (_, e) =>
        {
            if (updating)
            {
                return;
            }

            var endVal = Math.Clamp(isInteger ? Math.Round(e.Value) : e.Value, min, max);
            var startVal = hasSliderDragStart ? sliderDragStart : clampedInit;
            hasSliderDragStart = false;
            sliderDragStart = endVal;
            if (Math.Abs(endVal - startVal) > 1e-6 || isDelayed)
            {
                commitChange(startVal, endVal);
            }
        };

        scrub.ValueChanged += (_, e) =>
        {
            if (updating || e.ChangeSource == ScrubInputChangeSource.Programmatic)
            {
                return;
            }

            updating = true;
            var val = Math.Clamp(isInteger ? Math.Round(e.NewValue) : e.NewValue, min, max);
            slider.Value = val;
            if (!isDelayed)
            {
                applyLive(val);
            }
            updating = false;
        };

        scrub.ValueCommitted += (_, e) =>
        {
            if (updating)
            {
                return;
            }

            var oldVal = Math.Clamp(isInteger ? Math.Round(e.OldValue) : e.OldValue, min, max);
            var newVal = Math.Clamp(isInteger ? Math.Round(e.NewValue) : e.NewValue, min, max);
            sliderDragStart = newVal;
            if (Math.Abs(newVal - oldVal) > 1e-6 || isDelayed)
            {
                commitChange(oldVal, newVal);
            }
        };

        if (registerLiveRefresher != null && externalGetter != null)
        {
            registerLiveRefresher(() =>
            {
                if (scrub.IsScrubbing || scrub.IsKeyboardFocusWithin || hasSliderDragStart)
                {
                    return;
                }

                var next = Math.Clamp(isInteger ? Math.Round(externalGetter()) : externalGetter(), min, max);
                if (Math.Abs(scrub.Value - next) > 1e-5)
                {
                    updating = true;
                    scrub.Value = next;
                    slider.Value = next;
                    updating = false;
                }
            });
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,84"), ColumnSpacing = 8 };
        Grid.SetColumn(slider, 0);
        Grid.SetColumn(scrub, 1);
        grid.Children.Add(slider);
        grid.Children.Add(scrub);
        return grid;
    }

    public static object CreateAxisHandleContent(string? axisLabel, Color? axisColor)
    {
        if (string.IsNullOrEmpty(axisLabel))
        {
            var grip = new ArcGlyph
            {
                Data = ArcIcons.GripVertical,
                Size = 11,
                Opacity = 0.5,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            ArcTokens.Bind(grip, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            return grip;
        }

        var color = axisColor ?? Colors.Gray;
        var brush = new SolidColorBrush(color);

        var accentBar = new Border
        {
            Width = 2,
            Height = 12,
            CornerRadius = new CornerRadius(1),
            Background = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var text = new TextBlock
        {
            Text = axisLabel,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(accentBar);
        panel.Children.Add(text);
        return panel;
    }

    public static Border CreateFlatCollapsibleSection(string title, Control body, Geometry? icon, ArcDesignTokenKind iconToken, bool isExpanded, Action<bool>? onToggled)
    {
        var chevronGlyph = new ArcGlyph
        {
            Data = isExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var titleArea = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleArea.Children.Add(chevronGlyph);

        if (icon != null)
        {
            var iconGlyph = new ArcGlyph
            {
                Data = icon,
                Size = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(iconGlyph, ArcGlyph.ForegroundProperty, iconToken);
            titleArea.Children.Add(iconGlyph);
        }

        titleArea.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var headerBorder = new Border
        {
            Padding = new Thickness(10, 5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = titleArea,
        };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        headerBorder.PointerEntered += (_, _) => ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        headerBorder.PointerExited += (_, _) => ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);

        body.IsVisible = isExpanded;

        headerBorder.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(headerBorder).Properties.IsRightButtonPressed)
            {
                return;
            }

            isExpanded = !isExpanded;
            body.IsVisible = isExpanded;
            chevronGlyph.Data = isExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight;
            onToggled?.Invoke(isExpanded);
            e.Handled = true;
        };

        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(headerBorder);
        stack.Children.Add(body);

        var sectionBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = stack,
        };
        ArcTokens.Bind(sectionBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return sectionBorder;
    }

    public static TextBlock CreateGroupHeader(string groupName, Thickness margin)
    {
        var label = new TextBlock
        {
            Text = HumanizeIdentifier(groupName).ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = 0.5,
            Margin = margin,
        };
        ArcTokens.Bind(label, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        return label;
    }

    public static string HumanizeIdentifier(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length + 6);
        var start = raw.StartsWith('_') ? 1 : 0;
        var prevWasSpace = true;

        for (var i = start; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '_')
            {
                if (!prevWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }

                continue;
            }

            var prev = i > start ? raw[i - 1] : '\0';
            var next = i + 1 < raw.Length ? raw[i + 1] : '\0';

            if (!prevWasSpace && i > start)
            {
                if (char.IsUpper(c) && (char.IsLower(prev) || (char.IsUpper(prev) && char.IsLower(next))))
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
                else if (char.IsDigit(c) && char.IsLetter(prev))
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
            }

            sb.Append(prevWasSpace ? char.ToUpperInvariant(c) : c);
            prevWasSpace = false;
        }

        return sb.ToString();
    }
}
