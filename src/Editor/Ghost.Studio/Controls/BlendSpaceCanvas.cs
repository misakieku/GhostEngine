using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.AssetForge.Core.Models;
using Ghost.Core.Animation;
using Misaki.HighPerformance.Mathematics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Ghost.Studio.Controls;

/// <summary>
/// Interactive 1D/2D BlendSpace canvas supporting draggable sample points, live Delaunay triangulation wireframe (2D),
/// and a draggable preview crosshair that reports real-time interpolated sample weights.
/// </summary>
public sealed class BlendSpaceCanvas : Control
{
    private const double PAD_LEFT = 42.0;
    private const double PAD_RIGHT = 20.0;
    private const double PAD_TOP = 18.0;
    private const double PAD_BOTTOM = 28.0;
    private const double HIT_RADIUS = 10.0;

    private static readonly IBrush s_bgBrush = new SolidColorBrush(Color.Parse("#191C21"));
    private static readonly IPen s_gridPen = new Pen(new SolidColorBrush(Color.Parse("#2B3038")), 1.0);
    private static readonly IPen s_axisPen = new Pen(new SolidColorBrush(Color.Parse("#454D5A")), 1.2);
    private static readonly IPen s_triPen = new Pen(new SolidColorBrush(Color.Parse("#3D5B82")), 1.1);
    private static readonly IBrush s_activeTriBrush = new SolidColorBrush(Color.Parse("#383F82DF"));
    private static readonly IPen s_activeTriPen = new Pen(new SolidColorBrush(Color.Parse("#539BF5")), 1.6);
    private static readonly IBrush s_sampleBrush = new SolidColorBrush(Color.Parse("#5ABF6B"));
    private static readonly IBrush s_sampleSelectedBrush = new SolidColorBrush(Color.Parse("#E6B83A"));
    private static readonly IPen s_sampleBorderPen = new Pen(new SolidColorBrush(Color.Parse("#111317")), 1.5);
    private static readonly IBrush s_cursorBrush = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IPen s_cursorPen = new Pen(new SolidColorBrush(Color.Parse("#E5534B")), 1.2);
    private static readonly IBrush s_textBrush = new SolidColorBrush(Color.Parse("#A8B0BC"));
    private static readonly IBrush s_labelBrush = new SolidColorBrush(Color.Parse("#E4E4E4"));
    private static readonly Typeface s_mono = new("JetBrainsMono NFM, Consolas, Monospace");

    private BlendSpaceDocument _doc = new();
    private int _selectedSampleIndex = -1;
    private float _previewX;
    private float _previewY;
    private int _draggingSampleIndex = -1;
    private bool _draggingPreview;
    private float2[] _cachedPoints = Array.Empty<float2>();
    private List<BlendSpaceTriangle> _cachedTriangles = new();
    private bool _triangulationDirty = true;

    public float PreviewX => _previewX;
    public float PreviewY => _previewY;

    public event Action<int>? SampleSelected;
    public event Action<int, float, float>? SampleMoved;
    public event Action<string>? PreviewWeightsUpdated;

    public BlendSpaceCanvas()
    {
        MinHeight = 220;
        Height = 250;
        ClipToBounds = true;
    }

    public void Bind(BlendSpaceDocument doc, int selectedSampleIndex)
    {
        _doc = doc;
        _selectedSampleIndex = selectedSampleIndex;
        _previewX = Math.Clamp(_previewX, doc.MinX, MathF.Max(doc.MinX + 1e-4f, doc.MaxX));
        _previewY = Math.Clamp(_previewY, doc.MinY, MathF.Max(doc.MinY + 1e-4f, doc.MaxY));
        _triangulationDirty = true;
        NotifyWeights();
        InvalidateVisual();
    }

