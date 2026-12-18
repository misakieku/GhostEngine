using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using TKCode.Arc;

namespace Ghost.Studio.Controls;

/// <summary>
/// Reusable entity reference picker displaying a clickable pill, searchable entity flyout, clear button, and drag-drop target.
/// </summary>
public sealed class EntityPickerControl : UserControl
{
    private sealed class EntityChoiceItem
    {
        public Guid EditorGuid { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
    }

    private readonly ArcButton _pillButton;
    private readonly TextBlock _pillText;
    private readonly ArcButton _pickButton;
    private readonly ArcButton _clearButton;

    private StudioWorkspaceContext? _workspace;
    private Guid _selectedEntityGuid;
    private bool _isReadOnly;

    public StudioWorkspaceContext? Workspace
    {
        get => _workspace;
        set
        {
            _workspace = value;
            RefreshDisplay();
        }
    }

    public Guid SelectedEntityGuid
    {
        get => _selectedEntityGuid;
        set
        {
            _selectedEntityGuid = value;
            RefreshDisplay();
        }
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        set
        {
            _isReadOnly = value;
            _pickButton.IsEnabled = !value;
            _clearButton.IsEnabled = !value && _selectedEntityGuid != Guid.Empty;
        }
    }

    public event Action<Guid>? EntityChanged;

    public EntityPickerControl()
    {
        _pillText = new TextBlock
        {
            Text = "None (Entity)",
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
        };

        _pillButton = new ArcButton
        {
            Content = _pillText,
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Padding = new Thickness(8, 0),
        };
        StudioInspectorWidgets.ConfigureEllipsisPillButton(_pillButton, _pillText);
        _pillButton.Click += HandlePillClicked;

        _pickButton = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Content = new ArcGlyph
            {
                Data = ArcIcons.Search,
                Size = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ToolTip.SetTip(_pickButton, "Pick Entity");
        _pickButton.Click += HandlePickClicked;

        _clearButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Content = new ArcGlyph
            {
                Data = ArcIcons.X,
                Size = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ToolTip.SetTip(_clearButton, "Clear");
        _clearButton.Click += HandleClearClicked;

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 4,
        };

        Grid.SetColumn(_pillButton, 0);
        Grid.SetColumn(_pickButton, 1);
        Grid.SetColumn(_clearButton, 2);

        grid.Children.Add(_pillButton);
        grid.Children.Add(_pickButton);
        grid.Children.Add(_clearButton);

        Content = grid;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, HandleDragOver);
        AddHandler(DragDrop.DropEvent, HandleDrop);
    }

    public void RefreshDisplay()
    {
        if (_selectedEntityGuid == Guid.Empty)
        {
            _pillText.Text = "None (Entity)";
            _pillText.Opacity = 0.65;
            ToolTip.SetTip(_pillButton, null);
            _clearButton.IsEnabled = false;
            return;
        }

        _pillText.Opacity = 1.0;
        _clearButton.IsEnabled = !_isReadOnly;

        var node = EditorSyncBridge.Instance.FindEntityNode(_selectedEntityGuid);
        if (node != null)
        {
            _pillText.Text = node.Name;
            ToolTip.SetTip(_pillButton, $"{node.Name} (#{node.Id}, {node.EditorGuid})");
        }
        else
        {
            _pillText.Text = $"Missing ({_selectedEntityGuid.ToString("N")[..8]})";
            ToolTip.SetTip(_pillButton, _selectedEntityGuid.ToString());
        }
    }

    private void HandlePillClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedEntityGuid == Guid.Empty)
        {
            return;
        }

