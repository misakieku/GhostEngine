using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Core;
using Ghost.Editor.Core.Icons;
using Ghost.Editor.Core.Services;
using Ghost.Engine;
using Ghost.Studio.Controls;
using Ghost.Studio.Dialogs;
using Ghost.Studio.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Panels;

/// <summary>
/// Dockable Project browser displaying the workspace folder hierarchy, virtualized list/grid asset browser,
/// Explorer drag-and-drop import, drag-out asset payloads, and background import progress.
/// </summary>
public sealed partial class ProjectBrowserPanelControl : UserControl
{
    private void RebuildFolderTree()
    {
        _rootFolderNodes.Clear();
        if (string.IsNullOrEmpty(_rootDirectory) || !Directory.Exists(_rootDirectory))
        {
            return;
        }

        var rootNode = BuildFolderNodeRecursive(_rootDirectory, "Assets");
        _rootFolderNodes.Add(rootNode);
        SyncFolderTreeExpansion(rootNode);
    }

    private void SyncFolderTreeExpansion(FolderNode node)
    {
        if (_expandedDirectories.Contains(node.FullPath) && !_folderTree.IsItemExpanded(node))
        {
            _folderTree.Expand(node);
        }

        for (var i = 0; i < node.Children.Count; i++)
        {
            SyncFolderTreeExpansion(node.Children[i]);
        }
    }

    private FolderNode BuildFolderNodeRecursive(string directoryPath, string label)
    {
        var node = new FolderNode(label, directoryPath);

        try
        {
            var subDirs = Directory.GetDirectories(directoryPath);
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < subDirs.Length; i++)
            {
                var sub = subDirs[i];
                node.Children.Add(BuildFolderNodeRecursive(sub, Path.GetFileName(sub)));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to enumerate directory '{directoryPath}': {ex.Message}");
        }

        return node;
    }

    private void RefreshCurrentDirectory()
    {
        _currentItems.Clear();

        if (string.IsNullOrEmpty(CurrentDirectory) || !Directory.Exists(CurrentDirectory))
        {
            RebuildFilter();
            return;
        }

        try
        {
            var dirs = Directory.GetDirectories(CurrentDirectory);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < dirs.Length; i++)
            {
                var dir = dirs[i];
                ResolveVisual(dir, string.Empty, isDirectory: true, out var iconGeom, out var iconToken, out var typeLabel);
                _currentItems.Add(new AssetEntryInfo(Path.GetFileName(dir), dir, isDirectory: true, string.Empty, 0, iconGeom, iconToken, typeLabel));
            }

            var files = Directory.GetFiles(CurrentDirectory);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < files.Length; i++)
            {
                var file = files[i];
                var ext = Path.GetExtension(file);
                if (!_showMetaFiles && string.Equals(ext, ".meta", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var length = new FileInfo(file).Length;
                ResolveVisual(file, ext, isDirectory: false, out var iconGeom, out var iconToken, out var typeLabel);
                _currentItems.Add(new AssetEntryInfo(Path.GetFileName(file), file, isDirectory: false, ext, length, iconGeom, iconToken, typeLabel));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to read directory '{CurrentDirectory}': {ex.Message}");
        }

        RebuildFilter();
    }

    private void RebuildFilter()
    {
        var matcher = SearchQueryMatcher.Create(_searchQuery, _useRegexSearch);

        _suppressListSelection = true;
        try
        {
            _displayedItems.Clear();

            if (_searchAllFolders && !matcher.IsEmpty && _workspace?.AssetCatalog != null)
            {
                _workspace.AssetCatalog.SearchProjectAssets(in matcher, _catalogSearchScratch, includeBuiltIn: false);
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < _catalogSearchScratch.Count; i++)
                {
                    var catEntry = _catalogSearchScratch[i];
                    if (string.IsNullOrEmpty(catEntry.FullSourcePath) || !seenPaths.Add(catEntry.FullSourcePath))
                    {
                        continue;
                    }

                    if (!File.Exists(catEntry.FullSourcePath))
                    {
                        continue;
                    }

                    var ext = Path.GetExtension(catEntry.FullSourcePath);
                    var size = new FileInfo(catEntry.FullSourcePath).Length;
                    ResolveVisual(catEntry.FullSourcePath, ext, isDirectory: false, out var iconGeom, out var iconToken, out _);
                    _displayedItems.Add(new AssetEntryInfo(catEntry.DisplayName, catEntry.FullSourcePath, isDirectory: false, ext, size, iconGeom, iconToken, catEntry.VirtualPath));
                }
            }
            else
            {
                for (var i = 0; i < _currentItems.Count; i++)
                {
                    var item = _currentItems[i];
                    if (matcher.IsMatch(item.Name))
                    {
                        _displayedItems.Add(item);
                    }
                }
            }
        }
        finally
        {
            _suppressListSelection = false;
        }

        if (matcher.IsInvalidRegex)
        {
            _emptyState.IsVisible = true;
            _emptyState.Title = "Invalid regex pattern";
            _emptyState.Description = "Check your regular expression syntax";
        }
        else
        {
            _emptyState.IsVisible = _displayedItems.Count == 0;
            _emptyState.Title = string.IsNullOrWhiteSpace(_searchQuery) ? "Empty folder" : "No matching assets";
            _emptyState.Description = string.IsNullOrWhiteSpace(_searchQuery) ? "Drop files anywhere to import" : "Try a different search query";
        }

        SyncSelectionInAssetList();
    }

