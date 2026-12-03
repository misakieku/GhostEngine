using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Icons;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Studio.Controls;
using System;
using System.Collections.Generic;

namespace Ghost.Studio.Panels;

public sealed partial class InspectorPanelControl
{
    private Control BuildVolumeOverridesSection(EntityNode entity, VolumeOverridesPropertyNode volumeProp)
    {
        var container = new StackPanel { Spacing = 6 };

        if (!HasComponentType(entity, typeof(RenderVolume)))
        {
            var warnText = new TextBlock
            {
                Text = $"{EditorIcons.WARNING} Requires RenderVolume on this entity.",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };
            warnText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("StudioWarningBrush");
            container.Children.Add(warnText);
        }

        if (volumeProp.Overrides.Count == 0)
        {
            container.Children.Add(new TextBlock
            {
                Text = "No volume overrides added.",
                FontSize = 11,
                Opacity = 0.6,
            });
        }
        else
        {
            for (var i = 0; i < volumeProp.Overrides.Count; i++)
            {
                container.Children.Add(BuildVolumeOverrideCard(volumeProp, volumeProp.Overrides[i]));
            }
        }

        container.Children.Add(BuildAddVolumeOverrideButton(volumeProp));
        return container;
    }

    private Control BuildVolumeOverrideCard(VolumeOverridesPropertyNode volumeProp, VolumeOverrideEntry entry)
    {
        var activeCount = 0;
        for (var f = 0; f < entry.Fields.Count; f++)
        {
            if (entry.Fields[f].IsOverridden)
            {
                activeCount++;
            }
        }

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        headerGrid.Children.Add(new TextBlock
        {
            Text = $"{entry.DisplayName} ({activeCount}/{entry.Fields.Count})",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var gearBtn = new Button
        {
            Content = EditorIcons.SETTINGS,
            Padding = new Thickness(5, 1),
            MinHeight = 20,
            FontSize = 11,
        };
        if (this.TryFindResource("NerdIconFont", out var iconFontObj) && iconFontObj is FontFamily iconFont)
        {
            gearBtn.FontFamily = iconFont;
        }

        var menu = new ContextMenu();
        var allItem = new MenuItem { Header = "All" };
        allItem.Click += (_, _) =>
        {
            var nextBoxed = BuildAllOverriddenBoxed(entry);
            CommandHistory.Instance.Execute(new SetVolumeOverrideBoxedCommand(volumeProp, entry.SettingsType, entry.BoxedValue, nextBoxed, $"Enable All {entry.DisplayName}"));
        };

        var noneItem = new MenuItem { Header = "None" };
        noneItem.Click += (_, _) =>
        {
            CommandHistory.Instance.Execute(new SetVolumeOverrideBoxedCommand(volumeProp, entry.SettingsType, entry.BoxedValue, entry.Accessor.EmptyValue, $"Clear {entry.DisplayName}"));
        };

        var resetItem = new MenuItem { Header = "Reset to Defaults" };
        resetItem.Click += (_, _) =>
        {
            CommandHistory.Instance.Execute(new SetVolumeOverrideBoxedCommand(volumeProp, entry.SettingsType, entry.BoxedValue, entry.Accessor.DefaultValue, $"Reset {entry.DisplayName}"));
        };

        var removeItem = new MenuItem { Header = "Remove" };
        removeItem.Click += (_, _) =>
        {
            CommandHistory.Instance.Execute(new RemoveVolumeOverrideCommand(volumeProp, entry.SettingsType));
        };

        menu.Items.Add(allItem);
        menu.Items.Add(noneItem);
        menu.Items.Add(resetItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(removeItem);

        gearBtn.Click += (_, e) =>
        {
            e.Handled = true;
            menu.Open(gearBtn);
        };

        Grid.SetColumn(gearBtn, 1);
        headerGrid.Children.Add(gearBtn);

        var fieldsStack = new StackPanel { Spacing = 4, Margin = new Thickness(2, 4) };
        for (var f = 0; f < entry.Fields.Count; f++)
        {
            fieldsStack.Children.Add(BuildVolumeFieldRow(volumeProp, entry, entry.Fields[f]));
        }

        var expander = new Expander
        {
            Header = headerGrid,
            Content = fieldsStack,
            IsExpanded = entry.IsExpanded,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(4),
        };
        expander.Expanded += (_, _) => entry.IsExpanded = true;
        expander.Collapsed += (_, _) => entry.IsExpanded = false;
        expander[!Expander.BackgroundProperty] = new DynamicResourceExtension("StudioRecessedBrush");
        return expander;
    }

    private Control BuildVolumeFieldRow(VolumeOverridesPropertyNode volumeProp, VolumeOverrideEntry entry, VolumeOverrideField field)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,104,*"), ColumnSpacing = 4 };

        if (field.IsNullable)
        {
            var ovrCheck = new CheckBox
            {
                IsChecked = field.IsOverridden,
                VerticalAlignment = VerticalAlignment.Center,
                MinHeight = 20,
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

        var label = new TextBlock
        {
            Text = field.DisplayName,
            FontSize = 11,
            Opacity = field.IsOverridden ? 0.95 : 0.45,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (field.IsHardcut)
        {
            ToolTip.SetTip(label, "Hardcut parameter (no smooth blending across volume weights)");
        }

        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        Control valueEditor;
        if (field.ValueNode is AssetPropertyNode assetField)
        {
            var picker = new AssetPickerControl
            {
                Workspace = _workspace,
                ExpectedAssetType = assetField.ExpectedAssetType,
                SelectedGuid = assetField.AssetGuid,
                IsReadOnly = !field.IsOverridden,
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
        else
        {
            valueEditor = BuildTypedValueEditor(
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
                field.ValueNode);
        }

        valueEditor.IsEnabled = field.IsOverridden;
        Grid.SetColumn(valueEditor, 2);
        row.Children.Add(valueEditor);
        return row;
    }

    private Control BuildAddVolumeOverrideButton(VolumeOverridesPropertyNode volumeProp)
    {
        var btn = new Button
        {
            Content = "Add Override",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };

        btn.Click += (_, _) =>
        {
            var allVolumeTypes = VolumeTypeRegistry.DiscoverVolumeTypes();
            var searchBox = new TextBox { PlaceholderText = "Search volume overrides...", Margin = new Thickness(0, 0, 0, 6) };
            var listBox = new ListBox { Width = 260, MaxHeight = 280 };
            var flyout = new Flyout { Placement = PlacementMode.Top };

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
                    Text = accessor.DisplayName,
                    FontSize = 12,
                };
            });

            Populate(string.Empty);
            searchBox.TextChanged += (_, _) => Populate(searchBox.Text?.Trim() ?? string.Empty);
            listBox.SelectionChanged += (_, _) =>
            {
                if (listBox.SelectedItem is IVolumeOverrideAccessor chosen)
                {
                    flyout.Hide();
                    CommandHistory.Instance.Execute(new AddVolumeOverrideCommand(volumeProp, chosen.SettingsType));
                }
            };

            var container = new StackPanel { Width = 272 };
            container.Children.Add(searchBox);
            container.Children.Add(listBox);
            flyout.Content = container;
            flyout.ShowAt(btn);
            searchBox.Focus();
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
}