        var node = EditorSyncBridge.Instance.FindEntityNode(_selectedEntityGuid);
        if (node != null)
        {
            EditorSelection.Instance.Select(node);
        }
    }

    private void HandleClearClicked(object? sender, RoutedEventArgs e)
    {
        if (_isReadOnly || _selectedEntityGuid == Guid.Empty)
        {
            return;
        }

        _selectedEntityGuid = Guid.Empty;
        RefreshDisplay();
        EntityChanged?.Invoke(Guid.Empty);
    }

    private void HandlePickClicked(object? sender, RoutedEventArgs e)
    {
        if (_isReadOnly)
        {
            return;
        }

        var allChoices = new List<EntityChoiceItem>
        {
            new EntityChoiceItem { EditorGuid = Guid.Empty, DisplayName = "None", Subtitle = "Clear entity reference" },
        };

        var entities = EditorSyncBridge.Instance.Entities;
        for (var i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];
            allChoices.Add(new EntityChoiceItem
            {
                EditorGuid = entity.EditorGuid,
                DisplayName = entity.Name,
                Subtitle = $"Entity #{entity.Id} (Scene {entity.SceneId})",
            });
        }

        var useRegex = false;
        var searchBox = new SearchField
        {
            IsLabelVisible = false,
            Placeholder = "Search entities (/regex/)...",
            Size = ControlSize.Small,
        };
        var listBox = new ListBox
        {
            Width = 292,
            MaxHeight = 300,
            ItemsSource = allChoices,
            ItemTemplate = new FuncDataTemplate<EntityChoiceItem>((item, _) =>
            {
                if (item == null)
                {
                    return new Border();
                }

                var panel = new StackPanel { Spacing = 1 };
                panel.Children.Add(new TextBlock { Text = item.DisplayName, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                panel.Children.Add(new TextBlock { Text = item.Subtitle, FontSize = 10, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
                return panel;
            }),
        };

        void RefreshChoices()
        {
            var matcher = SearchQueryMatcher.Create(searchBox.Text, useRegex);
            var filtered = new List<EntityChoiceItem>();
            for (var i = 0; i < allChoices.Count; i++)
            {
                var choice = allChoices[i];
                if (matcher.IsMatch(choice.DisplayName) || matcher.IsMatch(choice.Subtitle))
                {
                    filtered.Add(choice);
                }
            }

            listBox.ItemsSource = filtered;
        }

        var regexBtn = StudioInspectorWidgets.CreateRegexToggleButton(false, enabled =>
        {
            useRegex = enabled;
            RefreshChoices();
        });

        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4, Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetColumn(searchBox, 0);
        Grid.SetColumn(regexBtn, 1);
        searchRow.Children.Add(searchBox);
        searchRow.Children.Add(regexBtn);

        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

        searchBox.TextChanged += (_, _) => RefreshChoices();

        listBox.SelectionChanged += (_, _) =>
        {
            if (listBox.SelectedItem is EntityChoiceItem picked)
            {
                flyout.Hide();
                if (picked.EditorGuid != _selectedEntityGuid)
                {
                    _selectedEntityGuid = picked.EditorGuid;
                    RefreshDisplay();
                    EntityChanged?.Invoke(picked.EditorGuid);
                }
            }
        };

        var container = new StackPanel { Width = 296 };
        container.Children.Add(searchRow);
        container.Children.Add(listBox);
        flyout.Content = container;
        flyout.ShowAt(_pickButton);
        searchBox.Focus();
    }

    private void HandleDragOver(object? sender, DragEventArgs e)
    {
        if (!_isReadOnly && TryResolveDroppedEntity(e, out _))
        {
            e.DragEffects = DragDropEffects.Link;
            e.Handled = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void HandleDrop(object? sender, DragEventArgs e)
    {
        if (_isReadOnly || !TryResolveDroppedEntity(e, out var resolvedGuid))
        {
            return;
        }

        e.Handled = true;
        if (resolvedGuid != _selectedEntityGuid)
        {
            _selectedEntityGuid = resolvedGuid;
            RefreshDisplay();
            EntityChanged?.Invoke(resolvedGuid);
        }
    }

    private static bool TryResolveDroppedEntity(DragEventArgs e, out Guid guid)
    {
        guid = Guid.Empty;
        var raw = e.DataTransfer.TryGetValue(StudioWorkspaceContext.HierarchyEntityDataFormat);
        if (string.IsNullOrWhiteSpace(raw) || !int.TryParse(raw, out var nodeId))
        {
            return false;
        }

        var node = EditorSyncBridge.Instance.FindEntityNode(nodeId);
        if (node == null || node.EditorGuid == Guid.Empty)
        {
            return false;
        }

        guid = node.EditorGuid;
        return true;
    }
}
