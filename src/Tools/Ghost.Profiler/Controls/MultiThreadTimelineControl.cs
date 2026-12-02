using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.Core.Profiling;
using Ghost.Profiler.Core;
using System.Globalization;

namespace Ghost.Profiler.Controls;

public sealed class MultiThreadTimelineControl : Control
{
    private const double GUTTER_WIDTH = 172.0;
    private const double RULER_HEIGHT = 24.0;
    private const double FRAMES_TRACK_HEIGHT = 28.0;
    private const double WORKER_STATE_HEIGHT = 7.0;
    private const double SCOPE_ROW_HEIGHT = 18.0;
    private const double TRACK_GAP = 6.0;

    private static readonly IBrush s_bgBrush = new SolidColorBrush(Color.Parse("#14161A"));
    private static readonly IBrush s_rulerBgBrush = new SolidColorBrush(Color.Parse("#1B1E24"));
    private static readonly IBrush s_gutterBgBrush = new SolidColorBrush(Color.Parse("#181B20"));
    private static readonly IBrush s_laneAltBrush = new SolidColorBrush(Color.Parse("#171A1F"));
    private static readonly IBrush s_selectedFrameTint = new SolidColorBrush(Color.FromArgb(24, 90, 175, 255));
    private static readonly IBrush s_hoveredFrameFill = new SolidColorBrush(Color.FromArgb(52, 86, 204, 242));
    private static readonly IBrush s_tooltipBgBrush = new SolidColorBrush(Color.FromArgb(240, 24, 27, 34));

