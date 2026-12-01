using Ghost.Core;
using Ghost.Editor.Core.Gizmos;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Ghost.Studio.Gizmos;
using Ghost.Studio.Rendering;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Editor.Test;

[TestClass]
public class EditorGizmoAndPickingTests
{
    [HierarchyIcon("★", 0x33, 0xCC, 0x66, 255, priority: 50)]
    [GizmoIcon("★", 0x33, 0xCC, 0x66, 255, category: "Gameplay", radiusPx: 24.0f)]
    private struct CustomGameplayMarker : IComponentData
    {
        public float range;
    }

    private struct LowPriorityTag : IComponentData
    {
    }

    private sealed class RecordingGizmoCanvas : IGizmoCanvas
    {
        public int IconDrawCount { get; private set; }
        public string? LastIconGlyph { get; private set; }
        public float LastRadiusPx { get; private set; }

        public float3 CameraPosition => float3.zero;
        public float3 CameraForward => new float3(0.0f, 0.0f, 1.0f);
        public float GetWorldScale(float3 worldPos, float screenFactor = 0.14f, float minScale = 0.75f) => 1.0f;
        public bool TryWorldToScreen(float3 worldPos, out Vector2 screenPos, out float ndcDepth) { screenPos = Vector2.Zero; ndcDepth = 0.5f; return true; }
        public void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, Vector4 iconColor, Vector4 bgColor, Vector4 borderColor, bool isSelected, float radiusPx = 20.0f) { IconDrawCount++; LastIconGlyph = iconGlyph; LastRadiusPx = radiusPx; }
        public void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, uint iconColor, uint bgColor, uint borderColor, bool isSelected, float radiusPx = 20.0f) { IconDrawCount++; LastIconGlyph = iconGlyph; LastRadiusPx = radiusPx; }
        public void DrawLine(float3 worldA, float3 worldB, Vector4 color, float thickness = 1.5f) { }
        public void DrawLine(float3 worldA, float3 worldB, uint color, float thickness = 1.5f) { }
        public void DrawArrow(float3 worldStart, float3 worldEnd, float3 orthoHint, Vector4 color, float headLength = 0.0f, float thickness = 1.75f) { }
        public void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, Vector4 color, int segments = 28, float thickness = 1.5f) { }
        public void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, uint color, int segments = 28, float thickness = 1.5f) { }
        public void DrawWireSphere(float3 center, float radius, Vector4 color, int segments = 24, float thickness = 1.5f) { }
        public void DrawWireSphere(float3 center, float radius, uint color, int segments = 24, float thickness = 1.5f) { }
        public void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, Vector4 color, float thickness = 1.5f) { }
        public void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, uint color, float thickness = 1.5f) { }
    }
    [TestMethod]
    public void EditorGizmoContext_ProjectsAndHitTestsWorldOrigin()
    {
        var cam = EditorCamera.Default;
        var view = math.inverse(cam.localToWorld);

        var aspect = 1280.0f / 720.0f;
        var vfov = 2.0f * math.atan(cam.camera.sensorSize.y / (2.0f * cam.camera.focalLength));
        var m11 = 1.0f / math.tan(vfov * 0.5f);
        var m00 = m11 / aspect;
        var near = MathF.Max(0.05f, cam.camera.nearClipPlane);
        var far = MathF.Max(near + 1.0f, cam.camera.farClipPlane);
        var m22 = far / (far - near);
        var m23 = -(far * near) / (far - near);

        var proj = new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 1.0f, 0.0f);

        var ctx = new EditorGizmoContext();
        ctx.BeginFrame(default, new Vector2(100.0f, 50.0f), new Vector2(1280.0f, 720.0f), in view, in proj, 1.0f);

        var projected = ctx.TryWorldToScreen(float3.zero, out var screenPos, out var ndcDepth);
        Assert.IsTrue(projected, $"Expected origin to project inside frustum, got screenPos={screenPos}, depth={ndcDepth}");
        Assert.AreEqual(100.0f + 640.0f, screenPos.X, 1.5f);
        Assert.AreEqual(50.0f + 360.0f, screenPos.Y, 1.5f);
    }

    [TestMethod]
    public void EditorGizmoContext_ProjectsRotatedAxisMatchingImGuizmoLayout()
    {
        var camPos = new float3(2.8f, 2.0f, -4.5f);
        var rotY = quaternion.AxisAngle(new float3(0.0f, 1.0f, 0.0f), 0.55f);
        var rotX = quaternion.AxisAngle(new float3(1.0f, 0.0f, 0.0f), 0.35f);
        var camRot = math.mul(rotY, rotX);
        var view = math.inverse(MathUtility.TRS(camPos, camRot, new float3(1.0f)));

        var aspect = 1280.0f / 720.0f;
        var vfov = 2.0f * math.atan(24.0f / (2.0f * 24.0f));
        var m11 = 1.0f / math.tan(vfov * 0.5f);
        var m00 = m11 / aspect;
        var near = 0.05f;
        var far = 1000.0f;
        var m22 = far / (far - near);
        var m23 = -(far * near) / (far - near);
        var proj = new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 1.0f, 0.0f);

        var objPos = new float3(0.5f, 1.2f, 1.0f);
        var objRot = quaternion.EulerXYZ(new float3(0.4f, 0.8f, 0.2f));
        var objLtw = MathUtility.TRS(objPos, objRot, new float3(1.0f));
        var forwardEnd = objLtw.c3.xyz + math.normalize(objLtw.c2.xyz) * 1.5f;

        var ctx = new EditorGizmoContext();
        ctx.BeginFrame(default, Vector2.Zero, new Vector2(1280.0f, 720.0f), in view, in proj, 1.0f);
        Assert.IsTrue(ctx.TryWorldToScreen(forwardEnd, out var gizmoScreen, out _));

        // ImGuizmo uses row-major Matrix4x4 bitcast from column-major float4x4 (v_row * View * Proj)
        var viewNum = System.Runtime.CompilerServices.Unsafe.BitCast<float4x4, Matrix4x4>(view);
        var projNum = System.Runtime.CompilerServices.Unsafe.BitCast<float4x4, Matrix4x4>(proj);
        var clipRow = Vector4.Transform(Vector4.Transform(new Vector4(forwardEnd.x, forwardEnd.y, forwardEnd.z, 1.0f), viewNum), projNum);
        var expectedScreen = new Vector2(
            (clipRow.X / clipRow.W * 0.5f + 0.5f) * 1280.0f,
            (0.5f - clipRow.Y / clipRow.W * 0.5f) * 720.0f);

        Assert.AreEqual(expectedScreen.X, gizmoScreen.X, 0.01f);
        Assert.AreEqual(expectedScreen.Y, gizmoScreen.Y, 0.01f);
    }

    [TestMethod]
    public void HierarchyVisualRegistry_ResolvesAttributeAndPriorityWithoutIfChains()
    {
        var registry = new HierarchyVisualRegistry();
        registry.SetDefaultEntityGlyph("E");
        registry.RegisterAssembly(typeof(EditorGizmoAndPickingTests).Assembly);
        registry.RegisterComponent<LowPriorityTag>("L", HierarchyThemeColors.FromRgba(0xAA, 0xAA, 0xAA), priority: 5);

        var comps = new List<ComponentNode>(2);
        var entityNode = new EntityNode(1, "Marker", comps);
        comps.Add(new ComponentNode("LowPriorityTag", typeof(LowPriorityTag), entityNode, Array.Empty<PropertyNode>()));
        comps.Add(new ComponentNode("CustomGameplayMarker", typeof(CustomGameplayMarker), entityNode, Array.Empty<PropertyNode>()));

        var theme = new HierarchyThemeColors(Vector4.One, Vector4.One, Vector4.One, Vector4.One, Vector4.One, Vector4.One);
        var visual = registry.Resolve(entityNode, in theme);

        Assert.AreEqual("★", visual.IconGlyph);
        Assert.AreEqual(0x33 / 255.0f, visual.IconColor.X, 0.01f);
        Assert.AreEqual(0xCC / 255.0f, visual.IconColor.Y, 0.01f);
        Assert.AreEqual(0x66 / 255.0f, visual.IconColor.Z, 0.01f);
    }

    [TestMethod]
    public void EditorGizmoRegistry_DiscoversCustomAttributesAndDispatchesPerComponent()
    {
        var registry = new EditorGizmoRegistry();
        registry.RegisterAssembly(typeof(EditorGizmoAndPickingTests).Assembly);

        var categories = registry.GetCategories();
        Assert.IsTrue(categories.Contains("Gameplay"));

        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 16);
        var em = world.EntityManager;
        var entity = em.CreateEntity(
            new CustomGameplayMarker { range = 4.0f },
            new LocalToWorld { matrix = float4x4.identity });

        var comps = new List<ComponentNode>(2);
        var node = new EntityNode(1, "Marker", comps) { EcsEntity = entity };
        comps.Add(new ComponentNode("CustomGameplayMarker", typeof(CustomGameplayMarker), node, Array.Empty<PropertyNode>()));
        comps.Add(new ComponentNode("LocalToWorld", typeof(LocalToWorld), node, Array.Empty<PropertyNode>()));

        var canvas = new RecordingGizmoCanvas();
        var tokens = new GizmoThemeColors(Vector4.One, Vector4.One, Vector4.One, Vector4.One, Vector4.One, Vector4.One);
        var entities = new List<EntityNode>(1);
        entities.Add(node);

        registry.DrawForEntities(em, entities, category => category == "Gameplay", Entity.Invalid, canvas, in tokens);

        Assert.AreEqual(1, canvas.IconDrawCount);
        Assert.AreEqual("★", canvas.LastIconGlyph);
        Assert.AreEqual(24.0f, canvas.LastRadiusPx, 0.01f);
    }
}
