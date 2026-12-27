using Ghost.Core;
using Ghost.Editor.Core.Icons;
using Ghost.Engine.Audio;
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
            else if (light.type == PunctualLightType.Spot)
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
            else if (light.type == PunctualLightType.Rectangle)
            {
                var forward = math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
                var right = math.normalizesafe(localToWorld.c0.xyz, new float3(1.0f, 0.0f, 0.0f));
                var up = math.normalizesafe(localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
                var halfW = MathF.Max(light.areaSize.x * 0.5f, 0.001f);
                var halfH = MathF.Max(light.areaSize.y * 0.5f, 0.001f);

                var c0 = pos - right * halfW + up * halfH;
                var c1 = pos + right * halfW + up * halfH;
                var c2 = pos + right * halfW - up * halfH;
                var c3 = pos - right * halfW - up * halfH;

                canvas.DrawLine(c0, c1, lineCol, 1.5f);
                canvas.DrawLine(c1, c2, lineCol, 1.5f);
                canvas.DrawLine(c2, c3, lineCol, 1.5f);
                canvas.DrawLine(c3, c0, lineCol, 1.5f);

                var arrowLen = MathF.Min(light.range, MathF.Max(0.5f, MathF.Max(halfW, halfH)));
                canvas.DrawArrow(pos, pos + forward * arrowLen, up, lineCol, MathF.Min(0.35f, arrowLen * 0.25f), 1.5f);

                var cosDoor = MathF.Cos(Math.Clamp(light.barnDoorAngle, 0.0f, MathF.PI * 0.5f));
                if (cosDoor > 0.017f && light.barnDoorLength > 0.05f)
                {
                    var sinDoor = MathF.Sqrt(MathF.Max(0.0f, 1.0f - cosDoor * cosDoor));
                    var doorZ = cosDoor * light.barnDoorLength;
                    var doorSpread = sinDoor * light.barnDoorLength;
                    var b0 = pos - right * (halfW + doorSpread) + up * (halfH + doorSpread) + forward * doorZ;
                    var b1 = pos + right * (halfW + doorSpread) + up * (halfH + doorSpread) + forward * doorZ;
                    var b2 = pos + right * (halfW + doorSpread) - up * (halfH + doorSpread) + forward * doorZ;
                    var b3 = pos - right * (halfW + doorSpread) - up * (halfH + doorSpread) + forward * doorZ;
                    canvas.DrawLine(c0, b0, lineCol, 1.25f);
                    canvas.DrawLine(c1, b1, lineCol, 1.25f);
                    canvas.DrawLine(c2, b2, lineCol, 1.25f);
                    canvas.DrawLine(c3, b3, lineCol, 1.25f);
                    canvas.DrawLine(b0, b1, lineCol, 1.25f);
                    canvas.DrawLine(b1, b2, lineCol, 1.25f);
                    canvas.DrawLine(b2, b3, lineCol, 1.25f);
                    canvas.DrawLine(b3, b0, lineCol, 1.25f);
                }
            }
            else if (light.type == PunctualLightType.Tube)
            {
                var right = math.normalizesafe(localToWorld.c0.xyz, new float3(1.0f, 0.0f, 0.0f));
                var up = math.normalizesafe(localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
                var forward = math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
                var halfLen = MathF.Max(light.areaSize.x * 0.5f, 0.001f);
                var p0 = pos - right * halfLen;
                var p1 = pos + right * halfLen;

                canvas.DrawLine(p0, p1, lineCol, 2.0f);
                canvas.DrawWireCircle(p0, up, forward, light.range, lineCol, 24, 1.0f);
                canvas.DrawWireCircle(p1, up, forward, light.range, lineCol, 24, 1.0f);
                canvas.DrawLine(p0 + up * light.range, p1 + up * light.range, lineCol, 1.0f);
                canvas.DrawLine(p0 - up * light.range, p1 - up * light.range, lineCol, 1.0f);
                canvas.DrawLine(p0 + forward * light.range, p1 + forward * light.range, lineCol, 1.0f);
                canvas.DrawLine(p0 - forward * light.range, p1 - forward * light.range, lineCol, 1.0f);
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

/// <summary>
/// Built-in gizmo drawer for <see cref="AudioSource"/> components.
/// </summary>
[CustomGizmo(typeof(AudioSource), GizmoCategories.AUDIO)]
public sealed class AudioSourceGizmoDrawer : EntityGizmoDrawer<AudioSource>
{
    public override string Category => GizmoCategories.AUDIO;

    protected override void DrawGizmo(EntityManager em, Entity entity, in AudioSource source, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        var pos = localToWorld.c3.xyz;
        var tint = GizmoThemeColors.FromRgba(0xF5, 0xB8, 0x41);
        var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
        var borderCol = isSelected ? tokens.Accent : tokens.BorderSubtle;

        canvas.DrawIcon(entity, pos, EditorIcons.ASSET_AUDIO, tint, bgCol, borderCol, isSelected, 20.0f);

        if (isSelected && source.spatialMode == AudioSpatialMode.Spatial3D)
        {
            if (source.minDistance > 0.01f)
            {
                canvas.DrawWireSphere(pos, source.minDistance, GizmoThemeColors.WithAlpha(tint, 0.90f), 28, 1.5f);
            }

            if (source.maxDistance > source.minDistance)
            {
                canvas.DrawWireSphere(pos, source.maxDistance, GizmoThemeColors.WithAlpha(tint, 0.38f), 32, 1.25f);
            }
        }
    }
}

/// <summary>
/// Built-in gizmo drawer for <see cref="AudioListener"/> components.
/// </summary>
[CustomGizmo(typeof(AudioListener), GizmoCategories.AUDIO)]
public sealed class AudioListenerGizmoDrawer : EntityGizmoDrawer<AudioListener>
{
    public override string Category => GizmoCategories.AUDIO;

    protected override void DrawGizmo(EntityManager em, Entity entity, in AudioListener listener, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        if (em.HasComponent<Camera>(entity) && !isSelected)
        {
            return;
        }

        var pos = localToWorld.c3.xyz;
        var isEnabled = em.IsEnabled<AudioListener>(entity);
        var tint = isEnabled ? GizmoThemeColors.FromRgba(0x4E, 0xC9, 0xB0) : GizmoThemeColors.FromRgba(0x88, 0x88, 0x88);
        var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
        var borderCol = isSelected ? tokens.Accent : tokens.BorderSubtle;

        canvas.DrawIcon(entity, pos, EditorIcons.ASSET_AUDIO, tint, bgCol, borderCol, isSelected, 18.0f);
    }
}
