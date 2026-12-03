using Avalonia;
using Avalonia.Media;
using Ghost.Core.Profiling;
using Ghost.Profiler.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ghost.Profiler.ViewModels.Tools;

public enum RenderGraphSubView
{
    Matrix = 0,
    HeapMap = 1,
    CommandStream = 2,
}

public enum RenderGraphResourceTypeFilter
{
    All = 0,
    Textures = 1,
    Buffers = 2,
}

public enum RenderGraphPassOrder
{
    Declaration = 0,
    Schedule = 1,
}

public enum HeapColorMode
{
    ResourceKind = 0,
    DistinctResource = 1,
    AliasReuseCount = 2,
}

public enum HeapLayoutMode
{
    ByteScale = 0,
    CompactLanes = 1,
}

public sealed class RenderGraphSnapshotItem
{
    public RenderGraphSnapshot Snapshot { get; }
    public string DisplayName { get; }

    public RenderGraphSnapshotItem(RenderGraphSnapshot snapshot)
    {
        Snapshot = snapshot;
        var frameLabel = snapshot.FrameIndex == ProfilerBinaryFormat.UNASSIGNED_FRAME ? "Unassigned" : $"#{snapshot.FrameIndex}";
        DisplayName = $"{snapshot.GraphName}  |  Frame {frameLabel}  ({snapshot.ViewportWidth}x{snapshot.ViewportHeight})";
    }
}

public sealed class RenderGraphCommandRow
{
    public RenderGraphCommandSnapshot Node { get; }
    public int Depth { get; }
    public bool IsExpanded { get; set; }
    public bool HasChildren => Node.SubCommands is { Length: > 0 };
    public Thickness IndentMargin => new(Depth * 18.0, 0, 6, 0);
    public string ExpanderGlyph => HasChildren ? (IsExpanded ? "▼" : "▶") : string.Empty;
    public string InstructionIndexText => $"[{Node.InstructionIndex:D4}]";
    public string Name => Node.Name;
    public string Action => Node.Action;

    public RenderGraphCommandRow(RenderGraphCommandSnapshot node, int depth, bool isExpanded)
    {
        Node = node;
        Depth = depth;
        IsExpanded = isExpanded;
    }
}

public sealed class RenderGraphHeapBlockRow
{
    public int BlockIndex { get; }
    public ulong Offset { get; }
    public ulong Size { get; }
    public bool IsFree { get; }
    public bool IsAliased { get; }
    public int[] OccupantIds { get; }
    public string BlockIndexText => $"#{BlockIndex}";
    public string OffsetText => $"0x{Offset:X} ({RenderGraphFormatters.FormatBytes(Offset)})";
    public string SizeText => RenderGraphFormatters.FormatBytes(Size);
    public string StatusLabel { get; }
    public IBrush StatusBackground { get; }
    public IBrush StatusForeground { get; }
    public string OccupantsSummary { get; }

    public RenderGraphHeapBlockRow(int blockIndex, RenderGraphHeapBlockSnapshot block, IReadOnlyDictionary<int, RenderGraphResourceSnapshot> resourceById)
    {
        BlockIndex = blockIndex;
        Offset = block.Offset;
        Size = block.Size;
        IsFree = block.IsFree;
        OccupantIds = block.AliasedLogicalResources;
        IsAliased = !block.IsFree && block.AliasedLogicalResources.Length > 1;

        if (block.IsFree)
        {
            StatusLabel = "FREE GAP";
            StatusBackground = s_freeBg;
            StatusForeground = s_freeFg;
            OccupantsSummary = "Unallocated alignment or padding space";
        }
        else
        {
            if (IsAliased)
            {
                StatusLabel = $"ALIASED ({block.AliasedLogicalResources.Length})";
                StatusBackground = s_aliasedBg;
                StatusForeground = Brushes.White;
            }
            else
            {
                StatusLabel = "DEDICATED";
                StatusBackground = s_dedicatedBg;
                StatusForeground = Brushes.White;
            }

            var parts = new List<string>(block.AliasedLogicalResources.Length);
            for (var i = 0; i < block.AliasedLogicalResources.Length; i++)
            {
                var id = block.AliasedLogicalResources[i];
                if (resourceById.TryGetValue(id, out var res))
                {
                    var tag = res.Kind == RGResourceKind.Texture ? "TEX" : "BUF";
                    parts.Add($"[{tag}] {res.Name} ({RenderGraphFormatters.FormatBytes(res.SizeInBytes)}, P{res.FirstUsePass}..P{res.LastUsePass})");
                }
                else
                {
                    parts.Add($"#{id}");
                }
            }

            OccupantsSummary = string.Join("  ->  ", parts);
        }
    }

    private static readonly IBrush s_freeBg = new SolidColorBrush(Color.Parse("#30363D"));
    private static readonly IBrush s_freeFg = new SolidColorBrush(Color.Parse("#9AA4B2"));
    private static readonly IBrush s_aliasedBg = new SolidColorBrush(Color.Parse("#9E6A03"));
    private static readonly IBrush s_dedicatedBg = new SolidColorBrush(Color.Parse("#1F6FEB"));
}

public sealed class InspectorFieldItem
{
    public string Label { get; }
    public string Value { get; }
    public IBrush ValueBrush { get; }

    public InspectorFieldItem(string label, string value, IBrush? valueBrush = null)
    {
        Label = label;
        Value = value;
        ValueBrush = valueBrush ?? s_defaultBrush;
    }

