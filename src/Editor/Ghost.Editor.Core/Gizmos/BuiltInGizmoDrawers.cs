using Ghost.Core;
using Ghost.Editor.Core.Icons;
using Ghost.Engine.Components;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Built-in gizmo drawer for <see cref="DirectionalLight"/> components.
/// </summary>
[CustomGizmo(typeof(DirectionalLight), GizmoCategories.LIGHTS)]
public sealed class DirectionalLightGizmoDrawer : EntityGizmoDrawer<DirectionalLight>
{
    public override string Category => GizmoCategories.LIGHTS;

    protected override void DrawGizmo(EntityManager em, Entity entity, in DirectionalLight light, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        var pos = localToWorld.c3.xyz;
        var tint = new Vector4(Math.Clamp(light.color.x, 0.25f, 1.0f), Math.Clamp(light.color.y, 0.25f, 1.0f), Math.Clamp(light.color.z, 0.25f, 1.0f), 1.0f);
        var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
        var borderCol = isSelected ? tokens.Accent : tokens.BorderSubtle;

        canvas.DrawIcon(entity, pos, EditorIcons.DIRECTIONAL_LIGHT, tint, bgCol, borderCol, isSelected, 22.0f);

        if (isSelected)
        {
            var forward = math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
            var right = math.normalizesafe(localToWorld.c0.xyz, new float3(1.0f, 0.0f, 0.0f));
            var up = math.normalizesafe(localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
            var scale = canvas.GetWorldScale(pos, 0.12f, 0.85f);
            var lineCol = GizmoThemeColors.WithAlpha(tint, 0.92f);

            var discRadius = 0.45f * scale;
            var mainLen = 2.2f * scale;
            var rayOffset = 0.34f * scale;
            var rayLen = 1.65f * scale;
            var headLen = 0.28f * scale;

            canvas.DrawWireCircle(pos, right, up, discRadius, lineCol, 24, 1.75f);
            canvas.DrawArrow(pos, pos + forward * mainLen, up, lineCol, headLen * 1.25f, 2.0f);

            canvas.DrawArrow(pos + right * rayOffset, pos + right * rayOffset + forward * rayLen, up, lineCol, headLen, 1.5f);
            canvas.DrawArrow(pos - right * rayOffset, pos - right * rayOffset + forward * rayLen, up, lineCol, headLen, 1.5f);
            canvas.DrawArrow(pos + up * rayOffset, pos + up * rayOffset + forward * rayLen, right, lineCol, headLen, 1.5f);
            canvas.DrawArrow(pos - up * rayOffset, pos - up * rayOffset + forward * rayLen, right, lineCol, headLen, 1.5f);
        }
    }
}

/// <summary>
/// Built-in gizmo drawer for <see cref="PunctualLight"/> components.
/// </summary>
[CustomGizmo(typeof(PunctualLight), GizmoCategories.LIGHTS)]
public sealed class PunctualLightGizmoDrawer : EntityGizmoDrawer<PunctualLight>
{
    public override string Category => GizmoCategories.LIGHTS;

    protected override void DrawGizmo(EntityManager em, Entity entity, in PunctualLight light, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        var pos = localToWorld.c3.xyz;
        var tint = new Vector4(Math.Clamp(light.color.x, 0.25f, 1.0f), Math.Clamp(light.color.y, 0.25f, 1.0f), Math.Clamp(light.color.z, 0.25f, 1.0f), 1.0f);
        var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
        var borderCol = isSelected ? tokens.Accent : tokens.BorderSubtle;

        canvas.DrawIcon(entity, pos, EditorIcons.PUNCTUAL_LIGHT, tint, bgCol, borderCol, isSelected, 20.0f);

        if (isSelected && light.range > 0.01f)
        {
            var lineCol = GizmoThemeColors.WithAlpha(tint, 0.88f);
            if (light.type == PunctualLightType.Point)
            {
                canvas.DrawWireSphere(pos, light.range, lineCol, 28, 1.5f);
            }
            else
            {
                var forward = math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
                var right = math.normalizesafe(localToWorld.c0.xyz, new float3(1.0f, 0.0f, 0.0f));
                var up = math.normalizesafe(localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
                var coneEnd = pos + forward * light.range;
                var outerRadius = light.range * MathF.Tan(Math.Clamp(light.outerSpotAngle * 0.5f, 0.01f, 1.5f));

                canvas.DrawArrow(pos, coneEnd, up, lineCol, MathF.Min(0.45f, light.range * 0.15f), 1.5f);
                canvas.DrawWireCircle(coneEnd, right, up, outerRadius, lineCol, 28, 1.5f);
                canvas.DrawLine(pos, coneEnd + right * outerRadius, lineCol, 1.5f);
                canvas.DrawLine(pos, coneEnd - right * outerRadius, lineCol, 1.5f);
                canvas.DrawLine(pos, coneEnd + up * outerRadius, lineCol, 1.5f);
                canvas.DrawLine(pos, coneEnd - up * outerRadius, lineCol, 1.5f);
            }
        }
    }
}

/// <summary>
/// Built-in gizmo drawer for <see cref="Camera"/> components.
/// </summary>
[CustomGizmo(typeof(Camera), GizmoCategories.CAMERAS)]
public sealed class CameraGizmoDrawer : EntityGizmoDrawer<Camera>
{
    public override string Category => GizmoCategories.CAMERAS;

