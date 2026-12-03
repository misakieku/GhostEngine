using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.Core.Profiling;
using Ghost.Profiler.ViewModels.Tools;
using System.Globalization;

namespace Ghost.Profiler.Controls;

public sealed class RenderGraphMatrixControl : Control
{
    private const double BASE_RES_GUTTER_WIDTH = 360.0;
    private const double BASE_HEADER_HEIGHT = 172.0;
    private const double BASE_COL_WIDTH = 36.0;
    private const double BASE_ROW_HEIGHT = 24.0;
    private const double BADGE_HEIGHT = 24.0;

    private static readonly IBrush s_bgDark = new SolidColorBrush(Color.Parse("#121418"));
    private static readonly IBrush s_bgPanel = new SolidColorBrush(Color.Parse("#181B20"));
    private static readonly IBrush s_bgHover = new SolidColorBrush(Color.Parse("#222733"));
    private static readonly IBrush s_bgSelected = new SolidColorBrush(Color.FromArgb(40, 88, 166, 255));
    private static readonly IBrush s_tooltipBg = new SolidColorBrush(Color.FromArgb(242, 24, 27, 34));

    private static readonly IBrush s_readBrush = new SolidColorBrush(Color.Parse("#7EE787"));
    private static readonly IBrush s_writeBrush = new SolidColorBrush(Color.Parse("#F85149"));
    private static readonly IBrush s_retainedBrush = new SolidColorBrush(Color.FromArgb(215, 56, 62, 74));

    private static readonly IBrush s_rasterBg = new SolidColorBrush(Color.FromArgb(51, 56, 139, 253));
    private static readonly IBrush s_rasterFg = new SolidColorBrush(Color.Parse("#58A6FF"));
    private static readonly IBrush s_computeBg = new SolidColorBrush(Color.FromArgb(51, 163, 113, 247));
    private static readonly IBrush s_computeFg = new SolidColorBrush(Color.Parse("#BC8CFF"));
    private static readonly IBrush s_asyncBg = new SolidColorBrush(Color.FromArgb(64, 227, 179, 65));
    private static readonly IBrush s_asyncFg = new SolidColorBrush(Color.Parse("#F1E05A"));
    private static readonly IBrush s_unsafeBg = new SolidColorBrush(Color.FromArgb(38, 139, 148, 158));
    private static readonly IBrush s_unsafeFg = new SolidColorBrush(Color.Parse("#C9D1D9"));
    private static readonly IBrush s_culledBg = new SolidColorBrush(Color.Parse("#1B1E24"));

    private static readonly IBrush s_tagTexBg = new SolidColorBrush(Color.Parse("#1F6FEB"));
    private static readonly IBrush s_tagBufBg = new SolidColorBrush(Color.Parse("#D97706"));
    private static readonly IBrush s_tagImpBg = new SolidColorBrush(Color.Parse("#238636"));
    private static readonly IBrush s_tagExtBg = new SolidColorBrush(Color.Parse("#8957E5"));
    private static readonly IBrush s_tagAliasBg = new SolidColorBrush(Color.Parse("#9E6A03"));

    private static readonly IBrush s_textPrimary = new SolidColorBrush(Color.Parse("#F0F6FC"));
    private static readonly IBrush s_textSecondary = new SolidColorBrush(Color.Parse("#8B949E"));
    private static readonly IBrush s_textMuted = new SolidColorBrush(Color.Parse("#656D76"));

    private static readonly IPen s_borderPen = new Pen(new SolidColorBrush(Color.Parse("#2E3440")), 1.0);
    private static readonly IPen s_gridPen = new Pen(new SolidColorBrush(Color.Parse("#232730")), 1.0);
    private static readonly IPen s_syncPen = new Pen(new SolidColorBrush(Color.Parse("#E3B341")), 1.5);
    private static readonly IPen s_selectedPen = new Pen(new SolidColorBrush(Color.Parse("#58A6FF")), 1.5);
    private static readonly IPen s_tooltipBorderPen = new Pen(new SolidColorBrush(Color.Parse("#444C56")), 1.0);

    private static readonly Typeface s_uiTypeface = new("Inter, Segoe UI, Arial");
    private static readonly Typeface s_monoTypeface = new("JetBrains Mono, Consolas, Monospace");