    private void SyncSelectionInAssetList()
    {
        _suppressListSelection = true;
        try
        {
            if (_selectedPaths.Count == 0 && !string.IsNullOrEmpty(_selectedPath))
            {
                _selectedPaths.Add(_selectedPath);
            }

            var firstSelectedIndex = -1;
            _assetListBox.Selection.BeginBatchUpdate();
            try
            {
                _assetListBox.Selection.Clear();
                if (_selectedPaths.Count > 0)
                {
                    for (var i = 0; i < _displayedItems.Count; i++)
                    {
                        if (_selectedPaths.Contains(_displayedItems[i].FullPath))
                        {
                            _assetListBox.Selection.Select(i);
                            if (firstSelectedIndex < 0 || string.Equals(_displayedItems[i].FullPath, _selectedPath, StringComparison.OrdinalIgnoreCase))
                            {
                                firstSelectedIndex = i;
                            }
                        }
                    }
                }
            }
            finally
            {
                _assetListBox.Selection.EndBatchUpdate();
            }

            if (firstSelectedIndex >= 0)
            {
                _assetListBox.ScrollIntoView(firstSelectedIndex);
            }
        }
        finally
        {
            _suppressListSelection = false;
        }
    }

    private void SyncTreeSelectionToCurrentDirectory()
    {
        if (string.IsNullOrEmpty(CurrentDirectory) || _rootFolderNodes.Count == 0)
        {
            return;
        }

        var match = FindFolderNode(_rootFolderNodes[0], CurrentDirectory);
        _suppressTreeSelection = true;
        try
        {
            _folderTree.SelectedItem = match;
        }
        finally
        {
            _suppressTreeSelection = false;
        }
    }

