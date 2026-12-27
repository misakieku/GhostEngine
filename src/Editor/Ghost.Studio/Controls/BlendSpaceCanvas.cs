using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.AssetForge.Core.Models;
using Ghost.Core.Animation;
using Ghost.Studio.Documents;
using Misaki.HighPerformance.Mathematics;
using System.Globalization;
using System.Runtime.InteropServices;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Controls;

/// <summary>
/// Interactive 1D/2D BlendSpace canvas supporting draggable sample points, live Delaunay triangulation wireframe (2D),
/// theme-aware <see cref="ArcDesignTokenKind"/> brushes, cached geometries/labels, and a draggable preview crosshair.
/// </summary>
public sealed class BlendSpaceCanvas : Control
{
    private const double PAD_LEFT = 42.0;
    private const double PAD_RIGHT = 20.0;
    private const double PAD_TOP = 18.0;
    private const double PAD_BOTTOM = 28.0;
    private const double HIT_RADIUS = 10.0;
    private const int GRID_DIVS = 4;

    private static readonly IBrush s_fallbackBg = new SolidColorBrush(Color.Parse("#191C21"));
    private static readonly IBrush s_fallbackGrid = new SolidColorBrush(Color.Parse("#2B3038"));
    private static readonly IBrush s_fallbackAxis = new SolidColorBrush(Color.Parse("#454D5A"));
    private static readonly IBrush s_fallbackAccent = new SolidColorBrush(Color.Parse("#539BF5"));
    private static readonly IBrush s_fallbackSuccess = new SolidColorBrush(Color.Parse("#5ABF6B"));
    private static readonly IBrush s_fallbackWarning = new SolidColorBrush(Color.Parse("#E6B83A"));
    private static readonly IBrush s_fallbackDanger = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush s_fallbackMuted = new SolidColorBrush(Color.Parse("#A8B0BC"));
    private static readonly IBrush s_fallbackFg = new SolidColorBrush(Color.Parse("#E4E4E4"));
    private static readonly Typeface s_mono = new("JetBrainsMono NFM, Consolas, Monospace");

    private IBrush _bgBrush = s_fallbackBg;
    private IPen _gridPen = new Pen(s_fallbackGrid, 1.0);
    private IPen _axisPen = new Pen(s_fallbackAxis, 1.2);
    private IPen _triPen = new Pen(AssetDocumentEditorBase.WithAlpha(s_fallbackAccent, 0x99), 1.1);
    private IBrush _activeTriBrush = AssetDocumentEditorBase.WithAlpha(s_fallbackAccent, 0x38);
    private IPen _activeTriPen = new Pen(s_fallbackAccent, 1.6);
    private IBrush _sampleBrush = s_fallbackSuccess;
    private IBrush _sampleSelectedBrush = s_fallbackWarning;
    private IPen _sampleBorderPen = new Pen(s_fallbackBg, 1.5);
    private IBrush _cursorBrush = s_fallbackDanger;
    private IPen _cursorPen = new Pen(s_fallbackDanger, 1.2);
    private IBrush _textBrush = s_fallbackMuted;
    private IBrush _labelBrush = s_fallbackFg;
    private bool _themeDirty = true;

    private BlendSpaceDocument _doc = new();
    private int _selectedSampleIndex = -1;
    private float _previewX;
    private float _previewY;
    private int _draggingSampleIndex = -1;
    private bool _draggingPreview;
    private float2[] _cachedPoints = Array.Empty<float2>();
    private List<BlendSpaceTriangle> _cachedTriangles = new();
    private StreamGeometry[] _cachedTriGeometries = Array.Empty<StreamGeometry>();
    private FormattedText[] _cachedSampleLabels = Array.Empty<FormattedText>();
    private FormattedText[] _cachedXAxisLabels = Array.Empty<FormattedText>();
    private FormattedText[] _cachedYAxisLabels = Array.Empty<FormattedText>();
    private Rect _cachedPlotRect;
    private bool _triangulationDirty = true;
    private bool _geometryDirty = true;
    private bool _labelsDirty = true;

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

