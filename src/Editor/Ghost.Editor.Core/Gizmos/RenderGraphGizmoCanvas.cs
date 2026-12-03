using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// RenderGraph-backed <see cref="IGizmoCanvas"/> implementation that emits 3D gizmo lines into <see cref="GhostRenderPayload"/>
/// and collects projected icon badges for Avalonia overlay rendering and click hit-testing.
/// </summary>
public sealed class RenderGraphGizmoCanvas : IGizmoCanvas
{
    private readonly struct PickableIconHit
    {
        public readonly Entity Entity;
        public readonly Vector2 ScreenPosPx;
        public readonly float RadiusPx;
        public readonly float SortDepth;

        public PickableIconHit(Entity entity, Vector2 screenPosPx, float radiusPx, float sortDepth)
        {
            Entity = entity;
            ScreenPosPx = screenPosPx;
            RadiusPx = radiusPx;
            SortDepth = sortDepth;
        }
    }

    private readonly List<GizmoIconOverlay> _iconOverlays = new(64);
    private readonly List<PickableIconHit> _pickableIcons = new(64);

    private GhostRenderPayload? _payload;
    private float4x4 _viewProj;
    private float2 _viewportSizePx = new float2(1.0f, 1.0f);
    private float _dpiScale = 1.0f;
    private bool _isReversedZ;

    /// <summary>
    /// Gets the camera world position extracted from the view matrix on the current frame.
    /// </summary>
    public float3 CameraPosition { get; private set; }

    /// <summary>
    /// Gets the camera world forward vector extracted from the view matrix on the current frame.
    /// </summary>
    public float3 CameraForward { get; private set; }

    /// <summary>
    /// Gets the projected icon badge descriptors collected during the current frame.
    /// </summary>
    public IReadOnlyList<GizmoIconOverlay> IconOverlays => _iconOverlays;

    /// <summary>
    /// Resets per-frame icon buffers and caches the camera view-projection state for gizmo submission.
    /// </summary>
    public void BeginFrame(GhostRenderPayload? payload, in float4x4 viewMatrix, in float4x4 projMatrix, float2 viewportSizePx, float dpiScale)
    {
        _payload = payload;
        _viewportSizePx = new float2(MathF.Max(1.0f, viewportSizePx.x), MathF.Max(1.0f, viewportSizePx.y));
        _dpiScale = MathF.Max(1.0f, dpiScale);
        _viewProj = math.mul(projMatrix, viewMatrix);
        _isReversedZ = projMatrix.c2.z <= 0.0f && projMatrix.c3.z > 0.0f;

        var camWorld = math.inverse(viewMatrix);
        CameraPosition = camWorld.c3.xyz;
        CameraForward = math.normalizesafe(camWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));