    private void EnsureTriangulation()
    {
        var count = _doc.Samples.Count;
        if (!_triangulationDirty && _cachedPoints.Length == count)
        {
            var unchanged = true;
            for (var i = 0; i < count; i++)
            {
                if (_cachedPoints[i].x != _doc.Samples[i].X || _cachedPoints[i].y != _doc.Samples[i].Y)
                {
                    unchanged = false;
                    break;
                }
            }
            if (unchanged)
            {
                return;
            }
        }

        _cachedPoints = new float2[count];
        for (var i = 0; i < count; i++)
        {
            _cachedPoints[i] = new float2(_doc.Samples[i].X, _doc.Samples[i].Y);
        }
        _cachedTriangles = _doc.Dimension == BlendSpaceDimension.TwoD && count >= 3
            ? BlendSpaceMath.BuildDelaunayTriangles(_cachedPoints)
            : new List<BlendSpaceTriangle>();
        _triangulationDirty = false;
    }

    private Rect GetPlotRect()
    {
        var w = Math.Max(10.0, Bounds.Width - PAD_LEFT - PAD_RIGHT);
        var h = Math.Max(10.0, Bounds.Height - PAD_TOP - PAD_BOTTOM);
        return new Rect(PAD_LEFT, PAD_TOP, w, h);
    }

    private Point ParamToPixel(float px, float py, Rect plot)
    {
        var rangeX = MathF.Max(1e-4f, _doc.MaxX - _doc.MinX);
        var nx = Math.Clamp((px - _doc.MinX) / rangeX, 0.0f, 1.0f);
        var x = plot.X + nx * plot.Width;
        if (_doc.Dimension == BlendSpaceDimension.OneD)
        {
            return new Point(x, plot.Y + plot.Height * 0.5);
        }

        var rangeY = MathF.Max(1e-4f, _doc.MaxY - _doc.MinY);
        var ny = Math.Clamp((py - _doc.MinY) / rangeY, 0.0f, 1.0f);
        var y = plot.Bottom - ny * plot.Height;
        return new Point(x, y);
    }

    private (float x, float y) PixelToParam(Point pt, Rect plot)
    {
        var nx = (float)Math.Clamp((pt.X - plot.X) / Math.Max(1.0, plot.Width), 0.0, 1.0);
        var px = _doc.MinX + nx * MathF.Max(1e-4f, _doc.MaxX - _doc.MinX);
        if (_doc.Dimension == BlendSpaceDimension.OneD)
        {
            return (MathF.Round(px, 3), 0.0f);
        }

        var ny = (float)Math.Clamp((plot.Bottom - pt.Y) / Math.Max(1.0, plot.Height), 0.0, 1.0);
        var py = _doc.MinY + ny * MathF.Max(1e-4f, _doc.MaxY - _doc.MinY);
        return (MathF.Round(px, 3), MathF.Round(py, 3));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 10.0 || Bounds.Height <= 10.0)
        {
            return;
        }

        context.FillRectangle(s_bgBrush, new Rect(0, 0, Bounds.Width, Bounds.Height));
        var plot = GetPlotRect();