    protected override void DrawGizmo(EntityManager em, Entity entity, in Camera cam, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        var pos = localToWorld.c3.xyz;
        var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
        var borderCol = isSelected ? tokens.AccentHovered : tokens.BorderSubtle;

        canvas.DrawIcon(entity, pos, EditorIcons.CAMERA, tokens.Accent, bgCol, borderCol, isSelected, 20.0f);

        if (isSelected)
        {
            var forward = math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
            var right = math.normalizesafe(localToWorld.c0.xyz, new float3(1.0f, 0.0f, 0.0f));
            var up = math.normalizesafe(localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));

            var nearDist = MathF.Max(0.1f, cam.nearClipPlane);
            var farDist = MathF.Min(MathF.Max(nearDist + 1.0f, cam.farClipPlane), 25.0f);
            var vTan = cam.sensorSize.y / (2.0f * MathF.Max(1.0f, cam.focalLength));
            var hTan = cam.sensorSize.x / (2.0f * MathF.Max(1.0f, cam.focalLength));

            var nc = pos + forward * nearDist;
            var fc = pos + forward * farDist;
            var nh = nearDist * vTan;
            var nw = nearDist * hTan;
            var fh = farDist * vTan;
            var fw = farDist * hTan;

            var n0 = nc - right * nw + up * nh;
            var n1 = nc + right * nw + up * nh;
            var n2 = nc + right * nw - up * nh;
            var n3 = nc - right * nw - up * nh;

            var f0 = fc - right * fw + up * fh;
            var f1 = fc + right * fw + up * fh;
            var f2 = fc + right * fw - up * fh;
            var f3 = fc - right * fw - up * fh;

            var lineCol = GizmoThemeColors.WithAlpha(tokens.Accent, 0.88f);
            canvas.DrawLine(n0, n1, lineCol, 1.5f);
            canvas.DrawLine(n1, n2, lineCol, 1.5f);
            canvas.DrawLine(n2, n3, lineCol, 1.5f);
            canvas.DrawLine(n3, n0, lineCol, 1.5f);

            canvas.DrawLine(f0, f1, lineCol, 1.5f);
            canvas.DrawLine(f1, f2, lineCol, 1.5f);
            canvas.DrawLine(f2, f3, lineCol, 1.5f);
            canvas.DrawLine(f3, f0, lineCol, 1.5f);

            canvas.DrawLine(n0, f0, lineCol, 1.5f);
            canvas.DrawLine(n1, f1, lineCol, 1.5f);
            canvas.DrawLine(n2, f2, lineCol, 1.5f);
            canvas.DrawLine(n3, f3, lineCol, 1.5f);
        }
    }
}

/// <summary>
/// Built-in gizmo drawer for <see cref="RenderVolume"/> components.
/// </summary>
[CustomGizmo(typeof(RenderVolume), GizmoCategories.VOLUMES)]
public sealed class RenderVolumeGizmoDrawer : EntityGizmoDrawer<RenderVolume>
{
    public override string Category => GizmoCategories.VOLUMES;

    protected override void DrawGizmo(EntityManager em, Entity entity, in RenderVolume volume, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        var pos = localToWorld.c3.xyz;
        var tint = GizmoThemeColors.FromRgba(0xB8, 0x8A, 0xE8);
        var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
        var borderCol = isSelected ? tokens.Accent : tokens.BorderSubtle;

        canvas.DrawIcon(entity, pos, EditorIcons.LAYERS, tint, bgCol, borderCol, isSelected, 20.0f);

        if (isSelected && !volume.isGlobal)
        {
            var lineCol = GizmoThemeColors.WithAlpha(tint, 0.88f);
            if (volume.shape == VolumeShape.Box)
            {
                canvas.DrawWireBox(in localToWorld, new float3(0.5f), lineCol, 1.5f);
            }
            else
            {
                var sx = math.length(localToWorld.c0.xyz);
                var sy = math.length(localToWorld.c1.xyz);
                var sz = math.length(localToWorld.c2.xyz);
                var radius = MathF.Max(0.1f, MathF.Max(sx, MathF.Max(sy, sz)) * 0.5f);
                canvas.DrawWireSphere(pos, radius, lineCol, 28, 1.5f);
            }
        }
    }
}
