using Avalonia.Controls;
using Avalonia.Interactivity;
using Ghost.Profiler.ViewModels.Tools;

namespace Ghost.Profiler.Views.Tools;

public sealed partial class RenderGraphView : UserControl
{
    private RenderGraphViewModel? _boundViewModel;

    public RenderGraphView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _boundViewModel = DataContext as RenderGraphViewModel;
        if (_boundViewModel != null)
        {
            MatrixControl.AttachViewModel(_boundViewModel);
            HeapMapControl.AttachViewModel(_boundViewModel);
        }
    }

    private void OnCaptureClick(object? sender, RoutedEventArgs e) => _boundViewModel?.RequestCapture();

    private void OnZoomOutClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.Zoom -= 0.1;
        }
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.Zoom += 0.1;
        }
    }

    private void OnZoomResetClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.Zoom = 1.0;
        }
    }

    private void OnHeapYZoomOutClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.HeapYZoom *= 0.75;
        }
    }

    private void OnHeapYZoomInClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.HeapYZoom *= 1.35;
        }
    }

    private void OnHeapYZoomResetClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.HeapYZoom = 1.0;
        }
    }

    private void OnCommandExpandClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null && sender is Button { DataContext: RenderGraphCommandRow row })
        {
            _boundViewModel.ToggleCommandExpand(row);
            e.Handled = true;
        }
    }

    private void OnInspectorLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null && sender is Button { DataContext: InspectorLinkItem link })
        {
            _boundViewModel.ActivateInspectorLink(link);
        }
    }
}
