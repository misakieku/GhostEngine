using Avalonia.Controls;
using Avalonia.Interactivity;
using Ghost.Profiler.Core;

namespace Ghost.Profiler.Views.Dialogs;

public sealed partial class SaveGprofDialog : Window
{
    public SaveGprofDialog()
        : this(0, 0, 0)
    {
    }

    public SaveGprofDialog(int frameCount, int trackCount, int renderGraphSnapshotCount)
    {
        InitializeComponent();

        var hasTimeline = frameCount > 0;
        var hasRenderGraphs = renderGraphSnapshotCount > 0;

        TimelineCheckBox.Content = hasTimeline
            ? $"CPU / GPU Timeline ({frameCount} frames, {trackCount} tracks)"
            : "CPU / GPU Timeline (empty)";
        TimelineCheckBox.IsEnabled = hasTimeline;
        TimelineCheckBox.IsChecked = hasTimeline;

        RenderGraphCheckBox.Content = hasRenderGraphs
            ? $"Render Graph Snapshots ({renderGraphSnapshotCount} captured)"
            : "Render Graph Snapshots (empty)";
        RenderGraphCheckBox.IsEnabled = hasRenderGraphs;
        RenderGraphCheckBox.IsChecked = hasRenderGraphs;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        var sections = GprofExportSections.None;
        if (TimelineCheckBox.IsChecked == true)
        {
            sections |= GprofExportSections.Timeline;
        }
        if (RenderGraphCheckBox.IsChecked == true)
        {
            sections |= GprofExportSections.RenderGraph;
        }

        if (sections == GprofExportSections.None)
        {
            ValidationText.Text = "Select at least one section to export.";
            ValidationText.IsVisible = true;
            return;
        }

        Close(sections);
    }
}