        // Draw grid lines and axis ticks.
        const int DIVS = 4;
        for (var i = 0; i <= DIVS; i++)
        {
            var t = (float)i / DIVS;
            var gx = plot.X + t * plot.Width;
            context.DrawLine(s_gridPen, new Point(gx, plot.Y), new Point(gx, plot.Bottom));
            var vx = _doc.MinX + t * (_doc.MaxX - _doc.MinX);
            var lblX = new FormattedText($"{vx:0.##}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_mono, 10.0, s_textBrush);
            context.DrawText(lblX, new Point(gx - lblX.Width * 0.5, plot.Bottom + 4.0));

            if (_doc.Dimension == BlendSpaceDimension.TwoD)
            {
                var gy = plot.Bottom - t * plot.Height;
                context.DrawLine(s_gridPen, new Point(plot.X, gy), new Point(plot.Right, gy));
                var vy = _doc.MinY + t * (_doc.MaxY - _doc.MinY);
                var lblY = new FormattedText($"{vy:0.##}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_mono, 10.0, s_textBrush);
                context.DrawText(lblY, new Point(4.0, gy - lblY.Height * 0.5));
            }
        }

        context.DrawRectangle(s_axisPen, plot);

        if (_doc.Dimension == BlendSpaceDimension.OneD)
        {
            var midY = plot.Y + plot.Height * 0.5;
            context.DrawLine(s_axisPen, new Point(plot.X, midY), new Point(plot.Right, midY));
        }
        else if (_doc.Samples.Count >= 3)
        {
            EnsureTriangulation();
            var triSpan = CollectionsMarshal.AsSpan(_cachedTriangles);
            var activeTri = BlendSpaceMath.FindEnclosingTriangle(_cachedPoints, triSpan, new float2(_previewX, _previewY), out _);

            for (var t = 0; t < _cachedTriangles.Count; t++)
            {
                var tri = _cachedTriangles[t];
                var p0 = ParamToPixel(_doc.Samples[tri.i0].X, _doc.Samples[tri.i0].Y, plot);
                var p1 = ParamToPixel(_doc.Samples[tri.i1].X, _doc.Samples[tri.i1].Y, plot);
                var p2 = ParamToPixel(_doc.Samples[tri.i2].X, _doc.Samples[tri.i2].Y, plot);

                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(p0, true);
                    gc.LineTo(p1);
                    gc.LineTo(p2);
                    gc.EndFigure(true);
                }

                var isActive = t == activeTri;
                context.DrawGeometry(isActive ? s_activeTriBrush : null, isActive ? s_activeTriPen : s_triPen, geo);
            }
        }

        // Draw sample points + labels.
        for (var i = 0; i < _doc.Samples.Count; i++)
        {
            var s = _doc.Samples[i];
            var p = ParamToPixel(s.X, s.Y, plot);
            var isSel = i == _selectedSampleIndex;
            var r = isSel ? 7.0 : 5.5;
            context.DrawEllipse(isSel ? s_sampleSelectedBrush : s_sampleBrush, s_sampleBorderPen, p, r, r);

            var title = string.IsNullOrWhiteSpace(s.ClipName) ? $"Sample {i}" : s.ClipName;
            var ft = new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_mono, 10.0, s_labelBrush);
            context.DrawText(ft, new Point(Math.Min(p.X + r + 3.0, Bounds.Width - ft.Width - 4.0), p.Y - 14.0));
        }

