using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.Studio.Documents;
using System.Globalization;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Controls;

/// <summary>
/// Interactive scrubbable animation timeline rendering a time ruler, playhead cursor,
/// instant notify diamonds, and state-window notify bars with greedy interval lane packing,
/// dynamic theme brushes from <see cref="ArcDesignTokenKind"/>, and cached geometries/text.
/// </summary>
public sealed class AnimationTimelineCanvas : Control
{
    private const double RULER_HEIGHT = 24.0;
    private const double LEFT_PAD = 12.0;
    private const double RIGHT_PAD = 12.0;
    private const double LANE_TOP = 32.0;
    private const double LANE_STRIDE = 24.0;
    private const double MARKER_HIT_RADIUS = 8.0;

    private static readonly IBrush s_fallbackBg = new SolidColorBrush(Color.Parse("#1A1C20"));
    private static readonly IBrush s_fallbackRuler = new SolidColorBrush(Color.Parse("#23262C"));
    private static readonly IBrush s_fallbackGrid = new SolidColorBrush(Color.Parse("#2E333B"));
    private static readonly IBrush s_fallbackBorder = new SolidColorBrush(Color.Parse("#3A404A"));
    private static readonly IBrush s_fallbackPlayhead = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush s_fallbackTickText = new SolidColorBrush(Color.Parse("#9AA2B0"));
    private static readonly IBrush s_fallbackInstant = new SolidColorBrush(Color.Parse("#E6B83A"));
    private static readonly IBrush s_fallbackAccent = new SolidColorBrush(Color.Parse("#539BF5"));
    private static readonly IBrush s_fallbackLabel = new SolidColorBrush(Color.Parse("#E4E4E4"));
    private static readonly Typeface s_monoTypeface = new("JetBrainsMono NFM, Consolas, Monospace");

    private IBrush _bgBrush = s_fallbackBg;
    private IBrush _rulerBgBrush = s_fallbackRuler;
    private IPen _gridPen = new Pen(s_fallbackGrid, 1.0);
    private IPen _borderPen = new Pen(s_fallbackBorder, 1.0);
    private IPen _playheadPen = new Pen(s_fallbackPlayhead, 1.5);
    private IBrush _playheadFill = s_fallbackPlayhead;
    private IBrush _tickTextBrush = s_fallbackTickText;
    private IBrush _instantBrush = s_fallbackInstant;
    private IBrush _instantSelectedBrush = s_fallbackLabel;
    private IBrush _windowBrush = AssetDocumentEditorBase.WithAlpha(s_fallbackAccent, 0x44);
    private IPen _windowPen = new Pen(s_fallbackAccent, 1.5);
    private IPen _selectedPen = new Pen(s_fallbackLabel, 1.5);
    private IBrush _labelBrush = s_fallbackLabel;
    private bool _themeDirty = true;

    private readonly StreamGeometry _diamondNormalGeo;
    private readonly StreamGeometry _diamondSelectedGeo;
    private readonly StreamGeometry _playheadTriangleGeo;

    private float _duration = 1.0f;
    private float _playheadTime;
    private IReadOnlyList<ClipNotifyAuthoringEntry> _notifies = Array.Empty<ClipNotifyAuthoringEntry>();
    private int[] _notifyLanes = Array.Empty<int>();
    private FormattedText[] _cachedNotifyLabels = Array.Empty<FormattedText>();
    private readonly List<(float time, FormattedText label)> _cachedRulerTicks = new();
    private double _cachedRulerWidth = -1.0;
    private float _cachedRulerDuration = -1.0f;
    private bool _layoutDirty = true;

    private int _selectedNotifyIndex = -1;
    private bool _draggingPlayhead;
    private int _draggingNotifyIndex = -1;

    public float Duration
    {
        get => _duration;
        set
        {
            _duration = MathF.Max(0.001f, value);
            _layoutDirty = true;
            _cachedRulerDuration = -1.0f;
            InvalidateVisual();
        }
    }

    public float PlayheadTime
    {
        get => _playheadTime;
        set
        {
            _playheadTime = Math.Clamp(value, 0.0f, _duration);
            InvalidateVisual();
        }
    }

