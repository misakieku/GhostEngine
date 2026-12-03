using Ghost.Core.Profiling;
using Ghost.Profiler.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ghost.Profiler.ViewModels.Tools;

public enum CallTreeSortColumn
{
    TotalMs = 0,
    SelfMs = 1,
    Calls = 2,
    Name = 3,
    Alloc = 4,
    NativeAlloc = 5,
    PersistentAlloc = 6,
}

public sealed class FrameProfilerViewModel : IProfilerToolViewModel
{
    private readonly ProfilerTraceSession _session;
    private readonly ProfilerConnectionService _connection;
    private readonly HashSet<ProfileTreeNode> _expandedNodes = new();

    private List<ProfileTreeNode> _treeRoots = new();
    private CallTreeMode _treeMode = CallTreeMode.Raw;
    private CallTreeSortColumn _sortColumn = CallTreeSortColumn.TotalMs;
    private bool _sortDescending = true;
    private string _searchQuery = string.Empty;
    private bool _isPaused;
    private bool _isolateSelectedSubtree;
    private string _statusText = "Click any frame or scope bar on the timeline to inspect details.";

    private CapturedFrame? _inspectedFrame;
    private (int TrackIndex, TimelineScope Scope)? _inspectedScope;
    private CallTreeRow? _selectedRow;

    public string Id => "timeline";
    public string Title => "Timeline";
    public string IconGlyph => "\udb81\ude6e";
    public string HintText => "Wheel: Zoom  |  Drag: Pan  |  Click Frame/Scope: Inspect Tree";

    public ProfilerTraceSession Session => _session;
    public ObservableCollection<CallTreeRow> VisibleRows { get; } = new();

