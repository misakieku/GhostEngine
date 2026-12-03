using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Ghost.AssetForge.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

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
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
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

        var saveBtn = new Button { Content = "Save", IsDefault = true };
        saveBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(UnsavedPromptResult.Save);
            dialog.Close();
        };

        var discardBtn = new Button { Content = "Don't Save" };
        discardBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(UnsavedPromptResult.Discard);
            dialog.Close();
        };

        var cancelBtn = new Button { Content = "Cancel", IsCancel = true };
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
        var dialog = new Window
        {
            Title = "New Ghost Project",
            Width = 480,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
        };

        var nameBox = new TextBox { Text = "NewGhostProject", PlaceholderText = "Project name" };
        var dirBox = new TextBox
        {
            Text = defaultParentDir ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            PlaceholderText = "Parent directory",
        };
        var errorText = new TextBlock { Foreground = Brushes.IndianRed, FontSize = 11, IsVisible = false };

        var browseBtn = new Button { Content = "Browse..." };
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

        var createBtn = new Button { Content = "Create", IsDefault = true };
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

        var cancelBtn = new Button { Content = "Cancel", IsCancel = true };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(null);
            dialog.Close();
        };

        buttons.Children.Add(createBtn);
        buttons.Children.Add(cancelBtn);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Project Name", FontSize = 12 });
        root.Children.Add(nameBox);
        root.Children.Add(new TextBlock { Text = "Parent Directory", FontSize = 12 });
        root.Children.Add(dirRow);
        root.Children.Add(errorText);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(null);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }
}