    public int SelectedNotifyIndex
    {
        get => _selectedNotifyIndex;
        set
        {
            _selectedNotifyIndex = value;
            InvalidateVisual();
        }
    }

    public event Action<float>? PlayheadScrubbed;
    public event Action<int>? NotifySelected;
    public event Action<int, float>? NotifyTimeDragged;

    public AnimationTimelineCanvas()
    {
        MinHeight = 112;
        Height = 116;
        ClipToBounds = true;

        _diamondNormalGeo = BuildDiamondGeometry(6.0);
        _diamondSelectedGeo = BuildDiamondGeometry(7.0);
        _playheadTriangleGeo = BuildPlayheadGeometry();

        ActualThemeVariantChanged += (_, _) =>
        {
            _themeDirty = true;
            _layoutDirty = true;
            _cachedRulerWidth = -1.0;
            InvalidateVisual();
        };
    }

    private static StreamGeometry BuildDiamondGeometry(double r)
    {
        var geo = new StreamGeometry();
        using var gc = geo.Open();
        gc.BeginFigure(new Point(0.0, -r), true);
        gc.LineTo(new Point(r, 0.0));
        gc.LineTo(new Point(0.0, r));
        gc.LineTo(new Point(-r, 0.0));
        gc.EndFigure(true);
        return geo;
    }

    private static StreamGeometry BuildPlayheadGeometry()
    {
        var geo = new StreamGeometry();
        using var gc = geo.Open();
        gc.BeginFigure(new Point(-6.0, 0.0), true);
        gc.LineTo(new Point(6.0, 0.0));
        gc.LineTo(new Point(0.0, 10.0));
        gc.EndFigure(true);
        return geo;
    }

