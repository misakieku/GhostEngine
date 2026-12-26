using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using System.Globalization;

namespace Ghost.Studio.Controls;

/// <summary>
/// Interactive scrubbable animation timeline rendering a time ruler, playhead cursor,
/// instant notify diamonds, and state-window notify bars with click-to-select and horizontal drag editing.
/// </summary>
public sealed class AnimationTimelineCanvas : Control
{
    private const double RULER_HEIGHT = 24.0;
    private const double LEFT_PAD = 12.0;
    private const double RIGHT_PAD = 12.0;
    private const double LANE_TOP = 32.0;
    private const double MARKER_HIT_RADIUS = 8.0;

    private static readonly IBrush s_bgBrush = new SolidColorBrush(Color.Parse("#1A1C20"));
    private static readonly IBrush s_rulerBgBrush = new SolidColorBrush(Color.Parse("#23262C"));
    private static readonly IPen s_gridPen = new Pen(new SolidColorBrush(Color.Parse("#2E333B")), 1.0);
    private static readonly IPen s_borderPen = new Pen(new SolidColorBrush(Color.Parse("#3A404A")), 1.0);
    private static readonly IPen s_playheadPen = new Pen(new SolidColorBrush(Color.Parse("#E5534B")), 1.5);
    private static readonly IBrush s_playheadFill = new SolidColorBrush(Color.Parse("#E5534B"));
    private static readonly IBrush s_tickTextBrush = new SolidColorBrush(Color.Parse("#9AA2B0"));
    private static readonly IBrush s_instantBrush = new SolidColorBrush(Color.Parse("#E6B83A"));
    private static readonly IBrush s_instantSelectedBrush = new SolidColorBrush(Color.Parse("#FFE07D"));
    private static readonly IBrush s_windowBrush = new SolidColorBrush(Color.Parse("#443F82DF"));
    private static readonly IPen s_windowPen = new Pen(new SolidColorBrush(Color.Parse("#539BF5")), 1.5);
    private static readonly IPen s_selectedPen = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF")), 1.5);
    private static readonly IBrush s_labelBrush = new SolidColorBrush(Color.Parse("#E4E4E4"));
    private static readonly Typeface s_monoTypeface = new("JetBrainsMono NFM, Consolas, Monospace");

    private float _duration = 1.0f;
    private float _playheadTime;
    private IReadOnlyList<ClipNotifyAuthoringEntry> _notifies = Array.Empty<ClipNotifyAuthoringEntry>();
    private int _selectedNotifyIndex = -1;
    private bool _draggingPlayhead;
    private int _draggingNotifyIndex = -1;

    public float Duration
    {
        get => _duration;
        set
        {
            _duration = MathF.Max(0.001f, value);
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
    }

    public void SetNotifies(IReadOnlyList<ClipNotifyAuthoringEntry> notifies, int selectedIndex)
    {
        _notifies = notifies;
        _selectedNotifyIndex = selectedIndex;
        InvalidateVisual();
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

        context.FillRectangle(s_bgBrush, new Rect(0, 0, w, h));
        context.FillRectangle(s_rulerBgBrush, new Rect(0, 0, w, RULER_HEIGHT));
        context.DrawLine(s_borderPen, new Point(0, RULER_HEIGHT), new Point(w, RULER_HEIGHT));

        // Adaptive time ruler ticks targeting ~70px spacing.
        var usable = Math.Max(1.0, w - LEFT_PAD - RIGHT_PAD);
        var desiredTicks = Math.Max(2, (int)(usable / 70.0));
        var rawStep = _duration / desiredTicks;
        var step = ChooseNiceStep(rawStep);

        for (var t = 0.0f; t <= _duration + step * 0.001f; t += step)
        {
            var clampedT = MathF.Min(t, _duration);
            var x = TimeToX(clampedT);
            context.DrawLine(s_gridPen, new Point(x, RULER_HEIGHT), new Point(x, h));
            context.DrawLine(s_borderPen, new Point(x, RULER_HEIGHT - 6), new Point(x, RULER_HEIGHT));

            var label = new FormattedText($"{clampedT:0.##}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.0, s_tickTextBrush);
            context.DrawText(label, new Point(Math.Min(x + 3.0, w - label.Width - 4.0), 5.0));
        }

        // Render notify markers (instant diamonds and state-window bars).
        for (var i = 0; i < _notifies.Count; i++)
        {
            var n = _notifies[i];
            var isSelected = i == _selectedNotifyIndex;
            var laneY = LANE_TOP + (i % 3) * 24.0;
            var x0 = TimeToX(n.Time);

            if (n.Duration > 1e-4f)
            {
                var x1 = TimeToX(MathF.Min(_duration, n.Time + n.Duration));
                var barRect = new Rect(x0, laneY, Math.Max(6.0, x1 - x0), 18.0);
                context.FillRectangle(s_windowBrush, barRect, 3.0f);
                context.DrawRectangle(isSelected ? s_selectedPen : s_windowPen, barRect, 3.0f);

                var label = new FormattedText(n.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.0, s_labelBrush);
                context.DrawText(label, new Point(x0 + 4.0, laneY + 2.0));
            }
            else
            {
                var cy = laneY + 9.0;
                var r = isSelected ? 7.0 : 6.0;
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(x0, cy - r), true);
                    gc.LineTo(new Point(x0 + r, cy));
                    gc.LineTo(new Point(x0, cy + r));
                    gc.LineTo(new Point(x0 - r, cy));
                    gc.EndFigure(true);
                }

                context.DrawGeometry(isSelected ? s_instantSelectedBrush : s_instantBrush, isSelected ? s_selectedPen : null, geo);
                var label = new FormattedText(n.Name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_monoTypeface, 10.0, s_labelBrush);
                context.DrawText(label, new Point(x0 + r + 4.0, cy - 6.0));
            }
        }

        // Playhead vertical line + ruler handle triangle.
        var px = TimeToX(_playheadTime);
        context.DrawLine(s_playheadPen, new Point(px, 0), new Point(px, h));
        var headGeo = new StreamGeometry();
        using (var gc = headGeo.Open())
        {
            gc.BeginFigure(new Point(px - 6.0, 0), true);
            gc.LineTo(new Point(px + 6.0, 0));
            gc.LineTo(new Point(px, 10.0));
            gc.EndFigure(true);
        }
        context.DrawGeometry(s_playheadFill, null, headGeo);

        context.DrawRectangle(s_borderPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0));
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
            var laneY = LANE_TOP + (i % 3) * 24.0;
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