    private RenderGraphViewModel? _viewModel;
    private List<RenderGraphPassSnapshot> _passes = new();
    private List<RenderGraphResourceSnapshot> _resources = new();

    private double _scrollX;
    private double _scrollY;
    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStart;
    private double _dragStartScrollX;
    private double _dragStartScrollY;

    private Point _hoverPoint;
    private bool _isPointerInside;
    private int _hoveredRow = -1;
    private int _hoveredCol = -1;
    private string? _hoverTooltip;

    public RenderGraphMatrixControl()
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
        if (_viewModel == null)
        {
            _passes.Clear();
            _resources.Clear();
        }
        else
        {
            _passes = _viewModel.GetDisplayPasses();
            _resources = _viewModel.GetDisplayResources();
        }

        ClampScroll();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        context.FillRectangle(s_bgDark, new Rect(0, 0, bounds.Width, bounds.Height));

        if (_viewModel == null || !_viewModel.HasSnapshot)
        {
            DrawEmptyMessage(context, bounds, "No Render Graph snapshot captured yet.\nSelect a Render Graph and click 'Capture Render Graph' above.");
            return;
        }

        var zoom = _viewModel.Zoom;
        var gutterW = Math.Min(BASE_RES_GUTTER_WIDTH, Math.Max(220.0, bounds.Width * 0.34));
        var headerH = BASE_HEADER_HEIGHT * Math.Max(0.85, Math.Min(1.15, zoom));
        var colW = BASE_COL_WIDTH * zoom;
        var rowH = BASE_ROW_HEIGHT * Math.Max(0.85, zoom);

        var bodyW = Math.Max(0.0, bounds.Width - gutterW);
        var bodyH = Math.Max(0.0, bounds.Height - headerH);

        var firstCol = Math.Max(0, (int)Math.Floor(_scrollX / colW));
        var lastCol = Math.Min(_passes.Count - 1, (int)Math.Ceiling((_scrollX + bodyW) / colW));
        var firstRow = Math.Max(0, (int)Math.Floor(_scrollY / rowH));
        var lastRow = Math.Min(_resources.Count - 1, (int)Math.Ceiling((_scrollY + bodyH) / rowH));

        // Body cells
        using (context.PushClip(new Rect(gutterW, headerH, bodyW, bodyH)))
        {
            for (var r = firstRow; r <= lastRow; r++)
            {
                var res = _resources[r];
                var y = headerH + r * rowH - _scrollY;
                var isRowSelected = _viewModel.SelectedResourceId == res.LogicalResourceId;
                var isRowHovered = r == _hoveredRow;

                if (isRowSelected)
                {
                    context.FillRectangle(s_bgSelected, new Rect(gutterW, y, bodyW, rowH));
                }
                else if (isRowHovered)
                {
                    context.FillRectangle(s_bgHover, new Rect(gutterW, y, bodyW, rowH));
                }

                for (var c = firstCol; c <= lastCol; c++)
                {
                    var pass = _passes[c];
                    var x = gutterW + c * colW - _scrollX;

                    if (c == _hoveredCol || _viewModel.SelectedPassIndex == pass.Index)
                    {
                        var colOverlay = _viewModel.SelectedPassIndex == pass.Index ? s_bgSelected : s_bgHover;
                        context.FillRectangle(colOverlay, new Rect(x, y, colW, rowH));
                    }

                    DrawCellAccess(context, res, pass, x, y, colW, rowH, _viewModel.PassOrder);
                    context.DrawLine(s_gridPen, new Point(x + colW, y), new Point(x + colW, y + rowH));

                    if (pass.SyncBoundaryBefore.HasValue)
                    {
                        context.DrawLine(s_syncPen, new Point(x, y), new Point(x, y + rowH));
                    }
                }

                context.DrawLine(s_gridPen, new Point(gutterW, y + rowH), new Point(gutterW + bodyW, y + rowH));
            }
        }