    private void EnsureThemeBrushes()
    {
        if (!_themeDirty)
        {
            return;
        }

        _bgBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Background, s_fallbackBg);
        _rulerBgBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.SurfaceMuted, s_fallbackRuler);
        var gridBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.BorderSubtle, s_fallbackGrid);
        var borderBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Border, s_fallbackBorder);
        var dangerBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Danger, s_fallbackPlayhead);
        var warningBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Warning, s_fallbackInstant);
        var accentBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Accent, s_fallbackAccent);
        var fgBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.Foreground, s_fallbackLabel);
        _tickTextBrush = AssetDocumentEditorBase.ResolveTokenBrush(this, ArcDesignTokenKind.TextMuted, s_fallbackTickText);

        _gridPen = new Pen(gridBrush, 1.0);
        _borderPen = new Pen(borderBrush, 1.0);
        _playheadPen = new Pen(dangerBrush, 1.5);
        _playheadFill = dangerBrush;
        _instantBrush = warningBrush;
        _instantSelectedBrush = fgBrush;
        _windowBrush = AssetDocumentEditorBase.WithAlpha(accentBrush, 0x44);
        _windowPen = new Pen(accentBrush, 1.5);
        _selectedPen = new Pen(fgBrush, 1.5);
        _labelBrush = fgBrush;
        _themeDirty = false;
    }

    public void SetNotifies(IReadOnlyList<ClipNotifyAuthoringEntry> notifies, int selectedIndex)
    {
        _notifies = notifies;
        _selectedNotifyIndex = selectedIndex;
        _layoutDirty = true;
        UpdateLaneLayout();
        InvalidateVisual();
    }

    private void EnsureNotifyCache()
    {
        if (!_layoutDirty)
        {
            return;
        }

        EnsureThemeBrushes();
        UpdateLaneLayout();

        var count = _notifies.Count;
        _cachedNotifyLabels = new FormattedText[count];
        for (var i = 0; i < count; i++)
        {
            _cachedNotifyLabels[i] = new FormattedText(_notifies[i].Name ?? string.Empty, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.0, _labelBrush);
        }

        _layoutDirty = false;
    }

    private void UpdateLaneLayout()
    {
        var count = _notifies.Count;
        if (_notifyLanes.Length != count)
        {
            _notifyLanes = new int[count];
        }

        if (count == 0)
        {
            Height = 116.0;
            return;
        }

        // Greedy interval packing: assign each notify to the lowest lane whose previous item ends before this item starts.
        var order = new int[count];
        for (var i = 0; i < count; i++)
        {
            order[i] = i;
        }
        Array.Sort(order, (a, b) => _notifies[a].Time.CompareTo(_notifies[b].Time));

        var laneEnds = new List<float>(4);
        var minInstantSpan = MathF.Max(0.04f * _duration, 0.02f);

        for (var k = 0; k < count; k++)
        {
            var idx = order[k];
            var n = _notifies[idx];
            var start = n.Time;
            var end = n.Duration > 1e-4f ? MathF.Min(_duration, start + n.Duration) : (start + minInstantSpan);

            var placedLane = -1;
            for (var l = 0; l < laneEnds.Count; l++)
            {
                if (laneEnds[l] <= start + 1e-5f)
                {
                    placedLane = l;
                    laneEnds[l] = end;
                    break;
                }
            }

            if (placedLane < 0)
            {
                placedLane = laneEnds.Count;
                laneEnds.Add(end);
            }

            _notifyLanes[idx] = placedLane;
        }

        var laneCount = Math.Max(3, laneEnds.Count);
        Height = Math.Max(116.0, LANE_TOP + laneCount * LANE_STRIDE + 12.0);
    }

    private void EnsureRulerCache(double width)
    {
        if (Math.Abs(width - _cachedRulerWidth) < 0.5 && MathF.Abs(_duration - _cachedRulerDuration) < 1e-6f && _cachedRulerTicks.Count > 0)
        {
            return;
        }

        _cachedRulerTicks.Clear();
        var usable = Math.Max(1.0, width - LEFT_PAD - RIGHT_PAD);
        var desiredTicks = Math.Max(2, (int)(usable / 70.0));
        var step = ChooseNiceStep(_duration / desiredTicks);

        for (var t = 0.0f; t <= _duration + step * 0.001f; t += step)
        {
            var clampedT = MathF.Min(t, _duration);
            var label = new FormattedText($"{clampedT:0.##}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.0, _tickTextBrush);
            _cachedRulerTicks.Add((clampedT, label));
        }

        _cachedRulerWidth = width;
        _cachedRulerDuration = _duration;
    }

    private double TimeToX(float time)
    {
        var usable = Math.Max(1.0, Bounds.Width - LEFT_PAD - RIGHT_PAD);
        return LEFT_PAD + (Math.Clamp(time, 0.0f, _duration) / _duration) * usable;
    }

    private float XToTime(double x)
    {
        var usable = Math.Max(1.0, Bounds.Width - LEFT_PAD - RIGHT_PAD);
        var t = (float)((x - LEFT_PAD) / usable) * _duration;
        return Math.Clamp(t, 0.0f, _duration);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4.0 || h <= 4.0)
        {
            return;
        }

        EnsureThemeBrushes();
        EnsureNotifyCache();
        EnsureRulerCache(w);

        context.FillRectangle(_bgBrush, new Rect(0, 0, w, h));
        context.FillRectangle(_rulerBgBrush, new Rect(0, 0, w, RULER_HEIGHT));
        context.DrawLine(_borderPen, new Point(0, RULER_HEIGHT), new Point(w, RULER_HEIGHT));

        for (var i = 0; i < _cachedRulerTicks.Count; i++)
        {
            var (clampedT, label) = _cachedRulerTicks[i];
            var x = TimeToX(clampedT);
            context.DrawLine(_gridPen, new Point(x, RULER_HEIGHT), new Point(x, h));
            context.DrawLine(_borderPen, new Point(x, RULER_HEIGHT - 6), new Point(x, RULER_HEIGHT));
            context.DrawText(label, new Point(Math.Min(x + 3.0, w - label.Width - 4.0), 5.0));
        }

        for (var i = 0; i < _notifies.Count; i++)
        {
            var n = _notifies[i];
            var isSelected = i == _selectedNotifyIndex;
            var lane = (uint)i < (uint)_notifyLanes.Length ? _notifyLanes[i] : 0;
            var laneY = LANE_TOP + lane * LANE_STRIDE;
            var x0 = TimeToX(n.Time);
            var label = _cachedNotifyLabels[i];

            if (n.Duration > 1e-4f)
            {
                var x1 = TimeToX(MathF.Min(_duration, n.Time + n.Duration));
                var barRect = new Rect(x0, laneY, Math.Max(6.0, x1 - x0), 18.0);
                context.FillRectangle(_windowBrush, barRect, 3.0f);
                context.DrawRectangle(isSelected ? _selectedPen : _windowPen, barRect, 3.0f);
                context.DrawText(label, new Point(x0 + 4.0, laneY + 2.0));
            }
            else
            {
                var cy = laneY + 9.0;
                var r = isSelected ? 7.0 : 6.0;
                using (context.PushTransform(Matrix.CreateTranslation(x0, cy)))
                {
                    context.DrawGeometry(isSelected ? _instantSelectedBrush : _instantBrush, isSelected ? _selectedPen : null, isSelected ? _diamondSelectedGeo : _diamondNormalGeo);
                }
                context.DrawText(label, new Point(x0 + r + 4.0, cy - 6.0));
            }
        }

        var px = TimeToX(_playheadTime);
        context.DrawLine(_playheadPen, new Point(px, 0), new Point(px, h));
        using (context.PushTransform(Matrix.CreateTranslation(px, 0.0)))
        {
            context.DrawGeometry(_playheadFill, null, _playheadTriangleGeo);
        }

        context.DrawRectangle(_borderPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetPosition(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (pt.Y > RULER_HEIGHT)
        {
            var hitIdx = HitTestNotify(pt);
            if (hitIdx >= 0)
            {
                _selectedNotifyIndex = hitIdx;
                _draggingNotifyIndex = hitIdx;
                e.Pointer.Capture(this);
                NotifySelected?.Invoke(hitIdx);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        _draggingPlayhead = true;
        e.Pointer.Capture(this);
        _playheadTime = XToTime(pt.X);
        PlayheadScrubbed?.Invoke(_playheadTime);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pt = e.GetPosition(this);
        if (_draggingNotifyIndex >= 0)
        {
            var newTime = MathF.Round(XToTime(pt.X), 3);
            NotifyTimeDragged?.Invoke(_draggingNotifyIndex, newTime);
            UpdateLaneLayout();
            InvalidateVisual();
            e.Handled = true;
        }
        else if (_draggingPlayhead)
        {
            _playheadTime = XToTime(pt.X);
            PlayheadScrubbed?.Invoke(_playheadTime);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingPlayhead || _draggingNotifyIndex >= 0)
        {
            _draggingPlayhead = false;
            _draggingNotifyIndex = -1;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private int HitTestNotify(Point pt)
    {
        for (var i = _notifies.Count - 1; i >= 0; i--)
        {
            var n = _notifies[i];
            var lane = (uint)i < (uint)_notifyLanes.Length ? _notifyLanes[i] : 0;
            var laneY = LANE_TOP + lane * LANE_STRIDE;
            var x0 = TimeToX(n.Time);
            if (n.Duration > 1e-4f)
            {
                var x1 = Math.Max(x0 + 8.0, TimeToX(MathF.Min(_duration, n.Time + n.Duration)));
                if (pt.X >= x0 - 4.0 && pt.X <= x1 + 4.0 && pt.Y >= laneY - 2.0 && pt.Y <= laneY + 20.0)
                {
                    return i;
                }
            }
            else
            {
                var cy = laneY + 9.0;
                if (Math.Abs(pt.X - x0) <= MARKER_HIT_RADIUS && Math.Abs(pt.Y - cy) <= MARKER_HIT_RADIUS)
                {
                    return i;
                }
            }
        }
        return -1;
    }

    private static float ChooseNiceStep(float rawStep)
    {
        if (rawStep <= 0.01f) return 0.01f;
        var mag = MathF.Pow(10.0f, MathF.Floor(MathF.Log10(rawStep)));
        var norm = rawStep / mag;
        if (norm <= 1.5f) return 1.0f * mag;
        if (norm <= 3.5f) return 2.5f * mag;
        if (norm <= 7.5f) return 5.0f * mag;
        return 10.0f * mag;
    }
}
