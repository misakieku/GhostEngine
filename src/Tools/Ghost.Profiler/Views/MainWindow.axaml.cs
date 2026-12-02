using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Ghost.Profiler.ViewModels;

namespace Ghost.Profiler.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(string? initialTraceFile)
    {
        InitializeComponent();

        _viewModel = new MainWindowViewModel();
        DataContext = _viewModel;

        TimelineControl.AttachSession(_viewModel.Session);

        _viewModel.TimelineDataChanged += () => TimelineControl.NotifySessionUpdated();
        _viewModel.FrameSelectionChanged += frameIndex => TimelineControl.SetSelectedFrame(frameIndex);
        _viewModel.TreeSelectionChanged += node =>
        {
            var primary = node.TimelineRefs.Count > 0 ? node.TimelineRefs[0] : ((int, int)?)null;
            TimelineControl.SetHighlightedScopes(node.TimelineRefs, primary);
        };
        _viewModel.ScrollToRowRequested += row => CallTreeList.ScrollIntoView(row);

        TimelineControl.FrameSelected += frame => _viewModel.SelectFrame(frame);
        TimelineControl.ScopeSelected += (trackIndex, scope) => _viewModel.SelectTimelineScope(trackIndex, scope);
        TimelineControl.UserInteracted += () =>
        {
            if (!_viewModel.IsPaused && !TimelineControl.FollowLatest)
            {
                _viewModel.IsPaused = true;
            }
        };

        if (!string.IsNullOrEmpty(initialTraceFile))
        {
            _viewModel.LoadTraceFile(initialTraceFile);
            TimelineControl.FitAll();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnPauseResumeClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.IsPaused = !_viewModel.IsPaused;
        if (!_viewModel.IsPaused)
        {
            TimelineControl.FollowLatest = true;
        }
    }

    private void OnFollowLatestClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.IsPaused = false;
        TimelineControl.FollowLatest = true;
        TimelineControl.NotifySessionUpdated();
    }

    private void OnFitAllClick(object? sender, RoutedEventArgs e)
    {
        TimelineControl.FollowLatest = false;
        TimelineControl.FitAll();
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.ClearSession();
        TimelineControl.ResetView();
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open GhostEngine Profiler Trace",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("GhostEngine Trace (*.gprof)")
                {
                    Patterns = new[] { "*.gprof" },
                },
            },
        });

        if (files.Count > 0)
        {
            var path = files[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path) && _viewModel.LoadTraceFile(path))
            {
                TimelineControl.FollowLatest = false;
                TimelineControl.FitAll();
            }
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save GhostEngine Profiler Trace",
            DefaultExtension = "gprof",
            SuggestedFileName = $"capture_{DateTime.Now:yyyyMMdd_HHmmss}.gprof",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("GhostEngine Trace (*.gprof)")
                {
                    Patterns = new[] { "*.gprof" },
                },
            },
        });

        if (file != null)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                _viewModel.SaveTraceFile(path);
            }
        }
    }

    private void OnRowToggleExpandClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CallTreeRow row })
        {
            _viewModel.ToggleExpand(row);
            e.Handled = true;
        }
    }

    private void OnTreeRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel.SelectedRow is { } row && row.Node.EndTick > row.Node.StartTick)
        {
            TimelineControl.FocusRange(row.Node.StartTick, row.Node.EndTick);
        }
    }

    private void OnSortNameClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.Name);
    private void OnSortTotalClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.TotalMs);
    private void OnSortSelfClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.SelfMs);
    private void OnSortCallsClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.Calls);
    private void OnSortAllocClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.Alloc);
    private void OnSortNativeAllocClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.NativeAlloc);
    private void OnSortPersistentAllocClick(object? sender, RoutedEventArgs e) => _viewModel.ToggleSort(CallTreeSortColumn.PersistentAlloc);
}
