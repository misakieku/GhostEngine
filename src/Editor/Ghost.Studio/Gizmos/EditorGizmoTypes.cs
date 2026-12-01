using Ghost.Editor.Core.Gizmos;
using Ghost.Entities;
using Hexa.NET.ImGui;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Studio.Gizmos;

/// <summary>
/// Immediate-mode gizmo drawing surface backed by the Scene Viewport <see cref="ImDrawListPtr"/>.
/// Collects projected billboard icon hit circles each frame so viewport click picking resolves them cleanly before GPU picking.
/// </summary>
internal sealed class EditorGizmoContext : IGizmoCanvas
{
    private readonly struct PickableIconHit
    {
        public readonly Entity Entity;
        public readonly Vector2 ScreenPos;
        public readonly float RadiusPx;
        public readonly float NdcDepth;

        public PickableIconHit(Entity entity, Vector2 screenPos, float radiusPx, float ndcDepth)
        {
            Entity = entity;
            ScreenPos = screenPos;
            RadiusPx = radiusPx;
            NdcDepth = ndcDepth;
        }
    }

    private readonly List<PickableIconHit> _pickableIcons = new(64);
    private ImDrawListPtr _drawList;
    private Vector2 _viewportOrigin;
    private Vector2 _viewportSize;
    private float4x4 _viewProj;
    private float _dpiScale = 1.0f;

    public float3 CameraPosition { get; private set; }
    public float3 CameraForward { get; private set; }

    public void BeginFrame(ImDrawListPtr drawList, Vector2 viewportOrigin, Vector2 viewportSize, in float4x4 viewMtx, in float4x4 projMtx, float dpiScale)
    {
        _drawList = drawList;
        _viewportOrigin = viewportOrigin;
        _viewportSize = viewportSize;
        _viewProj = math.mul(projMtx, viewMtx);
        _dpiScale = MathF.Max(1.0f, dpiScale);

        var camWorld = math.inverse(viewMtx);
        CameraPosition = camWorld.c3.xyz;
        CameraForward = math.normalizesafe(camWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
        _pickableIcons.Clear();
    }

    public float GetWorldScale(float3 worldPos, float screenFactor = 0.14f, float minScale = 0.75f)
    {
        var dist = math.length(worldPos - CameraPosition);
        return MathF.Max(minScale, dist * screenFactor);
    }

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

        screenPos = new Vector2(_viewportOrigin.X + (ndcX * 0.5f + 0.5f) * _viewportSize.X, _viewportOrigin.Y + (0.5f - ndcY * 0.5f) * _viewportSize.Y);
        return true;
    }