    private static readonly IBrush s_defaultBrush = new SolidColorBrush(Color.Parse("#E6EDF3"));
}

public sealed class InspectorLinkItem
{
    public string Label { get; }
    public string Badge { get; }
    public int? ResourceId { get; }
    public int? PassIndex { get; }
    public bool JumpToHeapView { get; }

    public InspectorLinkItem(string label, string badge, int? resourceId = null, int? passIndex = null, bool jumpToHeapView = false)
    {
        Label = label;
        Badge = badge;
        ResourceId = resourceId;
        PassIndex = passIndex;
        JumpToHeapView = jumpToHeapView;
    }
}

public static class RenderGraphFormatters
{
    public static string FormatBytes(ulong bytes)
    {
        if (bytes == 0)
        {
            return "0 B";
        }

        if (bytes >= 1024UL * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        }

        if (bytes >= 1024UL * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        }

        if (bytes >= 1024UL)
        {
            return $"{bytes / 1024.0:0} KB";
        }

        return $"{bytes} B";
    }
}

public sealed class RenderGraphViewModel : IProfilerToolViewModel
{
    private readonly ProfilerTraceSession _session;
    private readonly ProfilerConnectionService _connection;
    private readonly HashSet<RenderGraphCommandSnapshot> _expandedCommands = new();

    private RenderGraphDescriptor _selectedTargetGraph = new(-1, "All Active Graphs");
    private RenderGraphSnapshotItem? _selectedSnapshot;
    private RenderGraphSubView _activeSubView = RenderGraphSubView.Matrix;
    private string _searchQuery = string.Empty;
    private bool _hideCulledPasses = true;
    private bool _onlyAliasedResources;
    private RenderGraphResourceTypeFilter _resourceTypeFilter = RenderGraphResourceTypeFilter.All;
    private RenderGraphPassOrder _passOrder = RenderGraphPassOrder.Declaration;
    private HeapColorMode _heapColorMode = HeapColorMode.ResourceKind;
    private HeapLayoutMode _heapLayoutMode = HeapLayoutMode.ByteScale;
    private double _zoom = 1.0;
    private double _heapYZoom = 1.0;
    private bool _isCapturing;
    private bool _isInspectorOpen = true;

    private int? _selectedPassIndex;
    private int? _selectedResourceId;
    private ulong? _selectedHeapBlockOffset;
    private RenderGraphHeapBlockRow? _selectedHeapBlockRow;

    private string _statusText = "Connect with --profile and click Capture Render Graph to inspect a frame.";
    private string _inspectorTitle = "Inspector";
    private string _inspectorSubtitle = "Select any pass, resource, cell, or heap block";

    public string Id => "rendergraph";
    public string Title => "Render Graph";
    public string IconGlyph => "\udb84\udc49";
    public string HintText => "Click Pass/Resource/Cell: Inspect  |  Wheel: Scroll  |  Ctrl+Wheel: Zoom  |  Drag: Pan";

    public ObservableCollection<RenderGraphDescriptor> AvailableGraphs { get; } = new();
    public ObservableCollection<RenderGraphSnapshotItem> Snapshots { get; } = new();
    public ObservableCollection<RenderGraphCommandRow> VisibleCommands { get; } = new();
    public ObservableCollection<RenderGraphHeapBlockRow> VisibleHeapBlocks { get; } = new();
    public ObservableCollection<InspectorFieldItem> InspectorFields { get; } = new();
    public ObservableCollection<InspectorLinkItem> InspectorLinks { get; } = new();

    public RenderGraphDescriptor SelectedTargetGraph
    {
        get => _selectedTargetGraph;
        set
        {
            if (_selectedTargetGraph.Equals(value))
            {
                return;
            }

            _selectedTargetGraph = value;
            OnPropertyChanged();
        }
    }