        ActualThemeVariantChanged += (_, _) =>
        {
            _themeDirty = true;
            _labelsDirty = true;
            InvalidateVisual();
        };
    }

    private void EnsureThemeBrushes()
    {
        if (!_themeDirty)
        {
            return;
        }

        _bgBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Background, s_fallbackBg);
        var gridBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.BorderSubtle, s_fallbackGrid);
        var axisBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Border, s_fallbackAxis);
        var accentBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Accent, s_fallbackAccent);
        var successBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Success, s_fallbackSuccess);
        var warningBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Warning, s_fallbackWarning);
        var dangerBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Danger, s_fallbackDanger);
        _textBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.TextMuted, s_fallbackMuted);
        _labelBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Foreground, s_fallbackFg);

        _gridPen = new Pen(gridBrush, 1.0);
        _axisPen = new Pen(axisBrush, 1.2);
        _triPen = new Pen(AssetDocumentEditorBase.WithAlpha(accentBrush, 0x99), 1.1);
        _activeTriBrush = AssetDocumentEditorBase.WithAlpha(accentBrush, 0x38);
        _activeTriPen = new Pen(accentBrush, 1.6);
        _sampleBrush = successBrush;
        _sampleSelectedBrush = warningBrush;
        _sampleBorderPen = new Pen(_bgBrush, 1.5);
        _cursorBrush = dangerBrush;
        _cursorPen = new Pen(dangerBrush, 1.2);
        _themeDirty = false;
    }

    public void Bind(BlendSpaceDocument doc, int selectedSampleIndex)
    {
        _doc = doc;
        _selectedSampleIndex = selectedSampleIndex;
        _previewX = Math.Clamp(_previewX, doc.MinX, MathF.Max(doc.MinX + 1e-4f, doc.MaxX));
        _previewY = Math.Clamp(_previewY, doc.MinY, MathF.Max(doc.MinY + 1e-4f, doc.MaxY));
        _triangulationDirty = true;
        _geometryDirty = true;
        _labelsDirty = true;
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
        _geometryDirty = true;
    }

    private void EnsureTriangleGeometries(Rect plot)
    {
        if (!_geometryDirty && _cachedPlotRect == plot && _cachedTriGeometries.Length == _cachedTriangles.Count)
        {
            return;
        }

        _cachedTriGeometries = new StreamGeometry[_cachedTriangles.Count];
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
            _cachedTriGeometries[t] = geo;
        }

        _cachedPlotRect = plot;
        _geometryDirty = false;
    }

    private void EnsureLabels()
    {
        if (!_labelsDirty && _cachedSampleLabels.Length == _doc.Samples.Count && _cachedXAxisLabels.Length == GRID_DIVS + 1)
        {
            return;
        }

        _cachedXAxisLabels = new FormattedText[GRID_DIVS + 1];
        _cachedYAxisLabels = new FormattedText[GRID_DIVS + 1];
        for (var i = 0; i <= GRID_DIVS; i++)
        {
            var t = (float)i / GRID_DIVS;
            var vx = _doc.MinX + t * (_doc.MaxX - _doc.MinX);
            var vy = _doc.MinY + t * (_doc.MaxY - _doc.MinY);
            _cachedXAxisLabels[i] = new FormattedText($"{vx:0.##}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_mono, 10.0, _textBrush);
            _cachedYAxisLabels[i] = new FormattedText($"{vy:0.##}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_mono, 10.0, _textBrush);
        }

        var count = _doc.Samples.Count;
        _cachedSampleLabels = new FormattedText[count];
        for (var i = 0; i < count; i++)
        {
            var title = string.IsNullOrWhiteSpace(_doc.Samples[i].ClipName) ? $"Sample {i}" : _doc.Samples[i].ClipName;
            _cachedSampleLabels[i] = new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_mono, 10.0, _labelBrush);
        }

        _labelsDirty = false;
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

        EnsureThemeBrushes();
        EnsureLabels();

        context.FillRectangle(_bgBrush, new Rect(0, 0, Bounds.Width, Bounds.Height));
        var plot = GetPlotRect();

        for (var i = 0; i <= GRID_DIVS; i++)
        {
            var t = (float)i / GRID_DIVS;
            var gx = plot.X + t * plot.Width;
            context.DrawLine(_gridPen, new Point(gx, plot.Y), new Point(gx, plot.Bottom));
            var lblX = _cachedXAxisLabels[i];
            context.DrawText(lblX, new Point(gx - lblX.Width * 0.5, plot.Bottom + 4.0));

            if (_doc.Dimension == BlendSpaceDimension.TwoD)
            {
                var gy = plot.Bottom - t * plot.Height;
                context.DrawLine(_gridPen, new Point(plot.X, gy), new Point(plot.Right, gy));
                var lblY = _cachedYAxisLabels[i];
                context.DrawText(lblY, new Point(4.0, gy - lblY.Height * 0.5));
            }
        }

        context.DrawRectangle(_axisPen, plot);

        if (_doc.Dimension == BlendSpaceDimension.OneD)
        {
            var midY = plot.Y + plot.Height * 0.5;
            context.DrawLine(_axisPen, new Point(plot.X, midY), new Point(plot.Right, midY));
        }
        else if (_doc.Samples.Count >= 3)
        {
            EnsureTriangulation();
            EnsureTriangleGeometries(plot);
            var triSpan = CollectionsMarshal.AsSpan(_cachedTriangles);
            var activeTri = BlendSpaceMath.FindEnclosingTriangle(_cachedPoints, triSpan, new float2(_previewX, _previewY), out _);

            for (var t = 0; t < _cachedTriGeometries.Length; t++)
            {
                var isActive = t == activeTri;
                context.DrawGeometry(isActive ? _activeTriBrush : null, isActive ? _activeTriPen : _triPen, _cachedTriGeometries[t]);
            }
        }

        for (var i = 0; i < _doc.Samples.Count; i++)
        {
            var s = _doc.Samples[i];
            var p = ParamToPixel(s.X, s.Y, plot);
            var isSel = i == _selectedSampleIndex;
            var r = isSel ? 7.0 : 5.5;
            context.DrawEllipse(isSel ? _sampleSelectedBrush : _sampleBrush, _sampleBorderPen, p, r, r);

            var ft = _cachedSampleLabels[i];
            context.DrawText(ft, new Point(Math.Min(p.X + r + 3.0, Bounds.Width - ft.Width - 4.0), p.Y - 14.0));
        }

        var curPt = ParamToPixel(_previewX, _previewY, plot);
        context.DrawLine(_cursorPen, new Point(curPt.X - 9.0, curPt.Y), new Point(curPt.X + 9.0, curPt.Y));
        context.DrawLine(_cursorPen, new Point(curPt.X, curPt.Y - 9.0), new Point(curPt.X, curPt.Y + 9.0));
        context.DrawEllipse(_cursorBrush, null, curPt, 3.5, 3.5);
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
            _geometryDirty = true;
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
            PreviewWeightsUpdated.Invoke("No samples");
            return;
        }

        if (_doc.Dimension == BlendSpaceDimension.OneD)
        {
            var sorted = new List<(int idx, float x)>(_doc.Samples.Count);
            for (var i = 0; i < _doc.Samples.Count; i++)
            {
                sorted.Add((i, _doc.Samples[i].X));
            }
            sorted.Sort((a, b) => a.x.CompareTo(b.x));

            if (sorted.Count == 1 || _previewX <= sorted[0].x)
            {
                PreviewWeightsUpdated.Invoke($"X={_previewX:F2}  ->  {LabelOf(sorted[0].idx)}: 100%");
                return;
            }
            if (_previewX >= sorted[^1].x)
            {
                PreviewWeightsUpdated.Invoke($"X={_previewX:F2}  ->  {LabelOf(sorted[^1].idx)}: 100%");
                return;
            }
            for (var i = 0; i < sorted.Count - 1; i++)
            {
                if (_previewX <= sorted[i + 1].x)
                {
                    var span = MathF.Max(1e-5f, sorted[i + 1].x - sorted[i].x);
                    var a = Math.Clamp((_previewX - sorted[i].x) / span, 0.0f, 1.0f);
                    PreviewWeightsUpdated.Invoke($"X={_previewX:F2}  ->  {LabelOf(sorted[i].idx)}: {(1.0f - a) * 100.0f:F0}%,  {LabelOf(sorted[i + 1].idx)}: {a * 100.0f:F0}%");
                    return;
                }
            }
        }
        else
        {
            EnsureTriangulation();
            var triSpan = CollectionsMarshal.AsSpan(_cachedTriangles);
            BlendSpaceMath.EvaluateWeights2D(_cachedPoints, triSpan, new float2(_previewX, _previewY), out var i0, out var i1, out var i2, out var w, out _);
            var parts = new List<string>(3);
            if (w.x > 0.005f) parts.Add($"{LabelOf(i0)}: {w.x * 100.0f:F0}%");
            if (w.y > 0.005f && i1 != i0) parts.Add($"{LabelOf(i1)}: {w.y * 100.0f:F0}%");
            if (w.z > 0.005f && i2 != i0 && i2 != i1) parts.Add($"{LabelOf(i2)}: {w.z * 100.0f:F0}%");
            PreviewWeightsUpdated.Invoke($"({_previewX:F2}, {_previewY:F2})  ->  {string.Join(",  ", parts)}");
        }
    }

    private string LabelOf(int idx)
    {
        if (idx < 0 || idx >= _doc.Samples.Count)
        {
            return "?";
        }
        return string.IsNullOrWhiteSpace(_doc.Samples[idx].ClipName) ? $"S{idx}" : _doc.Samples[idx].ClipName;
    }
}