    private static FolderNode? FindFolderNode(FolderNode root, string fullPath)
    {
        if (string.Equals(root.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        for (var i = 0; i < root.Children.Count; i++)
        {
            var found = FindFolderNode(root.Children[i], fullPath);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private void ResolveVisual(string fullPath, string extension, bool isDirectory, out Geometry iconGeometry, out ArcDesignTokenKind iconToken, out string typeLabel)
    {
        if (isDirectory)
        {
            iconGeometry = ArcIcons.Folder;
            iconToken = ArcDesignTokenKind.Warning;
            typeLabel = "Folder";
            return;
        }

        var assetType = AssetType.Unknown;
        if (_workspace?.AssetCatalog != null && _workspace.AssetCatalog.TryGetBySourcePath(fullPath, out var catalogEntry))
        {
            assetType = catalogEntry.AssetType;
        }

        switch (extension.ToLowerInvariant())
        {
            case ".gmat":
                iconGeometry = ArcIcons.SlidersHorizontal;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Material";
                return;
            case ".gscene":
                iconGeometry = ArcIcons.Layers;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Scene";
                return;
            case ".gshdr":
            case ".gcomp":
            case ".ggraph":
            case ".hlsl":
                iconGeometry = ArcIcons.FileCode2;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Shader";
                return;
            case ".obj":
            case ".fbx":
            case ".gltf":
            case ".glb":
                iconGeometry = ArcIcons.Box;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Mesh";
                return;
            case ".png":
            case ".jpg":
            case ".jpeg":
            case ".tga":
            case ".dds":
            case ".hdr":
            case ".exr":
                iconGeometry = ArcIcons.FileImage;
                iconToken = ArcDesignTokenKind.Success;
                typeLabel = "Texture";
                return;
            case ".wav":
            case ".ogg":
            case ".mp3":
            case ".bank":
                iconGeometry = ArcIcons.Volume2;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Audio";
                return;
            case ".json":
            case ".xml":
                iconGeometry = ArcIcons.FileText;
                iconToken = ArcDesignTokenKind.TextSecondary;
                typeLabel = "Config";
                return;
            case ".meta":
                iconGeometry = ArcIcons.FileText;
                iconToken = ArcDesignTokenKind.TextMuted;
                typeLabel = "Meta";
                return;
        }

        switch (assetType)
        {
            case AssetType.Material:
                iconGeometry = ArcIcons.SlidersHorizontal;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Material";
                return;
            case AssetType.Scene:
                iconGeometry = ArcIcons.Layers;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Scene";
                return;
            case AssetType.Shader:
            case AssetType.ComputeShader:
            case AssetType.WorkGraph:
                iconGeometry = ArcIcons.FileCode2;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Shader";
                return;
            case AssetType.Mesh:
                iconGeometry = ArcIcons.Box;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Mesh";
                return;
            case AssetType.Texture:
                iconGeometry = ArcIcons.FileImage;
                iconToken = ArcDesignTokenKind.Success;
                typeLabel = "Texture";
                return;
            case AssetType.VirtualTexture:
                iconGeometry = ArcIcons.FileImage;
                iconToken = ArcDesignTokenKind.Success;
                typeLabel = "Virtual Texture";
                return;
            case AssetType.Audio:
                iconGeometry = ArcIcons.Volume2;
                iconToken = ArcDesignTokenKind.Warning;
                typeLabel = "Audio";
                return;
            case AssetType.EntityPrefab:
                iconGeometry = ArcIcons.Package;
                iconToken = ArcDesignTokenKind.Accent;
                typeLabel = "Prefab";
                return;
            default:
                iconGeometry = ArcIcons.File;
                iconToken = ArcDesignTokenKind.TextSecondary;
                typeLabel = "Asset";
                return;
        }
    }

    private Control BuildAssetListRow(AssetEntryInfo item, INameScope scope)
    {
        if (item == null)
        {
            return new Border();
        }

        var iconGlyph = new ArcGlyph
        {
            Data = item.IconGeometry,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(iconGlyph, ArcGlyph.ForegroundProperty, item.IconToken);

        var nameBlock = new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(nameBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var metaBlock = new TextBlock
        {
            Text = item.IsDirectory ? "Folder" : $"{item.TypeLabel} · {FormatSize(item.SizeBytes)}",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        ArcTokens.Bind(metaBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            Height = 24,
            Margin = new Thickness(4, 0),
        };
        Grid.SetColumn(iconGlyph, 0);
        Grid.SetColumn(nameBlock, 1);
        Grid.SetColumn(metaBlock, 2);
        grid.Children.Add(iconGlyph);
        grid.Children.Add(nameBlock);
        grid.Children.Add(metaBlock);
        return grid;
    }

    private Control BuildAssetGridTile(AssetEntryInfo item, INameScope scope)
    {
        if (item == null)
        {
            return new Border();
        }

        var iconGlyph = new ArcGlyph
        {
            Data = item.IconGeometry,
            Size = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(iconGlyph, ArcGlyph.ForegroundProperty, item.IconToken);

        var iconFrame = new Border
        {
            Width = 44,
            Height = 44,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
            Child = iconGlyph,
        };
        ArcTokens.Bind(iconFrame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(iconFrame, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        ArcTokens.Bind(iconFrame, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);

        var nameBlock = new TextBlock
        {
            Text = item.Name,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(nameBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Width = 82,
            Height = 84,
            Margin = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stack.Children.Add(iconFrame);
        stack.Children.Add(nameBlock);
        return stack;
    }

    private static void ConfigureAssetListStyles(ListBox listBox)
    {
        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(0, 1)));
        itemStyle.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 1)));
        itemStyle.Setters.Add(new Setter(TemplatedControl.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusStep15)));

        var hoverContentStyle = new Style(x => x.OfType<ListBoxItem>().Class(":pointerover").Template().OfType<ContentPresenter>());
        hoverContentStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension(ArcDesignTokenKind.SurfaceMuted)));
        hoverContentStyle.Setters.Add(new Setter(ContentPresenter.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusStep15)));

        var selectedContentStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>());
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("StudioSelectionBrush")));
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, new DynamicResourceExtension("StudioSelectionBorderBrush")));
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.BorderThicknessProperty, new Thickness(1)));
        selectedContentStyle.Setters.Add(new Setter(ContentPresenter.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusStep15)));

        var selectedHoverContentStyle = new Style(x => x.OfType<ListBoxItem>().Class(":selected").Class(":pointerover").Template().OfType<ContentPresenter>());
        selectedHoverContentStyle.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("StudioSelectionBrush")));

        var gridItemStyle = new Style(x => x.OfType<ListBox>().Class("grid").Descendant().OfType<ListBoxItem>());
        gridItemStyle.Setters.Add(new Setter(Layoutable.WidthProperty, 92.0));
        gridItemStyle.Setters.Add(new Setter(Layoutable.HeightProperty, 94.0));
        gridItemStyle.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(3)));
        gridItemStyle.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4)));
        gridItemStyle.Setters.Add(new Setter(TemplatedControl.CornerRadiusProperty, new DynamicResourceExtension(ArcDesignTokenKind.RadiusControl)));

        listBox.Styles.Add(itemStyle);
        listBox.Styles.Add(hoverContentStyle);
        listBox.Styles.Add(selectedContentStyle);
        listBox.Styles.Add(selectedHoverContentStyle);
        listBox.Styles.Add(gridItemStyle);
    }

    private static string FormatSize(long sizeBytes)
    {
        if (sizeBytes < 1024)
        {
            return $"{sizeBytes} B";
        }

        if (sizeBytes < 1024 * 1024)
        {
            return $"{sizeBytes / 1024.0:0.#} KB";
        }

        return $"{sizeBytes / (1024.0 * 1024.0):0.#} MB";
    }
}
