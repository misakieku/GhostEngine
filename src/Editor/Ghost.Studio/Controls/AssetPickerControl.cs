using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.Core;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.IO;
using TKCode.Arc;

namespace Ghost.Studio.Controls;

/// <summary>
/// Reusable asset reference picker displaying a clickable pill, searchable virtualized popup, clear button, and drag-drop target.
/// </summary>
public sealed class AssetPickerControl : UserControl
{
    private sealed class AssetChoiceItem
    {
        public Guid Guid { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
    }

    private readonly ArcButton _pillButton;
    private readonly TextBlock _pillText;
    private readonly ArcButton _pickButton;
    private readonly ArcButton _clearButton;
    private readonly List<EditorAssetCatalog.Entry> _catalogScratch = new List<EditorAssetCatalog.Entry>();

    private StudioWorkspaceContext? _workspace;
    private AssetType _expectedAssetType;
    private Guid _selectedGuid;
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

    public AssetType ExpectedAssetType
    {
        get => _expectedAssetType;
        set
        {
            _expectedAssetType = value;
            RefreshDisplay();
        }
    }

    public Guid SelectedGuid
    {
        get => _selectedGuid;
        set
        {
            _selectedGuid = value;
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
            _clearButton.IsEnabled = !value && _selectedGuid != Guid.Empty;
        }
    }

    public event Action<Guid>? AssetChanged;

    public AssetPickerControl()
    {
        _pillText = new TextBlock
        {
            Text = "None",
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
        ToolTip.SetTip(_pickButton, "Pick Asset");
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
        if (_selectedGuid == Guid.Empty)
        {
            _pillText.Text = $"None ({_expectedAssetType})";
            _pillText.Opacity = 0.65;
            ToolTip.SetTip(_pillButton, null);
            _clearButton.IsEnabled = false;
            return;
        }

        _pillText.Opacity = 1.0;
        _clearButton.IsEnabled = !_isReadOnly;

        if (_expectedAssetType == AssetType.Shader && _selectedGuid == MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID)
        {
            _pillText.Text = "StandardLit (Built-in)";
            ToolTip.SetTip(_pillButton, $"Built-in StandardLit Shader\n{_selectedGuid}");
            return;
        }

        var catalog = _workspace?.AssetCatalog;
        if (catalog != null && catalog.TryGetByGuid(_selectedGuid, out var entry))
        {
            _pillText.Text = entry.DisplayName;
            var tip = !string.IsNullOrEmpty(entry.FullSourcePath) ? $"{entry.VirtualPath}\n{entry.FullSourcePath}" : entry.VirtualPath;
            ToolTip.SetTip(_pillButton, tip);
            return;
        }

        _pillText.Text = _selectedGuid.ToString("N")[..12];
        ToolTip.SetTip(_pillButton, _selectedGuid.ToString());
    }

    private void HandlePillClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGuid == Guid.Empty)
        {
            return;
        }

        var catalog = _workspace?.AssetCatalog;
        if (catalog != null && catalog.TryGetByGuid(_selectedGuid, out var entry) && !string.IsNullOrEmpty(entry.FullSourcePath))
        {
            _workspace?.PingAssetInProject?.Invoke(entry.FullSourcePath);
        }
    }

    private void HandleClearClicked(object? sender, RoutedEventArgs e)
    {
        if (_isReadOnly || _selectedGuid == Guid.Empty)
        {
            return;
        }

        _selectedGuid = Guid.Empty;
        RefreshDisplay();
        AssetChanged?.Invoke(Guid.Empty);
    }