    public RenderGraphSnapshotItem? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set
        {
            if (_selectedSnapshot == value)
            {
                return;
            }

            _selectedSnapshot = value;
            _selectedPassIndex = null;
            _selectedResourceId = null;
            _selectedHeapBlockOffset = null;
            _expandedCommands.Clear();
            OnPropertyChanged();
            NotifySnapshotChanged();
        }
    }

    public RenderGraphSubView ActiveSubView
    {
        get => _activeSubView;
        set
        {
            if (_activeSubView == value)
            {
                return;
            }

            _activeSubView = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMatrixView));
            OnPropertyChanged(nameof(IsHeapMapView));
            OnPropertyChanged(nameof(IsCommandStreamView));
            ViewStateChanged?.Invoke();
        }
    }

    public bool IsMatrixView
    {
        get => _activeSubView == RenderGraphSubView.Matrix;
        set { if (value) ActiveSubView = RenderGraphSubView.Matrix; }
    }

    public bool IsHeapMapView
    {
        get => _activeSubView == RenderGraphSubView.HeapMap;
        set { if (value) ActiveSubView = RenderGraphSubView.HeapMap; }
    }

    public bool IsCommandStreamView
    {
        get => _activeSubView == RenderGraphSubView.CommandStream;
        set { if (value) ActiveSubView = RenderGraphSubView.CommandStream; }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            var normalized = value ?? string.Empty;
            if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _searchQuery = normalized;
            OnPropertyChanged();
            RefreshDerivedLists();
            ViewStateChanged?.Invoke();
        }
    }

    public bool HideCulledPasses
    {
        get => _hideCulledPasses;
        set
        {
            if (_hideCulledPasses == value)
            {
                return;
            }

            _hideCulledPasses = value;
            OnPropertyChanged();
            ViewStateChanged?.Invoke();
        }
    }

    public bool OnlyAliasedResources
    {
        get => _onlyAliasedResources;
        set
        {
            if (_onlyAliasedResources == value)
            {
                return;
            }

            _onlyAliasedResources = value;
            OnPropertyChanged();
            RefreshHeapBlocks();
            ViewStateChanged?.Invoke();
        }
    }

    public int ResourceTypeFilterIndex
    {
        get => (int)_resourceTypeFilter;
        set
        {
            var next = (RenderGraphResourceTypeFilter)Math.Clamp(value, 0, 2);
            if (_resourceTypeFilter == next)
            {
                return;
            }

            _resourceTypeFilter = next;
            OnPropertyChanged();
            ViewStateChanged?.Invoke();
        }
    }

    public int PassOrderIndex
    {
        get => (int)_passOrder;
        set
        {
            var next = (RenderGraphPassOrder)Math.Clamp(value, 0, 1);
            if (_passOrder == next)
            {
                return;
            }

            _passOrder = next;
            OnPropertyChanged();
            ViewStateChanged?.Invoke();
        }
    }

    public RenderGraphResourceTypeFilter ResourceTypeFilter => _resourceTypeFilter;
    public RenderGraphPassOrder PassOrder => _passOrder;
    public HeapColorMode HeapColorMode => _heapColorMode;
    public HeapLayoutMode HeapLayoutMode => _heapLayoutMode;

    public int HeapColorModeIndex
    {
        get => (int)_heapColorMode;
        set
        {
            var next = (HeapColorMode)Math.Clamp(value, 0, 2);
            if (_heapColorMode == next)
            {
                return;
            }

            _heapColorMode = next;
            OnPropertyChanged();
            ViewStateChanged?.Invoke();
        }
    }

    public int HeapLayoutModeIndex
    {
        get => (int)_heapLayoutMode;
        set
        {
            var next = (HeapLayoutMode)Math.Clamp(value, 0, 1);
            if (_heapLayoutMode == next)
            {
                return;
            }

            _heapLayoutMode = next;
            OnPropertyChanged();
            ViewStateChanged?.Invoke();
        }
    }

    public double HeapYZoom
    {
        get => _heapYZoom;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 1.0, 16.0);
            if (Math.Abs(_heapYZoom - clamped) < 0.001)
            {
                return;
            }

            _heapYZoom = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HeapYZoomLabel));
            ViewStateChanged?.Invoke();
        }
    }

    public string HeapYZoomLabel => $"{_heapYZoom:0.#}x";

    public double Zoom
    {
        get => _zoom;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0.6, 2.0);
            if (Math.Abs(_zoom - clamped) < 0.001)
            {
                return;
            }

            _zoom = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ZoomLabel));
            ViewStateChanged?.Invoke();
        }
    }

    public string ZoomLabel => $"{Math.Round(_zoom * 100)}%";

    public bool IsCapturing
    {
        get => _isCapturing;
        private set
        {
            if (_isCapturing == value)
            {
                return;
            }

            _isCapturing = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CaptureButtonLabel));
            OnPropertyChanged(nameof(CanCapture));
        }
    }

    public bool CanCapture => _connection.IsConnected && !_isCapturing;
    public string CaptureButtonLabel => _isCapturing ? "Capturing..." : "Capture Render Graph";

    public bool IsInspectorOpen
    {
        get => _isInspectorOpen;
        set
        {
            if (_isInspectorOpen == value)
            {
                return;
            }

            _isInspectorOpen = value;
            OnPropertyChanged();
        }
    }

    public int? SelectedPassIndex => _selectedPassIndex;
    public int? SelectedResourceId => _selectedResourceId;
    public ulong? SelectedHeapBlockOffset => _selectedHeapBlockOffset;

    public RenderGraphHeapBlockRow? SelectedHeapBlockRow
    {
        get => _selectedHeapBlockRow;
        set
        {
            if (_selectedHeapBlockRow == value)
            {
                return;
            }

            _selectedHeapBlockRow = value;
            OnPropertyChanged();
            if (value != null && !value.IsFree)
            {
                SelectHeapBlock(value.Offset);
            }
        }
    }

    public bool HasSnapshot => _selectedSnapshot != null;
    public string TotalHeapText => _selectedSnapshot is { Snapshot: var s } ? RenderGraphFormatters.FormatBytes(s.TotalHeapSize) : "-";
    public string WithoutAliasingText => _selectedSnapshot is { Snapshot: var s } ? RenderGraphFormatters.FormatBytes(s.SizeWithoutAliasing) : "-";
    public string VramSavedText
    {
        get
        {
            if (_selectedSnapshot is not { Snapshot: var s } || s.SizeWithoutAliasing == 0)
            {
                return "-";
            }

            var pct = (1.0 - (double)s.TotalHeapSize / s.SizeWithoutAliasing) * 100.0;
            return $"{pct:0.0}%";
        }
    }
    public string PassCountText
    {
        get
        {
            if (_selectedSnapshot is not { Snapshot: var s })
            {
                return "-";
            }

            var culled = 0;
            for (var i = 0; i < s.Passes.Length; i++)
            {
                if (s.Passes[i].IsCulled)
                {
                    culled++;
                }
            }

            return $"{s.Passes.Length} ({culled} culled)";
        }
    }
    public string CacheStatusText => _selectedSnapshot is { Snapshot: var s } ? (s.IsCacheHit ? "CACHE HIT" : "COMPILED") : "-";
    public IBrush CacheStatusBrush => _selectedSnapshot is { Snapshot.IsCacheHit: true } ? s_cacheHitBrush : s_compiledBrush;
    public string GraphHashText => _selectedSnapshot is { Snapshot: var s } ? $"0x{s.GraphHash:X16}" : "-";
    public string HeapAddressRangeText => _selectedSnapshot is { Snapshot: var s } ? $"Linear Address Space (0x00000000 - 0x{s.TotalHeapSize:X8})" : "Linear Address Space";

    public string InspectorTitle
    {
        get => _inspectorTitle;
        private set { _inspectorTitle = value; OnPropertyChanged(); }
    }

    public string InspectorSubtitle
    {
        get => _inspectorSubtitle;
        private set { _inspectorSubtitle = value; OnPropertyChanged(); }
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

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? ViewStateChanged;

    private static readonly IBrush s_cacheHitBrush = new SolidColorBrush(Color.Parse("#3FB950"));
    private static readonly IBrush s_compiledBrush = new SolidColorBrush(Color.Parse("#D29922"));
    private static readonly IBrush s_accentBrush = new SolidColorBrush(Color.Parse("#58A6FF"));
    private static readonly IBrush s_warnBrush = new SolidColorBrush(Color.Parse("#E3B341"));
    private static readonly IBrush s_readBrush = new SolidColorBrush(Color.Parse("#7EE787"));
    private static readonly IBrush s_writeBrush = new SolidColorBrush(Color.Parse("#F85149"));

    public RenderGraphViewModel(ProfilerTraceSession session, ProfilerConnectionService connection)
    {
        _session = session;
        _connection = connection;
        AvailableGraphs.Add(new RenderGraphDescriptor(-1, "All Active Graphs"));
        _selectedTargetGraph = AvailableGraphs[0];
    }

    public void NotifyConnectionStateChanged()
    {
        OnPropertyChanged(nameof(CanCapture));
        if (!_connection.IsConnected && _isCapturing)
        {
            IsCapturing = false;
        }
    }

    public void SyncRegistryFromSession()
    {
        var previousId = _selectedTargetGraph.Id;
        List<RenderGraphDescriptor> active;
        lock (_session.SyncLock)
        {
            active = new List<RenderGraphDescriptor>(_session.ActiveRenderGraphs);
        }

        AvailableGraphs.Clear();
        AvailableGraphs.Add(new RenderGraphDescriptor(-1, "All Active Graphs"));
        for (var i = 0; i < active.Count; i++)
        {
            AvailableGraphs.Add(active[i]);
        }

        var match = AvailableGraphs[0];
        for (var i = 0; i < AvailableGraphs.Count; i++)
        {
            if (AvailableGraphs[i].Id == previousId)
            {
                match = AvailableGraphs[i];
                break;
            }
        }

        SelectedTargetGraph = match;
    }

    public void SyncSnapshotsFromSession(bool selectLatest)
    {
        List<RenderGraphSnapshot> list;
        lock (_session.SyncLock)
        {
            list = new List<RenderGraphSnapshot>(_session.RenderGraphSnapshots);
        }

        var prevSnapshot = _selectedSnapshot?.Snapshot;
        Snapshots.Clear();
        for (var i = 0; i < list.Count; i++)
        {
            Snapshots.Add(new RenderGraphSnapshotItem(list[i]));
        }

        if (Snapshots.Count == 0)
        {
            SelectedSnapshot = null;
            return;
        }

        if (selectLatest)
        {
            SelectedSnapshot = Snapshots[^1];
            return;
        }

        for (var i = 0; i < Snapshots.Count; i++)
        {
            if (ReferenceEquals(Snapshots[i].Snapshot, prevSnapshot))
            {
                SelectedSnapshot = Snapshots[i];
                return;
            }
        }

        SelectedSnapshot = Snapshots[0];
    }

    public void OnSnapshotReceived(RenderGraphSnapshot snapshot)
    {
        IsCapturing = false;
        var item = new RenderGraphSnapshotItem(snapshot);
        Snapshots.Add(item);
        SelectedSnapshot = item;
        StatusText = $"Captured '{snapshot.GraphName}'  |  Frame #{snapshot.FrameIndex}  |  {snapshot.Passes.Length} passes, {snapshot.Resources.Length} resources, Heap {RenderGraphFormatters.FormatBytes(snapshot.TotalHeapSize)}";
    }

    public void RequestCapture()
    {
        if (!_connection.IsConnected)
        {
            StatusText = "Cannot capture: engine is not connected.";
            return;
        }

        var res = _connection.RequestRenderGraphCapture(_selectedTargetGraph.Id);
        if (res.IsFailure)
        {
            StatusText = res.Message ?? "Failed to request RenderGraph capture.";
            return;
        }

        IsCapturing = true;
        StatusText = _selectedTargetGraph.Id < 0
            ? "Capture requested for all active RenderGraphs (waiting for next frame)..."
            : $"Capture requested for '{_selectedTargetGraph.Name}' (waiting for next frame)...";
    }

    public void OnSessionCleared()
    {
        IsCapturing = false;
        Snapshots.Clear();
        SelectedSnapshot = null;
        VisibleCommands.Clear();
        VisibleHeapBlocks.Clear();
        InspectorFields.Clear();
        InspectorLinks.Clear();
        InspectorTitle = "Inspector";
        InspectorSubtitle = "Select any pass, resource, cell, or heap block";
        StatusText = "Session cleared.";
    }

    public List<RenderGraphPassSnapshot> GetDisplayPasses()
    {
        var result = new List<RenderGraphPassSnapshot>();
        if (_selectedSnapshot == null)
        {
            return result;
        }

        var passes = _selectedSnapshot.Snapshot.Passes;
        for (var i = 0; i < passes.Length; i++)
        {
            if (_hideCulledPasses && passes[i].IsCulled)
            {
                continue;
            }

            result.Add(passes[i]);
        }

        if (_passOrder == RenderGraphPassOrder.Schedule)
        {
            result.Sort(static (a, b) =>
            {
                if (a.IsCulled != b.IsCulled)
                {
                    return a.IsCulled ? 1 : -1;
                }

                return a.Index.CompareTo(b.Index);
            });
        }
        else
        {
            result.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        }

        return result;
    }

    public List<RenderGraphResourceSnapshot> GetDisplayResources()
    {
        var result = new List<RenderGraphResourceSnapshot>();
        if (_selectedSnapshot == null)
        {
            return result;
        }

        var resources = _selectedSnapshot.Snapshot.Resources;
        var search = _searchQuery.Trim();
        for (var i = 0; i < resources.Length; i++)
        {
            var r = resources[i];
            if (_onlyAliasedResources && r.AliasedWithResources.Length == 0)
            {
                continue;
            }

            if (_resourceTypeFilter == RenderGraphResourceTypeFilter.Textures && r.Kind != RGResourceKind.Texture)
            {
                continue;
            }

            if (_resourceTypeFilter == RenderGraphResourceTypeFilter.Buffers && r.Kind != RGResourceKind.Buffer)
            {
                continue;
            }

            if (search.Length > 0 && !r.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(r);
        }

        return result;
    }

    public void SelectPass(int passIndex)
    {
        _selectedPassIndex = passIndex;
        _selectedResourceId = null;
        _selectedHeapBlockOffset = null;
        BuildPassInspector(passIndex);
        ViewStateChanged?.Invoke();
    }

    public void SelectResource(int logicalResourceId)
    {
        _selectedResourceId = logicalResourceId;
        _selectedPassIndex = null;
        _selectedHeapBlockOffset = FindResourceHeapOffset(logicalResourceId);
        BuildResourceInspector(logicalResourceId);
        ViewStateChanged?.Invoke();
    }

    public void SelectCell(int passIndex, int logicalResourceId)
    {
        _selectedPassIndex = passIndex;
        _selectedResourceId = logicalResourceId;
        _selectedHeapBlockOffset = FindResourceHeapOffset(logicalResourceId);
        BuildCellInspector(passIndex, logicalResourceId);
        ViewStateChanged?.Invoke();
    }

    public void SelectHeapBlock(ulong offset)
    {
        _selectedHeapBlockOffset = offset;
        _selectedResourceId = null;
        _selectedPassIndex = null;
        BuildHeapBlockInspector(offset);
        ViewStateChanged?.Invoke();
    }

    public void SelectHeapResource(int logicalResourceId, ulong offset)
    {
        _selectedResourceId = logicalResourceId;
        _selectedHeapBlockOffset = offset;
        _selectedPassIndex = null;
        BuildResourceInspector(logicalResourceId);
        ViewStateChanged?.Invoke();
    }

    public void ActivateInspectorLink(InspectorLinkItem link)
    {
        if (link.JumpToHeapView && link.ResourceId.HasValue)
        {
            ActiveSubView = RenderGraphSubView.HeapMap;
            var offset = FindResourceHeapOffset(link.ResourceId.Value);
            if (offset.HasValue)
            {
                SelectHeapResource(link.ResourceId.Value, offset.Value);
            }
            else
            {
                SelectResource(link.ResourceId.Value);
            }
            return;
        }

        if (link.ResourceId.HasValue)
        {
            ActiveSubView = RenderGraphSubView.Matrix;
            SelectResource(link.ResourceId.Value);
            return;
        }

        if (link.PassIndex.HasValue)
        {
            ActiveSubView = RenderGraphSubView.Matrix;
            SelectPass(link.PassIndex.Value);
        }
    }

    public void ToggleCommandExpand(RenderGraphCommandRow row)
    {
        if (!row.HasChildren)
        {
            return;
        }

        if (!_expandedCommands.Add(row.Node))
        {
            _expandedCommands.Remove(row.Node);
        }

        RefreshCommandStream();
    }

    private void NotifySnapshotChanged()
    {
        OnPropertyChanged(nameof(HasSnapshot));
        OnPropertyChanged(nameof(TotalHeapText));
        OnPropertyChanged(nameof(WithoutAliasingText));
        OnPropertyChanged(nameof(VramSavedText));
        OnPropertyChanged(nameof(PassCountText));
        OnPropertyChanged(nameof(CacheStatusText));
        OnPropertyChanged(nameof(CacheStatusBrush));
        OnPropertyChanged(nameof(GraphHashText));
        OnPropertyChanged(nameof(HeapAddressRangeText));

        RefreshDerivedLists();
        InspectorFields.Clear();
        InspectorLinks.Clear();
        if (_selectedSnapshot is { Snapshot: var s })
        {
            InspectorTitle = s.GraphName;
            InspectorSubtitle = $"Frame #{s.FrameIndex}  |  {s.ViewportWidth}x{s.ViewportHeight}";
            InspectorFields.Add(new InspectorFieldItem("Graph ID", $"#{s.GraphId}"));
            InspectorFields.Add(new InspectorFieldItem("Hash", $"0x{s.GraphHash:X16}"));
            InspectorFields.Add(new InspectorFieldItem("Passes", $"{s.Passes.Length}"));
            InspectorFields.Add(new InspectorFieldItem("Resources", $"{s.Resources.Length}"));
            InspectorFields.Add(new InspectorFieldItem("Commands", $"{s.CommandStream.Length}"));
        }
        else
        {
            InspectorTitle = "Inspector";
            InspectorSubtitle = "No snapshot selected";
        }

        ViewStateChanged?.Invoke();
    }

    private void RefreshDerivedLists()
    {
        RefreshHeapBlocks();
        RefreshCommandStream();
    }

    private void RefreshHeapBlocks()
    {
        VisibleHeapBlocks.Clear();
        if (_selectedSnapshot == null)
        {
            return;
        }

        var snapshot = _selectedSnapshot.Snapshot;
        var resMap = new Dictionary<int, RenderGraphResourceSnapshot>(snapshot.Resources.Length);
        for (var i = 0; i < snapshot.Resources.Length; i++)
        {
            resMap[snapshot.Resources[i].LogicalResourceId] = snapshot.Resources[i];
        }

        var search = _searchQuery.Trim();
        for (var i = 0; i < snapshot.MemoryBlocks.Length; i++)
        {
            var block = snapshot.MemoryBlocks[i];
            if (block.IsFree && _onlyAliasedResources)
            {
                continue;
            }

            if (!block.IsFree && _onlyAliasedResources && block.AliasedLogicalResources.Length <= 1)
            {
                continue;
            }

            if (search.Length > 0 && !block.IsFree)
            {
                var matched = false;
                for (var r = 0; r < block.AliasedLogicalResources.Length; r++)
                {
                    if (resMap.TryGetValue(block.AliasedLogicalResources[r], out var res) && res.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    continue;
                }
            }
            else if (search.Length > 0 && block.IsFree)
            {
                continue;
            }

            VisibleHeapBlocks.Add(new RenderGraphHeapBlockRow(i, block, resMap));
        }
    }

    private void RefreshCommandStream()
    {
        VisibleCommands.Clear();
        if (_selectedSnapshot == null)
        {
            return;
        }

        var search = _searchQuery.Trim();
        var commands = _selectedSnapshot.Snapshot.CommandStream;
        for (var i = 0; i < commands.Length; i++)
        {
            AppendCommandRecursive(commands[i], 0, search);
        }
    }

    private void AppendCommandRecursive(RenderGraphCommandSnapshot cmd, int depth, string search)
    {
        var matchesSelf = search.Length == 0
            || cmd.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || cmd.Action.Contains(search, StringComparison.OrdinalIgnoreCase);

        var matchesChild = false;
        if (!matchesSelf && cmd.SubCommands != null)
        {
            for (var i = 0; i < cmd.SubCommands.Length; i++)
            {
                var sub = cmd.SubCommands[i];
                if (sub.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || sub.Action.Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    matchesChild = true;
                    break;
                }
            }
        }

        if (!matchesSelf && !matchesChild)
        {
            return;
        }

        var expanded = _expandedCommands.Contains(cmd) || (search.Length > 0 && matchesChild);
        VisibleCommands.Add(new RenderGraphCommandRow(cmd, depth, expanded));

        if (!expanded || cmd.SubCommands == null)
        {
            return;
        }

        for (var i = 0; i < cmd.SubCommands.Length; i++)
        {
            var sub = cmd.SubCommands[i];
            if (search.Length == 0 || matchesSelf || sub.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || sub.Action.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                AppendCommandRecursive(sub, depth + 1, string.Empty);
            }
        }
    }

    private ulong? FindResourceHeapOffset(int logicalResourceId)
    {
        if (_selectedSnapshot == null)
        {
            return null;
        }

        var resources = _selectedSnapshot.Snapshot.Resources;
        for (var i = 0; i < resources.Length; i++)
        {
            if (resources[i].LogicalResourceId == logicalResourceId && !resources[i].IsImported && resources[i].SizeInBytes > 0)
            {
                return resources[i].HeapOffset;
            }
        }

        return null;
    }

    private bool TryGetPass(int passIndex, out RenderGraphPassSnapshot pass)
    {
        if (_selectedSnapshot != null)
        {
            var passes = _selectedSnapshot.Snapshot.Passes;
            for (var i = 0; i < passes.Length; i++)
            {
                if (passes[i].Index == passIndex)
                {
                    pass = passes[i];
                    return true;
                }
            }
        }

        pass = default;
        return false;
    }

    private bool TryGetResource(int logicalResourceId, out RenderGraphResourceSnapshot resource)
    {
        if (_selectedSnapshot != null)
        {
            var resources = _selectedSnapshot.Snapshot.Resources;
            for (var i = 0; i < resources.Length; i++)
            {
                if (resources[i].LogicalResourceId == logicalResourceId)
                {
                    resource = resources[i];
                    return true;
                }
            }
        }

        resource = default;
        return false;
    }

    private void BuildPassInspector(int passIndex)
    {
        InspectorFields.Clear();
        InspectorLinks.Clear();

        if (!TryGetPass(passIndex, out var pass))
        {
            return;
        }

        InspectorTitle = $"P{pass.Index}: {pass.Name}";
        InspectorSubtitle = pass.IsCulled ? "Culled Pass" : $"{pass.Kind} Pass";

        InspectorFields.Add(new InspectorFieldItem("Type", pass.Kind.ToString(), s_accentBrush));
        InspectorFields.Add(new InspectorFieldItem("Culled", pass.IsCulled ? "Yes" : "No", pass.IsCulled ? s_warnBrush : null));
        InspectorFields.Add(new InspectorFieldItem("Native Pass", pass.NativePassIndex >= 0 ? $"#{pass.NativePassIndex}" : "None"));
        InspectorFields.Add(new InspectorFieldItem("Effective Queue", pass.EffectiveQueue?.ToString() ?? "None"));
        InspectorFields.Add(new InspectorFieldItem("Async Requested", pass.AsyncRequested ? "Yes" : "No"));
        InspectorFields.Add(new InspectorFieldItem("Queue Decision", pass.QueueDecision.ToString(), pass.AsyncCompute ? s_warnBrush : null));

        if (pass.SyncBoundaryBefore is { } before)
        {
            InspectorFields.Add(new InspectorFieldItem("Sync Before", $"{before.SourceQueue} -> {before.DestinationQueue} (Producers: [{string.Join(", ", before.ProducerCommandBufferIds)}])", s_warnBrush));
        }
        if (pass.SyncBoundaryAfter is { } after)
        {
            InspectorFields.Add(new InspectorFieldItem("Sync After", $"{after.SourceQueue} -> {after.DestinationQueue} (Producers: [{string.Join(", ", after.ProducerCommandBufferIds)}])", s_warnBrush));
        }

        AddResourceLinks(pass.ResourceCreates, "CREATE");
        AddResourceLinks(pass.ResourceWrites, "WRITE");
        AddResourceLinks(pass.ResourceReads, "READ");
        StatusText = $"Pass P{pass.Index} '{pass.Name}'  |  Reads: {pass.ResourceReads.Length}, Writes: {pass.ResourceWrites.Length}, Creates: {pass.ResourceCreates.Length}";
    }

    private void BuildResourceInspector(int logicalResourceId)
    {
        InspectorFields.Clear();
        InspectorLinks.Clear();

        if (!TryGetResource(logicalResourceId, out var res))
        {
            return;
        }

        InspectorTitle = res.Name;
        InspectorSubtitle = $"{res.Kind}  |  Logical #{res.LogicalResourceId}";

        var handleId = (int)(res.BackingResourceHandle & 0xFFFFFFFF);
        var handleGen = (int)(res.BackingResourceHandle >> 32);

        InspectorFields.Add(new InspectorFieldItem("Size", RenderGraphFormatters.FormatBytes(res.SizeInBytes)));
        InspectorFields.Add(new InspectorFieldItem("Heap Offset", res.IsImported ? "Imported (External)" : $"0x{res.HeapOffset:X}"));
        InspectorFields.Add(new InspectorFieldItem("Backing Handle", res.BackingResourceHandle != 0 ? $"({handleId}, gen {handleGen})" : "Unbound"));
        InspectorFields.Add(new InspectorFieldItem("Flags", $"{(res.IsImported ? "Imported " : "")}{(res.IsExtracted ? "Extracted " : "")}{(res.AliasedWithResources.Length > 0 ? "Aliased" : "Unique")}".Trim()));
        InspectorFields.Add(new InspectorFieldItem("Decl Lifetime", res.FirstUsePass >= 0 ? $"P{res.FirstUsePass} .. P{res.LastUsePass}" : "Unused"));
        InspectorFields.Add(new InspectorFieldItem("Sched Lifetime", res.ScheduledFirstUseIndex >= 0 ? $"P{res.ScheduledFirstUseIndex} .. P{res.ScheduledLastUseIndex}" : "Unused"));

        if (!res.IsImported && res.SizeInBytes > 0)
        {
            InspectorLinks.Add(new InspectorLinkItem("Inspect in Heap Memory Map", "HEAP ↗", resourceId: res.LogicalResourceId, jumpToHeapView: true));
        }

        for (var i = 0; i < res.AliasedWithResources.Length; i++)
        {
            var aliasId = res.AliasedWithResources[i];
            if (aliasId != res.LogicalResourceId && TryGetResource(aliasId, out var aliasRes))
            {
                InspectorLinks.Add(new InspectorLinkItem($"Aliased: {aliasRes.Name}", "ALIAS", resourceId: aliasId));
            }
        }

        AddPassLinks(res.ProducerPasses, "PRODUCER");
        AddPassLinks(res.ConsumerPasses, "CONSUMER");
        StatusText = $"Resource '{res.Name}' (#{res.LogicalResourceId})  |  {RenderGraphFormatters.FormatBytes(res.SizeInBytes)}  |  Offset 0x{res.HeapOffset:X}";
    }

    private void BuildCellInspector(int passIndex, int logicalResourceId)
    {
        InspectorFields.Clear();
        InspectorLinks.Clear();

        if (!TryGetPass(passIndex, out var pass) || !TryGetResource(logicalResourceId, out var res))
        {
            return;
        }

        var isWrite = pass.ResourceWrites.Contains(logicalResourceId) || pass.ResourceCreates.Contains(logicalResourceId);
        var isRead = pass.ResourceReads.Contains(logicalResourceId);
        var isAlive = _passOrder == RenderGraphPassOrder.Schedule && res.ScheduledFirstUseIndex >= 0
            ? pass.Index >= res.ScheduledFirstUseIndex && pass.Index <= res.ScheduledLastUseIndex
            : res.FirstUsePass >= 0 && pass.Index >= res.FirstUsePass && pass.Index <= res.LastUsePass;

        var accessText = (isWrite, isRead) switch
        {
            (true, true) => "Read & Write",
            (true, false) => "Write",
            (false, true) => "Read",
            _ => isAlive && !pass.IsCulled ? "Retained in Heap" : "Not Alive",
        };

        var accessBrush = (isWrite, isRead) switch
        {
            (true, _) => s_writeBrush,
            (false, true) => s_readBrush,
            _ => s_accentBrush,
        };

        InspectorTitle = $"P{pass.Index}: {pass.Name}";
        InspectorSubtitle = $"×  {res.Name}";

        InspectorFields.Add(new InspectorFieldItem("Access", accessText, accessBrush));
        InspectorFields.Add(new InspectorFieldItem("Pass Queue", pass.EffectiveQueue?.ToString() ?? "Culled"));
        InspectorFields.Add(new InspectorFieldItem("Queue Decision", pass.QueueDecision.ToString()));
        InspectorFields.Add(new InspectorFieldItem("Resource Size", RenderGraphFormatters.FormatBytes(res.SizeInBytes)));
        InspectorFields.Add(new InspectorFieldItem("Heap Offset", res.IsImported ? "Imported" : $"0x{res.HeapOffset:X}"));

        InspectorLinks.Add(new InspectorLinkItem($"Inspect Pass P{pass.Index}", "PASS", passIndex: pass.Index));
        InspectorLinks.Add(new InspectorLinkItem($"Inspect Resource {res.Name}", "RES", resourceId: res.LogicalResourceId));
        if (!res.IsImported && res.SizeInBytes > 0)
        {
            InspectorLinks.Add(new InspectorLinkItem("Locate in Heap Map", "HEAP ↗", resourceId: res.LogicalResourceId, jumpToHeapView: true));
        }

        StatusText = $"P{pass.Index} {pass.Name}  ×  {res.Name}  [{accessText}]";
    }

    private void BuildHeapBlockInspector(ulong offset)
    {
        InspectorFields.Clear();
        InspectorLinks.Clear();

        if (_selectedSnapshot == null)
        {
            return;
        }

        var blocks = _selectedSnapshot.Snapshot.MemoryBlocks;
        for (var i = 0; i < blocks.Length; i++)
        {
            if (blocks[i].Offset != offset)
            {
                continue;
            }

            var block = blocks[i];
            InspectorTitle = $"Heap Block #{i}";
            InspectorSubtitle = $"0x{block.Offset:X} .. 0x{block.Offset + block.Size:X}";
            InspectorFields.Add(new InspectorFieldItem("Offset", $"0x{block.Offset:X} ({RenderGraphFormatters.FormatBytes(block.Offset)})"));
            InspectorFields.Add(new InspectorFieldItem("Size", RenderGraphFormatters.FormatBytes(block.Size)));
            InspectorFields.Add(new InspectorFieldItem("State", block.IsFree ? "Free Gap" : block.AliasedLogicalResources.Length > 1 ? $"Aliased ({block.AliasedLogicalResources.Length})" : "Dedicated"));

            for (var r = 0; r < block.AliasedLogicalResources.Length; r++)
            {
                var resId = block.AliasedLogicalResources[r];
                if (TryGetResource(resId, out var res))
                {
                    InspectorLinks.Add(new InspectorLinkItem($"{res.Name} ({RenderGraphFormatters.FormatBytes(res.SizeInBytes)}, P{res.FirstUsePass}..P{res.LastUsePass})", "MATRIX ↗", resourceId: resId));
                }
            }

            StatusText = $"Heap Block #{i}  |  Offset 0x{block.Offset:X}  |  Size {RenderGraphFormatters.FormatBytes(block.Size)}";
            return;
        }
    }

    private void AddResourceLinks(int[] resourceIds, string badge)
    {
        for (var i = 0; i < resourceIds.Length; i++)
        {
            var id = resourceIds[i];
            if (TryGetResource(id, out var res))
            {
                InspectorLinks.Add(new InspectorLinkItem($"{res.Name} ({RenderGraphFormatters.FormatBytes(res.SizeInBytes)})", badge, resourceId: id));
            }
        }
    }

    private void AddPassLinks(int[] passIndices, string badge)
    {
        for (var i = 0; i < passIndices.Length; i++)
        {
            var idx = passIndices[i];
            if (TryGetPass(idx, out var pass))
            {
                InspectorLinks.Add(new InspectorLinkItem($"P{pass.Index}: {pass.Name}", badge, passIndex: idx));
            }
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
