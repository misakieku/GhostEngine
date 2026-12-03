using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.Core.Profiling;
using Ghost.Profiler.ViewModels.Tools;
using System.Globalization;

namespace Ghost.Profiler.Controls;

public sealed class HeapMapCanvasControl : Control
{
    private const double PADDING = 8.0;
    private const double CURVE_H = 58.0;
    private const double PASS_HEADER_H = 24.0;
    private const double YAXIS_W = 74.0;
    private const double HEATMAP_W = 12.0;
    private const double LANE_H = 24.0;
    private const double BASE_COL_W = 36.0;

    private static readonly IBrush s_bgPanel = new SolidColorBrush(Color.Parse("#14171D"));
    private static readonly IBrush s_bgGutter = new SolidColorBrush(Color.Parse("#181B20"));
    private static readonly IBrush s_bgCurve = new SolidColorBrush(Color.Parse("#12151B"));
    private static readonly IBrush s_curveFill = new SolidColorBrush(Color.FromArgb(64, 56, 139, 253));
    private static readonly IBrush s_bandFill = new SolidColorBrush(Color.FromArgb(32, 88, 166, 255));
    private static readonly IBrush s_dimOverlay = new SolidColorBrush(Color.FromArgb(175, 16, 18, 24));
    private static readonly IBrush s_hoverColBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
    private static readonly IBrush s_tooltipBg = new SolidColorBrush(Color.FromArgb(244, 24, 27, 34));

    private static readonly IBrush s_textPrimary = new SolidColorBrush(Color.Parse("#F0F6FC"));
    private static readonly IBrush s_textSecondary = new SolidColorBrush(Color.Parse("#8B949E"));
    private static readonly IBrush s_textMuted = new SolidColorBrush(Color.Parse("#656D76"));

    private static readonly IBrush[] s_textureBrushes =
    {
        new SolidColorBrush(Color.Parse("#1F6FEB")),
        new SolidColorBrush(Color.Parse("#2B7FD9")),
        new SolidColorBrush(Color.Parse("#0E7490")),
        new SolidColorBrush(Color.Parse("#2563EB")),
        new SolidColorBrush(Color.Parse("#0F766E")),
        new SolidColorBrush(Color.Parse("#4338CA")),
    };

    private static readonly IBrush[] s_bufferBrushes =
    {
        new SolidColorBrush(Color.Parse("#C2410C")),
        new SolidColorBrush(Color.Parse("#D97706")),
        new SolidColorBrush(Color.Parse("#B45309")),
        new SolidColorBrush(Color.Parse("#DC2626")),
        new SolidColorBrush(Color.Parse("#EA580C")),
    };

    private static readonly IBrush s_alias0Brush = new SolidColorBrush(Color.Parse("#1F6FEB"));
    private static readonly IBrush s_alias1Brush = new SolidColorBrush(Color.Parse("#2EA043"));
    private static readonly IBrush s_alias2Brush = new SolidColorBrush(Color.Parse("#D29922"));
    private static readonly IBrush s_aliasHighBrush = new SolidColorBrush(Color.Parse("#E5534B"));

    private static readonly IBrush s_heatFree = new SolidColorBrush(Color.Parse("#14171D"));
    private static readonly IBrush s_heat1 = new SolidColorBrush(Color.Parse("#1F6FEB"));
    private static readonly IBrush s_heat2 = new SolidColorBrush(Color.Parse("#2EA043"));
    private static readonly IBrush s_heat3 = new SolidColorBrush(Color.Parse("#D29922"));
    private static readonly IBrush s_heat4Plus = new SolidColorBrush(Color.Parse("#F85149"));