        _iconOverlays.Clear();
        _pickableIcons.Clear();
    }

    /// <summary>
    /// Computes a distance-proportional world scale factor for screen-consistent gizmo sizing.
    /// </summary>
    public float GetWorldScale(float3 worldPos, float screenFactor = 0.14f, float minScale = 0.75f)
    {
        var dist = math.length(worldPos - CameraPosition);
        return MathF.Max(minScale, dist * screenFactor);
    }

    /// <summary>
    /// Projects a world-space position into viewport-local pixel coordinates and normalized device depth.
    /// </summary>
    public bool TryWorldToScreen(float3 worldPos, out Vector2 screenPos, out float ndcDepth)
    {
        var clip = math.mul(_viewProj, new float4(worldPos, 1.0f));
        if (clip.w <= 1e-4f)
        {
            screenPos = default;
            ndcDepth = 0.0f;
            return false;
        }

        var invW = 1.0f / clip.w;
        var ndcX = clip.x * invW;
        var ndcY = clip.y * invW;
        ndcDepth = clip.z * invW;

        if (ndcDepth < 0.0f || ndcDepth > 1.0f)
        {
            screenPos = default;
            return false;
        }

        screenPos = new Vector2((ndcX * 0.5f + 0.5f) * _viewportSizePx.x, (0.5f - ndcY * 0.5f) * _viewportSizePx.y);
        return true;
    }

    /// <summary>
    /// Projects and records an entity icon badge for overlay rendering and click hit-testing.
    /// </summary>
    public void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, Vector4 iconColor, Vector4 bgColor, Vector4 borderColor, bool isSelected, float radiusPx = 20.0f)
    {
        DrawIcon(entity, worldPos, iconGlyph, GizmoThemeColors.PackAbgr(iconColor), GizmoThemeColors.PackAbgr(bgColor), GizmoThemeColors.PackAbgr(borderColor), isSelected, radiusPx);
    }

    /// <summary>
    /// Projects and records an entity icon badge for overlay rendering and click hit-testing.
    /// </summary>
    public void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, uint iconColor, uint bgColor, uint borderColor, bool isSelected, float radiusPx = 20.0f)
    {
        if (!TryWorldToScreen(worldPos, out var screenPos, out var ndcDepth))
        {
            return;
        }

        var scaledRadius = radiusPx * _dpiScale;
        if (screenPos.X + scaledRadius < 0.0f || screenPos.X - scaledRadius > _viewportSizePx.x || screenPos.Y + scaledRadius < 0.0f || screenPos.Y - scaledRadius > _viewportSizePx.y)
        {
            return;
        }

        var sortDepth = _isReversedZ ? (1.0f - ndcDepth) : ndcDepth;
        _pickableIcons.Add(new PickableIconHit(entity, screenPos, scaledRadius, sortDepth));
        _iconOverlays.Add(new GizmoIconOverlay
        {
            Entity = entity,
            ScreenPosPx = screenPos,
            RadiusPx = scaledRadius,
            Glyph = iconGlyph,
            IconColorRgba = iconColor,
            BgColorRgba = bgColor,
            BorderColorRgba = borderColor,
            IsSelected = isSelected,
        });
    }

    /// <summary>
    /// Submits a world-space depth-tested gizmo line segment with occluded X-ray dimming.
    /// </summary>
    public void DrawLine(float3 worldA, float3 worldB, Vector4 color, float thickness = 1.5f)
    {
        DrawLine(worldA, worldB, GizmoThemeColors.PackAbgr(color), thickness);
    }

    /// <summary>
    /// Submits a world-space depth-tested gizmo line segment with occluded X-ray dimming.
    /// </summary>
    public void DrawLine(float3 worldA, float3 worldB, uint color, float thickness = 1.5f)
    {
#if GHOST_EDITOR
        _payload?.AddGizmoLine(worldA, worldB, color, thickness * _dpiScale, overlay: false, occludedXRay: true);
#endif
    }

    /// <summary>
    /// Draws a 3D wireframe arrow from <paramref name="worldStart"/> to <paramref name="worldEnd"/>.
    /// </summary>
    public void DrawArrow(float3 worldStart, float3 worldEnd, float3 orthoHint, Vector4 color, float headLength = 0.0f, float thickness = 1.75f)
    {
        var packed = GizmoThemeColors.PackAbgr(color);
        DrawLine(worldStart, worldEnd, packed, thickness);

        var delta = worldEnd - worldStart;
        var len = math.length(delta);
        if (len < 1e-4f)
        {
            return;
        }

        var dir = delta / len;
        var resolvedHead = headLength > 0.0f ? headLength : len * 0.16f;
        var wingRadius = resolvedHead * 0.4f;

        var hint = MathF.Abs(math.dot(dir, orthoHint)) > 0.95f ? new float3(1.0f, 0.0f, 0.0f) : orthoHint;
        if (MathF.Abs(math.dot(dir, hint)) > 0.95f)
        {
            hint = new float3(0.0f, 1.0f, 0.0f);
        }

        var sideA = math.normalize(math.cross(dir, hint));
        var sideB = math.normalize(math.cross(dir, sideA));
        var headBase = worldEnd - dir * resolvedHead;

        DrawLine(worldEnd, headBase + sideA * wingRadius, packed, thickness);
        DrawLine(worldEnd, headBase - sideA * wingRadius, packed, thickness);
        DrawLine(worldEnd, headBase + sideB * wingRadius, packed, thickness);
        DrawLine(worldEnd, headBase - sideB * wingRadius, packed, thickness);
    }

    /// <summary>
    /// Draws a 3D wireframe circle spanned by <paramref name="axisU"/> and <paramref name="axisV"/>.
    /// </summary>
    public void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, Vector4 color, int segments = 28, float thickness = 1.5f)
    {
        DrawWireCircle(center, axisU, axisV, radius, GizmoThemeColors.PackAbgr(color), segments, thickness);
    }

    /// <summary>
    /// Draws a 3D wireframe circle spanned by <paramref name="axisU"/> and <paramref name="axisV"/>.
    /// </summary>
    public void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, uint color, int segments = 28, float thickness = 1.5f)
    {
        var step = MathF.PI * 2.0f / segments;
        var prev = center + axisU * radius;
        for (var i = 1; i <= segments; i++)
        {
            var angle = i * step;
            var next = center + (axisU * MathF.Cos(angle) + axisV * MathF.Sin(angle)) * radius;
            DrawLine(prev, next, color, thickness);
            prev = next;
        }
    }

    /// <summary>
    /// Draws three orthogonal 3D wireframe rings representing a sphere.
    /// </summary>
    public void DrawWireSphere(float3 center, float radius, Vector4 color, int segments = 24, float thickness = 1.5f)
    {
        DrawWireSphere(center, radius, GizmoThemeColors.PackAbgr(color), segments, thickness);
    }

    /// <summary>
    /// Draws three orthogonal 3D wireframe rings representing a sphere.
    /// </summary>
    public void DrawWireSphere(float3 center, float radius, uint color, int segments = 24, float thickness = 1.5f)
    {
        DrawWireCircle(center, new float3(1.0f, 0.0f, 0.0f), new float3(0.0f, 1.0f, 0.0f), radius, color, segments, thickness);
        DrawWireCircle(center, new float3(1.0f, 0.0f, 0.0f), new float3(0.0f, 0.0f, 1.0f), radius, color, segments, thickness);
        DrawWireCircle(center, new float3(0.0f, 1.0f, 0.0f), new float3(0.0f, 0.0f, 1.0f), radius, color, segments, thickness);
    }

    /// <summary>
    /// Draws an oriented 3D wireframe box from <paramref name="localToWorld"/> and <paramref name="halfExtents"/>.
    /// </summary>
    public void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, Vector4 color, float thickness = 1.5f)
    {
        DrawWireBox(in localToWorld, halfExtents, GizmoThemeColors.PackAbgr(color), thickness);
    }

    /// <summary>
    /// Draws an oriented 3D wireframe box from <paramref name="localToWorld"/> and <paramref name="halfExtents"/>.
    /// </summary>
    public void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, uint color, float thickness = 1.5f)
    {
        var rx = localToWorld.c0.xyz * halfExtents.x;
        var uy = localToWorld.c1.xyz * halfExtents.y;
        var fz = localToWorld.c2.xyz * halfExtents.z;
        var c = localToWorld.c3.xyz;

        var p000 = c - rx - uy - fz;
        var p100 = c + rx - uy - fz;
        var p110 = c + rx + uy - fz;
        var p010 = c - rx + uy - fz;
        var p001 = c - rx - uy + fz;
        var p101 = c + rx - uy + fz;
        var p111 = c + rx + uy + fz;
        var p011 = c - rx + uy + fz;

        DrawLine(p000, p100, color, thickness);
        DrawLine(p100, p110, color, thickness);
        DrawLine(p110, p010, color, thickness);
        DrawLine(p010, p000, color, thickness);

        DrawLine(p001, p101, color, thickness);
        DrawLine(p101, p111, color, thickness);
        DrawLine(p111, p011, color, thickness);
        DrawLine(p011, p001, color, thickness);

        DrawLine(p000, p001, color, thickness);
        DrawLine(p100, p101, color, thickness);
        DrawLine(p110, p111, color, thickness);
        DrawLine(p010, p011, color, thickness);
    }

    /// <summary>
    /// Hit-tests projected icon badges at <paramref name="mouseLocalPx"/> and returns the closest matching entity.
    /// </summary>
    public bool TryHitTestIcon(Vector2 mouseLocalPx, out Entity hitEntity)
    {
        hitEntity = Entity.Invalid;
        var bestDepth = float.MaxValue;

        for (var i = 0; i < _pickableIcons.Count; i++)
        {
            var hit = _pickableIcons[i];
            var dx = mouseLocalPx.X - hit.ScreenPosPx.X;
            var dy = mouseLocalPx.Y - hit.ScreenPosPx.Y;
            if (dx * dx + dy * dy <= hit.RadiusPx * hit.RadiusPx && hit.SortDepth < bestDepth)
            {
                bestDepth = hit.SortDepth;
                hitEntity = hit.Entity;
            }
        }

        return hitEntity.IsValid;
    }
}