        // Draw preview crosshair.
        var curPt = ParamToPixel(_previewX, _previewY, plot);
        context.DrawLine(s_cursorPen, new Point(curPt.X - 9.0, curPt.Y), new Point(curPt.X + 9.0, curPt.Y));
        context.DrawLine(s_cursorPen, new Point(curPt.X, curPt.Y - 9.0), new Point(curPt.X, curPt.Y + 9.0));
        context.DrawEllipse(s_cursorBrush, null, curPt, 3.5, 3.5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var plot = GetPlotRect();
        var pt = e.GetPosition(this);

        // Shift+Click or empty space drags the preview cursor; clicking a sample node selects & drags it.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            for (var i = _doc.Samples.Count - 1; i >= 0; i--)
            {
                var sp = ParamToPixel(_doc.Samples[i].X, _doc.Samples[i].Y, plot);
                var dx = pt.X - sp.X;
                var dy = pt.Y - sp.Y;
                if (dx * dx + dy * dy <= HIT_RADIUS * HIT_RADIUS)
                {
                    _selectedSampleIndex = i;
                    _draggingSampleIndex = i;
                    e.Pointer.Capture(this);
                    SampleSelected?.Invoke(i);
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
            }
        }

        _draggingPreview = true;
        e.Pointer.Capture(this);
        (_previewX, _previewY) = PixelToParam(pt, plot);
        NotifyWeights();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var plot = GetPlotRect();
        var pt = e.GetPosition(this);

        if (_draggingSampleIndex >= 0 && _draggingSampleIndex < _doc.Samples.Count)
        {
            var (nx, ny) = PixelToParam(pt, plot);
            _doc.Samples[_draggingSampleIndex].X = nx;
            if (_doc.Dimension == BlendSpaceDimension.TwoD)
            {
                _doc.Samples[_draggingSampleIndex].Y = ny;
            }
            _triangulationDirty = true;
            SampleMoved?.Invoke(_draggingSampleIndex, nx, ny);
            NotifyWeights();
            InvalidateVisual();
            e.Handled = true;
        }
        else if (_draggingPreview)
        {
            (_previewX, _previewY) = PixelToParam(pt, plot);
            NotifyWeights();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingSampleIndex >= 0 || _draggingPreview)
        {
            _draggingSampleIndex = -1;
            _draggingPreview = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void NotifyWeights()
    {
        if (PreviewWeightsUpdated == null)
        {
            return;
        }

        if (_doc.Samples.Count == 0)
        {
            PreviewWeightsUpdated("No samples — add AnimationClip samples below.");
            return;
        }

        string Label(int idx) => string.IsNullOrWhiteSpace(_doc.Samples[idx].ClipName) ? $"Sample {idx}" : _doc.Samples[idx].ClipName;

        if (_doc.Dimension == BlendSpaceDimension.OneD)
        {
            var order = Enumerable.Range(0, _doc.Samples.Count).OrderBy(i => _doc.Samples[i].X).ToArray();
            if (order.Length == 1 || _previewX <= _doc.Samples[order[0]].X)
            {
                PreviewWeightsUpdated($"Preview ({_doc.ParameterXName}={_previewX:F2}):  {Label(order[0])} = 100%");
                return;
            }
            if (_previewX >= _doc.Samples[order[^1]].X)
            {
                PreviewWeightsUpdated($"Preview ({_doc.ParameterXName}={_previewX:F2}):  {Label(order[^1])} = 100%");
                return;
            }

            for (var i = 0; i < order.Length - 1; i++)
            {
                var a = order[i];
                var b = order[i + 1];
                if (_previewX <= _doc.Samples[b].X)
                {
                    var span = MathF.Max(1e-5f, _doc.Samples[b].X - _doc.Samples[a].X);
                    var w1 = Math.Clamp((_previewX - _doc.Samples[a].X) / span, 0.0f, 1.0f);
                    var w0 = 1.0f - w1;
                    PreviewWeightsUpdated($"Preview ({_doc.ParameterXName}={_previewX:F2}):  {Label(a)} = {w0 * 100f:F0}%  |  {Label(b)} = {w1 * 100f:F0}%");
                    return;
                }
            }
            return;
        }

        if (_doc.Samples.Count < 3)
        {
            PreviewWeightsUpdated($"Preview ({_previewX:F2}, {_previewY:F2}): add at least 3 samples for 2D Delaunay triangulation.");
            return;
        }

        EnsureTriangulation();
        var triSpan = CollectionsMarshal.AsSpan(_cachedTriangles);
        BlendSpaceMath.EvaluateWeights2D(_cachedPoints, triSpan, new float2(_previewX, _previewY), out var i0, out var i1, out var i2, out var w, out var triIdx);
        if (triIdx >= 0)
        {
            PreviewWeightsUpdated($"Preview ({_previewX:F2}, {_previewY:F2}):  {Label(i0)}={w.x * 100f:F0}%  |  {Label(i1)}={w.y * 100f:F0}%  |  {Label(i2)}={w.z * 100f:F0}%");
        }
        else
        {
            PreviewWeightsUpdated($"Preview ({_previewX:F2}, {_previewY:F2}):  [edge] {Label(i0)}={w.x * 100f:F0}%  |  {Label(i1)}={w.y * 100f:F0}%");
        }
    }
}