    private void HandlePickClicked(object? sender, RoutedEventArgs e)
    {
        if (_isReadOnly)
        {
            return;
        }

        var allChoices = BuildChoices();
        var filteredChoices = new List<AssetChoiceItem>(allChoices);

        var useRegex = false;
        var searchBox = new SearchField
        {
            IsLabelVisible = false,
            Placeholder = $"Search {_expectedAssetType} (/regex/)...",
            Size = ControlSize.Small,
        };

        var listBox = new ListBox
        {
            Width = 312,
            MaxHeight = 320,
            ItemsSource = filteredChoices,
            ItemTemplate = new FuncDataTemplate<AssetChoiceItem>((item, _) =>
            {
                if (item == null)
                {
                    return new Border();
                }

                var panel = new StackPanel { Spacing = 1 };
                panel.Children.Add(new TextBlock { Text = item.DisplayName, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                if (!string.IsNullOrEmpty(item.Subtitle))
                {
                    panel.Children.Add(new TextBlock { Text = item.Subtitle, FontSize = 10, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
                }

                return panel;
            }),
        };

        void RefreshChoices()
        {
            var matcher = SearchQueryMatcher.Create(searchBox.Text, useRegex);
            var next = new List<AssetChoiceItem>();
            for (var i = 0; i < allChoices.Count; i++)
            {
                var choice = allChoices[i];
                if (matcher.IsMatch(choice.DisplayName) || matcher.IsMatch(choice.Subtitle))
                {
                    next.Add(choice);
                }
            }

            listBox.ItemsSource = next;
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
            if (listBox.SelectedItem is AssetChoiceItem picked)
            {
                flyout.Hide();
                if (picked.Guid != _selectedGuid)
                {
                    _selectedGuid = picked.Guid;
                    RefreshDisplay();
                    AssetChanged?.Invoke(picked.Guid);
                }
            }
        };

        var container = new StackPanel { Width = 316 };
        container.Children.Add(searchRow);
        container.Children.Add(listBox);
        flyout.Content = container;
        flyout.ShowAt(_pickButton);
        searchBox.Focus();
    }

    private List<AssetChoiceItem> BuildChoices()
    {
        var result = new List<AssetChoiceItem>
        {
            new AssetChoiceItem { Guid = Guid.Empty, DisplayName = "None", Subtitle = "Clear reference" },
        };

        if (_expectedAssetType == AssetType.Shader)
        {
            result.Add(new AssetChoiceItem
            {
                Guid = MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID,
                DisplayName = "StandardLit (Built-in)",
                Subtitle = "Engine default lit shader",
            });
        }

        var catalog = _workspace?.AssetCatalog;
        if (catalog != null)
        {
            _catalogScratch.Clear();
            catalog.GetAssets(_expectedAssetType, _catalogScratch);
            for (var i = 0; i < _catalogScratch.Count; i++)
            {
                var entry = _catalogScratch[i];
                if (_expectedAssetType == AssetType.Shader && entry.Guid == MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID)
                {
                    continue;
                }

                result.Add(new AssetChoiceItem
                {
                    Guid = entry.Guid,
                    DisplayName = entry.DisplayName,
                    Subtitle = entry.IsBuiltIn ? $"[Built-in] {entry.VirtualPath}" : entry.VirtualPath,
                });
            }
        }

        return result;
    }

    private void HandleDragOver(object? sender, DragEventArgs e)
    {
        if (!_isReadOnly && TryResolveDroppedAsset(e, out _))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void HandleDrop(object? sender, DragEventArgs e)
    {
        if (_isReadOnly || !TryResolveDroppedAsset(e, out var resolvedGuid))
        {
            return;
        }

        e.Handled = true;
        if (resolvedGuid != _selectedGuid)
        {
            _selectedGuid = resolvedGuid;
            RefreshDisplay();
            AssetChanged?.Invoke(resolvedGuid);
        }
    }

    private bool TryResolveDroppedAsset(DragEventArgs e, out Guid guid)
    {
        guid = Guid.Empty;
        var catalog = _workspace?.AssetCatalog;
        if (catalog == null)
        {
            return false;
        }

        var droppedPath = e.DataTransfer.TryGetValue(StudioWorkspaceContext.AssetPathDataFormat);
        if (string.IsNullOrWhiteSpace(droppedPath))
        {
            return false;
        }

        if (catalog.TryGetBySourcePath(droppedPath, out var entry) && (entry.AssetType == _expectedAssetType || (_expectedAssetType == AssetType.Texture && entry.AssetType == AssetType.VirtualTexture)))
        {
            guid = entry.Guid;
            return true;
        }

        return false;
    }
}