        // Left resource gutter
        context.FillRectangle(s_bgPanel, new Rect(0, headerH, gutterW, bodyH));
        using (context.PushClip(new Rect(0, headerH, gutterW, bodyH)))
        {
            for (var r = firstRow; r <= lastRow; r++)
            {
                var res = _resources[r];
                var y = headerH + r * rowH - _scrollY;
                var isSelected = _viewModel.SelectedResourceId == res.LogicalResourceId;
                if (isSelected)
                {
                    context.FillRectangle(s_bgSelected, new Rect(0, y, gutterW, rowH));
                }
                else if (r == _hoveredRow)
                {
                    context.FillRectangle(s_bgHover, new Rect(0, y, gutterW, rowH));
                }

                DrawResourceGutterRow(context, res, y, gutterW, rowH);
                context.DrawLine(s_gridPen, new Point(0, y + rowH), new Point(gutterW, y + rowH));
            }
        }

        // Top pass headers: draw backgrounds, badges, and grid lines first, then rotated labels on top
        context.FillRectangle(s_bgPanel, new Rect(gutterW, 0, bodyW, headerH));
        using (context.PushClip(new Rect(gutterW, 0, bodyW, headerH)))
        {
            for (var c = firstCol; c <= lastCol; c++)
            {
                var pass = _passes[c];
                var x = gutterW + c * colW - _scrollX;
                var isSelected = _viewModel.SelectedPassIndex == pass.Index;

                if (isSelected)
                {
                    context.FillRectangle(s_bgSelected, new Rect(x, 0, colW, headerH));
                }
                else if (c == _hoveredCol)
                {
                    context.FillRectangle(s_bgHover, new Rect(x, 0, colW, headerH));
                }

                DrawPassHeaderBadge(context, pass, x, colW, headerH);
                context.DrawLine(s_gridPen, new Point(x + colW, 0), new Point(x + colW, headerH));
                if (pass.SyncBoundaryBefore.HasValue)
                {
                    context.DrawLine(s_syncPen, new Point(x, 0), new Point(x, headerH));
                }
            }

            var labelStartCol = Math.Max(0, firstCol - 8);
            using (context.PushClip(new Rect(gutterW, 0, bodyW, Math.Max(0.0, headerH - BADGE_HEIGHT))))
            {
                for (var c = labelStartCol; c <= lastCol; c++)
                {
                    var pass = _passes[c];
                    var x = gutterW + c * colW - _scrollX;
                    var isSelected = _viewModel.SelectedPassIndex == pass.Index;
                    DrawPassHeaderLabel(context, pass, x, colW, headerH, isSelected || c == _hoveredCol);
                }
            }
        }

        // Top-left corner header
        context.FillRectangle(s_bgPanel, new Rect(0, 0, gutterW, headerH));
        var cornerTitle = new FormattedText($"Resources ({_resources.Count})", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 13.0, s_textPrimary);
        var cornerSub = new FormattedText($"Showing {_passes.Count} passes  |  Zoom {Math.Round(zoom * 100)}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 11.0, s_textSecondary);
        context.DrawText(cornerTitle, new Point(14, headerH - 42));
        context.DrawText(cornerSub, new Point(14, headerH - 22));

        // Dividers
        context.DrawLine(s_borderPen, new Point(gutterW, 0), new Point(gutterW, bounds.Height));
        context.DrawLine(s_borderPen, new Point(0, headerH), new Point(bounds.Width, headerH));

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

            _scrollX = _dragStartScrollX - dx;
            _scrollY = _dragStartScrollY - dy;
            ClampScroll();
            InvalidateVisual();
            return;
        }

