using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

public sealed partial class AssetImportStagingControl : UserControl, IAssetDocumentTab
{
    private void RebuildOrmGroupsSection()
    {
        _ormGroupsStack.Children.Clear();
        _ormSectionBorder.IsVisible = _ormGroups.Count > 0;
        if (_ormGroups.Count == 0)
        {
            return;
        }

        var header = new TextBlock
        {
            Text = $"Detected PBR ORM Sets ({_ormGroups.Count})",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
        };
        ArcTokens.Bind(header, TextBlock.ForegroundProperty, ArcDesignTokenKind.Accent);
        _ormGroupsStack.Children.Add(header);

        for (var i = 0; i < _ormGroups.Count; i++)
        {
            var group = _ormGroups[i];
            var card = new Border
            {
                Padding = new Thickness(6, 5),
                BorderThickness = new Thickness(1),
            };
            ArcTokens.Bind(card, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
            ArcTokens.Bind(card, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
            ArcTokens.Bind(card, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);

            var stack = new StackPanel { Spacing = 3 };

            var packCb = new Checkbox
            {
                Content = $"Pack -> {group.OutputFileName}",
                IsChecked = group.Enabled,
                FontSize = 11.5,
            };
            packCb.IsCheckedChanged += (_, _) =>
            {
                group.Enabled = packCb.IsChecked == true;
                RefreshListRowVisuals();
                UpdateFooterState();
            };

            var channelsSummary = $"R:{NameOrDash(group.OcclusionPath)}  G:{NameOrDash(group.RoughnessPath)}  B:{NameOrDash(group.MetallicPath)}";
            var channelsText = new TextBlock
            {
                Text = channelsSummary,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ArcTokens.Bind(channelsText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            var optsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var invertCb = new Checkbox
            {
                Content = "Invert G",
                IsChecked = group.InvertRoughness,
                FontSize = 11,
            };
            invertCb.IsCheckedChanged += (_, _) => group.InvertRoughness = invertCb.IsChecked == true;
            optsRow.Children.Add(invertCb);

            if (_mode == ImportStagingMode.DragDropModal)
            {
                var skipCb = new Checkbox
                {
                    Content = "Skip source maps",
                    IsChecked = group.SkipSourceFiles,
                    FontSize = 11,
                };
                skipCb.IsCheckedChanged += (_, _) =>
                {
                    group.SkipSourceFiles = skipCb.IsChecked == true;
                    RefreshListRowVisuals();
                    UpdateFooterState();
                };
                optsRow.Children.Add(skipCb);
            }

            stack.Children.Add(packCb);
            stack.Children.Add(channelsText);
            stack.Children.Add(optsRow);
            card.Child = stack;
            _ormGroupsStack.Children.Add(card);
        }
    }

    private static string NameOrDash(string? path) => string.IsNullOrWhiteSpace(path) ? "default" : Path.GetFileName(path);

    private void BuildFilterButtons()
    {
        _filterButtons.Children.Clear();
        AddFilterButton("All", TypeFilterKind.All);
        AddFilterButton("Tex", TypeFilterKind.Textures);
        AddFilterButton("Mesh", TypeFilterKind.Meshes);
        AddFilterButton("Other", TypeFilterKind.Other);
    }

    private void AddFilterButton(string label, TypeFilterKind kind)
    {
        var btn = new ArcButton
        {
            Content = label,
            Variant = _activeFilter == kind ? ButtonVariant.Primary : ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        btn.Click += (_, _) =>
        {
            _activeFilter = kind;
            BuildFilterButtons();
            RebuildFilteredList();
        };
        _filterButtons.Children.Add(btn);
    }

    private void RebuildFilteredList()
    {
        var selectedSet = new HashSet<PendingImportItem>();
        if (_itemListBox.SelectedItems != null)
        {
            foreach (var obj in _itemListBox.SelectedItems)
            {
                if (obj is PendingImportItem item)
                {
                    selectedSet.Add(item);
                }
            }
        }

        var matcher = SearchQueryMatcher.Create(_searchQuery, _useRegexSearch);
        _suppressSelectionSync = true;
        try
        {
            _displayedItems.Clear();
            for (var i = 0; i < _allItems.Count; i++)
            {
                var item = _allItems[i];
                if (!MatchesFilter(item, in matcher))
                {
                    continue;
                }

                _displayedItems.Add(item);
            }

            _itemListBox.SelectedItems?.Clear();
            for (var i = 0; i < _displayedItems.Count; i++)
            {
                if (selectedSet.Contains(_displayedItems[i]))
                {
                    _itemListBox.SelectedItems?.Add(_displayedItems[i]);
                }
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        _listEmptyState.IsVisible = _displayedItems.Count == 0;
        SyncSettingsEditorToListSelection();
    }

    private bool MatchesFilter(PendingImportItem item, in SearchQueryMatcher matcher)
    {
        if (!matcher.IsEmpty && !matcher.IsMatch(item.DisplayName) && !matcher.IsMatch(item.DisplayRelativePath))
        {
            return false;
        }

        var assetType = item.Metadata?.Type ?? AssetType.Unknown;
        return _activeFilter switch
        {
            TypeFilterKind.Textures => assetType is AssetType.Texture or AssetType.VirtualTexture,
            TypeFilterKind.Meshes => assetType == AssetType.Mesh,
            TypeFilterKind.Other => assetType is not (AssetType.Texture or AssetType.VirtualTexture or AssetType.Mesh),
            _ => true,
        };
    }

    private void SelectAllDisplayed()
    {
        _suppressSelectionSync = true;
        try
        {
            _itemListBox.SelectedItems?.Clear();
            for (var i = 0; i < _displayedItems.Count; i++)
            {
                _itemListBox.SelectedItems?.Add(_displayedItems[i]);
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        SyncSettingsEditorToListSelection();
    }

    private void SelectItems(IReadOnlyList<PendingImportItem> targets)
    {
        _suppressSelectionSync = true;
        try
        {
            _itemListBox.SelectedItems?.Clear();
            var targetSet = new HashSet<PendingImportItem>(targets);
            for (var i = 0; i < _displayedItems.Count; i++)
            {
                if (targetSet.Contains(_displayedItems[i]))
                {
                    _itemListBox.SelectedItems?.Add(_displayedItems[i]);
                }
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        SyncSettingsEditorToListSelection();
    }

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionSync)
        {
            return;
        }

        SyncSettingsEditorToListSelection();
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.A)
        {
            SelectAllDisplayed();
            e.Handled = true;
        }
    }

    private void SyncSettingsEditorToListSelection()
    {
        var selected = new List<PendingImportItem>();
        if (_itemListBox.SelectedItems != null)
        {
            foreach (var obj in _itemListBox.SelectedItems)
            {
                if (obj is PendingImportItem item)
                {
                    selected.Add(item);
                }
            }
        }

        _settingsEditor.BindTargets(selected);
        UpdateFooterState();
    }

    private Control BuildQueueItemRow(PendingImportItem item, INameScope scope)
    {
        if (item == null)
        {
            return new Border();
        }

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(2, 2),
        };

        if (_mode == ImportStagingMode.DragDropModal)
        {
            var includeCb = new Checkbox { IsChecked = item.Included, VerticalAlignment = VerticalAlignment.Center };
            includeCb.IsCheckedChanged += (_, _) =>
            {
                item.Included = includeCb.IsChecked == true;
                UpdateFooterState();
            };
            Grid.SetColumn(includeCb, 0);
            rowGrid.Children.Add(includeCb);
        }

        var skippedByOrm = IsSkippedByOrmGroup(item.SourcePath);
        var isDirty = !item.IsNewImport && item.Metadata != null
            && !string.Equals(_workspace.ProjectService.SerializeMetadata(item.Metadata), item.BaselineJson, StringComparison.Ordinal);

        var titleText = new TextBlock
        {
            Text = isDirty ? $"{item.DisplayName} *" : item.DisplayName,
            FontSize = 12,
            Opacity = skippedByOrm || !item.Included ? 0.45 : 1.0,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(titleText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var badgeText = skippedByOrm
            ? "Packed -> ORM"
            : ImportPresetDetector.GetSettingsBadge(item.Metadata?.Settings);

        var subtitleStr = string.IsNullOrEmpty(badgeText)
            ? item.DisplayRelativePath
            : $"{badgeText} · {item.DisplayRelativePath}";

        var subText = new TextBlock
        {
            Text = subtitleStr,
            FontSize = 10.5,
            Opacity = skippedByOrm || !item.Included ? 0.45 : 0.85,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(subText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var infoStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(titleText);
        infoStack.Children.Add(subText);
        Grid.SetColumn(infoStack, 1);
        rowGrid.Children.Add(infoStack);

        if (_mode == ImportStagingMode.DragDropModal && item.AlreadyExists)
        {
            var conflictSelect = new Select
            {
                ItemsSource = new[] { ImportConflictAction.Overwrite, ImportConflictAction.Skip, ImportConflictAction.KeepBoth },
                SelectedItem = item.ConflictAction,
                Size = ControlSize.Small,
                Width = 96,
                VerticalAlignment = VerticalAlignment.Center,
            };
            conflictSelect.SelectionChanged += (_, _) =>
            {
                if (conflictSelect.SelectedItem is ImportConflictAction action)
                {
                    item.ConflictAction = action;
                    UpdateFooterState();
                }
            };
            ToolTip.SetTip(conflictSelect, "File already exists in destination");
            Grid.SetColumn(conflictSelect, 2);
            rowGrid.Children.Add(conflictSelect);
        }

        var removeBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new ArcGlyph { Data = ArcIcons.X, Size = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTip.SetTip(removeBtn, "Remove from queue");
        removeBtn.Click += (_, _) =>
        {
            _allItems.Remove(item);
            RefreshDetectedOrmGroupsFromCurrentItems();
            RebuildFilteredList();
            UpdateFooterState();
            DirtyStateChanged?.Invoke();
        };
        Grid.SetColumn(removeBtn, 3);
        rowGrid.Children.Add(removeBtn);

        return rowGrid;
    }

    private void HandleSettingsMutated()
    {
        RefreshListRowVisuals();
        UpdateFooterState();
        DirtyStateChanged?.Invoke();
    }

    private void RefreshListRowVisuals()
    {
        RebuildFilteredList();
    }

    private void UpdateFooterState()
    {
        var hasItems = _allItems.Count > 0;
        var hasSelection = _itemListBox.SelectedItems != null && _itemListBox.SelectedItems.Count > 0;
        _resetBtn.IsEnabled = hasSelection;
        _revertBtn.IsEnabled = _mode == ImportStagingMode.EditExistingTab && IsDirty;

        if (_mode == ImportStagingMode.DragDropModal)
        {
            var activeCount = CountEffectiveImportItems();
            _primaryActionBtn.Content = activeCount > 0 ? $"Import & Bake ({activeCount})" : "Import & Bake";
            _primaryActionBtn.IsEnabled = activeCount > 0;
            _clearOrCancelBtn.IsEnabled = true;
            _statusText.Text = $"{activeCount} asset(s) queued for import.";
        }
        else
        {
            _clearOrCancelBtn.IsEnabled = hasItems || _ormGroups.Count > 0;
            _primaryActionBtn.IsEnabled = hasItems || GetEnabledOrmGroups().Count > 0;
            if (!hasItems)
            {
                _statusText.Text = "Queue empty.";
            }
            else
            {
                _statusText.Text = IsDirty
                    ? $"{_allItems.Count} asset(s) in queue (unsaved changes)."
                    : $"{_allItems.Count} asset(s) in queue.";
            }
        }
    }
}
