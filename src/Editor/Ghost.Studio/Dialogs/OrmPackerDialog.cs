using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Ghost.AssetForge.Core.Utilities;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Dialogs;

/// <summary>
/// Dialog for manually packing separate Occlusion (R), Roughness/Glossiness (G), and Metallic (B) textures
/// into a single linear <c>*_orm.png</c> asset compatible with <c>StandardLit.gshdr</c>.
/// </summary>
public static class OrmPackerDialog
{
    public static async Task<bool> ShowAsync(Window owner, StudioWorkspaceContext workspace, IReadOnlyList<string> selectedPaths, string targetDirectory)
    {
        var tcs = new TaskCompletionSource<bool>();
        var dialog = new ArcWindow
        {
            Title = "Pack ORM Texture (R=AO, G=Roughness, B=Metallic)",
            Width = 540,
            MinWidth = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var detected = OrmTexturePacker.DetectOrmGroups(selectedPaths);
        string? initialAo = detected.Count > 0 ? detected[0].OcclusionPath : null;
        string? initialRough = detected.Count > 0 ? detected[0].RoughnessPath : null;
        var initialInvertRough = detected.Count > 0 && detected[0].InvertRoughness;
        string? initialMetal = detected.Count > 0 ? detected[0].MetallicPath : null;

        if (detected.Count == 0 && selectedPaths.Count > 0)
        {
            for (var i = 0; i < selectedPaths.Count; i++)
            {
                var name = Path.GetFileNameWithoutExtension(selectedPaths[i]);
                if (initialAo == null && (name.Contains("ao", StringComparison.OrdinalIgnoreCase) || name.Contains("occ", StringComparison.OrdinalIgnoreCase)))
                {
                    initialAo = selectedPaths[i];
                }
                else if (initialRough == null && (name.Contains("rough", StringComparison.OrdinalIgnoreCase) || name.Contains("gloss", StringComparison.OrdinalIgnoreCase)))
                {
                    initialRough = selectedPaths[i];
                    initialInvertRough = name.Contains("gloss", StringComparison.OrdinalIgnoreCase);
                }
                else if (initialMetal == null && name.Contains("metal", StringComparison.OrdinalIgnoreCase))
                {
                    initialMetal = selectedPaths[i];
                }
            }
        }

        var defaultStem = detected.Count > 0
            ? detected[0].Stem
            : (selectedPaths.Count > 0 ? Path.GetFileNameWithoutExtension(selectedPaths[0]) : "material");

        var aoBox = new Input { IsLabelVisible = false, Size = ControlSize.Small, Text = initialAo ?? string.Empty, Placeholder = "Optional (default 1.0)" };
        var roughBox = new Input { IsLabelVisible = false, Size = ControlSize.Small, Text = initialRough ?? string.Empty, Placeholder = "Optional (default 0.5)" };
        var metalBox = new Input { IsLabelVisible = false, Size = ControlSize.Small, Text = initialMetal ?? string.Empty, Placeholder = "Optional (default 0.0)" };
        var invertRoughCb = new Checkbox { Content = "Invert G (Glossiness -> Roughness)", IsChecked = initialInvertRough, FontSize = 11.5 };
        var outNameBox = new Input { Label = "Output Filename", Size = ControlSize.Small, Text = $"{defaultStem}_orm.png" };
        var errorText = new TextBlock { FontSize = 11, IsVisible = false };
        ArcTokens.Bind(errorText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        Control MakeFileRow(string label, Input box)
        {
            var browseBtn = new ArcButton { Content = "...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small, Width = 34 };
            browseBtn.Click += async (_, _) =>
            {
                var startDir = !string.IsNullOrWhiteSpace(box.Text) ? Path.GetDirectoryName(box.Text) : targetDirectory;
                IStorageFolder? startFolder = !string.IsNullOrWhiteSpace(startDir) && Directory.Exists(startDir)
                    ? await dialog.StorageProvider.TryGetFolderFromPathAsync(startDir)
                    : null;

                var picked = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = $"Select {label} Texture",
                    AllowMultiple = false,
                    SuggestedStartLocation = startFolder,
                    FileTypeFilter = new List<FilePickerFileType>
                    {
                        new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.tga", "*.bmp" } },
                    },
                });
                if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } local)
                {
                    box.Text = local;
                }
            };

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*,Auto"), ColumnSpacing = 6 };
            var lbl = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            ArcTokens.Bind(lbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(box, 1);
            Grid.SetColumn(browseBtn, 2);
            row.Children.Add(lbl);
            row.Children.Add(box);
            row.Children.Add(browseBtn);
            return row;
        }

        var packBtn = new ArcButton { Content = "Pack & Bake", Variant = ButtonVariant.Primary, Size = ControlSize.Small, IsDefault = true };
        packBtn.Click += (_, _) =>
        {
            var aoPath = string.IsNullOrWhiteSpace(aoBox.Text) ? null : aoBox.Text.Trim();
            var roughPath = string.IsNullOrWhiteSpace(roughBox.Text) ? null : roughBox.Text.Trim();
            var metalPath = string.IsNullOrWhiteSpace(metalBox.Text) ? null : metalBox.Text.Trim();

            if (aoPath == null && roughPath == null && metalPath == null)
            {
                errorText.Text = "Select at least one input texture.";
                errorText.IsVisible = true;
                return;
            }

            var fileName = outNameBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                errorText.Text = "Output filename is required.";
                errorText.IsVisible = true;
                return;
            }

            if (!fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                fileName += ".png";
            }

            var primaryDir = workspace.ProjectService.AssetDirectories.LastOrDefault() ?? targetDirectory;
            var virtualSubDir = string.Empty;
            if (!string.IsNullOrEmpty(primaryDir) && !string.IsNullOrEmpty(targetDirectory))
            {
                var rel = Path.GetRelativePath(Path.GetFullPath(primaryDir), Path.GetFullPath(targetDirectory));
                virtualSubDir = rel == "." ? string.Empty : rel;
            }

            var group = new PendingOrmPackGroup
            {
                Stem = Path.GetFileNameWithoutExtension(fileName),
                TargetDirectory = targetDirectory,
                TargetVirtualSubDir = virtualSubDir,
                OcclusionPath = aoPath,
                RoughnessPath = roughPath,
                InvertRoughness = invertRoughCb.IsChecked == true,
                MetallicPath = metalPath,
                OutputFileName = fileName,
                Enabled = true,
                SkipSourceFiles = false,
            };

            workspace.AssetImportService?.EnqueueImport(Array.Empty<PendingImportItem>(), new[] { group });
            tcs.TrySetResult(true);
            dialog.Close();
        };

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(false);
            dialog.Close();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(packBtn);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(MakeFileRow("Occlusion (R)", aoBox));
        root.Children.Add(MakeFileRow("Roughness (G)", roughBox));
        root.Children.Add(invertRoughCb);
        root.Children.Add(MakeFileRow("Metallic (B)", metalBox));
        root.Children.Add(outNameBox);
        root.Children.Add(errorText);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(false);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }
}
