using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Studio.Controls;
using Ghost.Studio.SDK.Editors;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using MenuEntry = TKCode.Arc.MenuEntry;

namespace Ghost.Studio.Editors;

/// <summary>
/// Custom inspector editor for <see cref="RenderVolumeDataContainer"/> override stacks.
/// </summary>
[CustomEditor(typeof(RenderVolumeDataContainer))]
public sealed class RenderVolumeDataContainerEditor : ComponentEditor
{
    public override Control BuildBody(ComponentEditorContext context)
    {
        VolumeOverridesPropertyNode? volumeProp = null;
        for (var i = 0; i < context.MatchingProperties.Count; i++)
        {
            if (context.MatchingProperties[i] is VolumeOverridesPropertyNode found)
            {
                volumeProp = found;
                break;
            }
        }

        if (volumeProp == null)
        {
            return context.DrawDefaultInspector();
        }

        var container = new StackPanel { Spacing = 8 };

        if (!HasComponentType(context.Entity, typeof(RenderVolume)))
        {
            var warnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var warnIcon = new ArcGlyph { Data = ArcIcons.TriangleAlert, Size = 13, VerticalAlignment = VerticalAlignment.Center };
            ArcTokens.Bind(warnIcon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.Warning);

            var warnText = new TextBlock
            {
                Text = "Requires a Render Volume component on this entity.",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(warnText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Warning);

            warnRow.Children.Add(warnIcon);
            warnRow.Children.Add(warnText);
            container.Children.Add(warnRow);
        }

        if (volumeProp.Overrides.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "No volume overrides added.",
                FontSize = 11.5,
                Margin = new Thickness(2, 2),
            };
            ArcTokens.Bind(emptyText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            container.Children.Add(emptyText);
        }
        else
        {
            var overridesList = new StackPanel { Spacing = 0 };
            for (var i = 0; i < volumeProp.Overrides.Count; i++)
            {
                overridesList.Children.Add(BuildVolumeOverrideSection(context, volumeProp, volumeProp.Overrides[i], isLast: i == volumeProp.Overrides.Count - 1));
            }

            var listHost = new Border
            {
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Child = overridesList,
            };
            ArcTokens.Bind(listHost, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
            ArcTokens.Bind(listHost, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
            ArcTokens.Bind(listHost, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);
            container.Children.Add(listHost);
        }

        container.Children.Add(BuildAddVolumeOverrideButton(volumeProp));
        return container;
    }

    private static Control BuildVolumeOverrideSection(ComponentEditorContext context, VolumeOverridesPropertyNode volumeProp, VolumeOverrideEntry entry, bool isLast)
    {
        var activeCount = 0;
        for (var f = 0; f < entry.Fields.Count; f++)
        {
            if (entry.Fields[f].IsOverridden)
            {
                activeCount++;
            }
        }

        var chevronGlyph = new ArcGlyph
        {
            Data = entry.IsExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight,
            Size = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var titleText = new TextBlock
        {
            Text = StudioInspectorWidgets.HumanizeIdentifier(entry.DisplayName),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var countBadge = new Badge
        {
            Size = BadgeSize.Small,
            Tone = activeCount > 0 ? BadgeTone.Info : BadgeTone.Neutral,
            Content = $"{activeCount}/{entry.Fields.Count}",
            VerticalAlignment = VerticalAlignment.Center,
        };

        var titleArea = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleArea.Children.Add(chevronGlyph);
        titleArea.Children.Add(titleText);
        titleArea.Children.Add(countBadge);

        var menu = new MenuSurface { Alignment = MenuAlignment.End };

        var allItem = new MenuEntry { Header = "Enable All", Icon = new ArcGlyph { Data = ArcIcons.Check, Size = 13 } };
        allItem.Click += (_, _) =>
        {
            var nextBoxed = BuildAllOverriddenBoxed(entry);
            CommandHistory.Instance.Execute(new SetVolumeOverrideBoxedCommand(volumeProp, entry.SettingsType, entry.BoxedValue, nextBoxed, $"Enable All {entry.DisplayName}"));
        };
        menu.Items.Add(allItem);

        var noneItem = new MenuEntry { Header = "Clear All", Icon = new ArcGlyph { Data = ArcIcons.X, Size = 13 } };
        noneItem.Click += (_, _) =>
        {
            CommandHistory.Instance.Execute(new SetVolumeOverrideBoxedCommand(volumeProp, entry.SettingsType, entry.BoxedValue, entry.Accessor.EmptyValue, $"Clear {entry.DisplayName}"));
        };
        menu.Items.Add(noneItem);

        var resetItem = new MenuEntry { Header = "Reset to Defaults", Icon = new ArcGlyph { Data = ArcIcons.RotateCcw, Size = 13 } };
        resetItem.Click += (_, _) =>
        {
            CommandHistory.Instance.Execute(new SetVolumeOverrideBoxedCommand(volumeProp, entry.SettingsType, entry.BoxedValue, entry.Accessor.DefaultValue, $"Reset {entry.DisplayName}"));
        };
        menu.Items.Add(resetItem);

        var removeItem = new MenuEntry
        {
            Header = "Remove Override",
            HasSeparatorBefore = true,
            IsDestructive = true,
            Icon = new ArcGlyph { Data = ArcIcons.Trash2, Size = 13 },
        };
        removeItem.Click += (_, _) =>
        {
            CommandHistory.Instance.Execute(new RemoveVolumeOverrideCommand(volumeProp, entry.SettingsType));
        };
        menu.Items.Add(removeItem);

        var moreBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Content = new ArcGlyph { Data = ArcIcons.Ellipsis, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        DropdownMenu.SetMenu(moreBtn, menu);
        ToolTip.SetTip(moreBtn, $"{entry.DisplayName} Actions");

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(titleArea, 0);
        Grid.SetColumn(moreBtn, 1);
        headerRow.Children.Add(titleArea);
        headerRow.Children.Add(moreBtn);

        var headerBorder = new Border
        {
            Padding = new Thickness(8, 4, 6, 4),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = headerRow,
        };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.Surface);
        headerBorder.PointerEntered += (_, _) => ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        headerBorder.PointerExited += (_, _) => ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.Surface);

        var fieldsStack = new StackPanel
        {
            Spacing = 5,
            Margin = new Thickness(8, 6, 8, 8),
            IsVisible = entry.IsExpanded,
        };
        for (var f = 0; f < entry.Fields.Count; f++)
        {
            var volField = entry.Fields[f];
            var meta = InspectorPropertyMetadata.FromMember(volField.Field, volField.ValueType);
            if (meta.HideInInspector)
            {
                continue;
            }

            if (meta.SpaceHeight > 0.0)
            {
                fieldsStack.Children.Add(new Border { Height = meta.SpaceHeight });
            }

            var row = BuildVolumeFieldRow(context, volumeProp, entry, volField, meta);
            if (meta.ShowWhenConditions is { Count: > 0 })
            {
                var capturedMeta = meta;
                var capturedEntry = entry;
                row.IsVisible = EvaluateVolumeShowWhen(capturedEntry, capturedMeta);
                context.AddLiveRefresher(() => row.IsVisible = EvaluateVolumeShowWhen(capturedEntry, capturedMeta));
            }

            fieldsStack.Children.Add(row);
        }

        headerBorder.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(headerBorder).Properties.IsRightButtonPressed)
            {
                return;
            }

            entry.IsExpanded = !entry.IsExpanded;
            fieldsStack.IsVisible = entry.IsExpanded;
            chevronGlyph.Data = entry.IsExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight;
            e.Handled = true;
        };

        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(headerBorder);
        stack.Children.Add(fieldsStack);

        var sectionBorder = new Border
        {
            BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            Child = stack,
        };
        ArcTokens.Bind(sectionBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return sectionBorder;
    }

    private static Control BuildVolumeFieldRow(ComponentEditorContext context, VolumeOverridesPropertyNode volumeProp, VolumeOverrideEntry entry, VolumeOverrideField field, InspectorPropertyMetadata meta)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,38*,62*"), ColumnSpacing = 6 };

        if (field.IsNullable)
        {
            var ovrCheck = new Checkbox
            {
                IsChecked = field.IsOverridden,
                VerticalAlignment = VerticalAlignment.Center,
                MinHeight = 22,
                Height = 22,
            };
            ovrCheck.IsCheckedChanged += (_, _) =>
            {
                var nextOverridden = ovrCheck.IsChecked == true;
                if (nextOverridden == field.IsOverridden)
                {
                    return;
                }

                var capturedVal = field.ValueNode is AssetPropertyNode assetNode
                    ? assetNode.AssetGuid
                    : (field.ValueNode.Value ?? field.DefaultFieldValue);
                CommandHistory.Instance.Execute(new ModifyVolumeFieldCommand(volumeProp, entry.SettingsType, field.Name, field.IsOverridden, capturedVal, nextOverridden, capturedVal));
            };
            Grid.SetColumn(ovrCheck, 0);
            row.Children.Add(ovrCheck);
        }

        var rawDisplay = string.IsNullOrEmpty(meta.DisplayName) ? StudioInspectorWidgets.HumanizeIdentifier(field.DisplayName) : meta.DisplayName;
        var label = new TextBlock
        {
            Text = rawDisplay,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(label, TextBlock.ForegroundProperty, field.IsOverridden ? ArcDesignTokenKind.TextSecondary : ArcDesignTokenKind.TextMuted);
        var defaultTip = field.IsHardcut ? $"{rawDisplay}\nHardcut parameter (no smooth blending across volume weights)" : rawDisplay;
        ToolTip.SetTip(label, string.IsNullOrEmpty(meta.Tooltip) ? defaultTip : (field.IsHardcut ? $"{meta.Tooltip}\nHardcut parameter" : meta.Tooltip));

        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        Control valueEditor;
        if (field.ValueNode is AssetPropertyNode assetField)
        {
            var picker = new AssetPickerControl
            {
                Workspace = context.Workspace,
                ExpectedAssetType = assetField.ExpectedAssetType,
                SelectedGuid = assetField.AssetGuid,
                IsReadOnly = !field.IsOverridden || meta.IsReadOnly,
            };
            picker.AssetChanged += nextGuid =>
            {
                if (nextGuid != assetField.AssetGuid)
                {
                    CommandHistory.Instance.Execute(new ModifyVolumeFieldCommand(volumeProp, entry.SettingsType, field.Name, field.IsOverridden, assetField.AssetGuid, true, nextGuid));
                }
            };
            valueEditor = picker;
        }
        else if (meta.IsReadOnly)
        {
            valueEditor = context.DrawReadOnlyValue(() => field.ValueNode.Value ?? field.DefaultFieldValue);
        }
        else
        {
            valueEditor = context.DrawTypedValueEditor(
                field.ValueType,
                field.Name,
                () => field.ValueNode.Value ?? field.DefaultFieldValue,
                liveVal => volumeProp.SetFieldState(entry.SettingsType, field.Name, true, liveVal),
                (oldVal, newVal) =>
                {
                    if (!Equals(oldVal, newVal))
                    {
                        CommandHistory.Instance.Execute(new ModifyVolumeFieldCommand(volumeProp, entry.SettingsType, field.Name, field.IsOverridden, oldVal, true, newVal));
                    }
                },
                field.ValueNode,
                field.Field);
        }

        valueEditor.IsEnabled = field.IsOverridden;
        Grid.SetColumn(valueEditor, 2);
        row.Children.Add(valueEditor);
        return row;
    }

    private static bool EvaluateVolumeShowWhen(VolumeOverrideEntry entry, InspectorPropertyMetadata meta)
    {
        return InspectorPropertyMetadata.EvaluateShowWhen(meta.ShowWhenConditions, propName =>
        {
            var dep = entry.FindField(propName);
            return dep != null ? (dep.ValueNode.Value ?? dep.DefaultFieldValue) : null;
        });
    }

    private static Control BuildAddVolumeOverrideButton(VolumeOverridesPropertyNode volumeProp)
    {
        var btn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new ArcGlyph { Data = ArcIcons.Plus, Size = 12, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "Add Override", FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };

        var allVolumeTypes = VolumeTypeRegistry.DiscoverVolumeTypes();
        var searchBox = new SearchField
        {
            IsLabelVisible = false,
            Size = ControlSize.Small,
            Placeholder = "Search volume overrides...",
        };
        var listBox = new ListBox
        {
            Width = 260,
            MaxHeight = 280,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };

        void Populate(string query)
        {
            var items = new List<IVolumeOverrideAccessor>();
            for (var i = 0; i < allVolumeTypes.Count; i++)
            {
                var accessor = allVolumeTypes[i];
                if (volumeProp.HasOverride(accessor.SettingsType))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(query)
                    || accessor.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || StudioInspectorWidgets.HumanizeIdentifier(accessor.DisplayName).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || accessor.SettingsType.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(accessor);
                }
            }

            listBox.ItemsSource = items;
        }

        listBox.ItemTemplate = new FuncDataTemplate<IVolumeOverrideAccessor>((accessor, _) =>
        {
            if (accessor == null)
            {
                return new Border();
            }

            return new TextBlock
            {
                Text = StudioInspectorWidgets.HumanizeIdentifier(accessor.DisplayName),
                FontSize = 12,
                Margin = new Thickness(2, 1),
            };
        });

        var container = new StackPanel { Width = 268, Spacing = 6, Margin = new Thickness(2) };
        container.Children.Add(searchBox);
        container.Children.Add(listBox);

        var popover = new Popover
        {
            Placement = PopoverPlacement.Top,
            Alignment = PopoverAlignment.Center,
            TriggerMode = PopoverTriggerMode.Manual,
            Content = container,
        };
        Popover.SetAttach(btn, popover);

        searchBox.TextChanged += (_, _) => Populate(searchBox.Text?.Trim() ?? string.Empty);
        listBox.SelectionChanged += (_, _) =>
        {
            if (listBox.SelectedItem is IVolumeOverrideAccessor chosen)
            {
                popover.IsOpen = false;
                CommandHistory.Instance.Execute(new AddVolumeOverrideCommand(volumeProp, chosen.SettingsType));
            }
        };

        btn.Click += (_, _) =>
        {
            searchBox.Text = string.Empty;
            Populate(string.Empty);
            popover.IsOpen = !popover.IsOpen;
            if (popover.IsOpen)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() => searchBox.Focus(), global::Avalonia.Threading.DispatcherPriority.Input);
            }
        };

        return btn;
    }

    private static object BuildAllOverriddenBoxed(VolumeOverrideEntry entry)
    {
        var boxed = entry.BoxedValue;
        for (var i = 0; i < entry.Fields.Count; i++)
        {
            var field = entry.Fields[i];
            if (!field.IsOverridden)
            {
                field.Field.SetValue(boxed, field.ValueNode.Value ?? field.DefaultFieldValue);
            }
        }

        return boxed;
    }

    private static bool HasComponentType(EntityNode entity, Type componentType)
    {
        for (var i = 0; i < entity.Components.Count; i++)
        {
            if (entity.Components[i].ComponentType == componentType)
            {
                return true;
            }
        }

        return false;
    }
}
