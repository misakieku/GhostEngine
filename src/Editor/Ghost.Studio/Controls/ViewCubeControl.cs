using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Globalization;

namespace Ghost.Studio.Controls;

/// <summary>
/// Interactive 78x78 DIP 3D ViewCube overlay rendered in the top-right corner of the Scene Viewport.
/// Displays camera orientation in left-handed coordinates (+X Right, +Y Top, +Z Front) and snaps
/// the camera to cardinal axes when a visible face is clicked.
/// </summary>
public sealed class ViewCubeControl : Control
{
    private const float CUBE_SIZE_DIP = 78.0f;
    private const float PROJECTION_DISTANCE = 4.5f;
    private const float PROJECTION_SCALE = 17.5f;
    private const float ORIENTATION_EPSILON = 1e-3f;
    private const float TOP_BOTTOM_PITCH_RAD = 89.0f * (MathF.PI / 180.0f);

    private readonly struct CubeFaceDef
    {
        public readonly string Label;
        public readonly float3 Normal;
        public readonly float3 V0;
        public readonly float3 V1;
        public readonly float3 V2;
        public readonly float3 V3;
        public readonly Color BaseColor;
        public readonly float TargetYaw;
        public readonly float TargetPitch;
        public readonly bool PreserveYaw;

        public CubeFaceDef(string label, float3 normal, float3 v0, float3 v1, float3 v2, float3 v3, Color baseColor, float targetYaw, float targetPitch, bool preserveYaw = false)
        {
            Label = label;
            Normal = normal;
            V0 = v0;
            V1 = v1;
            V2 = v2;
            V3 = v3;
            BaseColor = baseColor;
            TargetYaw = targetYaw;
            TargetPitch = targetPitch;
            PreserveYaw = preserveYaw;
        }
    }

    private struct ProjectedFace
    {
        public int FaceIndex;
        public float Depth;
        public float Facing;
        public Point P0;
        public Point P1;
        public Point P2;
        public Point P3;
        public Point Center;
    }

    private static readonly CubeFaceDef[] s_faces = new CubeFaceDef[]
    {
        new("R", new float3(1.0f, 0.0f, 0.0f), new float3(1.0f, -1.0f, -1.0f), new float3(1.0f, 1.0f, -1.0f), new float3(1.0f, 1.0f, 1.0f), new float3(1.0f, -1.0f, 1.0f), Color.FromRgb(208, 68, 68), -MathF.PI * 0.5f, 0.0f),
        new("L", new float3(-1.0f, 0.0f, 0.0f), new float3(-1.0f, -1.0f, 1.0f), new float3(-1.0f, 1.0f, 1.0f), new float3(-1.0f, 1.0f, -1.0f), new float3(-1.0f, -1.0f, -1.0f), Color.FromRgb(132, 46, 46), MathF.PI * 0.5f, 0.0f),
        new("T", new float3(0.0f, 1.0f, 0.0f), new float3(-1.0f, 1.0f, -1.0f), new float3(-1.0f, 1.0f, 1.0f), new float3(1.0f, 1.0f, 1.0f), new float3(1.0f, 1.0f, -1.0f), Color.FromRgb(76, 186, 86), 0.0f, TOP_BOTTOM_PITCH_RAD, preserveYaw: true),
        new("B", new float3(0.0f, -1.0f, 0.0f), new float3(-1.0f, -1.0f, 1.0f), new float3(-1.0f, -1.0f, -1.0f), new float3(1.0f, -1.0f, -1.0f), new float3(1.0f, -1.0f, 1.0f), Color.FromRgb(48, 114, 54), 0.0f, -TOP_BOTTOM_PITCH_RAD, preserveYaw: true),
        new("F", new float3(0.0f, 0.0f, 1.0f), new float3(1.0f, -1.0f, 1.0f), new float3(1.0f, 1.0f, 1.0f), new float3(-1.0f, 1.0f, 1.0f), new float3(-1.0f, -1.0f, 1.0f), Color.FromRgb(68, 130, 224), MathF.PI, 0.0f),
        new("Bk", new float3(0.0f, 0.0f, -1.0f), new float3(-1.0f, -1.0f, -1.0f), new float3(-1.0f, 1.0f, -1.0f), new float3(1.0f, 1.0f, -1.0f), new float3(1.0f, -1.0f, -1.0f), Color.FromRgb(42, 80, 142), 0.0f, 0.0f),
    };