        UpdateHoverHitTest(pt);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isPointerInside = false;
        _hoveredRow = -1;
        _hoveredCol = -1;
        _hoverTooltip = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed)
        {
            return;
        }

        _isDragging = true;
        _dragMoved = false;
        _dragStart = point.Position;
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
            HandleClick(e.GetPosition(this));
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

        if (mods.HasFlag(KeyModifiers.Shift))
        {
            _scrollX -= e.Delta.Y * 42.0;
        }
        else
        {
            _scrollY -= e.Delta.Y * 36.0;
            _scrollX -= e.Delta.X * 36.0;
        }

        ClampScroll();
        UpdateHoverHitTest(e.GetPosition(this));
        InvalidateVisual();
        e.Handled = true;
    }

    private void HandleClick(Point pt)
    {
        if (_viewModel == null || !_viewModel.HasSnapshot)
        {
            return;
        }

        GetMetrics(out var gutterW, out var headerH, out var colW, out var rowH);
        var col = pt.X >= gutterW ? (int)Math.Floor((pt.X - gutterW + _scrollX) / colW) : -1;
        var row = pt.Y >= headerH ? (int)Math.Floor((pt.Y - headerH + _scrollY) / rowH) : -1;

        var validCol = col >= 0 && col < _passes.Count;
        var validRow = row >= 0 && row < _resources.Count;

        if (validCol && validRow)
        {
            _viewModel.SelectCell(_passes[col].Index, _resources[row].LogicalResourceId);
        }
        else if (validCol && pt.Y < headerH)
        {
            _viewModel.SelectPass(_passes[col].Index);
        }
        else if (validRow && pt.X < gutterW)
        {
            _viewModel.SelectResource(_resources[row].LogicalResourceId);
        }
    }

    private void UpdateHoverHitTest(Point pt)
    {
        if (_viewModel == null || !_viewModel.HasSnapshot)
        {
            _hoveredRow = -1;
            _hoveredCol = -1;
            _hoverTooltip = null;
            return;
        }

        GetMetrics(out var gutterW, out var headerH, out var colW, out var rowH);
        _hoveredCol = pt.X >= gutterW ? (int)Math.Floor((pt.X - gutterW + _scrollX) / colW) : -1;
        _hoveredRow = pt.Y >= headerH ? (int)Math.Floor((pt.Y - headerH + _scrollY) / rowH) : -1;

        if (_hoveredCol < 0 || _hoveredCol >= _passes.Count)
        {
            _hoveredCol = -1;
        }
        if (_hoveredRow < 0 || _hoveredRow >= _resources.Count)
        {
            _hoveredRow = -1;
        }

        if (_hoveredCol >= 0 && _hoveredRow >= 0)
        {
            var pass = _passes[_hoveredCol];
            var res = _resources[_hoveredRow];
            var action = DescribeAccess(res, pass, _viewModel.PassOrder);
            _hoverTooltip = $"P{pass.Index}: {pass.Name}\n{res.Name} ({res.Kind}, {RenderGraphFormatters.FormatBytes(res.SizeInBytes)})\nAccess: {action}";
        }
        else if (_hoveredCol >= 0 && pt.Y < headerH)
        {
            var pass = _passes[_hoveredCol];
            var sync = pass.SyncBoundaryBefore is { } b ? $"\nSync Before: {b.SourceQueue} -> {b.DestinationQueue}" : string.Empty;
            _hoverTooltip = $"P{pass.Index}: {pass.Name}\nQueue: {pass.EffectiveQueue?.ToString() ?? "Culled"} ({pass.QueueDecision}){sync}";
        }
        else if (_hoveredRow >= 0 && pt.X < gutterW)
        {
            var res = _resources[_hoveredRow];
            _hoverTooltip = $"{res.Name} (#{res.LogicalResourceId})\nSize: {RenderGraphFormatters.FormatBytes(res.SizeInBytes)}  |  Offset: 0x{res.HeapOffset:X}\nLifetime: P{res.FirstUsePass}..P{res.LastUsePass}";
        }
        else
        {
            _hoverTooltip = null;
        }
    }

    private void GetMetrics(out double gutterW, out double headerH, out double colW, out double rowH)
    {
        var zoom = _viewModel?.Zoom ?? 1.0;
        gutterW = Math.Min(BASE_RES_GUTTER_WIDTH, Math.Max(220.0, Bounds.Width * 0.34));
        headerH = BASE_HEADER_HEIGHT * Math.Max(0.85, Math.Min(1.15, zoom));
        colW = BASE_COL_WIDTH * zoom;
        rowH = BASE_ROW_HEIGHT * Math.Max(0.85, zoom);
    }

    private void ClampScroll()
    {
        GetMetrics(out var gutterW, out var headerH, out var colW, out var rowH);
        var bodyW = Math.Max(0.0, Bounds.Width - gutterW);
        var bodyH = Math.Max(0.0, Bounds.Height - headerH);
        var maxScrollX = Math.Max(0.0, _passes.Count * colW - bodyW);
        var maxScrollY = Math.Max(0.0, _resources.Count * rowH - bodyH);

        _scrollX = Math.Clamp(_scrollX, 0.0, maxScrollX);
        _scrollY = Math.Clamp(_scrollY, 0.0, maxScrollY);
    }

    private static void DrawCellAccess(DrawingContext context, RenderGraphResourceSnapshot res, RenderGraphPassSnapshot pass, double x, double y, double colW, double rowH, RenderGraphPassOrder order)
    {
        var isWrite = pass.ResourceWrites.Contains(res.LogicalResourceId) || pass.ResourceCreates.Contains(res.LogicalResourceId);
        var isRead = pass.ResourceReads.Contains(res.LogicalResourceId);
        var isAlive = order == RenderGraphPassOrder.Schedule && res.ScheduledFirstUseIndex >= 0
            ? pass.Index >= res.ScheduledFirstUseIndex && pass.Index <= res.ScheduledLastUseIndex
            : res.FirstUsePass >= 0 && pass.Index >= res.FirstUsePass && pass.Index <= res.LastUsePass;

        var padY = Math.Max(2.0, (rowH - 18.0) * 0.5);
        var blockRect = new Rect(x + 1.0, y + padY, Math.Max(4.0, colW - 2.0), Math.Max(6.0, rowH - padY * 2.0));

        if (isWrite && isRead)
        {
            var geoTop = new StreamGeometry();
            using (var ctx = geoTop.Open())
            {
                ctx.BeginFigure(blockRect.TopLeft, true);
                ctx.LineTo(blockRect.TopRight);
                ctx.LineTo(blockRect.BottomLeft);
                ctx.EndFigure(true);
            }
            var geoBot = new StreamGeometry();
            using (var ctx = geoBot.Open())
            {
                ctx.BeginFigure(blockRect.TopRight, true);
                ctx.LineTo(blockRect.BottomRight);
                ctx.LineTo(blockRect.BottomLeft);
                ctx.EndFigure(true);
            }
            context.DrawGeometry(s_writeBrush, null, geoTop);
            context.DrawGeometry(s_readBrush, null, geoBot);
        }
        else if (isWrite)
        {
            context.FillRectangle(s_writeBrush, blockRect, 2.0f);
        }
        else if (isRead)
        {
            context.FillRectangle(s_readBrush, blockRect, 2.0f);
        }
        else if (isAlive && !pass.IsCulled)
        {
            var retainedRect = new Rect(x, y + padY, colW, Math.Max(6.0, rowH - padY * 2.0));
            context.FillRectangle(s_retainedBrush, retainedRect);
        }
    }

    private static void DrawPassHeaderBadge(DrawingContext context, RenderGraphPassSnapshot pass, double x, double colW, double headerH)
    {
        var (label, bg, fg, accent) = GetBadgeStyle(pass);
        var badgeRect = new Rect(x, headerH - BADGE_HEIGHT, colW, BADGE_HEIGHT);
        context.FillRectangle(bg, badgeRect);
        context.FillRectangle(accent, new Rect(x, headerH - 2.0, colW, 2.0));

        var badgeFt = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 9.5, fg);
        var bx = x + Math.Max(1.0, (colW - badgeFt.Width) * 0.5);
        var by = headerH - BADGE_HEIGHT + Math.Max(1.0, (BADGE_HEIGHT - badgeFt.Height) * 0.5);
        context.DrawText(badgeFt, new Point(bx, by));
    }

    private static void DrawPassHeaderLabel(DrawingContext context, RenderGraphPassSnapshot pass, double x, double colW, double headerH, bool highlighted)
    {
        var anchorX = x + colW * 0.5;
        var anchorY = headerH - BADGE_HEIGHT - 6.0;
        var textColor = pass.IsCulled ? s_textMuted : (highlighted ? s_rasterFg : s_textPrimary);

        var nameText = $"P{pass.Index} {pass.Name}";
        var ft = new FormattedText(nameText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 11.0, textColor);
        using (context.PushTransform(Matrix.CreateRotation(-Math.PI / 4.0) * Matrix.CreateTranslation(anchorX, anchorY)))
        {
            context.DrawText(ft, new Point(0, -ft.Height * 0.5));
        }
    }

    private static (string Label, IBrush Bg, IBrush Fg, IBrush Accent) GetBadgeStyle(RenderGraphPassSnapshot pass)
    {
        if (pass.IsCulled)
        {
            return ("CUL", s_culledBg, s_textMuted, s_culledBg);
        }
        if (pass.AsyncCompute)
        {
            return ("ASYNC", s_asyncBg, s_asyncFg, s_asyncFg);
        }
        if (pass.Kind == RGPassKind.Compute)
        {
            return ("COMP", s_computeBg, s_computeFg, s_computeFg);
        }
        if (pass.Kind == RGPassKind.Raster)
        {
            var label = pass.NativePassIndex >= 0 ? $"N{pass.NativePassIndex}" : "RAST";
            return (label, s_rasterBg, s_rasterFg, s_rasterFg);
        }

        return ("UNSF", s_unsafeBg, s_unsafeFg, s_unsafeFg);
    }

    private static void DrawResourceGutterRow(DrawingContext context, RenderGraphResourceSnapshot res, double y, double gutterW, double rowH)
    {
        var curX = 8.0;
        curX += DrawTagPill(context, res.Kind == RGResourceKind.Texture ? "TEX" : "BUF", res.Kind == RGResourceKind.Texture ? s_tagTexBg : s_tagBufBg, curX, y, rowH) + 4.0;

        if (res.IsImported)
        {
            curX += DrawTagPill(context, "IMP", s_tagImpBg, curX, y, rowH) + 4.0;
        }
        if (res.IsExtracted)
        {
            curX += DrawTagPill(context, "EXT", s_tagExtBg, curX, y, rowH) + 4.0;
        }
        if (res.AliasedWithResources.Length > 0)
        {
            curX += DrawTagPill(context, "ALIAS", s_tagAliasBg, curX, y, rowH) + 4.0;
        }

        var sizeStr = RenderGraphFormatters.FormatBytes(res.SizeInBytes);
        var sizeFt = new FormattedText(sizeStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.5, s_textSecondary);
        var sizeX = Math.Max(curX + 6.0, gutterW - sizeFt.Width - 10.0);
        context.DrawText(sizeFt, new Point(sizeX, y + (rowH - sizeFt.Height) * 0.5));

        var nameAvailW = Math.Max(10.0, sizeX - curX - 8.0);
        using (context.PushClip(new Rect(curX, y, nameAvailW, rowH)))
        {
            var nameFt = new FormattedText(res.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 11.5, s_textPrimary);
            context.DrawText(nameFt, new Point(curX, y + (rowH - nameFt.Height) * 0.5));
        }
    }

    private static double DrawTagPill(DrawingContext context, string text, IBrush bg, double x, double y, double rowH)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 8.5, Brushes.White);
        var w = ft.Width + 7.0;
        var h = ft.Height + 2.0;
        var py = y + (rowH - h) * 0.5;
        context.FillRectangle(bg, new Rect(x, py, w, h), 3.0f);
        context.DrawText(ft, new Point(x + 3.5, py + 1.0));
        return w;
    }

    private static string DescribeAccess(RenderGraphResourceSnapshot res, RenderGraphPassSnapshot pass, RenderGraphPassOrder order)
    {
        var isWrite = pass.ResourceWrites.Contains(res.LogicalResourceId) || pass.ResourceCreates.Contains(res.LogicalResourceId);
        var isRead = pass.ResourceReads.Contains(res.LogicalResourceId);
        if (isWrite && isRead) return "Read & Write";
        if (isWrite) return "Write";
        if (isRead) return "Read";

        var isAlive = order == RenderGraphPassOrder.Schedule && res.ScheduledFirstUseIndex >= 0
            ? pass.Index >= res.ScheduledFirstUseIndex && pass.Index <= res.ScheduledLastUseIndex
            : res.FirstUsePass >= 0 && pass.Index >= res.FirstUsePass && pass.Index <= res.LastUsePass;
        return isAlive && !pass.IsCulled ? "Retained in Heap" : "No Access";
    }

    private static void DrawEmptyMessage(DrawingContext context, Rect bounds, string message)
    {
        var ft = new FormattedText(message, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_uiTypeface, 13.0, s_textSecondary);
        var x = Math.Max(20.0, (bounds.Width - ft.Width) * 0.5);
        var y = Math.Max(20.0, (bounds.Height - ft.Height) * 0.5);
        context.DrawText(ft, new Point(x, y));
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