    public CallTreeMode TreeMode
    {
        get => _treeMode;
        set
        {
            if (_treeMode == value)
            {
                return;
            }

            _treeMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMergedMode));
            RebuildTree();
        }
    }

    public bool IsMergedMode
    {
        get => _treeMode == CallTreeMode.Merged;
        set => TreeMode = value ? CallTreeMode.Merged : CallTreeMode.Raw;
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (string.Equals(_searchQuery, value, StringComparison.Ordinal))
            {
                return;
            }

            _searchQuery = value ?? string.Empty;
            OnPropertyChanged();
            RebuildTree();
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value)
            {
                return;
            }

            _isPaused = value;
            _connection.Paused = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RecordButtonLabel));
        }
    }

    public string RecordButtonLabel => _isPaused ? "Resume" : "Pause";

    public bool IsolateSelectedSubtree
    {
        get => _isolateSelectedSubtree;
        set
        {
            if (_isolateSelectedSubtree == value)
            {
                return;
            }

            _isolateSelectedSubtree = value;
            OnPropertyChanged();
            RebuildTree();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (string.Equals(_statusText, value, StringComparison.Ordinal))
            {
                return;
            }

            _statusText = value;
            OnPropertyChanged();
        }
    }

    public CallTreeRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_selectedRow == value)
            {
                return;
            }

            _selectedRow = value;
            OnPropertyChanged();
            if (value != null)
            {
                TreeSelectionChanged?.Invoke(value.Node);
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? TimelineDataChanged;
    public event Action<ulong?>? FrameSelectionChanged;
    public event Action<ProfileTreeNode>? TreeSelectionChanged;
    public event Action<CallTreeRow>? ScrollToRowRequested;
    public event Action? ResetTimelineViewRequested;
    public event Action? FitAllRequested;

    public FrameProfilerViewModel(ProfilerTraceSession session, ProfilerConnectionService connection)
    {
        _session = session;
        _connection = connection;
    }

    public void NotifyTimelineUpdated()
    {
        TimelineDataChanged?.Invoke();
    }

    public void OnTraceLoaded(bool fitAll)
    {
        IsPaused = true;
        _inspectedFrame = null;
        _inspectedScope = null;
        _treeRoots.Clear();
        VisibleRows.Clear();

        lock (_session.SyncLock)
        {
            if (_session.Frames.Count > 0)
            {
                _inspectedFrame = _session.Frames[0];
            }
        }

        if (_inspectedFrame.HasValue)
        {
            SelectFrame(_inspectedFrame.Value);
        }
        else
        {
            FrameSelectionChanged?.Invoke(null);
            StatusText = "No timeline frames in loaded trace.";
        }

        TimelineDataChanged?.Invoke();
        if (fitAll)
        {
            FitAllRequested?.Invoke();
        }
    }

    public void OnSessionCleared()
    {
        _inspectedFrame = null;
        _inspectedScope = null;
        _treeRoots.Clear();
        _expandedNodes.Clear();
        VisibleRows.Clear();
        StatusText = "Session cleared.";
        FrameSelectionChanged?.Invoke(null);
        TimelineDataChanged?.Invoke();
        ResetTimelineViewRequested?.Invoke();
    }

    public void SelectFrame(CapturedFrame frame)
    {
        IsPaused = true;
        _inspectedFrame = frame;
        _inspectedScope = null;
        RebuildTree();
        FrameSelectionChanged?.Invoke(frame.FrameIndex);

        var ms = _session.TicksToMs(frame.DurationTicks);
        StatusText = $"Frame #{frame.FrameIndex}  |  Duration: {ms:0.000} ms  |  Tracks: {_session.Tracks.Count}";
    }

    public void SelectTimelineScope(int trackIndex, TimelineScope scope)
    {
        IsPaused = true;
        _inspectedScope = (trackIndex, scope);
        _inspectedFrame = scope.FrameIndex != ProfilerBinaryFormat.UNASSIGNED_FRAME
            ? FindFrameByIndex(scope.FrameIndex)
            : FindFrameForTick(scope.StartTick);
        RebuildTree();
        FrameSelectionChanged?.Invoke(_inspectedFrame?.FrameIndex);

        var rowToSelect = FindRowForScope(trackIndex, scope.ScopeId);
        if (rowToSelect != null)
        {
            SelectedRow = rowToSelect;
            ScrollToRowRequested?.Invoke(rowToSelect);
        }

        var ms = _session.TicksToMs(scope.DurationTicks);
        var threadName = trackIndex >= 0 && trackIndex < _session.Tracks.Count ? _session.Tracks[trackIndex].Name : "Thread";
        var frameText = scope.FrameIndex != ProfilerBinaryFormat.UNASSIGNED_FRAME ? $"  |  Frame #{scope.FrameIndex}" : string.Empty;
        StatusText = $"{scope.Name}  |  {ms:0.000} ms  |  {threadName}{frameText}";
    }

    public void ToggleExpand(CallTreeRow row)
    {
        if (!row.HasChildren)
        {
            return;
        }

        if (!_expandedNodes.Add(row.Node))
        {
            _expandedNodes.Remove(row.Node);
        }

        FlattenVisibleRows();
    }

    public void ToggleSort(CallTreeSortColumn column)
    {
        if (_sortColumn == column)
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _sortColumn = column;
            _sortDescending = column != CallTreeSortColumn.Name;
        }

        SortNodes(_treeRoots);
        FlattenVisibleRows();
    }

    private void RebuildTree()
    {
        _expandedNodes.Clear();

        if (_isolateSelectedSubtree && _inspectedScope.HasValue)
        {
            _treeRoots = CallTreeBuilder.BuildForSubtree(_session, _inspectedScope.Value.TrackIndex, _inspectedScope.Value.Scope.ScopeId, _treeMode, _searchQuery);
        }
        else if (_inspectedFrame.HasValue)
        {
            _treeRoots = CallTreeBuilder.BuildForFrame(_session, _inspectedFrame.Value, _treeMode, null, _searchQuery);
        }
        else if (_inspectedScope.HasValue)
        {
            _treeRoots = CallTreeBuilder.BuildForSubtree(_session, _inspectedScope.Value.TrackIndex, _inspectedScope.Value.Scope.ScopeId, _treeMode, _searchQuery);
        }
        else
        {
            _treeRoots = new List<ProfileTreeNode>();
        }

        for (var i = 0; i < _treeRoots.Count; i++)
        {
            _expandedNodes.Add(_treeRoots[i]);
        }

        if (_inspectedScope.HasValue)
        {
            ExpandPathToScope(_treeRoots, _inspectedScope.Value.TrackIndex, _inspectedScope.Value.Scope.ScopeId);
        }

        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            ExpandAll(_treeRoots);
        }

        SortNodes(_treeRoots);
        FlattenVisibleRows();
    }

    private void FlattenVisibleRows()
    {
        VisibleRows.Clear();
        for (var i = 0; i < _treeRoots.Count; i++)
        {
            AppendVisibleRecursive(_treeRoots[i], 0);
        }
    }

    private void AppendVisibleRecursive(ProfileTreeNode node, int depth)
    {
        var isExpanded = _expandedNodes.Contains(node);
        VisibleRows.Add(new CallTreeRow(node, depth, isExpanded));

        if (!isExpanded)
        {
            return;
        }

        for (var i = 0; i < node.Children.Count; i++)
        {
            AppendVisibleRecursive(node.Children[i], depth + 1);
        }
    }

    private bool ExpandPathToScope(List<ProfileTreeNode> nodes, int trackIndex, int scopeId)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var isMatch = false;
            for (var r = 0; r < node.TimelineRefs.Count; r++)
            {
                if (node.TimelineRefs[r].TrackIndex == trackIndex && node.TimelineRefs[r].ScopeId == scopeId)
                {
                    isMatch = true;
                    break;
                }
            }

            if (isMatch)
            {
                return true;
            }

            if (ExpandPathToScope(node.Children, trackIndex, scopeId))
            {
                _expandedNodes.Add(node);
                return true;
            }
        }

        return false;
    }

    private void ExpandAll(List<ProfileTreeNode> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Children.Count > 0)
            {
                _expandedNodes.Add(nodes[i]);
                ExpandAll(nodes[i].Children);
            }
        }
    }

    private CallTreeRow? FindRowForScope(int trackIndex, int scopeId)
    {
        for (var i = 0; i < VisibleRows.Count; i++)
        {
            var row = VisibleRows[i];
            for (var r = 0; r < row.Node.TimelineRefs.Count; r++)
            {
                var tr = row.Node.TimelineRefs[r];
                if (tr.TrackIndex == trackIndex && tr.ScopeId == scopeId)
                {
                    return row;
                }
            }
        }

        return null;
    }

    private CapturedFrame? FindFrameByIndex(ulong frameIndex)
    {
        lock (_session.SyncLock)
        {
            var lo = 0;
            var hi = _session.Frames.Count - 1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                var frame = _session.Frames[mid];
                if (frame.FrameIndex == frameIndex)
                {
                    return frame;
                }

                if (frame.FrameIndex < frameIndex)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
        }

        return null;
    }

    private CapturedFrame? FindFrameForTick(long tick)
    {
        lock (_session.SyncLock)
        {
            var idx = _session.FindFirstFrameAtOrAfter(tick);
            if (idx < _session.Frames.Count)
            {
                var f = _session.Frames[idx];
                if (tick >= f.StartTick && tick <= f.EndTick)
                {
                    return f;
                }
            }
        }

        return null;
    }

    private void SortNodes(List<ProfileTreeNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            var cmp = _sortColumn switch
            {
                CallTreeSortColumn.TotalMs => a.TotalMs.CompareTo(b.TotalMs),
                CallTreeSortColumn.SelfMs => a.SelfMs.CompareTo(b.SelfMs),
                CallTreeSortColumn.Calls => a.Calls.CompareTo(b.Calls),
                CallTreeSortColumn.Name => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                CallTreeSortColumn.Alloc => a.AllocBytes.CompareTo(b.AllocBytes),
                CallTreeSortColumn.NativeAlloc => a.NativeAllocBytes.CompareTo(b.NativeAllocBytes),
                CallTreeSortColumn.PersistentAlloc => a.PersistentNativeAllocBytes.CompareTo(b.PersistentNativeAllocBytes),
                _ => a.TotalMs.CompareTo(b.TotalMs),
            };

            return _sortDescending ? -cmp : cmp;
        });

        for (var i = 0; i < nodes.Count; i++)
        {
            SortNodes(nodes[i].Children);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