    private static readonly IPen s_gridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1.0);
    private static readonly IPen s_dividerPen = new Pen(new SolidColorBrush(Color.Parse("#2B303A")), 1.0);
    private static readonly IPen s_scopeBorderPen = new Pen(new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), 1.0);
    private static readonly IPen s_selectedScopePen = new Pen(Brushes.White, 1.75);
    private static readonly IPen s_highlightedScopePen = new Pen(new SolidColorBrush(Color.Parse("#FFD166")), 1.5);
    private static readonly IPen s_hoveredFramePen = new Pen(new SolidColorBrush(Color.Parse("#56CCF2")), 2.0);
    private static readonly IPen s_tooltipBorderPen = new Pen(new SolidColorBrush(Color.Parse("#4A5568")), 1.0);

    private static readonly IBrush s_textPrimary = new SolidColorBrush(Color.Parse("#E6EAF0"));
    private static readonly IBrush s_textMuted = new SolidColorBrush(Color.Parse("#9AA4B2"));
    private static readonly IBrush s_frameOkBrush = new SolidColorBrush(Color.Parse("#2E7D4F"));
    private static readonly IBrush s_frameWarnBrush = new SolidColorBrush(Color.Parse("#B58922"));
    private static readonly IBrush s_frameSlowBrush = new SolidColorBrush(Color.Parse("#B83B3B"));

    private static readonly IBrush s_stateIdleBrush = new SolidColorBrush(Color.Parse("#2A2F38"));
    private static readonly IBrush s_stateSpinBrush = new SolidColorBrush(Color.Parse("#C48A1E"));
    private static readonly IBrush s_stateExecBrush = new SolidColorBrush(Color.Parse("#34A853"));
    private static readonly IBrush s_stateWaitBrush = new SolidColorBrush(Color.Parse("#4C6EF5"));

    private static readonly Typeface s_uiTypeface = new("Inter, Segoe UI, Arial");
    private static readonly Typeface s_monoTypeface = new("JetBrains Mono, Consolas, Monospace");

    private static readonly IBrush[] s_paletteBrushes = BuildPaletteBrushes();

    private readonly struct TrackLayout
    {
        public readonly int TrackIndex;
        public readonly double Top;
        public readonly double Height;
        public readonly bool HasStates;

        public TrackLayout(int trackIndex, double top, double height, bool hasStates)
        {
            TrackIndex = trackIndex;
            Top = top;
            Height = height;
            HasStates = hasStates;
        }
    }

    private ProfilerTraceSession? _session;
    private long _viewStartTick;
    private long _viewEndTick;
    private bool _hasViewWindow;
    private double _verticalScroll;

    private ulong? _selectedFrameIndex;
    private ulong? _hoveredFrameIndex;
    private (int TrackIndex, int ScopeId)? _selectedScope;
    private readonly HashSet<(int TrackIndex, int ScopeId)> _highlightedScopes = new();
    private readonly List<TrackLayout> _cachedLayouts = new(16);

    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStartPoint;
    private long _dragStartViewStart;
    private long _dragStartViewEnd;
    private double _dragStartVScroll;

    private Point _hoverPoint;
    private bool _isPointerInside;
    private string? _hoverTooltip;

    public bool FollowLatest { get; set; } = true;

    public event Action<CapturedFrame>? FrameSelected;
    public event Action<int, TimelineScope>? ScopeSelected;
    public event Action? UserInteracted;

    public MultiThreadTimelineControl()
    {
        ClipToBounds = true;
    }

    public void AttachSession(ProfilerTraceSession session)
    {
        _session = session;
        ResetView();
    }

    public void ResetView()
    {
        _hasViewWindow = false;
        _verticalScroll = 0.0;
        _selectedFrameIndex = null;
        _hoveredFrameIndex = null;
        _selectedScope = null;
        _highlightedScopes.Clear();
        InvalidateVisual();
    }

    public void SetSelectedFrame(ulong? frameIndex)
    {
        if (_selectedFrameIndex == frameIndex)
        {
            return;
        }

        _selectedFrameIndex = frameIndex;
        InvalidateVisual();
    }

    public void SetHighlightedScopes(IEnumerable<(int TrackIndex, int ScopeId)>? refs, (int TrackIndex, int ScopeId)? primary = null)
    {
        _highlightedScopes.Clear();
        if (refs != null)
        {
            foreach (var r in refs)
            {
                _highlightedScopes.Add(r);
            }
        }

        _selectedScope = primary;
        InvalidateVisual();
    }

    public void FitAll()
    {
        if (_session == null)
        {
            return;
        }

        lock (_session.SyncLock)
        {
            if (!_session.HasData)
            {
                _hasViewWindow = false;
                InvalidateVisual();
                return;
            }

            var start = _session.SessionStartTick;
            var end = Math.Max(start + 1000, _session.SessionEndTick);
            var pad = Math.Max(100L, (end - start) / 40);
            _viewStartTick = start - pad;
            _viewEndTick = end + pad;
            _hasViewWindow = true;
        }

        InvalidateVisual();
    }

    public void FocusRange(long startTick, long endTick)
    {
        var span = Math.Max(100L, endTick - startTick);
        var pad = Math.Max(50L, span / 8);
        _viewStartTick = startTick - pad;
        _viewEndTick = endTick + pad;
        _hasViewWindow = true;
        FollowLatest = false;
        InvalidateVisual();
    }

    public void NotifySessionUpdated()
    {
        if (_session == null)
        {
            return;
        }

        if (FollowLatest)
        {
            lock (_session.SyncLock)
            {
                if (_session.HasData)
                {
                    var latestEnd = _session.SessionEndTick;
                    if (!_hasViewWindow)
                    {
                        var defaultWindow = _session.MsToTicks(120.0);
                        _viewEndTick = latestEnd + _session.MsToTicks(5.0);
                        _viewStartTick = Math.Max(_session.SessionStartTick - _session.MsToTicks(2.0), _viewEndTick - defaultWindow);
                        _hasViewWindow = true;
                    }
                    else
                    {
                        var span = Math.Max(1000L, _viewEndTick - _viewStartTick);
                        _viewEndTick = latestEnd + span / 20;
                        _viewStartTick = _viewEndTick - span;
                    }
                }
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        context.FillRectangle(s_bgBrush, new Rect(0, 0, bounds.Width, bounds.Height));

        if (_session == null)
        {
            return;
        }

        var timelineLeft = GUTTER_WIDTH;
        var timelineWidth = Math.Max(1.0, bounds.Width - timelineLeft);
        var contentTop = RULER_HEIGHT + FRAMES_TRACK_HEIGHT;

        lock (_session.SyncLock)
        {
            if (!_session.HasData)
            {
                DrawEmptyState(context, bounds);
                return;
            }

            if (!_hasViewWindow)
            {
                var defaultWindow = _session.MsToTicks(120.0);
                _viewEndTick = _session.SessionEndTick + _session.MsToTicks(5.0);
                _viewStartTick = Math.Max(_session.SessionStartTick - _session.MsToTicks(2.0), _viewEndTick - defaultWindow);
                _hasViewWindow = true;
            }

            var viewSpan = Math.Max(1.0, (double)(_viewEndTick - _viewStartTick));
            var ticksPerPx = viewSpan / timelineWidth;

            var layouts = ComputeTrackLayouts(_session, contentTop);
            var totalContentHeight = layouts.Count > 0 ? layouts[^1].Top + layouts[^1].Height - contentTop : 0.0;
            var maxScroll = Math.Max(0.0, totalContentHeight - Math.Max(0.0, bounds.Height - contentTop));
            if (_verticalScroll > maxScroll)
            {
                _verticalScroll = maxScroll;
            }

            // Draw timeline grid lines across content area
            DrawRulerAndGrid(context, bounds, timelineLeft, timelineWidth, viewSpan, ticksPerPx);

            // Draw selected frame vertical guide across all lanes
            if (_selectedFrameIndex.HasValue)
            {
                DrawSelectedFrameGuide(context, _session, _selectedFrameIndex.Value, timelineLeft, timelineWidth, viewSpan, contentTop, bounds.Height);
            }

            // Clip and render thread tracks
            using (context.PushClip(new Rect(0, contentTop, bounds.Width, Math.Max(0.0, bounds.Height - contentTop))))
            {
                DrawThreadTracks(context, _session, layouts, timelineLeft, timelineWidth, viewSpan, ticksPerPx, bounds);
            }

            // Draw frames track on top of grid, below ruler
            DrawFramesTrack(context, _session, timelineLeft, timelineWidth, viewSpan, ticksPerPx);

            // Draw gutter headers
            DrawGutterHeaders(context, _session, layouts, contentTop, bounds.Height);

            // Draw separator lines
            context.DrawLine(s_dividerPen, new Point(timelineLeft, 0), new Point(timelineLeft, bounds.Height));
            context.DrawLine(s_dividerPen, new Point(0, RULER_HEIGHT), new Point(bounds.Width, RULER_HEIGHT));
            context.DrawLine(s_dividerPen, new Point(0, contentTop), new Point(bounds.Width, contentTop));

            // Draw hover tooltip
            if (_isPointerInside && !string.IsNullOrEmpty(_hoverTooltip))
            {
                DrawTooltip(context, bounds, _hoverPoint, _hoverTooltip);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var point = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;

        if (props.IsLeftButtonPressed || props.IsRightButtonPressed || props.IsMiddleButtonPressed)
        {
            _isDragging = true;
            _dragMoved = false;
            _dragStartPoint = point;
            _dragStartViewStart = _viewStartTick;
            _dragStartViewEnd = _viewEndTick;
            _dragStartVScroll = _verticalScroll;
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var point = e.GetPosition(this);
        _hoverPoint = point;
        _isPointerInside = true;

        if (_isDragging && _hasViewWindow)
        {
            var dx = point.X - _dragStartPoint.X;
            var dy = point.Y - _dragStartPoint.Y;
            if (!_dragMoved && (Math.Abs(dx) > 4.0 || Math.Abs(dy) > 4.0))
            {
                _dragMoved = true;
                FollowLatest = false;
                UserInteracted?.Invoke();
            }

            if (_dragMoved)
            {
                var timelineWidth = Math.Max(1.0, Bounds.Width - GUTTER_WIDTH);
                var span = Math.Max(100L, _dragStartViewEnd - _dragStartViewStart);
                var deltaTicks = (long)(-dx / timelineWidth * span);
                _viewStartTick = _dragStartViewStart + deltaTicks;
                _viewEndTick = _dragStartViewEnd + deltaTicks;
                _verticalScroll = Math.Max(0.0, _dragStartVScroll - dy);
                _hoverTooltip = null;
                _hoveredFrameIndex = null;
                InvalidateVisual();
                return;
            }
        }

        if (UpdateHoverTooltip(point))
        {
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (!_isDragging)
        {
            return;
        }

        var point = e.GetPosition(this);
        var wasDrag = _dragMoved;
        _isDragging = false;
        _dragMoved = false;
        if (e.Pointer.Captured == this)
        {
            e.Pointer.Capture(null);
        }

        if (!wasDrag && e.InitialPressMouseButton == MouseButton.Left)
        {
            HandleLeftClick(point);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isPointerInside = false;
        _hoverTooltip = null;
        _hoveredFrameIndex = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        if (_session == null || !_hasViewWindow)
        {
            return;
        }

        var point = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _verticalScroll = Math.Max(0.0, _verticalScroll - e.Delta.Y * 36.0);
            InvalidateVisual();
            return;
        }

        var timelineWidth = Math.Max(1.0, Bounds.Width - GUTTER_WIDTH);
        var anchorFrac = Math.Clamp((point.X - GUTTER_WIDTH) / timelineWidth, 0.0, 1.0);
        var oldSpan = Math.Max(100.0, (double)(_viewEndTick - _viewStartTick));
        var zoomFactor = e.Delta.Y > 0 ? 0.80 : 1.25;
        var minSpan = Math.Max(10.0, _session.MsToTicks(0.02));
        var maxSpan = Math.Max(minSpan * 10, (_session.SessionEndTick - _session.SessionStartTick) * 4.0 + _session.MsToTicks(100.0));
        var newSpan = Math.Clamp(oldSpan * zoomFactor, minSpan, maxSpan);

        var anchorTick = _viewStartTick + anchorFrac * oldSpan;
        _viewStartTick = (long)(anchorTick - anchorFrac * newSpan);
        _viewEndTick = _viewStartTick + (long)newSpan;
        FollowLatest = false;
        UserInteracted?.Invoke();
        InvalidateVisual();
    }

    private void HandleLeftClick(Point point)
    {
        if (_session == null || !_hasViewWindow || point.X < GUTTER_WIDTH)
        {
            return;
        }

        var timelineWidth = Math.Max(1.0, Bounds.Width - GUTTER_WIDTH);
        var viewSpan = Math.Max(1.0, (double)(_viewEndTick - _viewStartTick));
        var clickTick = _viewStartTick + (long)((point.X - GUTTER_WIDTH) / timelineWidth * viewSpan);

        if (point.Y >= RULER_HEIGHT && point.Y < RULER_HEIGHT + FRAMES_TRACK_HEIGHT)
        {
            CapturedFrame? hitFrame = null;
            lock (_session.SyncLock)
            {
                var idx = _session.FindFirstFrameAtOrAfter(clickTick);
                if (idx < _session.Frames.Count)
                {
                    var f = _session.Frames[idx];
                    if (clickTick >= f.StartTick && clickTick <= f.EndTick)
                    {
                        hitFrame = f;
                    }
                }
            }

            if (hitFrame.HasValue)
            {
                FollowLatest = false;
                _selectedFrameIndex = hitFrame.Value.FrameIndex;
                _selectedScope = null;
                _highlightedScopes.Clear();
                UserInteracted?.Invoke();
                FrameSelected?.Invoke(hitFrame.Value);
                InvalidateVisual();
            }

            return;
        }

        var contentTop = RULER_HEIGHT + FRAMES_TRACK_HEIGHT;
        if (point.Y < contentTop)
        {
            return;
        }

        TimelineScope? hitScope = null;
        var hitTrackIdx = -1;

        lock (_session.SyncLock)
        {
            var layouts = ComputeTrackLayouts(_session, contentTop);
            if (HitTestScope(_session, layouts, point, clickTick, out hitTrackIdx, out var foundScope))
            {
                hitScope = foundScope;
            }
        }

        if (hitScope.HasValue && hitTrackIdx >= 0)
        {
            FollowLatest = false;
            _selectedScope = (hitTrackIdx, hitScope.Value.ScopeId);
            if (hitScope.Value.FrameIndex != ProfilerBinaryFormat.UNASSIGNED_FRAME)
            {
                _selectedFrameIndex = hitScope.Value.FrameIndex;
            }
            _highlightedScopes.Clear();
            _highlightedScopes.Add(_selectedScope.Value);
            UserInteracted?.Invoke();
            ScopeSelected?.Invoke(hitTrackIdx, hitScope.Value);
            InvalidateVisual();
        }
    }

    private bool UpdateHoverTooltip(Point point)
    {
        var previousFrame = _hoveredFrameIndex;
        var previousTooltip = _hoverTooltip;

        _hoverTooltip = null;
        _hoveredFrameIndex = null;
        if (_session == null || !_hasViewWindow || point.X < GUTTER_WIDTH || point.Y < RULER_HEIGHT)
        {
            return previousFrame != _hoveredFrameIndex || !string.Equals(previousTooltip, _hoverTooltip, StringComparison.Ordinal);
        }

        var timelineWidth = Math.Max(1.0, Bounds.Width - GUTTER_WIDTH);
        var viewSpan = Math.Max(1.0, (double)(_viewEndTick - _viewStartTick));
        var tick = _viewStartTick + (long)((point.X - GUTTER_WIDTH) / timelineWidth * viewSpan);

        lock (_session.SyncLock)
        {
            if (point.Y < RULER_HEIGHT + FRAMES_TRACK_HEIGHT)
            {
                var idx = _session.FindFirstFrameAtOrAfter(tick);
                if (idx < _session.Frames.Count)
                {
                    var f = _session.Frames[idx];
                    if (tick >= f.StartTick && tick <= f.EndTick)
                    {
                        _hoveredFrameIndex = f.FrameIndex;
                        var ms = _session.TicksToMs(f.DurationTicks);
                        var fps = ms > 0.001 ? 1000.0 / ms : 0.0;
                        _hoverTooltip = $"Frame #{f.FrameIndex}\nDuration: {ms:0.000} ms ({fps:0.0} FPS)";
                    }
                }
            }
            else
            {
                var contentTop = RULER_HEIGHT + FRAMES_TRACK_HEIGHT;
                var layouts = ComputeTrackLayouts(_session, contentTop);
                if (HitTestScope(_session, layouts, point, tick, out var trackIdx, out var scope))
                {
                    var ms = _session.TicksToMs(scope.DurationTicks);
                    var allocText = scope.AllocBytes > 0 ? $"\nGC Alloc: {FormatBytes(scope.AllocBytes)}" : string.Empty;
                    var nativeText = scope.NativeAllocBytes > 0 ? $"\nNative Alloc: {FormatBytes(scope.NativeAllocBytes)}" : string.Empty;
                    var persistentText = scope.PersistentNativeAllocBytes > 0 ? $"\nPersistent Alloc: {FormatBytes(scope.PersistentNativeAllocBytes)}" : string.Empty;
                    var frameText = scope.FrameIndex != ProfilerBinaryFormat.UNASSIGNED_FRAME ? $"Frame #{scope.FrameIndex}  |  " : string.Empty;
                    var kindText = scope.Flags.HasFlag(ProfilerScopeFlags.JobExecution)
                        ? " [Job]"
                        : scope.Flags.HasFlag(ProfilerScopeFlags.GpuExecution)
                            ? " [GPU]"
                            : string.Empty;
                    _hoverTooltip = $"{scope.Name}{kindText}\nTotal: {ms:0.000} ms  |  {frameText}Thread: {_session.Tracks[trackIdx].Name}{allocText}{nativeText}{persistentText}";
                }
            }
        }

        return _hoverTooltip != null || previousTooltip != null || previousFrame != _hoveredFrameIndex;
    }

    private bool HitTestScope(ProfilerTraceSession session, List<TrackLayout> layouts, Point point, long tick, out int trackIndex, out TimelineScope hitScope)
    {
        trackIndex = -1;
        hitScope = default;

        for (var l = 0; l < layouts.Count; l++)
        {
            var layout = layouts[l];
            var laneTop = layout.Top - _verticalScroll;
            var laneBottom = laneTop + layout.Height;
            if (point.Y < laneTop || point.Y > laneBottom)
            {
                continue;
            }

            var scopeTop = laneTop + (layout.HasStates ? WORKER_STATE_HEIGHT + 2.0 : 2.0);
            if (point.Y < scopeTop)
            {
                return false;
            }

            var depth = (int)((point.Y - scopeTop) / SCOPE_ROW_HEIGHT);
            var track = session.Tracks[layout.TrackIndex];
            var startIdx = track.FindFirstIndexAtOrAfter(tick - track.MaxScopeDurationTicks);
            for (var i = startIdx; i < track.Scopes.Count; i++)
            {
                var scope = track.Scopes[i];
                if (scope.StartTick > tick)
                {
                    break;
                }

                if (scope.Depth == depth && tick >= scope.StartTick && tick <= scope.EndTick)
                {
                    trackIndex = layout.TrackIndex;
                    hitScope = scope;
                    return true;
                }
            }

            return false;
        }

        return false;
    }

    private List<TrackLayout> ComputeTrackLayouts(ProfilerTraceSession session, double contentTop)
    {
        _cachedLayouts.Clear();
        var y = contentTop + 2.0;

        for (var i = 0; i < session.Tracks.Count; i++)
        {
            var track = session.Tracks[i];
            var hasStates = track.StateSpans.Count > 0;
            var depthRows = Math.Max(1, track.MaxDepth + 1);
            var height = (hasStates ? WORKER_STATE_HEIGHT + 2.0 : 2.0) + depthRows * SCOPE_ROW_HEIGHT + 4.0;
            _cachedLayouts.Add(new TrackLayout(i, y, height, hasStates));
            y += height + TRACK_GAP;
        }

        return _cachedLayouts;
    }

    private void DrawEmptyState(DrawingContext context, Rect bounds)
    {
        var msg = "Waiting for profiler frames...\nStart Ghost.Profiler and run TestGame with --profile (or open a .gprof trace file).";
        var ft = new FormattedText(msg, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 13.0, s_textMuted);
        var x = Math.Max(24.0, (bounds.Width - ft.Width) * 0.5);
        var y = Math.Max(24.0, (bounds.Height - ft.Height) * 0.5);
        context.DrawText(ft, new Point(x, y));
    }

    private void DrawRulerAndGrid(DrawingContext context, Rect bounds, double timelineLeft, double timelineWidth, double viewSpan, double ticksPerPx)
    {
        context.FillRectangle(s_rulerBgBrush, new Rect(0, 0, bounds.Width, RULER_HEIGHT));

        var viewMsSpan = _session!.TicksToMs((long)viewSpan);
        if (viewMsSpan <= 0.0001)
        {
            return;
        }

        var targetTicks = Math.Max(2.0, timelineWidth / 110.0);
        var rawStepMs = viewMsSpan / targetTicks;
        var stepMs = ChooseNiceStep(rawStepMs);
        var stepTicks = Math.Max(1.0, stepMs * _session.StopwatchFrequency / 1000.0);

        var startRelTicks = (double)(_viewStartTick - _session.SessionStartTick);
        var firstGridIndex = Math.Floor(startRelTicks / stepTicks);

        using (context.PushClip(new Rect(timelineLeft, 0, timelineWidth, bounds.Height)))
        {
            for (var k = 0; k < 200; k++)
            {
                var tick = _session.SessionStartTick + (firstGridIndex + k) * stepTicks;
                var x = timelineLeft + (tick - _viewStartTick) / ticksPerPx;
                if (x > bounds.Width + 20.0)
                {
                    break;
                }

                if (x < timelineLeft - 1.0)
                {
                    continue;
                }

                context.DrawLine(s_gridPen, new Point(x, 0), new Point(x, bounds.Height));
                var relMs = (tick - _session.SessionStartTick) * 1000.0 / _session.StopwatchFrequency;
                var label = stepMs < 1.0 ? $"{relMs:0.00} ms" : $"{relMs:0.0} ms";
                var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.5, s_textMuted);
                context.DrawText(ft, new Point(x + 4.0, 5.0));
            }
        }
    }

    private void DrawSelectedFrameGuide(DrawingContext context, ProfilerTraceSession session, ulong frameIndex, double timelineLeft, double timelineWidth, double viewSpan, double top, double bottom)
    {
        for (var i = 0; i < session.Frames.Count; i++)
        {
            var f = session.Frames[i];
            if (f.FrameIndex != frameIndex)
            {
                continue;
            }

            if (f.EndTick < _viewStartTick || f.StartTick > _viewEndTick)
            {
                return;
            }

            var x0 = Math.Max(timelineLeft, timelineLeft + (f.StartTick - _viewStartTick) / viewSpan * timelineWidth);
            var x1 = Math.Min(timelineLeft + timelineWidth, timelineLeft + (f.EndTick - _viewStartTick) / viewSpan * timelineWidth);
            if (x1 > x0)
            {
                context.FillRectangle(s_selectedFrameTint, new Rect(x0, top, Math.Max(1.0, x1 - x0), Math.Max(0.0, bottom - top)));
            }
            return;
        }
    }

    private void DrawFramesTrack(DrawingContext context, ProfilerTraceSession session, double timelineLeft, double timelineWidth, double viewSpan, double ticksPerPx)
    {
        var top = RULER_HEIGHT;
        context.FillRectangle(s_laneAltBrush, new Rect(timelineLeft, top, timelineWidth, FRAMES_TRACK_HEIGHT));

        using (context.PushClip(new Rect(timelineLeft, top, timelineWidth, FRAMES_TRACK_HEIGHT)))
        {
            var startIdx = session.FindFirstFrameAtOrAfter(_viewStartTick);
            for (var i = startIdx; i < session.Frames.Count; i++)
            {
                var f = session.Frames[i];
                if (f.StartTick > _viewEndTick)
                {
                    break;
                }

                var x0 = timelineLeft + (f.StartTick - _viewStartTick) / ticksPerPx;
                var x1 = timelineLeft + (f.EndTick - _viewStartTick) / ticksPerPx;
                var w = Math.Max(1.5, x1 - x0);
                var ms = session.TicksToMs(f.DurationTicks);

                var brush = ms <= 16.7 ? s_frameOkBrush : ms <= 33.4 ? s_frameWarnBrush : s_frameSlowBrush;
                var rect = new Rect(x0, top + 3.0, w, FRAMES_TRACK_HEIGHT - 6.0);
                context.FillRectangle(brush, rect);

                var isHovered = _hoveredFrameIndex.HasValue && _hoveredFrameIndex.Value == f.FrameIndex;
                if (isHovered)
                {
                    context.FillRectangle(s_hoveredFrameFill, rect);
                }

                if (_selectedFrameIndex.HasValue && _selectedFrameIndex.Value == f.FrameIndex)
                {
                    context.DrawRectangle(null, s_selectedScopePen, rect);
                }
                else if (isHovered)
                {
                    context.DrawRectangle(null, s_hoveredFramePen, rect);
                }
                else if (w >= 4.0)
                {
                    context.DrawRectangle(null, s_scopeBorderPen, rect);
                }

                if (w >= 46.0)
                {
                    var label = $"#{f.FrameIndex} ({ms:0.0}ms)";
                    var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.5, s_textPrimary);
                    using (context.PushClip(new Rect(rect.X + 3.0, rect.Y, Math.Max(0.0, rect.Width - 6.0), rect.Height)))
                    {
                        context.DrawText(ft, new Point(rect.X + 4.0, rect.Y + 3.0));
                    }
                }
            }
        }
    }

    private void DrawThreadTracks(DrawingContext context, ProfilerTraceSession session, List<TrackLayout> layouts, double timelineLeft, double timelineWidth, double viewSpan, double ticksPerPx, Rect bounds)
    {
        for (var l = 0; l < layouts.Count; l++)
        {
            var layout = layouts[l];
            var laneTop = layout.Top - _verticalScroll;
            var laneBottom = laneTop + layout.Height;
            if (laneBottom < RULER_HEIGHT + FRAMES_TRACK_HEIGHT || laneTop > bounds.Height)
            {
                continue;
            }

            if ((l & 1) == 1)
            {
                context.FillRectangle(s_laneAltBrush, new Rect(timelineLeft, laneTop, timelineWidth, layout.Height));
            }

            var track = session.Tracks[layout.TrackIndex];

            using (context.PushClip(new Rect(timelineLeft, laneTop, timelineWidth, layout.Height)))
            {
                if (layout.HasStates)
                {
                    var stateStart = track.FindFirstStateIndexAtOrAfter(_viewStartTick);
                    for (var s = stateStart; s < track.StateSpans.Count; s++)
                    {
                        var span = track.StateSpans[s];
                        if (span.StartTick > _viewEndTick)
                        {
                            break;
                        }

                        var sx0 = timelineLeft + (span.StartTick - _viewStartTick) / ticksPerPx;
                        var sx1 = timelineLeft + (span.EndTick - _viewStartTick) / ticksPerPx;
                        var sw = Math.Max(1.0, sx1 - sx0);
                        var sBrush = span.State switch
                        {
                            0 => s_stateIdleBrush,
                            1 => s_stateSpinBrush,
                            2 => s_stateExecBrush,
                            3 => s_stateWaitBrush,
                            _ => s_stateIdleBrush,
                        };
                        context.FillRectangle(sBrush, new Rect(sx0, laneTop + 1.0, sw, WORKER_STATE_HEIGHT - 1.0));
                    }
                }

                var scopeTop = laneTop + (layout.HasStates ? WORKER_STATE_HEIGHT + 2.0 : 2.0);
                var scopeStartIdx = track.FindFirstIndexAtOrAfter(_viewStartTick - track.MaxScopeDurationTicks);

                for (var s = scopeStartIdx; s < track.Scopes.Count; s++)
                {
                    var scope = track.Scopes[s];
                    if (scope.StartTick > _viewEndTick)
                    {
                        break;
                    }

                    if (scope.EndTick < _viewStartTick)
                    {
                        continue;
                    }

                    var x0 = timelineLeft + (scope.StartTick - _viewStartTick) / ticksPerPx;
                    var x1 = timelineLeft + (scope.EndTick - _viewStartTick) / ticksPerPx;
                    var w = x1 - x0;

                    if (w < 1.0)
                    {
                        if (scope.Depth > 0)
                        {
                            continue;
                        }

                        w = 1.0;
                    }

                    var sy = scopeTop + scope.Depth * SCOPE_ROW_HEIGHT;
                    var rect = new Rect(x0, sy, w, SCOPE_ROW_HEIGHT - 2.0);
                    var brush = GetScopeBrush(scope.Name, scope.Flags);
                    context.FillRectangle(brush, rect);

                    var isFrameHovered = _hoveredFrameIndex.HasValue && scope.Depth == 0 && scope.FrameIndex == _hoveredFrameIndex.Value;
                    if (isFrameHovered)
                    {
                        context.FillRectangle(s_hoveredFrameFill, rect);
                    }

                    var key = (layout.TrackIndex, scope.ScopeId);
                    if (_selectedScope.HasValue && _selectedScope.Value == key)
                    {
                        context.DrawRectangle(null, s_selectedScopePen, rect);
                    }
                    else if (isFrameHovered)
                    {
                        context.DrawRectangle(null, s_hoveredFramePen, rect);
                    }
                    else if (_highlightedScopes.Contains(key))
                    {
                        context.DrawRectangle(null, s_highlightedScopePen, rect);
                    }
                    else if (w >= 3.0)
                    {
                        context.DrawRectangle(null, s_scopeBorderPen, rect);
                    }

                    if (w >= 30.0)
                    {
                        var label = w >= 95.0
                            ? $"{scope.Name} ({session.TicksToMs(scope.DurationTicks):0.00}ms)"
                            : scope.Name;
                        var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 10.5, s_textPrimary);
                        using (context.PushClip(new Rect(rect.X + 3.0, rect.Y, Math.Max(0.0, rect.Width - 6.0), rect.Height)))
                        {
                            context.DrawText(ft, new Point(rect.X + 4.0, rect.Y + 1.5));
                        }
                    }
                }
            }

            context.DrawLine(s_dividerPen, new Point(0, laneBottom + TRACK_GAP * 0.5), new Point(bounds.Width, laneBottom + TRACK_GAP * 0.5));
        }
    }

    private void DrawGutterHeaders(DrawingContext context, ProfilerTraceSession session, List<TrackLayout> layouts, double contentTop, double bottom)
    {
        context.FillRectangle(s_gutterBgBrush, new Rect(0, RULER_HEIGHT, GUTTER_WIDTH, Math.Max(0.0, bottom - RULER_HEIGHT)));

        var framesLabel = new FormattedText($"Frames ({session.Frames.Count})", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 11.5, s_textPrimary);
        context.DrawText(framesLabel, new Point(10.0, RULER_HEIGHT + 6.0));

        using (context.PushClip(new Rect(0, contentTop, GUTTER_WIDTH, Math.Max(0.0, bottom - contentTop))))
        {
            for (var l = 0; l < layouts.Count; l++)
            {
                var layout = layouts[l];
                var laneTop = layout.Top - _verticalScroll;
                if (laneTop + layout.Height < contentTop || laneTop > bottom)
                {
                    continue;
                }

                var track = session.Tracks[layout.TrackIndex];
                var ft = new FormattedText(track.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 11.5, s_textPrimary);
                context.DrawText(ft, new Point(10.0, laneTop + 5.0));
            }
        }
    }

    private static void DrawTooltip(DrawingContext context, Rect bounds, Point pointer, string text)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 11.0, s_textPrimary);
        var w = ft.Width + 16.0;
        var h = ft.Height + 12.0;
        var x = pointer.X + 14.0;
        var y = pointer.Y + 14.0;
        if (x + w > bounds.Width - 6.0)
        {
            x = Math.Max(6.0, pointer.X - w - 10.0);
        }

        if (y + h > bounds.Height - 6.0)
        {
            y = Math.Max(6.0, pointer.Y - h - 10.0);
        }

        var rect = new Rect(x, y, w, h);
        context.FillRectangle(s_tooltipBgBrush, rect, 4.0f);
        context.DrawRectangle(null, s_tooltipBorderPen, rect, 4.0f);
        context.DrawText(ft, new Point(x + 8.0, y + 6.0));
    }

    private static double ChooseNiceStep(double rawMs)
    {
        var steps = new[] { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1.0, 2.0, 5.0, 10.0, 20.0, 50.0, 100.0, 250.0, 500.0, 1000.0, 2000.0, 5000.0 };
        for (var i = 0; i < steps.Length; i++)
        {
            if (steps[i] >= rawMs)
            {
                return steps[i];
            }
        }

        return Math.Ceiling(rawMs / 1000.0) * 1000.0;
    }

    private static IBrush GetScopeBrush(string name, ProfilerScopeFlags flags)
    {
        var hash = 2166136261u;
        for (var i = 0; i < name.Length; i++)
        {
            hash ^= name[i];
            hash *= 16777619u;
        }

        var offset = flags.HasFlag(ProfilerScopeFlags.JobExecution)
            ? s_paletteBrushes.Length / 2
            : flags.HasFlag(ProfilerScopeFlags.GpuExecution)
                ? s_paletteBrushes.Length / 3
                : 0;
        var index = (int)((hash + (uint)offset) % (uint)s_paletteBrushes.Length);
        return s_paletteBrushes[index];
    }

    private static IBrush[] BuildPaletteBrushes()
    {
        var hexColors = new[]
        {
            "#3B6EA5", "#357A7B", "#5B6BA4", "#7C5E99", "#9A5B7A", "#9E6443",
            "#7D7A3B", "#4B8356", "#2E7D8B", "#3A7CA5", "#5170B5", "#7B61A6",
            "#2B7A78", "#3B82A6", "#4D7C8A", "#52796F", "#4A6FA5", "#3D7068",
        };

        var result = new IBrush[hexColors.Length];
        for (var i = 0; i < hexColors.Length; i++)
        {
            result[i] = new SolidColorBrush(Color.Parse(hexColors[i]));
        }

        return result;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):0.00} MB";
        }

        if (bytes >= 1024)
        {
            return $"{bytes / 1024.0:0.0} KB";
        }

        return $"{bytes} B";
    }
}