    public void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, Vector4 iconColor, Vector4 bgColor, Vector4 borderColor, bool isSelected, float radiusPx = 20.0f)
    {
        DrawIcon(entity, worldPos, iconGlyph, GizmoThemeColors.PackAbgr(iconColor), GizmoThemeColors.PackAbgr(bgColor), GizmoThemeColors.PackAbgr(borderColor), isSelected, radiusPx);
    }

    public void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, uint iconColor, uint bgColor, uint borderColor, bool isSelected, float radiusPx = 20.0f)
    {
        if (!TryWorldToScreen(worldPos, out var screenPos, out var ndcDepth))
        {
            return;
        }

        var scaledRadius = radiusPx * _dpiScale;
        if (screenPos.X + scaledRadius < _viewportOrigin.X || screenPos.X - scaledRadius > _viewportOrigin.X + _viewportSize.X || screenPos.Y + scaledRadius < _viewportOrigin.Y || screenPos.Y - scaledRadius > _viewportOrigin.Y + _viewportSize.Y)
        {
            return;
        }

        _pickableIcons.Add(new PickableIconHit(entity, screenPos, scaledRadius, ndcDepth));

        _drawList.AddCircleFilled(screenPos, scaledRadius + 1.5f * _dpiScale, 0x80000000u, 24);
        _drawList.AddCircleFilled(screenPos, scaledRadius, bgColor, 24);
        _drawList.AddCircle(screenPos, scaledRadius, borderColor, 24, (isSelected ? 2.5f : 1.25f) * _dpiScale);

        var font = ImGui.GetFont();
        var fontSize = scaledRadius * 1.25f;
        ImGui.PushFont(font, fontSize);
        var textSize = ImGui.CalcTextSize(iconGlyph);
        var textPos = new Vector2(screenPos.X - textSize.X * 0.5f, screenPos.Y - textSize.Y * 0.5f);
        _drawList.AddText(textPos, iconColor, iconGlyph);
        ImGui.PopFont();
    }

    public void DrawLine(float3 worldA, float3 worldB, Vector4 color, float thickness = 1.5f)
    {
        DrawLine(worldA, worldB, GizmoThemeColors.PackAbgr(color), thickness);
    }

    public void DrawLine(float3 worldA, float3 worldB, uint color, float thickness = 1.5f)
    {
        var clipA = math.mul(_viewProj, new float4(worldA, 1.0f));
        var clipB = math.mul(_viewProj, new float4(worldB, 1.0f));

        const float nearW = 1e-3f;
        if (clipA.w < nearW && clipB.w < nearW)
        {
            return;
        }

        if (clipA.w < nearW)
        {
            var t = (nearW - clipA.w) / (clipB.w - clipA.w);
            clipA = math.lerp(clipA, clipB, t);
        }
        else if (clipB.w < nearW)
        {
            var t = (nearW - clipB.w) / (clipA.w - clipB.w);
            clipB = math.lerp(clipB, clipA, t);
        }

        var screenA = ClipToScreen(clipA);
        var screenB = ClipToScreen(clipB);
        _drawList.AddLine(screenA, screenB, color, thickness * _dpiScale);
    }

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

    public void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, Vector4 color, int segments = 28, float thickness = 1.5f)
    {
        DrawWireCircle(center, axisU, axisV, radius, GizmoThemeColors.PackAbgr(color), segments, thickness);
    }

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

    public void DrawWireSphere(float3 center, float radius, Vector4 color, int segments = 24, float thickness = 1.5f)
    {
        DrawWireSphere(center, radius, GizmoThemeColors.PackAbgr(color), segments, thickness);
    }

    public void DrawWireSphere(float3 center, float radius, uint color, int segments = 24, float thickness = 1.5f)
    {
        DrawWireCircle(center, new float3(1.0f, 0.0f, 0.0f), new float3(0.0f, 1.0f, 0.0f), radius, color, segments, thickness);
        DrawWireCircle(center, new float3(1.0f, 0.0f, 0.0f), new float3(0.0f, 0.0f, 1.0f), radius, color, segments, thickness);
        DrawWireCircle(center, new float3(0.0f, 1.0f, 0.0f), new float3(0.0f, 0.0f, 1.0f), radius, color, segments, thickness);
    }

    public void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, Vector4 color, float thickness = 1.5f)
    {
        DrawWireBox(in localToWorld, halfExtents, GizmoThemeColors.PackAbgr(color), thickness);
    }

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

    public bool TryHitTestIcon(Vector2 mouseScreenPos, out Entity hitEntity)
    {
        hitEntity = Entity.Invalid;
        var bestDepth = float.MaxValue;

        for (var i = 0; i < _pickableIcons.Count; i++)
        {
            var hit = _pickableIcons[i];
            var dx = mouseScreenPos.X - hit.ScreenPos.X;
            var dy = mouseScreenPos.Y - hit.ScreenPos.Y;
            if (dx * dx + dy * dy <= hit.RadiusPx * hit.RadiusPx && hit.NdcDepth < bestDepth)
            {
                bestDepth = hit.NdcDepth;
                hitEntity = hit.Entity;
            }
        }

        return hitEntity.IsValid;
    }

    private Vector2 ClipToScreen(float4 clip)
    {
        var invW = 1.0f / clip.w;
        var ndcX = clip.x * invW;
        var ndcY = clip.y * invW;
        return new Vector2(_viewportOrigin.X + (ndcX * 0.5f + 0.5f) * _viewportSize.X, _viewportOrigin.Y + (0.5f - ndcY * 0.5f) * _viewportSize.Y);
    }
}
