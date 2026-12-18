using Avalonia;
using Avalonia.Controls;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Documents;
using Ghost.Studio.Services;
using System.Collections.Generic;
using System.Threading.Tasks;
using TKCode.Arc;

namespace Ghost.Studio.Dialogs;

/// <summary>
/// Modal staging window opened when dropping files or folders into the Project Browser,
/// allowing pre-import configuration, bulk edits, and optional PBR ORM packing before baking once.
/// </summary>
public static class ImportStagingWindow
{
    public static async Task<bool> ShowAsync(Window owner, StudioWorkspaceContext workspace, IReadOnlyList<PendingImportItem> items, IReadOnlyList<PendingOrmPackGroup> ormGroups, string targetDirectoryDisplay)
    {
        var tcs = new TaskCompletionSource<bool>();
        var dialog = new ArcWindow
        {
            Title = "Import Assets",
            Width = 940,
            Height = 640,
            MinWidth = 680,
            MinHeight = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };

        var stagingControl = new AssetImportStagingControl(workspace, ImportStagingMode.DragDropModal, targetDirectoryDisplay);
        stagingControl.LoadDroppedBatch(items, ormGroups);
        stagingControl.CompletedModalRequested += confirmed =>
        {
            tcs.TrySetResult(confirmed);
            dialog.Close();
        };

        dialog.Content = stagingControl;
        dialog.Closed += (_, _) => tcs.TrySetResult(false);

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }
}
