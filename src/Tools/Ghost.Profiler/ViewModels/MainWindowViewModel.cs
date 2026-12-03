using Avalonia.Threading;
using Ghost.Core.Profiling;
using Ghost.Profiler.Core;
using Ghost.Profiler.ViewModels.Tools;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ghost.Profiler.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ProfilerTraceSession _session = new();
    private readonly ProfilerConnectionService _connection;
    private readonly DispatcherTimer _uiRefreshTimer;

    private bool _hasPendingTimelineRefresh;
    private IProfilerToolViewModel _selectedTool;
    private string _connectionBadge = $"Listening: {ProfilerBinaryFormat.DEFAULT_PIPE_NAME}";
    private string? _shellStatusOverride;

    public ProfilerTraceSession Session => _session;
    public ProfilerConnectionService Connection => _connection;
    public FrameProfilerViewModel FrameProfiler { get; }
    public RenderGraphViewModel RenderGraphViewer { get; }
    public ObservableCollection<IProfilerToolViewModel> Tools { get; } = new();

    public IProfilerToolViewModel SelectedTool
    {
        get => _selectedTool;
        set
        {
            if (_selectedTool == value)
            {
                return;
            }

            _selectedTool.PropertyChanged -= OnSelectedToolPropertyChanged;
            _selectedTool = value;
            _selectedTool.PropertyChanged += OnSelectedToolPropertyChanged;
            _shellStatusOverride = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActiveStatusText));
            OnPropertyChanged(nameof(ActiveHintText));
        }
    }

    public string ConnectionBadge
    {
        get => _connectionBadge;
        private set
        {
            _connectionBadge = value;
            OnPropertyChanged();
        }
    }

    public string ActiveStatusText => _shellStatusOverride ?? _selectedTool.StatusText;
    public string ActiveHintText => _selectedTool.HintText;

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindowViewModel()
    {
        _connection = new ProfilerConnectionService(_session);

        FrameProfiler = new FrameProfilerViewModel(_session, _connection);
        RenderGraphViewer = new RenderGraphViewModel(_session, _connection);

        Tools.Add(FrameProfiler);
        Tools.Add(RenderGraphViewer);
        _selectedTool = FrameProfiler;
        _selectedTool.PropertyChanged += OnSelectedToolPropertyChanged;

        _connection.StateChanged += HandleConnectionStateChanged;
        _connection.SessionUpdated += () => _hasPendingTimelineRefresh = true;
        _connection.RenderGraphRegistryUpdated += () => Dispatcher.UIThread.Post(() => RenderGraphViewer.SyncRegistryFromSession());
        _connection.RenderGraphCaptured += snapshot => Dispatcher.UIThread.Post(() => RenderGraphViewer.OnSnapshotReceived(snapshot));

        _uiRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _uiRefreshTimer.Tick += (_, _) =>
        {
            if (_hasPendingTimelineRefresh)
            {
                _hasPendingTimelineRefresh = false;
                FrameProfiler.NotifyTimelineUpdated();
                UpdateConnectionBadge(_connection.State);
            }
        };
        _uiRefreshTimer.Start();

        _connection.StartListening(ProfilerBinaryFormat.DEFAULT_PIPE_NAME);
    }

    public void ClearSession()
    {
        _session.ClearData();
        _shellStatusOverride = null;
        for (var i = 0; i < Tools.Count; i++)
        {
            Tools[i].OnSessionCleared();
        }
        UpdateConnectionBadge(_connection.State);
        OnPropertyChanged(nameof(ActiveStatusText));
    }

    public bool LoadTraceFile(string filePath)
    {
        FrameProfiler.IsPaused = true;
        var res = _session.LoadFromFile(filePath);
        if (res.IsFailure)
        {
            _shellStatusOverride = res.Message ?? "Failed to load profiler trace.";
            OnPropertyChanged(nameof(ActiveStatusText));
            return false;
        }

        _shellStatusOverride = null;
        FrameProfiler.OnTraceLoaded(fitAll: true);
        RenderGraphViewer.SyncSnapshotsFromSession(selectLatest: true);

        int frameCount;
        int rgCount;
        lock (_session.SyncLock)
        {
            frameCount = _session.Frames.Count;
            rgCount = _session.RenderGraphSnapshots.Count;
        }

        if (frameCount == 0 && rgCount > 0)
        {
            SelectedTool = RenderGraphViewer;
        }

        ConnectionBadge = $"Trace File: {Path.GetFileName(filePath)} ({frameCount} frames, {rgCount} RG)";
        OnPropertyChanged(nameof(ActiveStatusText));
        return true;
    }

    public bool SaveTraceFile(string filePath, GprofExportSections sections)
    {
        var res = _session.SaveToFile(filePath, sections);
        _shellStatusOverride = res.IsSuccess
            ? $"Saved trace ({sections}) to {Path.GetFileName(filePath)}"
            : (res.Message ?? "Failed to save profiler trace.");
        OnPropertyChanged(nameof(ActiveStatusText));
        return res.IsSuccess;
    }

    public (int FrameCount, int TrackCount, int RenderGraphCount) GetExportCounts()
    {
        lock (_session.SyncLock)
        {
            return (_session.Frames.Count, _session.Tracks.Count, _session.RenderGraphSnapshots.Count);
        }
    }

    private void OnSelectedToolPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IProfilerToolViewModel.StatusText))
        {
            _shellStatusOverride = null;
            OnPropertyChanged(nameof(ActiveStatusText));
        }
        else if (e.PropertyName == nameof(IProfilerToolViewModel.HintText))
        {
            OnPropertyChanged(nameof(ActiveHintText));
        }
    }

    private void HandleConnectionStateChanged(ProfilerConnectionState state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateConnectionBadge(state);
            RenderGraphViewer.NotifyConnectionStateChanged();
        });
    }

    private void UpdateConnectionBadge(ProfilerConnectionState state)
    {
        ConnectionBadge = state switch
        {
            ProfilerConnectionState.Connected => $"Connected: {_session.ProcessName} (PID {_session.ProcessId}) | {_session.Frames.Count} frames",
            ProfilerConnectionState.Listening => $"Listening on pipe '{_connection.PipeName}'",
            _ => "Disconnected",
        };
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        _uiRefreshTimer.Stop();
        _connection.Dispose();
    }
}