    private static readonly IPen s_borderPen = new Pen(new SolidColorBrush(Color.Parse("#2E3440")), 1.0);
    private static readonly IPen s_gridPen = new Pen(new SolidColorBrush(Color.Parse("#20242D")), 1.0);
    private static readonly IPen s_blockBorderPen = new Pen(new SolidColorBrush(Color.FromArgb(180, 12, 14, 18)), 1.0);
    private static readonly IPen s_curvePen = new Pen(new SolidColorBrush(Color.Parse("#58A6FF")), 1.5);
    private static readonly IPen s_ceilingPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 248, 81, 73)), 1.0, new DashStyle(new[] { 4.0, 4.0 }, 0.0));
    private static readonly IPen s_bandPen = new Pen(new SolidColorBrush(Color.Parse("#58A6FF")), 1.0, new DashStyle(new[] { 4.0, 3.0 }, 0.0));
    private static readonly IPen s_highlightPen = new Pen(Brushes.White, 1.75);
    private static readonly IPen s_peerPen = new Pen(new SolidColorBrush(Color.Parse("#58A6FF")), 1.5);
    private static readonly IPen s_tooltipBorderPen = new Pen(new SolidColorBrush(Color.Parse("#444C56")), 1.0);

    private static readonly Typeface s_uiTypeface = new("Inter, Segoe UI, Arial");
    private static readonly Typeface s_monoTypeface = new("JetBrains Mono, Consolas, Monospace");

    private readonly struct PlacedItem
    {
        public readonly RenderGraphResourceSnapshot Resource;
        public readonly int StartPassIdx;
        public readonly int EndPassIdx;
        public readonly int LaneIndex;

        public PlacedItem(RenderGraphResourceSnapshot resource, int startPassIdx, int endPassIdx, int laneIndex)
        {
            Resource = resource;
            StartPassIdx = startPassIdx;
            EndPassIdx = endPassIdx;
            LaneIndex = laneIndex;
        }
    }

    private readonly struct HitRegion
    {
        public readonly Rect Rect;
        public readonly RenderGraphResourceSnapshot Resource;
        public readonly string Tooltip;

        public HitRegion(Rect rect, RenderGraphResourceSnapshot resource, string tooltip)
        {
            Rect = rect;
            Resource = resource;
            Tooltip = tooltip;
        }
    }

    private RenderGraphViewModel? _viewModel;
    private readonly List<HitRegion> _hitRegions = new();
    private readonly Dictionary<int, IBrush> _distinctBrushCache = new();

    private double _scrollX;
    private double _scrollY;
    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStart;
    private double _dragStartScrollX;
    private double _dragStartScrollY;

    private Point _hoverPoint;
    private bool _isPointerInside;
    private RenderGraphResourceSnapshot? _hoveredResource;
    private int _hoveredPassCol = -1;
    private string? _hoverTooltip;

    public HeapMapCanvasControl()
    {
        ClipToBounds = true;
    }

    public void AttachViewModel(RenderGraphViewModel viewModel)
    {
        if (_viewModel != null)
        {
            _viewModel.ViewStateChanged -= RefreshData;
        }

        _viewModel = viewModel;
        _viewModel.ViewStateChanged += RefreshData;
        RefreshData();
    }

    public void RefreshData()
    {
        _hoveredResource = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        _hitRegions.Clear();
        var bounds = Bounds;
        context.FillRectangle(s_bgPanel, new Rect(0, 0, bounds.Width, bounds.Height));

        if (_viewModel?.SelectedSnapshot is not { Snapshot: var snapshot })
        {
            var ft = new FormattedText("Capture or open a Render Graph snapshot to inspect Heap Memory Aliasing.", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 12.5, s_textSecondary);
            context.DrawText(ft, new Point(Math.Max(16.0, (bounds.Width - ft.Width) * 0.5), Math.Max(16.0, (bounds.Height - ft.Height) * 0.5)));
            return;
        }

        var displayPasses = _viewModel.GetDisplayPasses();
        var displayResources = _viewModel.GetDisplayResources();
        var totalHeap = Math.Max(1UL, snapshot.TotalHeapSize);

        var leftGutterW = YAXIS_W + HEATMAP_W;
        var bodyX = PADDING + leftGutterW;
        var bodyW = Math.Max(60.0, bounds.Width - bodyX - PADDING);
        var curveTop = PADDING;
        var headerTop = curveTop + CURVE_H;
        var bodyY = headerTop + PASS_HEADER_H;
        var bodyH = Math.Max(80.0, bounds.Height - bodyY - PADDING);

        var colW = BASE_COL_W * _viewModel.Zoom;
        var maxScrollX = Math.Max(0.0, displayPasses.Count * colW - bodyW);
        _scrollX = Math.Clamp(_scrollX, 0.0, maxScrollX);

        // Compute placed items + pass live bytes
        var placedAll = CollectPlacedItems(snapshot, displayPasses, _viewModel.PassOrder);
        var visiblePlaced = FilterPlacedItems(placedAll, displayResources);
        var laneCount = AssignCompactLanes(visiblePlaced);

        var isCompactLanes = _viewModel.HeapLayoutMode == HeapLayoutMode.CompactLanes;
        var virtualH = isCompactLanes
            ? Math.Max(bodyH, laneCount * LANE_H)
            : Math.Max(bodyH, bodyH * _viewModel.HeapYZoom);
        var maxScrollY = Math.Max(0.0, virtualH - bodyH);
        _scrollY = Math.Clamp(_scrollY, 0.0, maxScrollY);

        var liveBytes = ComputeLiveBytesPerPass(snapshot, displayPasses, _viewModel.PassOrder);
        var peakLive = liveBytes.Length > 0 ? liveBytes.Max() : 0UL;

        // Top Live VRAM Curve Strip
        DrawLiveCurve(context, new Rect(PADDING, curveTop, leftGutterW, CURVE_H), new Rect(bodyX, curveTop, bodyW, CURVE_H), displayPasses, liveBytes, totalHeap, peakLive, colW);

        // Left Y-Axis + Aliasing Density Heatmap
        DrawLeftAxisAndHeatmap(context, bodyY, bodyH, virtualH, totalHeap, placedAll, visiblePlaced, laneCount, isCompactLanes);

        // Pass Headers (X-axis)
        DrawPassHeaders(context, bodyX, headerTop, bodyW, displayPasses, colW);

        // Determine active address band for aliasing highlight
        RenderGraphResourceSnapshot? activeBandRes = _hoveredResource;
        if (!activeBandRes.HasValue && _viewModel.SelectedResourceId.HasValue)
        {
            for (var i = 0; i < visiblePlaced.Count; i++)
            {
                if (visiblePlaced[i].Resource.LogicalResourceId == _viewModel.SelectedResourceId.Value)
                {
                    activeBandRes = visiblePlaced[i].Resource;
                    break;
                }
            }
        }

        // Main 2D Aliasing Body
        var bodyRect = new Rect(bodyX, bodyY, bodyW, bodyH);
        context.FillRectangle(s_bgPanel, bodyRect);

        using (context.PushClip(bodyRect))
        {
            // Grid lines
            for (var p = 0; p < displayPasses.Count; p++)
            {
                var px = bodyX + p * colW - _scrollX;
                if (px + colW < bodyX || px > bodyRect.Right)
                {
                    continue;
                }

                if (p == _hoveredPassCol)
                {
                    context.FillRectangle(s_hoverColBrush, new Rect(px, bodyY, colW, bodyH));
                }

                context.DrawLine(s_gridPen, new Point(px + colW, bodyY), new Point(px + colW, bodyRect.Bottom));
            }

            if (isCompactLanes)
            {
                for (var l = 1; l <= laneCount; l++)
                {
                    var ly = bodyY + l * LANE_H - _scrollY;
                    if (ly >= bodyY && ly <= bodyRect.Bottom)
                    {
                        context.DrawLine(s_gridPen, new Point(bodyX, ly), new Point(bodyRect.Right, ly));
                    }
                }
            }
            else
            {
                for (var i = 1; i < 8; i++)
                {
                    var gy = bodyY + virtualH * (i / 8.0) - _scrollY;
                    if (gy >= bodyY && gy <= bodyRect.Bottom)
                    {
                        context.DrawLine(s_gridPen, new Point(bodyX, gy), new Point(bodyRect.Right, gy));
                    }
                }

                // Draw horizontal address band guide behind blocks in ByteScale mode
                if (activeBandRes is { } band)
                {
                    var bandTop = bodyY + (double)band.HeapOffset / totalHeap * virtualH - _scrollY;
                    var bandH = Math.Max(2.0, (double)band.SizeInBytes / totalHeap * virtualH);
                    var bandRect = new Rect(bodyX, bandTop, bodyW, bandH);
                    context.FillRectangle(s_bandFill, bandRect);
                    context.DrawLine(s_bandPen, new Point(bodyX, bandTop), new Point(bodyRect.Right, bandTop));
                    context.DrawLine(s_bandPen, new Point(bodyX, bandTop + bandH), new Point(bodyRect.Right, bandTop + bandH));
                }
            }

            // Draw resource blocks
            for (var i = 0; i < visiblePlaced.Count; i++)
            {
                var item = visiblePlaced[i];
                var res = item.Resource;

                var x = bodyX + item.StartPassIdx * colW - _scrollX + 0.5;
                var w = Math.Max(colW - 1.0, (item.EndPassIdx - item.StartPassIdx + 1) * colW - 1.0);
                if (x + w < bodyX || x > bodyRect.Right)
                {
                    continue;
                }

                double y;
                double h;
                if (isCompactLanes)
                {
                    y = bodyY + item.LaneIndex * LANE_H - _scrollY + 1.5;
                    h = LANE_H - 3.0;
                }
                else
                {
                    y = bodyY + (double)res.HeapOffset / totalHeap * virtualH - _scrollY;
                    h = Math.Max(2.0, (double)res.SizeInBytes / totalHeap * virtualH);
                }

                if (y + h < bodyY || y > bodyRect.Bottom)
                {
                    continue;
                }

                var rect = new Rect(x, y, w, h);
                var fill = GetResourceBrush(res, _viewModel.HeapColorMode);
                context.FillRectangle(fill, rect, h >= 6.0 ? 2.0f : 0.0f);

                var overlapsActiveBand = false;
                var isSelected = _viewModel.SelectedResourceId == res.LogicalResourceId;
                var isHovered = _hoveredResource.HasValue && _hoveredResource.Value.LogicalResourceId == res.LogicalResourceId;

                if (activeBandRes is { } band)
                {
                    overlapsActiveBand = RangesOverlap(res.HeapOffset, res.SizeInBytes, band.HeapOffset, band.SizeInBytes);
                    if (!overlapsActiveBand)
                    {
                        context.FillRectangle(s_dimOverlay, rect);
                    }
                }

                if (isHovered || isSelected)
                {
                    context.DrawRectangle(null, s_highlightPen, rect);
                }
                else if (overlapsActiveBand && activeBandRes.HasValue)
                {
                    context.DrawRectangle(null, s_peerPen, rect);
                }
                else if (h >= 3.0)
                {
                    context.DrawRectangle(null, s_blockBorderPen, rect);
                }

                if (h >= 13.5 && w >= 28.0)
                {
                    using (context.PushClip(rect.Deflate(new Thickness(3.0, 1.0))))
                    {
                        var tag = res.Kind == RGResourceKind.Buffer ? "BUF" : "TEX";
                        var title = $"{tag} {res.Name}";
                        var titleFt = new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 10.0, Brushes.White);
                        context.DrawText(titleFt, new Point(rect.X + 4.0, rect.Y + (h >= 26.0 ? 2.0 : Math.Max(0.0, (h - titleFt.Height) * 0.5))));

                        if (h >= 27.0 && w >= 64.0)
                        {
                            var sub = $"{RenderGraphFormatters.FormatBytes(res.SizeInBytes)}  ·  0x{res.HeapOffset:X}";
                            var subFt = new FormattedText(sub, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 9.0, s_textPrimary);
                            context.DrawText(subFt, new Point(rect.X + 4.0, rect.Y + 14.5));
                        }
                    }
                }

                var aliasCount = res.AliasedWithResources.Length > 0 ? res.AliasedWithResources.Length - 1 : 0;
                var tt = $"{res.Name} ({res.Kind})\nOffset: 0x{res.HeapOffset:X} .. 0x{res.HeapOffset + res.SizeInBytes:X}\nSize: {RenderGraphFormatters.FormatBytes(res.SizeInBytes)}  |  Lifetime: P{res.FirstUsePass}..P{res.LastUsePass}\nAliased Peers: {aliasCount}";
                _hitRegions.Add(new HitRegion(rect, res, tt));
            }
        }

        // Outer borders
        context.DrawRectangle(null, s_borderPen, new Rect(PADDING, curveTop, leftGutterW + bodyW, CURVE_H + PASS_HEADER_H + bodyH));
        context.DrawLine(s_borderPen, new Point(bodyX, curveTop), new Point(bodyX, bodyRect.Bottom));
        context.DrawLine(s_borderPen, new Point(PADDING, headerTop), new Point(bodyRect.Right, headerTop));
        context.DrawLine(s_borderPen, new Point(PADDING, bodyY), new Point(bodyRect.Right, bodyY));

        if (_isPointerInside && !string.IsNullOrEmpty(_hoverTooltip))
        {
            DrawTooltip(context, bounds, _hoverPoint, _hoverTooltip);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pt = e.GetPosition(this);
        _hoverPoint = pt;
        _isPointerInside = true;

        if (_isDragging)
        {
            var dx = pt.X - _dragStart.X;
            var dy = pt.Y - _dragStart.Y;
            if (Math.Abs(dx) > 3.0 || Math.Abs(dy) > 3.0)
            {
                _dragMoved = true;
            }

            _scrollX = Math.Max(0.0, _dragStartScrollX - dx);
            _scrollY = Math.Max(0.0, _dragStartScrollY - dy);
            InvalidateVisual();
            return;
        }

        UpdateHover(pt);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isPointerInside = false;
        _hoveredResource = null;
        _hoveredPassCol = -1;
        _hoverTooltip = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed && !pt.Properties.IsMiddleButtonPressed)
        {
            return;
        }

        _isDragging = true;
        _dragMoved = false;
        _dragStart = pt.Position;
        _dragStartScrollX = _scrollX;
        _dragStartScrollY = _scrollY;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        e.Pointer.Capture(null);

        if (!_dragMoved && _viewModel != null)
        {
            var pt = e.GetPosition(this);
            for (var i = _hitRegions.Count - 1; i >= 0; i--)
            {
                if (_hitRegions[i].Rect.Contains(pt))
                {
                    var res = _hitRegions[i].Resource;
                    _viewModel.SelectHeapResource(res.LogicalResourceId, res.HeapOffset);
                    return;
                }
            }
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_viewModel == null)
        {
            return;
        }

        var mods = e.KeyModifiers;
        if (mods.HasFlag(KeyModifiers.Control))
        {
            _viewModel.Zoom += e.Delta.Y > 0 ? 0.1 : -0.1;
            e.Handled = true;
            return;
        }

        if (mods.HasFlag(KeyModifiers.Alt))
        {
            var bodyY = PADDING + CURVE_H + PASS_HEADER_H;
            var pointerRelY = Math.Max(0.0, e.GetPosition(this).Y - bodyY);
            var oldZoom = _viewModel.HeapYZoom;
            var factor = e.Delta.Y > 0 ? 1.25 : 0.8;
            _viewModel.HeapYZoom = oldZoom * factor;
            var newZoom = _viewModel.HeapYZoom;
            if (Math.Abs(newZoom - oldZoom) > 0.001)
            {
                var scale = newZoom / oldZoom;
                _scrollY = Math.Max(0.0, (_scrollY + pointerRelY) * scale - pointerRelY);
            }
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (mods.HasFlag(KeyModifiers.Shift))
        {
            _scrollX = Math.Max(0.0, _scrollX - e.Delta.Y * 42.0);
        }
        else
        {
            _scrollY = Math.Max(0.0, _scrollY - e.Delta.Y * 36.0);
            _scrollX = Math.Max(0.0, _scrollX - e.Delta.X * 36.0);
        }

        UpdateHover(e.GetPosition(this));
        InvalidateVisual();
        e.Handled = true;
    }

    private void UpdateHover(Point pt)
    {
        _hoveredResource = null;
        _hoverTooltip = null;

        var bodyX = PADDING + YAXIS_W + HEATMAP_W;
        var colW = BASE_COL_W * (_viewModel?.Zoom ?? 1.0);
        _hoveredPassCol = pt.X >= bodyX ? (int)Math.Floor((pt.X - bodyX + _scrollX) / colW) : -1;

        for (var i = _hitRegions.Count - 1; i >= 0; i--)
        {
            if (_hitRegions[i].Rect.Contains(pt))
            {
                _hoveredResource = _hitRegions[i].Resource;
                _hoverTooltip = _hitRegions[i].Tooltip;
                return;
            }
        }
    }

    private void DrawLiveCurve(DrawingContext context, Rect labelRect, Rect plotRect, List<RenderGraphPassSnapshot> displayPasses, ulong[] liveBytes, ulong totalHeap, ulong peakLive, double colW)
    {
        context.FillRectangle(s_bgGutter, labelRect);
        context.FillRectangle(s_bgCurve, plotRect);

        var titleFt = new FormattedText("Live VRAM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 11.0, s_textPrimary);
        var peakFt = new FormattedText($"Peak: {RenderGraphFormatters.FormatBytes(peakLive)}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 9.5, s_textSecondary);
        var capFt = new FormattedText($"Heap: {RenderGraphFormatters.FormatBytes(totalHeap)}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 9.5, s_textMuted);
        context.DrawText(titleFt, new Point(labelRect.X + 8.0, labelRect.Y + 6.0));
        context.DrawText(peakFt, new Point(labelRect.X + 8.0, labelRect.Y + 24.0));
        context.DrawText(capFt, new Point(labelRect.X + 8.0, labelRect.Y + 39.0));

        if (displayPasses.Count == 0)
        {
            return;
        }

        var maxBytes = Math.Max(1.0, Math.Max(totalHeap, peakLive) * 1.08);
        using (context.PushClip(plotRect))
        {
            // Committed heap ceiling dashed line
            var ceilY = plotRect.Bottom - (totalHeap / maxBytes) * (plotRect.Height - 6.0) - 2.0;
            context.DrawLine(s_ceilingPen, new Point(plotRect.X, ceilY), new Point(plotRect.Right, ceilY));

            var fillGeo = new StreamGeometry();
            var strokeGeo = new StreamGeometry();
            using (var fCtx = fillGeo.Open())
            using (var sCtx = strokeGeo.Open())
            {
                var started = false;
                var lastX = plotRect.X;
                for (var p = 0; p < displayPasses.Count; p++)
                {
                    var x0 = plotRect.X + p * colW - _scrollX;
                    var x1 = x0 + colW;
                    if (x1 < plotRect.X || x0 > plotRect.Right)
                    {
                        continue;
                    }

                    var y = plotRect.Bottom - (liveBytes[p] / maxBytes) * (plotRect.Height - 6.0) - 2.0;
                    if (!started)
                    {
                        fCtx.BeginFigure(new Point(x0, plotRect.Bottom), true);
                        fCtx.LineTo(new Point(x0, y));
                        sCtx.BeginFigure(new Point(x0, y), false);
                        started = true;
                    }
                    else
                    {
                        fCtx.LineTo(new Point(x0, y));
                        sCtx.LineTo(new Point(x0, y));
                    }

                    fCtx.LineTo(new Point(x1, y));
                    sCtx.LineTo(new Point(x1, y));
                    lastX = x1;
                }

                if (started)
                {
                    fCtx.LineTo(new Point(lastX, plotRect.Bottom));
                    fCtx.EndFigure(true);
                    sCtx.EndFigure(false);
                }
            }

            context.DrawGeometry(s_curveFill, null, fillGeo);
            context.DrawGeometry(null, s_curvePen, strokeGeo);
        }
    }

    private void DrawLeftAxisAndHeatmap(DrawingContext context, double bodyY, double bodyH, double virtualH, ulong totalHeap,
        List<PlacedItem> allPlaced, List<PlacedItem> visiblePlaced, int laneCount, bool isCompactLanes)
    {
        var axisRect = new Rect(PADDING, bodyY, YAXIS_W, bodyH);
        var heatRect = new Rect(PADDING + YAXIS_W, bodyY, HEATMAP_W, bodyH);
        context.FillRectangle(s_bgGutter, axisRect);
        context.FillRectangle(s_heatFree, heatRect);

        using (context.PushClip(new Rect(PADDING, bodyY, YAXIS_W + HEATMAP_W, bodyH)))
        {
            if (isCompactLanes)
            {
                for (var l = 0; l < laneCount; l++)
                {
                    var y = bodyY + l * LANE_H - _scrollY;
                    if (y + LANE_H < bodyY || y > bodyY + bodyH)
                    {
                        continue;
                    }

                    var laneFt = new FormattedText($"Lane {l}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 9.5, s_textSecondary);
                    context.DrawText(laneFt, new Point(PADDING + 8.0, y + (LANE_H - laneFt.Height) * 0.5));

                    var count = 0;
                    for (var i = 0; i < visiblePlaced.Count; i++)
                    {
                        if (visiblePlaced[i].LaneIndex == l)
                        {
                            count++;
                        }
                    }

                    context.FillRectangle(GetHeatBrush(count), new Rect(heatRect.X + 1.0, y + 1.5, HEATMAP_W - 2.0, LANE_H - 3.0));
                }
            }
            else
            {
                // Draw 8 evenly spaced offset ticks along virtualH
                for (var i = 0; i <= 8; i++)
                {
                    var gy = bodyY + virtualH * (i / 8.0) - _scrollY;
                    if (gy < bodyY - 12.0 || gy > bodyY + bodyH + 12.0)
                    {
                        continue;
                    }

                    var byteOffset = (ulong)(totalHeap * (i / 8.0));
                    var label = byteOffset == 0 ? "0 B" : RenderGraphFormatters.FormatBytes(byteOffset);
                    var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 9.5, s_textSecondary);
                    var ly = i == 8 ? gy - ft.Height - 2.0 : (i == 0 ? gy + 2.0 : gy - ft.Height * 0.5);
                    context.DrawText(ft, new Point(PADDING + 6.0, ly));
                }

                // Aliasing density heatmap in 3px vertical buckets
                const double bucketPx = 3.0;
                var bucketCount = (int)Math.Ceiling(bodyH / bucketPx);
                for (var b = 0; b < bucketCount; b++)
                {
                    var py = bodyY + b * bucketPx;
                    var vTop = (py - bodyY + _scrollY) / virtualH;
                    var vBot = (py + bucketPx - bodyY + _scrollY) / virtualH;
                    var offStart = (ulong)(Math.Clamp(vTop, 0.0, 1.0) * totalHeap);
                    var offEnd = (ulong)(Math.Clamp(vBot, 0.0, 1.0) * totalHeap);
                    if (offEnd <= offStart)
                    {
                        offEnd = offStart + 1;
                    }

                    var overlapCount = 0;
                    for (var r = 0; r < allPlaced.Count; r++)
                    {
                        var res = allPlaced[r].Resource;
                        if (RangesOverlap(res.HeapOffset, res.SizeInBytes, offStart, offEnd - offStart))
                        {
                            overlapCount++;
                            if (overlapCount >= 4)
                            {
                                break;
                            }
                        }
                    }

                    if (overlapCount > 0)
                    {
                        context.FillRectangle(GetHeatBrush(overlapCount), new Rect(heatRect.X + 1.0, py, HEATMAP_W - 2.0, bucketPx));
                    }
                }
            }
        }

        context.DrawLine(s_gridPen, new Point(heatRect.X, bodyY), new Point(heatRect.X, bodyY + bodyH));
    }

    private void DrawPassHeaders(DrawingContext context, double bodyX, double headerTop, double bodyW, List<RenderGraphPassSnapshot> displayPasses, double colW)
    {
        var headerRect = new Rect(PADDING, headerTop, YAXIS_W + HEATMAP_W + bodyW, PASS_HEADER_H);
        context.FillRectangle(s_bgGutter, headerRect);

        var axisLabel = _viewModel?.HeapLayoutMode == HeapLayoutMode.CompactLanes ? "Alias Lanes" : "Heap Offset";
        var axisFt = new FormattedText(axisLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 10.5, s_textSecondary);
        context.DrawText(axisFt, new Point(PADDING + 6.0, headerTop + (PASS_HEADER_H - axisFt.Height) * 0.5));

        using (context.PushClip(new Rect(bodyX, headerTop, bodyW, PASS_HEADER_H)))
        {
            for (var p = 0; p < displayPasses.Count; p++)
            {
                var px = bodyX + p * colW - _scrollX;
                if (px + colW < bodyX || px > bodyX + bodyW)
                {
                    continue;
                }

                if (p == _hoveredPassCol)
                {
                    context.FillRectangle(s_hoverColBrush, new Rect(px, headerTop, colW, PASS_HEADER_H));
                }

                var label = $"P{displayPasses[p].Index}";
                var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 9.5, p == _hoveredPassCol ? s_textPrimary : s_textSecondary);
                context.DrawText(ft, new Point(px + Math.Max(2.0, (colW - ft.Width) * 0.5), headerTop + (PASS_HEADER_H - ft.Height) * 0.5));
                context.DrawLine(s_gridPen, new Point(px + colW, headerTop), new Point(px + colW, headerTop + PASS_HEADER_H));
            }
        }
    }

    private static List<PlacedItem> CollectPlacedItems(RenderGraphSnapshot snapshot, List<RenderGraphPassSnapshot> displayPasses, RenderGraphPassOrder order)
    {
        var items = new List<PlacedItem>(snapshot.Resources.Length);
        for (var i = 0; i < snapshot.Resources.Length; i++)
        {
            var res = snapshot.Resources[i];
            if (res.IsImported || res.SizeInBytes == 0)
            {
                continue;
            }

            if (!TryFindPassSpan(res, displayPasses, order, out var startIdx, out var endIdx))
            {
                continue;
            }

            items.Add(new PlacedItem(res, startIdx, endIdx, 0));
        }

        return items;
    }

    private static List<PlacedItem> FilterPlacedItems(List<PlacedItem> allPlaced, List<RenderGraphResourceSnapshot> displayResources)
    {
        var allowedIds = new HashSet<int>(displayResources.Count);
        for (var i = 0; i < displayResources.Count; i++)
        {
            allowedIds.Add(displayResources[i].LogicalResourceId);
        }

        var result = new List<PlacedItem>(allPlaced.Count);
        for (var i = 0; i < allPlaced.Count; i++)
        {
            if (allowedIds.Contains(allPlaced[i].Resource.LogicalResourceId))
            {
                result.Add(allPlaced[i]);
            }
        }

        return result;
    }

    private static int AssignCompactLanes(List<PlacedItem> items)
    {
        items.Sort(static (a, b) =>
        {
            var cmp = a.Resource.HeapOffset.CompareTo(b.Resource.HeapOffset);
            return cmp != 0 ? cmp : a.StartPassIdx.CompareTo(b.StartPassIdx);
        });

        var laneOccupants = new List<List<PlacedItem>>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var assignedLane = -1;

            // Prefer sharing a lane with an existing byte-overlapping, non-time-overlapping resource (aliasing chain)
            for (var l = 0; l < laneOccupants.Count; l++)
            {
                var lane = laneOccupants[l];
                var timeConflict = false;
                var byteOverlap = false;
                for (var k = 0; k < lane.Count; k++)
                {
                    var occ = lane[k];
                    if (item.StartPassIdx <= occ.EndPassIdx && occ.StartPassIdx <= item.EndPassIdx)
                    {
                        timeConflict = true;
                        break;
                    }

                    if (RangesOverlap(item.Resource.HeapOffset, item.Resource.SizeInBytes, occ.Resource.HeapOffset, occ.Resource.SizeInBytes))
                    {
                        byteOverlap = true;
                    }
                }

                if (!timeConflict && byteOverlap)
                {
                    assignedLane = l;
                    break;
                }
            }

            if (assignedLane < 0)
            {
                assignedLane = laneOccupants.Count;
                laneOccupants.Add(new List<PlacedItem>());
            }

            var updated = new PlacedItem(item.Resource, item.StartPassIdx, item.EndPassIdx, assignedLane);
            items[i] = updated;
            laneOccupants[assignedLane].Add(updated);
        }

        return Math.Max(1, laneOccupants.Count);
    }

    private static ulong[] ComputeLiveBytesPerPass(RenderGraphSnapshot snapshot, List<RenderGraphPassSnapshot> displayPasses, RenderGraphPassOrder order)
    {
        var live = new ulong[displayPasses.Count];
        for (var p = 0; p < displayPasses.Count; p++)
        {
            var passNum = displayPasses[p].Index;
            ulong sum = 0;
            for (var r = 0; r < snapshot.Resources.Length; r++)
            {
                var res = snapshot.Resources[r];
                if (res.IsImported || res.SizeInBytes == 0)
                {
                    continue;
                }

                if (IsAliveAtPass(res, passNum, order))
                {
                    sum += res.SizeInBytes;
                }
            }
            live[p] = sum;
        }

        return live;
    }

    private static bool TryFindPassSpan(RenderGraphResourceSnapshot res, List<RenderGraphPassSnapshot> displayPasses, RenderGraphPassOrder order, out int startIdx, out int endIdx)
    {
        startIdx = -1;
        endIdx = -1;
        for (var p = 0; p < displayPasses.Count; p++)
        {
            if (IsAliveAtPass(res, displayPasses[p].Index, order))
            {
                if (startIdx < 0) startIdx = p;
                endIdx = p;
            }
        }

        return startIdx >= 0;
    }

    private static bool IsAliveAtPass(RenderGraphResourceSnapshot res, int passIndex, RenderGraphPassOrder order)
    {
        return order == RenderGraphPassOrder.Schedule && res.ScheduledFirstUseIndex >= 0
            ? passIndex >= res.ScheduledFirstUseIndex && passIndex <= res.ScheduledLastUseIndex
            : res.FirstUsePass >= 0 && passIndex >= res.FirstUsePass && passIndex <= res.LastUsePass;
    }

    private static bool RangesOverlap(ulong aStart, ulong aSize, ulong bStart, ulong bSize)
    {
        if (aSize == 0 || bSize == 0)
        {
            return false;
        }

        var aEnd = aStart + aSize;
        var bEnd = bStart + bSize;
        return aStart < bEnd && bStart < aEnd;
    }

    private IBrush GetResourceBrush(RenderGraphResourceSnapshot res, HeapColorMode mode)
    {
        switch (mode)
        {
            case HeapColorMode.DistinctResource:
            {
                if (_distinctBrushCache.TryGetValue(res.LogicalResourceId, out var cached))
                {
                    return cached;
                }

                var hue = (res.LogicalResourceId * 137.508) % 360.0;
                var brush = new SolidColorBrush(ColorFromHsl(hue, 0.56, 0.43));
                _distinctBrushCache[res.LogicalResourceId] = brush;
                return brush;
            }

            case HeapColorMode.AliasReuseCount:
            {
                var peers = res.AliasedWithResources.Length > 0 ? res.AliasedWithResources.Length - 1 : 0;
                return peers switch
                {
                    0 => s_alias0Brush,
                    1 => s_alias1Brush,
                    <= 3 => s_alias2Brush,
                    _ => s_aliasHighBrush,
                };
            }

            default:
            {
                var idx = Math.Abs(res.LogicalResourceId);
                return res.Kind == RGResourceKind.Buffer
                    ? s_bufferBrushes[idx % s_bufferBrushes.Length]
                    : s_textureBrushes[idx % s_textureBrushes.Length];
            }
        }
    }

    private static IBrush GetHeatBrush(int overlapCount)
    {
        return overlapCount switch
        {
            <= 0 => s_heatFree,
            1 => s_heat1,
            2 => s_heat2,
            3 => s_heat3,
            _ => s_heat4Plus,
        };
    }

    private static Color ColorFromHsl(double hueDeg, double sat, double light)
    {
        var c = (1.0 - Math.Abs(2.0 * light - 1.0)) * sat;
        var x = c * (1.0 - Math.Abs((hueDeg / 60.0) % 2.0 - 1.0));
        var m = light - c * 0.5;
        double r = 0, g = 0, b = 0;

        if (hueDeg < 60) { r = c; g = x; }
        else if (hueDeg < 120) { r = x; g = c; }
        else if (hueDeg < 180) { g = c; b = x; }
        else if (hueDeg < 240) { g = x; b = c; }
        else if (hueDeg < 300) { r = x; b = c; }
        else { r = c; b = x; }

        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static void DrawTooltip(DrawingContext context, Rect bounds, Point pointer, string text)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 11.0, s_textPrimary);
        var w = ft.Width + 16.0;
        var h = ft.Height + 12.0;
        var x = pointer.X + 14.0;
        var y = pointer.Y + 14.0;
        if (x + w > bounds.Width - 6.0) x = Math.Max(6.0, pointer.X - w - 10.0);
        if (y + h > bounds.Height - 6.0) y = Math.Max(6.0, pointer.Y - h - 10.0);

        var rect = new Rect(x, y, w, h);
        context.FillRectangle(s_tooltipBg, rect, 4.0f);
        context.DrawRectangle(null, s_tooltipBorderPen, rect, 4.0f);
        context.DrawText(ft, new Point(x + 8.0, y + 6.0));
    }
}
