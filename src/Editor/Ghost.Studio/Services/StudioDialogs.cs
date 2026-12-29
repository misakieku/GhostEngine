using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Services;

public enum UnsavedPromptResult
{
    Save,
    Discard,
    Cancel,
}

/// <summary>
/// Native Avalonia <see cref="IStorageProvider"/> file/folder pickers and modal Studio confirmation dialogs.
/// </summary>
public static class StudioDialogs
{
    public static async Task<string?> ShowOpenProjectDialogAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Ghost Project",
            AllowMultiple = false,
            FileTypeFilter = new List<FilePickerFileType>
            {
                new FilePickerFileType("Ghost Project Files") { Patterns = new[] { "*.ghostproj" } },
            },
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> ShowSaveSceneDialogAsync(Window owner, string? initialDir, string suggestedName)
    {
        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
        {
            startFolder = await owner.StorageProvider.TryGetFolderFromPathAsync(initialDir);
        }

        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Scene",
            SuggestedFileName = suggestedName,
            DefaultExtension = SceneAssetDocument.EXTENSION.TrimStart('.'),
            SuggestedStartLocation = startFolder,
            FileTypeChoices = new List<FilePickerFileType>
            {
                new FilePickerFileType("Ghost Scene Files") { Patterns = new[] { $"*{SceneAssetDocument.EXTENSION}" } },
            },
        });

        return file?.TryGetLocalPath();
    }

    public static async Task<string?> ShowOpenSceneDialogAsync(Window owner, string? initialDir)
    {
        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
        {
            startFolder = await owner.StorageProvider.TryGetFolderFromPathAsync(initialDir);
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Scene",
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
            FileTypeFilter = new List<FilePickerFileType>
            {
                new FilePickerFileType("Ghost Scene Files") { Patterns = new[] { $"*{SceneAssetDocument.EXTENSION}" } },
            },
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> ShowPickFolderDialogAsync(Window owner, string title, string? initialDir = null)
    {
        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
        {
            startFolder = await owner.StorageProvider.TryGetFolderFromPathAsync(initialDir);
        }

        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public static async Task<UnsavedPromptResult> ShowConfirmUnsavedChangesAsync(Window owner, string title, string message)
    {
        var tcs = new TaskCompletionSource<UnsavedPromptResult>();
        var dialog = new ArcWindow
        {
            Title = title,
            Width = 440,
            MinWidth = 360,
            MinHeight = 140,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var root = new StackPanel { Spacing = 14, Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Primary, Size = ControlSize.Small, IsDefault = true };
        saveBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(UnsavedPromptResult.Save);
            dialog.Close();
        };

        var discardBtn = new ArcButton { Content = "Don't Save", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        discardBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(UnsavedPromptResult.Discard);
            dialog.Close();
        };

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(UnsavedPromptResult.Cancel);
            dialog.Close();
        };

        buttons.Children.Add(saveBtn);
        buttons.Children.Add(discardBtn);
        buttons.Children.Add(cancelBtn);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(UnsavedPromptResult.Cancel);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    public static async Task<(string ProjectName, string ParentDirectory)?> ShowCreateProjectDialogAsync(Window owner, string? defaultParentDir = null)
    {
        var tcs = new TaskCompletionSource<(string ProjectName, string ParentDirectory)?>();
        var dialog = new ArcWindow
        {
            Title = "New Ghost Project",
            Width = 480,
            MinWidth = 380,
            MinHeight = 180,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var nameBox = new Input { Label = "Project Name", Text = "NewGhostProject", Placeholder = "Project name", Size = ControlSize.Small };
        var dirBox = new Input
        {
            IsLabelVisible = false,
            Text = defaultParentDir ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Placeholder = "Parent directory",
            Size = ControlSize.Small,
        };
        var errorText = new TextBlock { FontSize = 11, IsVisible = false };
        ArcTokens.Bind(errorText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        var browseBtn = new ArcButton { Content = "Browse...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        browseBtn.Click += async (_, _) =>
        {
            var picked = await ShowPickFolderDialogAsync(dialog, "Select Parent Directory", dirBox.Text);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                dirBox.Text = picked;
            }
        };

        var dirRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(dirBox, 0);
        Grid.SetColumn(browseBtn, 1);
        dirRow.Children.Add(dirBox);
        dirRow.Children.Add(browseBtn);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var createBtn = new ArcButton { Content = "Create", Variant = ButtonVariant.Primary, Size = ControlSize.Small, IsDefault = true };
        createBtn.Click += (_, _) =>
        {
            var name = nameBox.Text?.Trim() ?? string.Empty;
            var parent = dirBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parent))
            {
                errorText.Text = "Project name and parent directory are required.";
                errorText.IsVisible = true;
                return;
            }

            tcs.TrySetResult((name, parent));
            dialog.Close();
        };

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(null);
            dialog.Close();
        };

        buttons.Children.Add(createBtn);
        buttons.Children.Add(cancelBtn);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(nameBox);
        root.Children.Add(new TextBlock { Text = "Parent Directory", FontSize = 12, FontWeight = FontWeight.Medium });
        root.Children.Add(dirRow);
        root.Children.Add(errorText);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(null);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    public static async Task<string?> ShowSaveLayoutPresetDialogAsync(Window owner)
    {
        var tcs = new TaskCompletionSource<string?>();
        var dialog = new ArcWindow
        {
            Title = "Save Layout Preset",
            Width = 380,
            MinWidth = 320,
            MinHeight = 140,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var nameBox = new Input { Label = "Preset Name", Placeholder = "e.g. Material Authoring", Size = ControlSize.Small };
        var errorText = new TextBlock { FontSize = 11, IsVisible = false };
        ArcTokens.Bind(errorText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        void Submit()
        {
            var raw = nameBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                errorText.Text = "Preset name is required.";
                errorText.IsVisible = true;
                return;
            }

            tcs.TrySetResult(raw);
            dialog.Close();
        }

        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                Submit();
                e.Handled = true;
            }
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Primary, Size = ControlSize.Small, IsDefault = true };
        saveBtn.Click += (_, _) => Submit();

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(null);
            dialog.Close();
        };

        buttons.Children.Add(saveBtn);
        buttons.Children.Add(cancelBtn);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(nameBox);
        root.Children.Add(errorText);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Opened += (_, _) => nameBox.Focus();
        dialog.Closed += (_, _) => tcs.TrySetResult(null);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    public static async Task<bool> ShowConfirmDeleteAssetsAsync(Window owner, IReadOnlyList<string> paths, IReadOnlyList<string> referencingFiles, bool recycleBinAvailable)
    {
        var tcs = new TaskCompletionSource<bool>();
        var dialog = new ArcWindow
        {
            Title = paths.Count == 1 ? $"Delete '{Path.GetFileName(paths[0])}'?" : $"Delete {paths.Count} Selected Items?",
            Width = 480,
            MinWidth = 380,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var root = new StackPanel { Spacing = 12, Margin = new Thickness(18) };

        var modeDesc = recycleBinAvailable
            ? "Source files and .meta sidecars will be moved to the Recycle Bin. Baked cache files will be removed."
            : "Source files, .meta sidecars, and baked cache files will be permanently deleted.";

        root.Children.Add(new TextBlock
        {
            Text = modeDesc,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
        });

        var previewLines = new List<string>(Math.Min(paths.Count, 8));
        for (var i = 0; i < Math.Min(paths.Count, 8); i++)
        {
            previewLines.Add($"• {Path.GetFileName(paths[i])}");
        }

        if (paths.Count > 8)
        {
            previewLines.Add($"• ...and {paths.Count - 8} more item(s)");
        }

        var itemsBox = new Border
        {
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = string.Join(Environment.NewLine, previewLines),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        ArcTokens.Bind(itemsBox, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(itemsBox, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        ArcTokens.Bind(itemsBox, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);
        root.Children.Add(itemsBox);

        if (referencingFiles.Count > 0)
        {
            var refPreview = new List<string>(Math.Min(referencingFiles.Count, 6));
            for (var i = 0; i < Math.Min(referencingFiles.Count, 6); i++)
            {
                refPreview.Add($"• {referencingFiles[i]}");
            }

            if (referencingFiles.Count > 6)
            {
                refPreview.Add($"• ...and {referencingFiles.Count - 6} more file(s)");
            }

            var warnHeader = new TextBlock
            {
                Text = $"Warning: Referenced by {referencingFiles.Count} project file(s):",
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
            };
            ArcTokens.Bind(warnHeader, TextBlock.ForegroundProperty, ArcDesignTokenKind.Warning);

            var warnBody = new TextBlock
            {
                Text = string.Join(Environment.NewLine, refPreview),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };

            var warnStack = new StackPanel { Spacing = 4 };
            warnStack.Children.Add(warnHeader);
            warnStack.Children.Add(warnBody);

            var warnBox = new Border
            {
                Padding = new Thickness(10, 8),
                BorderThickness = new Thickness(1),
                Child = warnStack,
            };
            ArcTokens.Bind(warnBox, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
            ArcTokens.Bind(warnBox, Border.BorderBrushProperty, ArcDesignTokenKind.Warning);
            ArcTokens.Bind(warnBox, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);
            root.Children.Add(warnBox);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var deleteBtn = new ArcButton
        {
            Content = recycleBinAvailable ? "Move to Recycle Bin" : "Delete Permanently",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        deleteBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(true);
            dialog.Close();
        };

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(false);
            dialog.Close();
        };

        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(deleteBtn);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(false);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    public static async Task<(string AudioBackend, string TextureCompressor)?> ShowProjectSettingsDialogAsync(Window owner, Project project)
    {
        var tcs = new TaskCompletionSource<(string AudioBackend, string TextureCompressor)?>();
        var settings = GhostEngineSettings.Load();

        var dialog = new ArcWindow
        {
            Title = $"Project Settings - {project.Name}",
            Width = 520,
            MinWidth = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var audioBox = new ComboBox
        {
            ItemsSource = new[] { "Miniaudio", "Fmod" },
            SelectedItem = string.Equals(project.AudioBackend, "Fmod", StringComparison.OrdinalIgnoreCase) ? "Fmod" : "Miniaudio",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var compressorBox = new ComboBox
        {
            ItemsSource = new[] { TextureCompressorLoader.BACKEND_BCN_ENCODER, TextureCompressorLoader.BACKEND_NVTT },
            SelectedItem = string.Equals(project.TextureCompressor, TextureCompressorLoader.BACKEND_NVTT, StringComparison.OrdinalIgnoreCase)
                ? TextureCompressorLoader.BACKEND_NVTT
                : TextureCompressorLoader.BACKEND_BCN_ENCODER,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var fmodStatus = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        var fmodLocateBtn = new ArcButton { Content = "Locate FMOD SDK...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        var fmodRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(fmodStatus, 0);
        Grid.SetColumn(fmodLocateBtn, 1);
        fmodRow.Children.Add(fmodStatus);
        fmodRow.Children.Add(fmodLocateBtn);

        var nvttStatus = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        var nvttLocateBtn = new ArcButton { Content = "Locate NVTT3 SDK...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        var nvttRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(nvttStatus, 0);
        Grid.SetColumn(nvttLocateBtn, 1);
        nvttRow.Children.Add(nvttStatus);
        nvttRow.Children.Add(nvttLocateBtn);

        void RefreshSdkStatuses()
        {
            var isFmod = string.Equals(audioBox.SelectedItem as string, "Fmod", StringComparison.OrdinalIgnoreCase);
            var fmodDir = settings.ResolveFmodSdkPath();
            fmodRow.IsVisible = isFmod;
            fmodStatus.Text = !string.IsNullOrEmpty(fmodDir)
                ? $"FMOD SDK found: {fmodDir}"
                : "FMOD SDK not configured. Select your FMOD Engine API folder.";
            ArcTokens.Bind(fmodStatus, TextBlock.ForegroundProperty, !string.IsNullOrEmpty(fmodDir) ? ArcDesignTokenKind.Success : ArcDesignTokenKind.Warning);

            var isNvtt = string.Equals(compressorBox.SelectedItem as string, TextureCompressorLoader.BACKEND_NVTT, StringComparison.OrdinalIgnoreCase);
            var nvttDir = settings.ResolveNvttSdkPath();
            nvttRow.IsVisible = isNvtt;
            nvttStatus.Text = !string.IsNullOrEmpty(nvttDir)
                ? $"NVTT3 SDK found: {nvttDir}"
                : "NVTT3 SDK not configured. Select your NVIDIA Texture Tools 3 folder.";
            ArcTokens.Bind(nvttStatus, TextBlock.ForegroundProperty, !string.IsNullOrEmpty(nvttDir) ? ArcDesignTokenKind.Success : ArcDesignTokenKind.Warning);
        }

        audioBox.SelectionChanged += (_, _) => RefreshSdkStatuses();
        compressorBox.SelectionChanged += (_, _) => RefreshSdkStatuses();

        fmodLocateBtn.Click += async (_, _) =>
        {
            var picked = await ShowPickFolderDialogAsync(dialog, "Select FMOD Engine API Windows Folder", settings.FmodSdkPath);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                settings.FmodSdkPath = picked;
                settings.Save();
                RefreshSdkStatuses();
            }
        };

        nvttLocateBtn.Click += async (_, _) =>
        {
            var picked = await ShowPickFolderDialogAsync(dialog, "Select NVIDIA Texture Tools 3 Folder", settings.NvttSdkPath);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                settings.NvttSdkPath = picked;
                settings.Save();
                RefreshSdkStatuses();
            }
        };

        RefreshSdkStatuses();

        var saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Primary, Size = ControlSize.Small, IsDefault = true };
        saveBtn.Click += (_, _) =>
        {
            var selectedAudio = audioBox.SelectedItem as string ?? "Miniaudio";
            var selectedCompressor = compressorBox.SelectedItem as string ?? TextureCompressorLoader.BACKEND_BCN_ENCODER;
            tcs.TrySetResult((selectedAudio, selectedCompressor));
            dialog.Close();
        };

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(null);
            dialog.Close();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(saveBtn);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Audio Backend (Game Build)", FontSize = 12, FontWeight = FontWeight.Medium });
        root.Children.Add(audioBox);
        root.Children.Add(fmodRow);
        root.Children.Add(new TextBlock { Text = "Texture Compressor (Offline Bake)", FontSize = 12, FontWeight = FontWeight.Medium, Margin = new Thickness(0, 6, 0, 0) });
        root.Children.Add(compressorBox);
        root.Children.Add(nvttRow);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(null);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }
}
