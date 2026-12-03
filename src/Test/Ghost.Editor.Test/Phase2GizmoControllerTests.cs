using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Gizmos;
using Ghost.Editor.Core.Rendering;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class Phase2GizmoControllerTests
{
    private static EditorCamera CreateFrontCamera(float3 position)
    {
        var cam = EditorCamera.Default;
        cam.position = position;
        cam.yaw = 0.0f;
        cam.pitch = 0.0f;
        cam.localToWorld = MathUtility.TRS(position, quaternion.identity, new float3(1.0f));
        return cam;
    }

    private static float4x4 BuildProjection(in EditorCamera cam, float width, float height, bool reversedZ)
    {
        var aspect = width / height;
        var vfov = 2.0f * math.atan(cam.camera.sensorSize.y / (2.0f * cam.camera.focalLength));
        var m11 = 1.0f / math.tan(vfov * 0.5f);
        var m00 = m11 / aspect;
        var near = MathF.Max(0.05f, cam.camera.nearClipPlane);
        var far = MathF.Max(near + 1.0f, cam.camera.farClipPlane);

        float m22;
        float m23;
        if (reversedZ)
        {
            m22 = near / (near - far);
            m23 = (far * near) / (far - near);
        }
        else
        {
            m22 = far / (far - near);
            m23 = -(far * near) / (far - near);
        }

        return new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 1.0f, 0.0f);
    }

    private static EntityNode CreateTransformEntityNode(World world, LocalTransform initialTransform, out Entity entity)
    {
        var em = world.EntityManager;
        entity = em.CreateEntity(initialTransform, new LocalToWorld { matrix = initialTransform.ToMatrix() });

        var node = new EntityNode(1, "TestEntity", Array.Empty<ComponentNode>()) { EcsEntity = entity };
        var ltComp = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), node, initialTransform, EditorSyncBridge.Instance);
        var ltwComp = ComponentNodeFactory.CreateComponentNode(typeof(LocalToWorld), node, new LocalToWorld { matrix = initialTransform.ToMatrix() }, EditorSyncBridge.Instance);
        node.Components = new ComponentNode[] { ltComp, ltwComp };
        return node;
    }

    private static GizmoRay RayThroughWorldPoint(float3 cameraPos, float3 worldPoint)
    {
        return new GizmoRay
        {
            Origin = cameraPos,
            Direction = math.normalize(worldPoint - cameraPos),
        };
    }

    [TestMethod]
    public void ScreenPointToRay_CenterPixelMatchesCameraForward()
    {
        var cam = EditorCamera.Default;
        var viewport = new float2(1280.0f, 720.0f);
        var centerRay = TransformGizmoController.ScreenPointToRay(new float2(640.0f, 360.0f), viewport, in cam);

        var expectedForward = math.normalize(cam.localToWorld.c2.xyz);
        Assert.AreEqual(cam.localToWorld.c3.x, centerRay.Origin.x, 1e-4f);
        Assert.AreEqual(cam.localToWorld.c3.y, centerRay.Origin.y, 1e-4f);
        Assert.AreEqual(cam.localToWorld.c3.z, centerRay.Origin.z, 1e-4f);
        Assert.AreEqual(1.0f, math.length(centerRay.Direction), 1e-4f);
        Assert.AreEqual(expectedForward.x, centerRay.Direction.x, 1e-4f);
        Assert.AreEqual(expectedForward.y, centerRay.Direction.y, 1e-4f);
        Assert.AreEqual(expectedForward.z, centerRay.Direction.z, 1e-4f);

        var samplePx = new float2(960.0f, 180.0f);
        var offCenterRay = TransformGizmoController.ScreenPointToRay(samplePx, viewport, in cam);
        var worldSample = offCenterRay.Origin + offCenterRay.Direction * 10.0f;

        var view = math.inverse(cam.localToWorld);
        var proj = BuildProjection(in cam, viewport.x, viewport.y, reversedZ: true);
        var canvas = new RenderGraphGizmoCanvas();
        canvas.BeginFrame(null, in view, in proj, viewport, 1.0f);

        Assert.IsTrue(canvas.TryWorldToScreen(worldSample, out var projectedPx, out _));
        Assert.AreEqual(samplePx.x, projectedPx.X, 0.05f);
        Assert.AreEqual(samplePx.y, projectedPx.Y, 0.05f);
    }

    [TestMethod]
    public void TranslateAxisDrag_MovesEntityAndCommitsUndoRedo()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 16);
        var previousWorld = EditorSyncBridge.Instance.World;
        EditorSyncBridge.Instance.World = world;
        CommandHistory.Instance.Clear();

        try
        {
            var em = world.EntityManager;
            var node = CreateTransformEntityNode(world, LocalTransform.Identity, out var entity);
            var camPos = new float3(0.0f, 0.0f, -5.0f);
            var inputState = new EditorViewportInputState
            {
                GizmoOperation = GizmoOperation.Translate,
                GizmoMode = GizmoSpace.World,
                SnapEnabled = false,
                TranslateSnap = 0.5f,
            };

            var controller = new TransformGizmoController();
            var startRay = RayThroughWorldPoint(camPos, new float3(0.4f, 0.0f, 0.0f));
            Assert.IsTrue(controller.UpdateHover(in startRay, em, node, inputState));
            Assert.IsTrue(controller.IsHovering);
            Assert.IsTrue(controller.TryBeginDrag(in startRay, em, node, inputState));
            Assert.IsTrue(controller.IsDragging);

            var freeDragRay = RayThroughWorldPoint(camPos, new float3(1.9f, 0.0f, 0.0f));
            controller.UpdateDrag(in freeDragRay, em, inputState);
            Assert.AreEqual(1.5f, em.GetComponent<LocalTransform>(entity).position.x, 1e-3f);

            inputState.SnapEnabled = true;
            var snapDragRay = RayThroughWorldPoint(camPos, new float3(1.55f, 0.0f, 0.0f));
            controller.UpdateDrag(in snapDragRay, em, inputState);
            Assert.AreEqual(1.0f, em.GetComponent<LocalTransform>(entity).position.x, 1e-3f);

            controller.EndDrag(em);
            Assert.IsFalse(controller.IsDragging);
            Assert.IsTrue(CommandHistory.Instance.CanUndo);

            CommandHistory.Instance.Undo();
            Assert.AreEqual(0.0f, em.GetComponent<LocalTransform>(entity).position.x, 1e-3f);

            CommandHistory.Instance.Redo();
            Assert.AreEqual(1.0f, em.GetComponent<LocalTransform>(entity).position.x, 1e-3f);
        }
        finally
        {
            CommandHistory.Instance.Clear();
            EditorSyncBridge.Instance.World = previousWorld;
        }
    }

    [TestMethod]
    public void RotateRingDrag_RotatesEntityWithSnapAndUndo()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 16);
        var previousWorld = EditorSyncBridge.Instance.World;
        EditorSyncBridge.Instance.World = world;
        CommandHistory.Instance.Clear();

        try
        {
            var em = world.EntityManager;
            var node = CreateTransformEntityNode(world, LocalTransform.Identity, out var entity);
            var camPos = new float3(0.0f, 0.0f, -5.0f);
            var inputState = new EditorViewportInputState
            {
                GizmoOperation = GizmoOperation.Rotate,
                GizmoMode = GizmoSpace.World,
                SnapEnabled = true,
                RotateSnap = 15.0f,
            };

            var controller = new TransformGizmoController();
            const float ringRadius = 0.95f * (5.0f * 0.16f);
            var startRay = RayThroughWorldPoint(camPos, new float3(ringRadius, 0.0f, 0.0f));
            Assert.IsTrue(controller.UpdateHover(in startRay, em, node, inputState));
            Assert.IsTrue(controller.TryBeginDrag(in startRay, em, node, inputState));

            var angle43 = math.radians(43.0f);
            var dragRay = RayThroughWorldPoint(camPos, new float3(ringRadius * MathF.Cos(angle43), ringRadius * MathF.Sin(angle43), 0.0f));
            controller.UpdateDrag(in dragRay, em, inputState);

            var expectedRot = quaternion.AxisAngle(new float3(0.0f, 0.0f, 1.0f), math.radians(45.0f));
            var actualRot = em.GetComponent<LocalTransform>(entity).rotation;
            Assert.AreEqual(1.0f, MathF.Abs(math.dot(expectedRot.value, actualRot.value)), 1e-3f);

            controller.EndDrag(em);
            Assert.IsTrue(CommandHistory.Instance.CanUndo);

            CommandHistory.Instance.Undo();
            var undoneRot = em.GetComponent<LocalTransform>(entity).rotation;
            Assert.AreEqual(1.0f, MathF.Abs(math.dot(quaternion.identity.value, undoneRot.value)), 1e-3f);

            CommandHistory.Instance.Redo();
            var redoneRot = em.GetComponent<LocalTransform>(entity).rotation;
            Assert.AreEqual(1.0f, MathF.Abs(math.dot(expectedRot.value, redoneRot.value)), 1e-3f);
        }
        finally
        {
            CommandHistory.Instance.Clear();
            EditorSyncBridge.Instance.World = previousWorld;
        }
    }

    [TestMethod]
    public void ScaleAxisDrag_ScalesEntityAndUndo()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 16);
        var previousWorld = EditorSyncBridge.Instance.World;
        EditorSyncBridge.Instance.World = world;
        CommandHistory.Instance.Clear();

        try
        {
            var em = world.EntityManager;
            var node = CreateTransformEntityNode(world, LocalTransform.Identity, out var entity);
            var camPos = new float3(0.0f, 0.0f, -5.0f);
            var inputState = new EditorViewportInputState
            {
                GizmoOperation = GizmoOperation.Scale,
                GizmoMode = GizmoSpace.Local,
                SnapEnabled = true,
                ScaleSnap = 0.25f,
            };

            var controller = new TransformGizmoController();
            var startRay = RayThroughWorldPoint(camPos, new float3(0.5f, 0.0f, 0.0f));
            Assert.IsTrue(controller.UpdateHover(in startRay, em, node, inputState));
            Assert.IsTrue(controller.TryBeginDrag(in startRay, em, node, inputState));

            // Gizmo scale at distance 5 is 0.8f; +0.48f delta yields raw factor 1.6 -> snapped to 1.5f.
            var dragRay = RayThroughWorldPoint(camPos, new float3(0.98f, 0.0f, 0.0f));
            controller.UpdateDrag(in dragRay, em, inputState);

            var scaled = em.GetComponent<LocalTransform>(entity).scale;
            Assert.AreEqual(1.5f, scaled.x, 1e-3f);
            Assert.AreEqual(1.0f, scaled.y, 1e-3f);
            Assert.AreEqual(1.0f, scaled.z, 1e-3f);

            controller.EndDrag(em);
            Assert.IsTrue(CommandHistory.Instance.CanUndo);

            CommandHistory.Instance.Undo();
            Assert.AreEqual(1.0f, em.GetComponent<LocalTransform>(entity).scale.x, 1e-3f);

            CommandHistory.Instance.Redo();
            Assert.AreEqual(1.5f, em.GetComponent<LocalTransform>(entity).scale.x, 1e-3f);
        }
        finally
        {
            CommandHistory.Instance.Clear();
            EditorSyncBridge.Instance.World = previousWorld;
        }
    }

    [TestMethod]
    public void CancelDrag_RestoresOriginalTransformWithoutUndoEntry()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 16);
        var previousWorld = EditorSyncBridge.Instance.World;
        EditorSyncBridge.Instance.World = world;
        CommandHistory.Instance.Clear();

        try
        {
            var em = world.EntityManager;
            var initialPos = new float3(0.0f, 2.0f, 0.0f);
            var node = CreateTransformEntityNode(world, LocalTransform.FromPosition(initialPos), out var entity);
            var camPos = new float3(0.0f, 2.0f, -5.0f);
            var inputState = new EditorViewportInputState
            {
                GizmoOperation = GizmoOperation.Translate,
                GizmoMode = GizmoSpace.World,
            };

            var controller = new TransformGizmoController();
            var startRay = RayThroughWorldPoint(camPos, new float3(0.4f, 2.0f, 0.0f));
            Assert.IsTrue(controller.TryBeginDrag(in startRay, em, node, inputState));

            var dragRay = RayThroughWorldPoint(camPos, new float3(2.4f, 2.0f, 0.0f));
            controller.UpdateDrag(in dragRay, em, inputState);
            Assert.AreEqual(2.0f, em.GetComponent<LocalTransform>(entity).position.x, 1e-3f);

            controller.CancelDrag(em);
            Assert.IsFalse(controller.IsDragging);
            Assert.AreEqual(initialPos.x, em.GetComponent<LocalTransform>(entity).position.x, 1e-4f);
            Assert.AreEqual(initialPos.y, em.GetComponent<LocalTransform>(entity).position.y, 1e-4f);
            Assert.AreEqual(initialPos.z, em.GetComponent<LocalTransform>(entity).position.z, 1e-4f);
            Assert.IsFalse(CommandHistory.Instance.CanUndo);
        }
        finally
        {
            CommandHistory.Instance.Clear();
            EditorSyncBridge.Instance.World = previousWorld;
        }
    }

    [TestMethod]
    public void RenderGraphGizmoCanvas_ProjectsAndHitTestsClosestIcon()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 16);
        var em = world.EntityManager;
        var nearEntity = em.CreateEntity();
        var farEntity = em.CreateEntity();

        var cam = CreateFrontCamera(new float3(0.0f, 0.0f, -5.0f));
        var view = math.inverse(cam.localToWorld);
        var viewport = new float2(1280.0f, 720.0f);

        for (var i = 0; i < 2; i++)
        {
            var reversedZ = i == 1;
            var proj = BuildProjection(in cam, viewport.x, viewport.y, reversedZ);
            var canvas = new RenderGraphGizmoCanvas();
            canvas.BeginFrame(null, in view, in proj, viewport, 1.0f);

            canvas.DrawIcon(farEntity, new float3(0.0f, 0.0f, 3.0f), "F", 0xFFFFFFFFu, 0xFF000000u, 0xFFFFFFFFu, false, 20.0f);
            canvas.DrawIcon(nearEntity, new float3(0.0f, 0.0f, -1.0f), "N", 0xFFFFFFFFu, 0xFF000000u, 0xFFFFFFFFu, true, 20.0f);

            Assert.HasCount(2, canvas.IconOverlays);
            Assert.AreEqual(640.0f, canvas.IconOverlays[0].ScreenPosPx.X, 0.5f);
            Assert.AreEqual(360.0f, canvas.IconOverlays[0].ScreenPosPx.Y, 0.5f);

            Assert.IsTrue(canvas.TryHitTestIcon(new Vector2(640.0f, 360.0f), out var hitEntity));
            Assert.AreEqual(nearEntity, hitEntity);
            Assert.IsFalse(canvas.TryHitTestIcon(new Vector2(100.0f, 100.0f), out _));
        }
    }
}