    private static readonly IBrush s_backdropBrush = new SolidColorBrush(Color.FromArgb(145, 22, 22, 26));
    private static readonly IPen s_backdropPen = new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 1.0);
    private static readonly IPen s_edgePen = new Pen(new SolidColorBrush(Color.FromArgb(200, 18, 18, 22)), 1.2);
    private static readonly IPen s_hoverEdgePen = new Pen(new SolidColorBrush(Color.FromArgb(245, 255, 255, 255)), 1.6);
    private static readonly IBrush s_labelBrush = Brushes.White;
    private static readonly IBrush s_labelShadowBrush = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));
    private static readonly Typeface s_labelTypeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    private readonly ProjectedFace[] _projectedFaces = new ProjectedFace[6];
    private int _visibleFaceCount;
    private float _yaw;
    private float _pitch;
    private int _hoveredFaceIndex = -1;
    private int _pressedFaceIndex = -1;

    /// <summary>
    /// Raised when a visible face is clicked, passing <c>(targetYaw, targetPitch)</c> in radians.
    /// </summary>
    public event Action<float, float>? SnapOrientationRequested;

    /// <summary>
    /// Initializes a new <see cref="ViewCubeControl"/> sized to 78x78 DIPs.
    /// </summary>
    public ViewCubeControl()
    {
        Width = CUBE_SIZE_DIP;
        Height = CUBE_SIZE_DIP;
        ClipToBounds = true;
    }

    /// <summary>
    /// Updates the displayed camera orientation and requests redraw only when <paramref name="yaw"/> or <paramref name="pitch"/> changed.
    /// </summary>
    public void SetCameraOrientation(float yaw, float pitch)
    {
        if (MathF.Abs(yaw - _yaw) <= ORIENTATION_EPSILON && MathF.Abs(pitch - _pitch) <= ORIENTATION_EPSILON)
        {
            return;
        }

        _yaw = yaw;
        _pitch = pitch;
        UpdateProjectedFaces();
        InvalidateVisual();
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var w = Bounds.Width > 0.0 ? Bounds.Width : CUBE_SIZE_DIP;
        var h = Bounds.Height > 0.0 ? Bounds.Height : CUBE_SIZE_DIP;
        var radius = Math.Min(w, h) * 0.5 - 2.0;
        var center = new Point(w * 0.5, h * 0.5);
        context.DrawEllipse(s_backdropBrush, s_backdropPen, center, radius, radius);

        UpdateProjectedFaces();

        for (var i = 0; i < _visibleFaceCount; i++)
        {
            ref readonly var proj = ref _projectedFaces[i];
            ref readonly var face = ref s_faces[proj.FaceIndex];
            var isHovered = proj.FaceIndex == _hoveredFaceIndex;

            var shade = 0.68f + 0.32f * Math.Clamp(proj.Facing, 0.0f, 1.0f);
            if (isHovered)
            {
                shade = MathF.Min(1.25f, shade + 0.22f);
            }

            var fillColor = ScaleColor(face.BaseColor, shade, isHovered ? (byte)245 : (byte)222);
            var fillBrush = new SolidColorBrush(fillColor);
            var edgePen = isHovered ? s_hoverEdgePen : s_edgePen;

            var geom = new StreamGeometry();
            using (var gc = geom.Open())
            {
                gc.BeginFigure(proj.P0, isFilled: true);
                gc.LineTo(proj.P1);
                gc.LineTo(proj.P2);
                gc.LineTo(proj.P3);
                gc.EndFigure(isClosed: true);
            }

            context.DrawGeometry(fillBrush, edgePen, geom);

            var formatted = new FormattedText(face.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_labelTypeface, 11.0, s_labelBrush);
            var textPos = new Point(proj.Center.X - formatted.Width * 0.5, proj.Center.Y - formatted.Height * 0.5);

            var shadowText = new FormattedText(face.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_labelTypeface, 11.0, s_labelShadowBrush);
            context.DrawText(shadowText, new Point(textPos.X + 0.8, textPos.Y + 0.8));
            context.DrawText(formatted, textPos);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var pos = e.GetPosition(this);
        var hitFace = HitTestFace(pos);
        if (hitFace != _hoveredFaceIndex)
        {
            _hoveredFaceIndex = hitFace;
            Cursor = hitFace >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_hoveredFaceIndex != -1)
        {
            _hoveredFaceIndex = -1;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var point = e.GetCurrentPoint(this);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            _pressedFaceIndex = HitTestFace(point.Position);
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var point = e.GetCurrentPoint(this);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        e.Handled = true;
        var releasedFace = HitTestFace(point.Position);
        var clickedFace = releasedFace >= 0 && releasedFace == _pressedFaceIndex ? releasedFace : -1;
        _pressedFaceIndex = -1;

        if (clickedFace >= 0 && clickedFace < s_faces.Length)
        {
            ref readonly var face = ref s_faces[clickedFace];
            var targetYaw = face.PreserveYaw ? _yaw : face.TargetYaw;
            SnapOrientationRequested?.Invoke(targetYaw, face.TargetPitch);
        }
    }

    private void UpdateProjectedFaces()
    {
        var w = (float)(Bounds.Width > 0.0 ? Bounds.Width : CUBE_SIZE_DIP);
        var h = (float)(Bounds.Height > 0.0 ? Bounds.Height : CUBE_SIZE_DIP);
        var centerX = w * 0.5f;
        var centerY = h * 0.5f;

        var rotY = quaternion.AxisAngle(new float3(0.0f, 1.0f, 0.0f), _yaw);
        var rotX = quaternion.AxisAngle(new float3(1.0f, 0.0f, 0.0f), _pitch);
        var rot = math.mul(rotY, rotX);
        var right = math.mul(rot, new float3(1.0f, 0.0f, 0.0f));
        var up = math.mul(rot, new float3(0.0f, 1.0f, 0.0f));
        var forward = math.mul(rot, new float3(0.0f, 0.0f, 1.0f));

        var count = 0;
        for (var i = 0; i < s_faces.Length; i++)
        {
            ref readonly var face = ref s_faces[i];
            var dotForward = math.dot(face.Normal, forward);
            if (dotForward >= -0.02f)
            {
                continue;
            }

            var p0 = ProjectPoint(in face.V0, in right, in up, in forward, centerX, centerY);
            var p1 = ProjectPoint(in face.V1, in right, in up, in forward, centerX, centerY);
            var p2 = ProjectPoint(in face.V2, in right, in up, in forward, centerX, centerY);
            var p3 = ProjectPoint(in face.V3, in right, in up, in forward, centerX, centerY);
            var c = ProjectPoint(in face.Normal, in right, in up, in forward, centerX, centerY);

            _projectedFaces[count++] = new ProjectedFace
            {
                FaceIndex = i,
                Depth = dotForward,
                Facing = -dotForward,
                P0 = p0,
                P1 = p1,
                P2 = p2,
                P3 = p3,
                Center = c,
            };
        }

        _visibleFaceCount = count;

        // Back-to-front sort: larger Depth (further along camera forward) draws first.
        for (var i = 1; i < _visibleFaceCount; i++)
        {
            var key = _projectedFaces[i];
            var j = i - 1;
            while (j >= 0 && _projectedFaces[j].Depth < key.Depth)
            {
                _projectedFaces[j + 1] = _projectedFaces[j];
                j--;
            }

            _projectedFaces[j + 1] = key;
        }
    }

    private int HitTestFace(Point pos)
    {
        UpdateProjectedFaces();

        // Iterate front-to-back so the closest visible face wins.
        for (var i = _visibleFaceCount - 1; i >= 0; i--)
        {
            ref readonly var face = ref _projectedFaces[i];
            if (IsPointInQuad(pos, face.P0, face.P1, face.P2, face.P3))
            {
                return face.FaceIndex;
            }
        }

        return -1;
    }

    private static Point ProjectPoint(in float3 v, in float3 right, in float3 up, in float3 forward, float centerX, float centerY)
    {
        var cx = math.dot(v, right);
        var cy = math.dot(v, up);
        var cz = math.dot(v, forward);
        var persp = PROJECTION_DISTANCE / MathF.Max(1.0f, PROJECTION_DISTANCE + cz);
        return new Point(centerX + cx * persp * PROJECTION_SCALE, centerY - cy * persp * PROJECTION_SCALE);
    }

    private static bool IsPointInQuad(Point pt, Point p0, Point p1, Point p2, Point p3)
    {
        var d0 = Cross2D(p0, p1, pt);
        var d1 = Cross2D(p1, p2, pt);
        var d2 = Cross2D(p2, p3, pt);
        var d3 = Cross2D(p3, p0, pt);

        var hasNeg = d0 < 0.0 || d1 < 0.0 || d2 < 0.0 || d3 < 0.0;
        var hasPos = d0 > 0.0 || d1 > 0.0 || d2 > 0.0 || d3 > 0.0;
        return !(hasNeg && hasPos);
    }

    private static double Cross2D(Point a, Point b, Point p)
    {
        return (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    }

    private static Color ScaleColor(Color color, float factor, byte alpha)
    {
        var r = (byte)Math.Clamp((int)MathF.Round(color.R * factor), 0, 255);
        var g = (byte)Math.Clamp((int)MathF.Round(color.G * factor), 0, 255);
        var b = (byte)Math.Clamp((int)MathF.Round(color.B * factor), 0, 255);
        return Color.FromArgb(alpha, r, g, b);
    }
}
