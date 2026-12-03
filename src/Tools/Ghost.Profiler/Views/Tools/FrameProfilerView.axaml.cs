using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ghost.Profiler.ViewModels;
using Ghost.Profiler.ViewModels.Tools;

namespace Ghost.Profiler.Views.Tools;

public sealed partial class FrameProfilerView : UserControl
{
    private FrameProfilerViewModel? _boundViewModel;

    public FrameProfilerView()
    {
        InitializeComponent();

        TimelineControl.FrameSelected += frame => _boundViewModel?.SelectFrame(frame);
        TimelineControl.ScopeSelected += (trackIndex, scope) => _boundViewModel?.SelectTimelineScope(trackIndex, scope);
        TimelineControl.UserInteracted += () =>
        {
            if (_boundViewModel != null && !_boundViewModel.IsPaused && !TimelineControl.FollowLatest)
            {
                _boundViewModel.IsPaused = true;
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_boundViewModel != null)
        {
            _boundViewModel.TimelineDataChanged -= OnTimelineDataChanged;
            _boundViewModel.FrameSelectionChanged -= OnFrameSelectionChanged;
            _boundViewModel.TreeSelectionChanged -= OnTreeSelectionChanged;
            _boundViewModel.ScrollToRowRequested -= OnScrollToRowRequested;
            _boundViewModel.ResetTimelineViewRequested -= OnResetTimelineViewRequested;
            _boundViewModel.FitAllRequested -= OnFitAllRequested;
        }

        _boundViewModel = DataContext as FrameProfilerViewModel;
        if (_boundViewModel != null)
        {
            TimelineControl.AttachSession(_boundViewModel.Session);
            _boundViewModel.TimelineDataChanged += OnTimelineDataChanged;
            _boundViewModel.FrameSelectionChanged += OnFrameSelectionChanged;
            _boundViewModel.TreeSelectionChanged += OnTreeSelectionChanged;
            _boundViewModel.ScrollToRowRequested += OnScrollToRowRequested;
            _boundViewModel.ResetTimelineViewRequested += OnResetTimelineViewRequested;
            _boundViewModel.FitAllRequested += OnFitAllRequested;
            TimelineControl.NotifySessionUpdated();
        }
    }

    private void OnTimelineDataChanged() => TimelineControl.NotifySessionUpdated();
    private void OnFrameSelectionChanged(ulong? frameIndex) => TimelineControl.SetSelectedFrame(frameIndex);

    private void OnTreeSelectionChanged(Core.ProfileTreeNode node)
    {
        var primary = node.TimelineRefs.Count > 0 ? node.TimelineRefs[0] : ((int, int)?)null;
        TimelineControl.SetHighlightedScopes(node.TimelineRefs, primary);
    }

    private void OnScrollToRowRequested(CallTreeRow row) => CallTreeList.ScrollIntoView(row);
    private void OnResetTimelineViewRequested() => TimelineControl.ResetView();

    private void OnFitAllRequested()
    {
        TimelineControl.FollowLatest = false;
        TimelineControl.FitAll();
    }

    private void OnPauseResumeClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel == null)
        {
            return;
        }

        _boundViewModel.IsPaused = !_boundViewModel.IsPaused;
        if (!_boundViewModel.IsPaused)
        {
            TimelineControl.FollowLatest = true;
        }
    }

    private void OnFollowLatestClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel == null)
        {
            return;
        }

        _boundViewModel.IsPaused = false;
        TimelineControl.FollowLatest = true;
        TimelineControl.NotifySessionUpdated();
    }

    private void OnFitAllClick(object? sender, RoutedEventArgs e)
    {
        TimelineControl.FollowLatest = false;
        TimelineControl.FitAll();
    }

    private void OnRowToggleExpandClick(object? sender, RoutedEventArgs e)
    {
        if (_boundViewModel != null && sender is Button { DataContext: CallTreeRow row })
        {
            _boundViewModel.ToggleExpand(row);
            e.Handled = true;
        }
    }

    private void OnTreeRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_boundViewModel?.SelectedRow is { } row && row.Node.EndTick > row.Node.StartTick)
        {
            TimelineControl.FocusRange(row.Node.StartTick, row.Node.EndTick);
        }
    }

    private void OnSortNameClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.Name);
    private void OnSortTotalClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.TotalMs);
    private void OnSortSelfClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.SelfMs);
    private void OnSortCallsClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.Calls);
    private void OnSortAllocClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.Alloc);
    private void OnSortNativeAllocClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.NativeAlloc);
    private void OnSortPersistentAllocClick(object? sender, RoutedEventArgs e) => _boundViewModel?.ToggleSort(CallTreeSortColumn.PersistentAlloc);
}
