using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Rendering;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Pure-math left-handed (<c>+X</c> right, <c>+Y</c> up, <c>+Z</c> forward) 3D transform gizmo controller
/// supporting analytic ray hit-testing, world/local manipulation, snapping, and atomic Undo/Redo commits.
/// </summary>
public sealed class TransformGizmoController
{
    private enum GizmoHandle
    {
        None,
        TranslateX,
        TranslateY,
        TranslateZ,
        TranslateXY,
        TranslateXZ,
        TranslateYZ,
        RotateX,
        RotateY,
        RotateZ,
        RotateScreen,
        ScaleX,
        ScaleY,
        ScaleZ,
        ScaleUniform,
    }

    private readonly struct GizmoFrame
    {
        public float3 Origin { get; init; }
        public quaternion WorldRotation { get; init; }
        public float3 WorldScale { get; init; }
        public float3 AxisX { get; init; }
        public float3 AxisY { get; init; }
        public float3 AxisZ { get; init; }
        public bool HasLocalTransform { get; init; }
        public bool HasParentWorld { get; init; }
        public float4x4 ParentWorldMatrix { get; init; }
    }

    private const float AXIS_LENGTH = 1.0f;
    private const float TRANSLATE_CONE_START = 0.85f;
    private const float TRANSLATE_TIP_END = 1.08f;
    private const float TRANSLATE_CONE_RADIUS = 0.065f;
    private const float PLANE_MIN = 0.24f;
    private const float PLANE_MAX = 0.48f;
    private const float ROTATE_RADIUS = 0.95f;
    private const float ROTATE_SCREEN_RADIUS = 1.12f;
    private const float SCALE_TIP_HALF = 0.06f;
    private const float SCALE_CENTER_HALF = 0.11f;
    private const float HIT_RADIUS_FACTOR = 0.09f;
    private const float SCREEN_RING_HIT_FACTOR = 0.075f;
    private const float MIN_SCALE_VALUE = 0.01f;

    private static readonly uint COLOR_X = PackRgba(0xE8, 0x4A, 0x5F, 0xFF);
    private static readonly uint COLOR_Y = PackRgba(0x52, 0xD1, 0x7A, 0xFF);
    private static readonly uint COLOR_Z = PackRgba(0x4A, 0x9E, 0xFF, 0xFF);
    private static readonly uint COLOR_HOVER = PackRgba(0xFF, 0xD9, 0x3D, 0xFF);
    private static readonly uint COLOR_CENTER = PackRgba(0xE6, 0xF4, 0xFF, 0xFF);
    private static readonly uint COLOR_SCREEN_RING = PackRgba(0xCC, 0xD6, 0xE6, 0xCC);
    private static readonly uint COLOR_XY_FILL = PackRgba(0x4A, 0x9E, 0xFF, 0x55);
    private static readonly uint COLOR_XZ_FILL = PackRgba(0x52, 0xD1, 0x7A, 0x55);
    private static readonly uint COLOR_YZ_FILL = PackRgba(0xE8, 0x4A, 0x5F, 0x55);
    private static readonly uint COLOR_PLANE_HOVER_FILL = PackRgba(0xFF, 0xD9, 0x3D, 0x88);

    private GizmoHandle _hoveredHandle = GizmoHandle.None;
    private GizmoHandle _activeHandle = GizmoHandle.None;
    private Entity _dragEntity = Entity.Invalid;
    private bool _dragHasLocalTransform;
    private bool _dragHasParentWorld;
    private float4x4 _dragParentWorldMtx = float4x4.identity;
    private float4x4 _dragParentWorldInv = float4x4.identity;
    private quaternion _dragParentWorldRot = quaternion.identity;

    private LocalTransform _dragStartLocalTransform;
    private LocalToWorld _dragStartLocalToWorld;
    private PropertyNode? _dragPosProp;
    private PropertyNode? _dragRotProp;
    private PropertyNode? _dragScaleProp;
    private PropertyNode? _dragLtwMatrixProp;

    private GizmoSpace _dragSpace;
    private float _dragGizmoScale;
    private float3 _dragStartWorldPos;
    private quaternion _dragStartWorldRot;
    private float3 _dragStartWorldScale;
    private float3 _dragAxis;
    private float3 _dragLocalUnitAxis;
    private float3 _dragPlaneAxisU;
    private float3 _dragPlaneAxisV;
    private float3 _dragPlaneNormal;
    private bool _dragHasStartParam;
    private float _dragStartAxisParam;
    private float3 _dragStartPlaneOffset;
    private float3 _dragStartRotateVec;

    /// <summary>
    /// Gets a value indicating whether the pointer is currently hovering a gizmo handle.
    /// </summary>
    public bool IsHovering => _hoveredHandle != GizmoHandle.None;

    /// <summary>
    /// Gets a value indicating whether a gizmo handle drag is currently active.
    /// </summary>
    public bool IsDragging => _activeHandle != GizmoHandle.None;

    /// <summary>
    /// Converts viewport-local pixel coordinates into a normalized world-space <see cref="GizmoRay"/>
    /// matching <c>RenderPipelineUtility.GetVPMatricesReversedZ</c> and left-handed camera projection.
    /// </summary>
    public static GizmoRay ScreenPointToRay(float2 localPx, float2 viewportSizePx, in EditorCamera cam)
    {
        var width = MathF.Max(1.0f, viewportSizePx.x);
        var height = MathF.Max(1.0f, viewportSizePx.y);
        var aspectScreen = width / height;

        var focalLength = MathF.Max(1e-4f, cam.camera.focalLength);
        var sensorWidth = MathF.Max(1e-4f, cam.camera.sensorSize.x);
        var sensorHeight = MathF.Max(1e-4f, cam.camera.sensorSize.y);

        var vfov = 2.0f * math.atan(sensorHeight / (2.0f * focalLength));
        var hfov = 2.0f * math.atan(sensorWidth / (2.0f * focalLength));
        var aspectSensor = sensorWidth / sensorHeight;

        var vfovFinal = cam.camera.gateFit switch
        {
            GateFit.Horizontal => 2.0f * math.atan(math.tan(hfov * 0.5f) / aspectScreen),
            GateFit.Fill => aspectSensor > aspectScreen ? vfov : 2.0f * math.atan(math.tan(hfov * 0.5f) / aspectScreen),
            GateFit.Overscan => aspectSensor > aspectScreen ? 2.0f * math.atan(math.tan(hfov * 0.5f) / aspectScreen) : vfov,
            _ => vfov,
        };

        var ndcX = (localPx.x / width) * 2.0f - 1.0f;
        var ndcY = 1.0f - (localPx.y / height) * 2.0f;

        var tanHalfVfov = math.tan(vfovFinal * 0.5f);
        var viewX = ndcX * tanHalfVfov * aspectScreen;
        var viewY = ndcY * tanHalfVfov;

        var camRight = math.normalizesafe(cam.localToWorld.c0.xyz, new float3(1.0f, 0.0f, 0.0f));
        var camUp = math.normalizesafe(cam.localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
        var camForward = math.normalizesafe(cam.localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));

        var dir = math.normalizesafe(camRight * viewX + camUp * viewY + camForward, camForward);
        return new GizmoRay
        {
            Origin = cam.localToWorld.c3.xyz,
            Direction = dir,
        };
    }

    /// <summary>
    /// Updates the currently hovered gizmo handle by analytically intersecting <paramref name="ray"/> against the active entity's handles.
    /// </summary>
    public bool UpdateHover(in GizmoRay ray, EntityManager em, EntityNode? activeEntity, EditorViewportInputState inputState)
    {
        if (IsDragging)
        {
            return true;
        }

        if (!TryGetGizmoFrame(em, activeEntity, inputState.GizmoOperation, inputState.GizmoMode, out var frame))
        {
            _hoveredHandle = GizmoHandle.None;
            return false;
        }

        var scale = ComputeGizmoScale(frame.Origin, ray.Origin);
        _hoveredHandle = HitTestHandles(in ray, frame.Origin, frame.AxisX, frame.AxisY, frame.AxisZ, scale, inputState.GizmoOperation);
        return _hoveredHandle != GizmoHandle.None;
    }

    /// <summary>
    /// Attempts to begin a gizmo drag on the handle intersected by <paramref name="ray"/>.
    /// </summary>
    public bool TryBeginDrag(in GizmoRay ray, EntityManager em, EntityNode? activeEntity, EditorViewportInputState inputState)
    {
        if (!TryGetGizmoFrame(em, activeEntity, inputState.GizmoOperation, inputState.GizmoMode, out var frame))
        {
            _hoveredHandle = GizmoHandle.None;
            _activeHandle = GizmoHandle.None;
            return false;
        }

        var scale = ComputeGizmoScale(frame.Origin, ray.Origin);
        var hit = HitTestHandles(in ray, frame.Origin, frame.AxisX, frame.AxisY, frame.AxisZ, scale, inputState.GizmoOperation);
        _hoveredHandle = hit;
        if (hit == GizmoHandle.None)
        {
            return false;
        }

        var entity = activeEntity!.EcsEntity;
        _activeHandle = hit;
        _dragEntity = entity;
        _dragHasLocalTransform = frame.HasLocalTransform;
        _dragHasParentWorld = frame.HasParentWorld;
        _dragParentWorldMtx = frame.ParentWorldMatrix;
        _dragParentWorldInv = frame.HasParentWorld ? math.inverse(frame.ParentWorldMatrix) : float4x4.identity;
        _dragParentWorldRot = frame.HasParentWorld ? frame.ParentWorldMatrix.GetRotation() : quaternion.identity;

        _dragSpace = inputState.GizmoOperation == GizmoOperation.Scale ? GizmoSpace.Local : inputState.GizmoMode;
        _dragGizmoScale = scale;
        _dragStartWorldPos = frame.Origin;
        _dragStartWorldRot = frame.WorldRotation;
        _dragStartWorldScale = frame.WorldScale;

        if (frame.HasLocalTransform)
        {
            _dragStartLocalTransform = em.GetComponent<LocalTransform>(entity);
            var ltComp = FindComponentNode(activeEntity, typeof(LocalTransform));
            _dragPosProp = FindPropertyNode(ltComp, nameof(LocalTransform.position));
            _dragRotProp = FindPropertyNode(ltComp, nameof(LocalTransform.rotation));
            _dragScaleProp = FindPropertyNode(ltComp, nameof(LocalTransform.scale));
            _dragLtwMatrixProp = null;
        }
        else
        {
            _dragStartLocalToWorld = em.GetComponent<LocalToWorld>(entity);
            var ltwComp = FindComponentNode(activeEntity, typeof(LocalToWorld));
            _dragLtwMatrixProp = FindPropertyNode(ltwComp, nameof(LocalToWorld.matrix));
            _dragPosProp = null;
            _dragRotProp = null;
            _dragScaleProp = null;
        }

        InitializeDragProjection(in ray, hit, frame.Origin, frame.AxisX, frame.AxisY, frame.AxisZ);
        return true;
    }

    /// <summary>
    /// Updates the active entity's live ECS transform and inspector property nodes along the locked handle for <paramref name="ray"/>.
    /// </summary>
    public void UpdateDrag(in GizmoRay ray, EntityManager em, EditorViewportInputState inputState)
    {
        if (!IsDragging || !_dragEntity.IsValid || !em.Exists(_dragEntity))
        {
            return;
        }

        switch (_activeHandle)
        {
            case GizmoHandle.TranslateX:
            case GizmoHandle.TranslateY:
            case GizmoHandle.TranslateZ:
                ApplyTranslateAxisDrag(in ray, em, inputState);
                break;

            case GizmoHandle.TranslateXY:
            case GizmoHandle.TranslateXZ:
            case GizmoHandle.TranslateYZ:
                ApplyTranslatePlaneDrag(in ray, em, inputState);
                break;

            case GizmoHandle.RotateX:
            case GizmoHandle.RotateY:
            case GizmoHandle.RotateZ:
            case GizmoHandle.RotateScreen:
                ApplyRotateDrag(in ray, em, inputState);
                break;

            case GizmoHandle.ScaleX:
            case GizmoHandle.ScaleY:
            case GizmoHandle.ScaleZ:
                ApplyScaleAxisDrag(in ray, em, inputState);
                break;

            case GizmoHandle.ScaleUniform:
                ApplyScaleUniformDrag(in ray, em, inputState);
                break;
        }
    }

    /// <summary>
    /// Commits any transform changes from the active drag as a single atomic Undo/Redo command and clears drag state.
    /// </summary>
    public void EndDrag(EntityManager em)
    {
        if (!IsDragging)
        {
            return;
        }

        var entity = _dragEntity;
        var hasLocal = _dragHasLocalTransform;

        if (entity.IsValid && em.Exists(entity))
        {
            if (hasLocal && em.HasComponent<LocalTransform>(entity))
            {
                var current = em.GetComponent<LocalTransform>(entity);
                var cmds = new List<IEditorCommand>(3);

                if (_dragPosProp != null && !current.position.Equals(_dragStartLocalTransform.position))
                {
                    cmds.Add(new ModifyPropertyCommand(_dragPosProp, _dragStartLocalTransform.position, current.position));
                }

                if (_dragRotProp != null && !current.rotation.Equals(_dragStartLocalTransform.rotation))
                {
                    cmds.Add(new ModifyPropertyCommand(_dragRotProp, _dragStartLocalTransform.rotation, current.rotation));
                }

                if (_dragScaleProp != null && !current.scale.Equals(_dragStartLocalTransform.scale))
                {
                    cmds.Add(new ModifyPropertyCommand(_dragScaleProp, _dragStartLocalTransform.scale, current.scale));
                }

                if (cmds.Count == 1)
                {
                    CommandHistory.Instance.Execute(cmds[0]);
                }
                else if (cmds.Count > 1)
                {
                    CommandHistory.Instance.Execute(new CompoundCommand("Transform Entity", cmds));
                }
            }
            else if (!hasLocal && _dragLtwMatrixProp != null && em.HasComponent<LocalToWorld>(entity))
            {
                var current = em.GetComponent<LocalToWorld>(entity);
                if (!current.matrix.Equals(_dragStartLocalToWorld.matrix))
                {
                    CommandHistory.Instance.Execute(new ModifyPropertyCommand(_dragLtwMatrixProp, _dragStartLocalToWorld.matrix, current.matrix));
                }
            }
        }

        ClearDragState();
    }

    /// <summary>
    /// Cancels the active drag and restores the entity's pre-drag transform without pushing an Undo entry.
    /// </summary>
    public void CancelDrag(EntityManager em)
    {
        if (!IsDragging)
        {
            return;
        }

        var entity = _dragEntity;
        if (entity.IsValid && em.Exists(entity))
        {
            if (_dragHasLocalTransform && em.HasComponent<LocalTransform>(entity))
            {
                ref var lt = ref em.GetComponent<LocalTransform>(entity);
                lt = _dragStartLocalTransform;

                if (em.HasComponent<LocalToWorld>(entity))
                {
                    var localMtx = lt.ToMatrix();
                    ref var ltw = ref em.GetComponent<LocalToWorld>(entity);
                    ltw.matrix = _dragHasParentWorld ? math.mul(_dragParentWorldMtx, localMtx) : localMtx;
                }

                SyncLocalTransformPropertyNodes(in lt);
                EditorSyncBridge.Instance.DirtyTracker.MarkTransformDirty(entity);
            }
            else if (!_dragHasLocalTransform && em.HasComponent<LocalToWorld>(entity))
            {
                ref var ltw = ref em.GetComponent<LocalToWorld>(entity);
                ltw = _dragStartLocalToWorld;
                if (_dragLtwMatrixProp != null)
                {
                    _dragLtwMatrixProp.Value = ltw.matrix;
                    _dragLtwMatrixProp.ComponentNode.LiveValue = ltw;
                }

                EditorSyncBridge.Instance.DirtyTracker.MarkTransformDirty(entity);
            }
        }

        ClearDragState();
    }

    /// <summary>
    /// Submits overlay 3D gizmo lines and solid triangles for the active entity to <paramref name="payload"/>.
    /// </summary>
    public void Draw(GhostRenderPayload payload, EntityManager em, EntityNode? activeEntity, EditorViewportInputState inputState, float3 cameraPos, float3 cameraForward)
    {
#if GHOST_EDITOR
        if (!TryGetGizmoFrame(em, activeEntity, inputState.GizmoOperation, inputState.GizmoMode, out var frame))
        {
            return;
        }

        var scale = ComputeGizmoScale(frame.Origin, cameraPos);
        var highlighted = IsDragging ? _activeHandle : _hoveredHandle;

        switch (inputState.GizmoOperation)
        {
            case GizmoOperation.Translate:
                DrawTranslateGizmo(payload, frame.Origin, frame.AxisX, frame.AxisY, frame.AxisZ, scale, highlighted);
                break;

            case GizmoOperation.Rotate:
                DrawRotateGizmo(payload, in frame, scale, cameraPos, cameraForward, highlighted);
                break;

            case GizmoOperation.Scale:
                DrawScaleGizmo(payload, frame.Origin, frame.AxisX, frame.AxisY, frame.AxisZ, scale, highlighted);
                break;
        }
#endif
    }

    private void InitializeDragProjection(in GizmoRay ray, GizmoHandle handle, float3 origin, float3 axisX, float3 axisY, float3 axisZ)
    {
        _dragHasStartParam = false;

        switch (handle)
        {
            case GizmoHandle.TranslateX:
            case GizmoHandle.ScaleX:
                _dragAxis = axisX;
                _dragHasStartParam = TryProjectRayOntoAxis(in ray, origin, _dragAxis, out _dragStartAxisParam);
                break;

            case GizmoHandle.TranslateY:
            case GizmoHandle.ScaleY:
                _dragAxis = axisY;
                _dragHasStartParam = TryProjectRayOntoAxis(in ray, origin, _dragAxis, out _dragStartAxisParam);
                break;

            case GizmoHandle.TranslateZ:
            case GizmoHandle.ScaleZ:
                _dragAxis = axisZ;
                _dragHasStartParam = TryProjectRayOntoAxis(in ray, origin, _dragAxis, out _dragStartAxisParam);
                break;

            case GizmoHandle.TranslateXY:
                _dragPlaneAxisU = axisX;
                _dragPlaneAxisV = axisY;
                _dragPlaneNormal = axisZ;
                _dragHasStartParam = TryIntersectPlane(in ray, origin, _dragPlaneNormal, out var hitXy);
                _dragStartPlaneOffset = hitXy - origin;
                break;

            case GizmoHandle.TranslateXZ:
                _dragPlaneAxisU = axisX;
                _dragPlaneAxisV = axisZ;
                _dragPlaneNormal = axisY;
                _dragHasStartParam = TryIntersectPlane(in ray, origin, _dragPlaneNormal, out var hitXz);
                _dragStartPlaneOffset = hitXz - origin;
                break;

            case GizmoHandle.TranslateYZ:
                _dragPlaneAxisU = axisY;
                _dragPlaneAxisV = axisZ;
                _dragPlaneNormal = axisX;
                _dragHasStartParam = TryIntersectPlane(in ray, origin, _dragPlaneNormal, out var hitYz);
                _dragStartPlaneOffset = hitYz - origin;
                break;

            case GizmoHandle.RotateX:
                _dragAxis = axisX;
                _dragLocalUnitAxis = new float3(1.0f, 0.0f, 0.0f);
                InitRotateStartVector(in ray, origin, axisX, axisY);
                break;

            case GizmoHandle.RotateY:
                _dragAxis = axisY;
                _dragLocalUnitAxis = new float3(0.0f, 1.0f, 0.0f);
                InitRotateStartVector(in ray, origin, axisY, axisZ);
                break;

            case GizmoHandle.RotateZ:
                _dragAxis = axisZ;
                _dragLocalUnitAxis = new float3(0.0f, 0.0f, 1.0f);
                InitRotateStartVector(in ray, origin, axisZ, axisX);
                break;

            case GizmoHandle.RotateScreen:
                _dragAxis = math.normalizesafe(origin - ray.Origin, new float3(0.0f, 0.0f, 1.0f));
                _dragLocalUnitAxis = _dragAxis;
                var upFallback = MathF.Abs(_dragAxis.y) > 0.98f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f);
                var orthoFallback = math.normalizesafe(math.cross(upFallback, _dragAxis), new float3(1.0f, 0.0f, 0.0f));
                InitRotateStartVector(in ray, origin, _dragAxis, orthoFallback);
                break;

            case GizmoHandle.ScaleUniform:
                _dragPlaneNormal = math.normalizesafe(origin - ray.Origin, new float3(0.0f, 0.0f, 1.0f));
                ComputeScreenPlaneBasis(_dragPlaneNormal, out _dragPlaneAxisU, out _dragPlaneAxisV);
                _dragHasStartParam = TryIntersectPlane(in ray, origin, _dragPlaneNormal, out var hitUniform);
                _dragStartPlaneOffset = hitUniform - origin;
                break;
        }
    }

    private void InitRotateStartVector(in GizmoRay ray, float3 origin, float3 normal, float3 fallbackRadial)
    {
        if (TryIntersectPlane(in ray, origin, normal, out var hit) && math.lengthsq(hit - origin) > 1e-6f)
        {
            _dragStartRotateVec = math.normalize(hit - origin);
            _dragHasStartParam = true;
        }
        else
        {
            _dragStartRotateVec = math.normalizesafe(fallbackRadial, new float3(1.0f, 0.0f, 0.0f));
            _dragHasStartParam = false;
        }
    }

    private void ApplyTranslateAxisDrag(in GizmoRay ray, EntityManager em, EditorViewportInputState inputState)
    {
        if (!TryProjectRayOntoAxis(in ray, _dragStartWorldPos, _dragAxis, out var currentParam))
        {
            return;
        }

        if (!_dragHasStartParam)
        {
            _dragStartAxisParam = currentParam;
            _dragHasStartParam = true;
            return;
        }

        var delta = currentParam - _dragStartAxisParam;
        if (inputState.SnapEnabled && inputState.TranslateSnap > 0.0f)
        {
            delta = MathF.Round(delta / inputState.TranslateSnap) * inputState.TranslateSnap;
        }

        var newWorldPos = _dragStartWorldPos + _dragAxis * delta;
        WriteTranslatedWorldPosition(em, newWorldPos);
    }

    private void ApplyTranslatePlaneDrag(in GizmoRay ray, EntityManager em, EditorViewportInputState inputState)
    {
        if (!TryIntersectPlane(in ray, _dragStartWorldPos, _dragPlaneNormal, out var hitPoint))
        {
            return;
        }

        if (!_dragHasStartParam)
        {
            _dragStartPlaneOffset = hitPoint - _dragStartWorldPos;
            _dragHasStartParam = true;
            return;
        }

        var rawDelta = (hitPoint - _dragStartWorldPos) - _dragStartPlaneOffset;
        var deltaU = math.dot(rawDelta, _dragPlaneAxisU);
        var deltaV = math.dot(rawDelta, _dragPlaneAxisV);

        if (inputState.SnapEnabled && inputState.TranslateSnap > 0.0f)
        {
            deltaU = MathF.Round(deltaU / inputState.TranslateSnap) * inputState.TranslateSnap;
            deltaV = MathF.Round(deltaV / inputState.TranslateSnap) * inputState.TranslateSnap;
        }

        var newWorldPos = _dragStartWorldPos + _dragPlaneAxisU * deltaU + _dragPlaneAxisV * deltaV;
        WriteTranslatedWorldPosition(em, newWorldPos);
    }

    private void ApplyRotateDrag(in GizmoRay ray, EntityManager em, EditorViewportInputState inputState)
    {
        if (!TryIntersectPlane(in ray, _dragStartWorldPos, _dragAxis, out var hitPoint))
        {
            return;
        }

        var radial = hitPoint - _dragStartWorldPos;
        if (math.lengthsq(radial) <= 1e-6f)
        {
            return;
        }

        var currentVec = math.normalize(radial);
        if (!_dragHasStartParam)
        {
            _dragStartRotateVec = currentVec;
            _dragHasStartParam = true;
            return;
        }

        var sinAngle = math.dot(_dragAxis, math.cross(_dragStartRotateVec, currentVec));
        var cosAngle = math.dot(_dragStartRotateVec, currentVec);
        var angleRad = math.atan2(sinAngle, cosAngle);

        if (inputState.SnapEnabled && inputState.RotateSnap > 0.0f)
        {
            var deg = math.degrees(angleRad);
            deg = MathF.Round(deg / inputState.RotateSnap) * inputState.RotateSnap;
            angleRad = math.radians(deg);
        }

        quaternion newWorldRot;
        if (_activeHandle != GizmoHandle.RotateScreen && _dragSpace == GizmoSpace.Local)
        {
            var deltaRot = quaternion.AxisAngle(_dragLocalUnitAxis, angleRad);
            newWorldRot = math.normalize(math.mul(_dragStartWorldRot, deltaRot));
        }
        else
        {
            var deltaRot = quaternion.AxisAngle(_dragAxis, angleRad);
            newWorldRot = math.normalize(math.mul(deltaRot, _dragStartWorldRot));
        }

        WriteRotatedWorldRotation(em, newWorldRot);
    }

    private void ApplyScaleAxisDrag(in GizmoRay ray, EntityManager em, EditorViewportInputState inputState)
    {
        if (!TryProjectRayOntoAxis(in ray, _dragStartWorldPos, _dragAxis, out var currentParam))
        {
            return;
        }

        if (!_dragHasStartParam)
        {
            _dragStartAxisParam = currentParam;
            _dragHasStartParam = true;
            return;
        }

        var deltaParam = currentParam - _dragStartAxisParam;
        var factor = MathF.Max(MIN_SCALE_VALUE, 1.0f + deltaParam / MathF.Max(0.1f, _dragGizmoScale));

        if (_dragHasLocalTransform && em.HasComponent<LocalTransform>(_dragEntity))
        {
            var baseScale = _dragStartLocalTransform.scale;
            var axisIdx = _activeHandle switch
            {
                GizmoHandle.ScaleX => 0,
                GizmoHandle.ScaleY => 1,
                _ => 2,
            };

            var targetAxisScale = baseScale[axisIdx] * factor;
            if (inputState.SnapEnabled && inputState.ScaleSnap > 0.0f)
            {
                targetAxisScale = MathF.Round(targetAxisScale / inputState.ScaleSnap) * inputState.ScaleSnap;
            }

            targetAxisScale = ClampScaleComponent(targetAxisScale, baseScale[axisIdx]);
            var nextScale = baseScale;
            nextScale[axisIdx] = targetAxisScale;
            WriteScaleValue(em, nextScale);
        }
        else if (!_dragHasLocalTransform && em.HasComponent<LocalToWorld>(_dragEntity))
        {
            if (inputState.SnapEnabled && inputState.ScaleSnap > 0.0f)
            {
                factor = MathF.Max(MIN_SCALE_VALUE, MathF.Round(factor / inputState.ScaleSnap) * inputState.ScaleSnap);
            }

            var nextWorldScale = _dragStartWorldScale;
            switch (_activeHandle)
            {
                case GizmoHandle.ScaleX:
                    nextWorldScale.x = ClampScaleComponent(_dragStartWorldScale.x * factor, _dragStartWorldScale.x);
                    break;
                case GizmoHandle.ScaleY:
                    nextWorldScale.y = ClampScaleComponent(_dragStartWorldScale.y * factor, _dragStartWorldScale.y);
                    break;
                case GizmoHandle.ScaleZ:
                    nextWorldScale.z = ClampScaleComponent(_dragStartWorldScale.z * factor, _dragStartWorldScale.z);
                    break;
            }

            WriteWorldMatrixOnly(em, MathUtility.TRS(_dragStartWorldPos, _dragStartWorldRot, nextWorldScale));
        }
    }

    private void ApplyScaleUniformDrag(in GizmoRay ray, EntityManager em, EditorViewportInputState inputState)
    {
        if (!TryIntersectPlane(in ray, _dragStartWorldPos, _dragPlaneNormal, out var hitPoint))
        {
            return;
        }

        if (!_dragHasStartParam)
        {
            _dragStartPlaneOffset = hitPoint - _dragStartWorldPos;
            _dragHasStartParam = true;
            return;
        }

        var delta = (hitPoint - _dragStartWorldPos) - _dragStartPlaneOffset;
        var screenDelta = math.dot(delta, _dragPlaneAxisU) + math.dot(delta, _dragPlaneAxisV);
        var factor = MathF.Max(MIN_SCALE_VALUE, 1.0f + screenDelta / MathF.Max(0.1f, _dragGizmoScale));

        if (inputState.SnapEnabled && inputState.ScaleSnap > 0.0f)
        {
            factor = MathF.Max(MIN_SCALE_VALUE, MathF.Round(factor / inputState.ScaleSnap) * inputState.ScaleSnap);
        }

        if (_dragHasLocalTransform && em.HasComponent<LocalTransform>(_dragEntity))
        {
            var baseScale = _dragStartLocalTransform.scale;
            var nextScale = new float3(
                ClampScaleComponent(baseScale.x * factor, baseScale.x),
                ClampScaleComponent(baseScale.y * factor, baseScale.y),
                ClampScaleComponent(baseScale.z * factor, baseScale.z));
            WriteScaleValue(em, nextScale);
        }
        else if (!_dragHasLocalTransform && em.HasComponent<LocalToWorld>(_dragEntity))
        {
            var nextWorldScale = new float3(
                ClampScaleComponent(_dragStartWorldScale.x * factor, _dragStartWorldScale.x),
                ClampScaleComponent(_dragStartWorldScale.y * factor, _dragStartWorldScale.y),
                ClampScaleComponent(_dragStartWorldScale.z * factor, _dragStartWorldScale.z));
            WriteWorldMatrixOnly(em, MathUtility.TRS(_dragStartWorldPos, _dragStartWorldRot, nextWorldScale));
        }
    }

    private void WriteTranslatedWorldPosition(EntityManager em, float3 newWorldPos)
    {
        if (_dragHasLocalTransform && em.HasComponent<LocalTransform>(_dragEntity))
        {
            var newLocalPos = _dragHasParentWorld ? math.mul(_dragParentWorldInv, new float4(newWorldPos, 1.0f)).xyz : newWorldPos;
            ref var lt = ref em.GetComponent<LocalTransform>(_dragEntity);
            lt.position = newLocalPos;
            lt.rotation = _dragStartLocalTransform.rotation;
            lt.scale = _dragStartLocalTransform.scale;

            UpdateLocalToWorldAndProperties(em, ref lt);
        }
        else if (!_dragHasLocalTransform && em.HasComponent<LocalToWorld>(_dragEntity))
        {
            WriteWorldMatrixOnly(em, MathUtility.TRS(newWorldPos, _dragStartWorldRot, _dragStartWorldScale));
        }
    }

    private void WriteRotatedWorldRotation(EntityManager em, quaternion newWorldRot)
    {
        if (_dragHasLocalTransform && em.HasComponent<LocalTransform>(_dragEntity))
        {
            var newLocalRot = _dragHasParentWorld ? math.normalize(math.mul(math.inverse(_dragParentWorldRot), newWorldRot)) : newWorldRot;
            ref var lt = ref em.GetComponent<LocalTransform>(_dragEntity);
            lt.position = _dragStartLocalTransform.position;
            lt.rotation = newLocalRot;
            lt.scale = _dragStartLocalTransform.scale;

            UpdateLocalToWorldAndProperties(em, ref lt);
        }
        else if (!_dragHasLocalTransform && em.HasComponent<LocalToWorld>(_dragEntity))
        {
            WriteWorldMatrixOnly(em, MathUtility.TRS(_dragStartWorldPos, newWorldRot, _dragStartWorldScale));
        }
    }

    private void WriteScaleValue(EntityManager em, float3 nextLocalScale)
    {
        ref var lt = ref em.GetComponent<LocalTransform>(_dragEntity);
        lt.position = _dragStartLocalTransform.position;
        lt.rotation = _dragStartLocalTransform.rotation;
        lt.scale = nextLocalScale;

        UpdateLocalToWorldAndProperties(em, ref lt);
    }

    private void UpdateLocalToWorldAndProperties(EntityManager em, ref LocalTransform lt)
    {
        if (em.HasComponent<LocalToWorld>(_dragEntity))
        {
            var localMtx = lt.ToMatrix();
            ref var ltw = ref em.GetComponent<LocalToWorld>(_dragEntity);
            ltw.matrix = _dragHasParentWorld ? math.mul(_dragParentWorldMtx, localMtx) : localMtx;
        }

        SyncLocalTransformPropertyNodes(in lt);
        EditorSyncBridge.Instance.DirtyTracker.MarkTransformDirty(_dragEntity);
    }

    private void WriteWorldMatrixOnly(EntityManager em, float4x4 nextWorldMtx)
    {
        ref var ltw = ref em.GetComponent<LocalToWorld>(_dragEntity);
        ltw.matrix = nextWorldMtx;
        if (_dragLtwMatrixProp != null)
        {
            _dragLtwMatrixProp.Value = nextWorldMtx;
            _dragLtwMatrixProp.ComponentNode.LiveValue = ltw;
        }

        EditorSyncBridge.Instance.DirtyTracker.MarkTransformDirty(_dragEntity);
    }

    private void SyncLocalTransformPropertyNodes(in LocalTransform lt)
    {
        if (_dragPosProp != null)
        {
            _dragPosProp.Value = lt.position;
            _dragPosProp.ComponentNode.LiveValue = lt;
        }

        if (_dragRotProp != null)
        {
            _dragRotProp.Value = lt.rotation;
            _dragRotProp.ComponentNode.LiveValue = lt;
        }

        if (_dragScaleProp != null)
        {
            _dragScaleProp.Value = lt.scale;
            _dragScaleProp.ComponentNode.LiveValue = lt;
        }
    }

    private void ClearDragState()
    {
        _activeHandle = GizmoHandle.None;
        _dragEntity = Entity.Invalid;
        _dragPosProp = null;
        _dragRotProp = null;
        _dragScaleProp = null;
        _dragLtwMatrixProp = null;
        _dragHasStartParam = false;
    }

    private static GizmoHandle HitTestHandles(in GizmoRay ray, float3 origin, float3 axisX, float3 axisY, float3 axisZ, float scale, GizmoOperation operation)
    {
        var hitRadius = HIT_RADIUS_FACTOR * scale;

        switch (operation)
        {
            case GizmoOperation.Translate:
            {
                var bestPlane = GizmoHandle.None;
                var bestPlaneT = float.MaxValue;

                if (TryHitPlanarQuad(in ray, origin, axisX, axisY, axisZ, PLANE_MIN * scale, PLANE_MAX * scale, out var tXy) && tXy < bestPlaneT)
                {
                    bestPlaneT = tXy;
                    bestPlane = GizmoHandle.TranslateXY;
                }

                if (TryHitPlanarQuad(in ray, origin, axisX, axisZ, axisY, PLANE_MIN * scale, PLANE_MAX * scale, out var tXz) && tXz < bestPlaneT)
                {
                    bestPlaneT = tXz;
                    bestPlane = GizmoHandle.TranslateXZ;
                }

                if (TryHitPlanarQuad(in ray, origin, axisY, axisZ, axisX, PLANE_MIN * scale, PLANE_MAX * scale, out var tYz) && tYz < bestPlaneT)
                {
                    bestPlane = GizmoHandle.TranslateYZ;
                }

                if (bestPlane != GizmoHandle.None)
                {
                    return bestPlane;
                }

                return HitTestAxes(in ray, origin, axisX, axisY, axisZ, 0.0f, TRANSLATE_TIP_END * scale, hitRadius, isScale: false);
            }

            case GizmoOperation.Rotate:
            {
                var bestRing = GizmoHandle.None;
                var bestRingT = float.MaxValue;
                var ringRadius = ROTATE_RADIUS * scale;

                if (TryHitRing(in ray, origin, axisX, ringRadius, hitRadius, out var tRx) && tRx < bestRingT)
                {
                    bestRingT = tRx;
                    bestRing = GizmoHandle.RotateX;
                }

                if (TryHitRing(in ray, origin, axisY, ringRadius, hitRadius, out var tRy) && tRy < bestRingT)
                {
                    bestRingT = tRy;
                    bestRing = GizmoHandle.RotateY;
                }

                if (TryHitRing(in ray, origin, axisZ, ringRadius, hitRadius, out var tRz) && tRz < bestRingT)
                {
                    bestRing = GizmoHandle.RotateZ;
                }

                if (bestRing != GizmoHandle.None)
                {
                    return bestRing;
                }

                var screenNormal = math.normalizesafe(origin - ray.Origin, new float3(0.0f, 0.0f, 1.0f));
                if (TryHitRing(in ray, origin, screenNormal, ROTATE_SCREEN_RADIUS * scale, SCREEN_RING_HIT_FACTOR * scale, out _))
                {
                    return GizmoHandle.RotateScreen;
                }

                return GizmoHandle.None;
            }

            case GizmoOperation.Scale:
            {
                if (RayPointDistance(in ray, origin) < (SCALE_CENTER_HALF * 1.4f) * scale)
                {
                    return GizmoHandle.ScaleUniform;
                }

                var startOff = SCALE_CENTER_HALF * scale;
                var endOff = (AXIS_LENGTH + SCALE_TIP_HALF) * scale;
                return HitTestAxes(in ray, origin, axisX, axisY, axisZ, startOff, endOff, hitRadius, isScale: true);
            }

            default:
                return GizmoHandle.None;
        }
    }

    private static GizmoHandle HitTestAxes(in GizmoRay ray, float3 origin, float3 axisX, float3 axisY, float3 axisZ, float startOffset, float endOffset, float hitRadius, bool isScale)
    {
        var bestHandle = GizmoHandle.None;
        var bestDist = hitRadius;

        var dX = RaySegmentDistance(in ray, origin + axisX * startOffset, origin + axisX * endOffset);
        if (dX < bestDist)
        {
            bestDist = dX;
            bestHandle = isScale ? GizmoHandle.ScaleX : GizmoHandle.TranslateX;
        }

        var dY = RaySegmentDistance(in ray, origin + axisY * startOffset, origin + axisY * endOffset);
        if (dY < bestDist)
        {
            bestDist = dY;
            bestHandle = isScale ? GizmoHandle.ScaleY : GizmoHandle.TranslateY;
        }

        var dZ = RaySegmentDistance(in ray, origin + axisZ * startOffset, origin + axisZ * endOffset);
        if (dZ < bestDist)
        {
            bestHandle = isScale ? GizmoHandle.ScaleZ : GizmoHandle.TranslateZ;
        }

        return bestHandle;
    }

    private static bool TryHitPlanarQuad(in GizmoRay ray, float3 origin, float3 axisU, float3 axisV, float3 planeNormal, float minExtent, float maxExtent, out float hitT)
    {
        hitT = 0.0f;
        var denom = math.dot(ray.Direction, planeNormal);
        if (MathF.Abs(denom) <= 1e-5f)
        {
            return false;
        }

        var t = math.dot(origin - ray.Origin, planeNormal) / denom;
        if (t <= 0.0f)
        {
            return false;
        }

        var offset = (ray.Origin + ray.Direction * t) - origin;
        var u = math.dot(offset, axisU);
        var v = math.dot(offset, axisV);
        if (u >= minExtent && u <= maxExtent && v >= minExtent && v <= maxExtent)
        {
            hitT = t;
            return true;
        }

        return false;
    }

    private static bool TryHitRing(in GizmoRay ray, float3 origin, float3 ringNormal, float radius, float hitThreshold, out float hitT)
    {
        hitT = 0.0f;
        var denom = math.dot(ray.Direction, ringNormal);
        if (MathF.Abs(denom) <= 0.02f)
        {
            return false;
        }

        var t = math.dot(origin - ray.Origin, ringNormal) / denom;
        if (t <= 0.0f)
        {
            return false;
        }

        var distFromCenter = math.length((ray.Origin + ray.Direction * t) - origin);
        if (MathF.Abs(distFromCenter - radius) < hitThreshold)
        {
            hitT = t;
            return true;
        }

        return false;
    }

    private static bool TryProjectRayOntoAxis(in GizmoRay ray, float3 origin, float3 axis, out float axisParam)
    {
        var w = ray.Origin - origin;
        var b = math.dot(ray.Direction, axis);
        var d = math.dot(ray.Direction, w);
        var e = math.dot(axis, w);
        var denom = 1.0f - b * b;

        if (denom < 1e-5f)
        {
            axisParam = 0.0f;
            return false;
        }

        var s = (e - b * d) / denom;
        var rayT = b * s - d;
        if (rayT <= 0.0f)
        {
            axisParam = 0.0f;
            return false;
        }

        axisParam = s;
        return true;
    }

    private static bool TryIntersectPlane(in GizmoRay ray, float3 planeOrigin, float3 planeNormal, out float3 hitPoint)
    {
        var denom = math.dot(ray.Direction, planeNormal);
        if (MathF.Abs(denom) <= 1e-5f)
        {
            hitPoint = planeOrigin;
            return false;
        }

        var t = math.dot(planeOrigin - ray.Origin, planeNormal) / denom;
        if (t <= 0.0f)
        {
            hitPoint = planeOrigin;
            return false;
        }

        hitPoint = ray.Origin + ray.Direction * t;
        return true;
    }

    private static float RaySegmentDistance(in GizmoRay ray, float3 segA, float3 segB)
    {
        var u = ray.Direction;
        var v = segB - segA;
        var w = ray.Origin - segA;
        var a = math.dot(u, u);
        var b = math.dot(u, v);
        var c = math.dot(v, v);
        var d = math.dot(u, w);
        var e = math.dot(v, w);
        var denom = a * c - b * b;

        float sc;
        float tc;

        if (denom < 1e-7f)
        {
            sc = 0.0f;
            tc = c > 1e-7f ? math.clamp(e / c, 0.0f, 1.0f) : 0.0f;
        }
        else
        {
            sc = (b * e - c * d) / denom;
            tc = (a * e - b * d) / denom;
            if (tc < 0.0f)
            {
                tc = 0.0f;
                sc = a > 1e-7f ? math.max(0.0f, -d / a) : 0.0f;
            }
            else if (tc > 1.0f)
            {
                tc = 1.0f;
                sc = a > 1e-7f ? math.max(0.0f, (b - d) / a) : 0.0f;
            }
            else if (sc < 0.0f)
            {
                sc = 0.0f;
                tc = c > 1e-7f ? math.clamp(e / c, 0.0f, 1.0f) : 0.0f;
            }
        }

        if (sc < 0.0f)
        {
            sc = 0.0f;
        }

        return math.length(w + sc * u - tc * v);
    }

    private static float RayPointDistance(in GizmoRay ray, float3 point)
    {
        var t = math.max(0.0f, math.dot(point - ray.Origin, ray.Direction));
        return math.length(point - (ray.Origin + ray.Direction * t));
    }

    private static void ComputeScreenPlaneBasis(float3 normal, out float3 screenRight, out float3 screenUp)
    {
        var worldUp = MathF.Abs(normal.y) > 0.98f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f);
        screenRight = math.normalizesafe(math.cross(worldUp, normal), new float3(1.0f, 0.0f, 0.0f));
        screenUp = math.normalizesafe(math.cross(normal, screenRight), new float3(0.0f, 1.0f, 0.0f));
    }

    private static float ComputeGizmoScale(float3 origin, float3 cameraPos)
    {
        return MathF.Max(0.2f, math.length(origin - cameraPos) * 0.16f);
    }

    private static float ClampScaleComponent(float candidate, float original)
    {
        if (original >= 0.0f)
        {
            return MathF.Max(MIN_SCALE_VALUE, candidate);
        }

        return MathF.Abs(candidate) < MIN_SCALE_VALUE ? -MIN_SCALE_VALUE : candidate;
    }

    private static bool TryGetGizmoFrame(EntityManager em, EntityNode? activeEntity, GizmoOperation operation, GizmoSpace space, out GizmoFrame frame)
    {
        if (activeEntity == null || !activeEntity.EcsEntity.IsValid || !em.Exists(activeEntity.EcsEntity))
        {
            frame = default;
            return false;
        }

        var entity = activeEntity.EcsEntity;
        var hasLocal = em.HasComponent<LocalTransform>(entity);
        var hasLtw = em.HasComponent<LocalToWorld>(entity);
        if (!hasLocal && !hasLtw)
        {
            frame = default;
            return false;
        }

        var hasParentWorld = false;
        var parentWorldMtx = float4x4.identity;
        if (em.HasComponent<Hierarchy>(entity))
        {
            var parent = em.GetComponent<Hierarchy>(entity).parent;
            if (parent.IsValid && em.Exists(parent) && em.HasComponent<LocalToWorld>(parent))
            {
                parentWorldMtx = em.GetComponent<LocalToWorld>(parent).matrix;
                hasParentWorld = true;
            }
        }

        float4x4 worldMtx;
        if (hasLocal)
        {
            var localMtx = em.GetComponent<LocalTransform>(entity).ToMatrix();
            worldMtx = hasParentWorld ? math.mul(parentWorldMtx, localMtx) : localMtx;
        }
        else
        {
            worldMtx = em.GetComponent<LocalToWorld>(entity).matrix;
        }

        worldMtx.GetTRS(out var origin, out var worldRot, out var worldScale);
        var axisX = new float3(1.0f, 0.0f, 0.0f);
        var axisY = new float3(0.0f, 1.0f, 0.0f);
        var axisZ = new float3(0.0f, 0.0f, 1.0f);

        if (operation == GizmoOperation.Scale || space == GizmoSpace.Local)
        {
            axisX = math.normalizesafe(math.mul(worldRot, new float3(1.0f, 0.0f, 0.0f)), new float3(1.0f, 0.0f, 0.0f));
            axisY = math.normalizesafe(math.mul(worldRot, new float3(0.0f, 1.0f, 0.0f)), new float3(0.0f, 1.0f, 0.0f));
            axisZ = math.normalizesafe(math.mul(worldRot, new float3(0.0f, 0.0f, 1.0f)), new float3(0.0f, 0.0f, 1.0f));
        }

        frame = new GizmoFrame
        {
            Origin = origin,
            WorldRotation = worldRot,
            WorldScale = worldScale,
            AxisX = axisX,
            AxisY = axisY,
            AxisZ = axisZ,
            HasLocalTransform = hasLocal,
            HasParentWorld = hasParentWorld,
            ParentWorldMatrix = parentWorldMtx,
        };
        return true;
    }

    private static ComponentNode? FindComponentNode(EntityNode entity, Type componentType)
    {
        for (var i = 0; i < entity.Components.Count; i++)
        {
            if (entity.Components[i].ComponentType == componentType)
            {
                return entity.Components[i];
            }
        }

        return null;
    }

    private static PropertyNode? FindPropertyNode(ComponentNode? comp, string propertyName)
    {
        return comp?.FindProperty(propertyName);
    }

    private static uint PackRgba(byte r, byte g, byte b, byte a)
    {
        return (uint)(r | (g << 8) | (b << 16) | (a << 24));
    }

#if GHOST_EDITOR
    private static void DrawTranslateGizmo(GhostRenderPayload payload, float3 origin, float3 axisX, float3 axisY, float3 axisZ, float scale, GizmoHandle highlighted)
    {
        var minExt = PLANE_MIN * scale;
        var maxExt = PLANE_MAX * scale;
        var xyHover = highlighted == GizmoHandle.TranslateXY;
        var xzHover = highlighted == GizmoHandle.TranslateXZ;
        var yzHover = highlighted == GizmoHandle.TranslateYZ;

        DrawPlanarHandle(payload, origin, axisX, axisY, minExt, maxExt, xyHover ? COLOR_PLANE_HOVER_FILL : COLOR_XY_FILL, xyHover ? COLOR_HOVER : COLOR_Z);
        DrawPlanarHandle(payload, origin, axisX, axisZ, minExt, maxExt, xzHover ? COLOR_PLANE_HOVER_FILL : COLOR_XZ_FILL, xzHover ? COLOR_HOVER : COLOR_Y);
        DrawPlanarHandle(payload, origin, axisY, axisZ, minExt, maxExt, yzHover ? COLOR_PLANE_HOVER_FILL : COLOR_YZ_FILL, yzHover ? COLOR_HOVER : COLOR_X);

        DrawTranslateAxis(payload, origin, axisX, axisY, axisZ, scale, highlighted == GizmoHandle.TranslateX ? COLOR_HOVER : COLOR_X, highlighted == GizmoHandle.TranslateX);
        DrawTranslateAxis(payload, origin, axisY, axisZ, axisX, scale, highlighted == GizmoHandle.TranslateY ? COLOR_HOVER : COLOR_Y, highlighted == GizmoHandle.TranslateY);
        DrawTranslateAxis(payload, origin, axisZ, axisX, axisY, scale, highlighted == GizmoHandle.TranslateZ ? COLOR_HOVER : COLOR_Z, highlighted == GizmoHandle.TranslateZ);
    }

    private static void DrawTranslateAxis(GhostRenderPayload payload, float3 origin, float3 axis, float3 orthoU, float3 orthoV, float scale, uint color, bool isHighlighted)
    {
        var shaftEnd = origin + axis * (TRANSLATE_CONE_START * scale);
        var tip = origin + axis * (TRANSLATE_TIP_END * scale);
        payload.AddGizmoLine(origin, shaftEnd, color, isHighlighted ? 3.5f : 2.5f, overlay: true, occludedXRay: false);
        DrawCone(payload, shaftEnd, tip, orthoU, orthoV, TRANSLATE_CONE_RADIUS * scale, 12, color);
    }

    private static void DrawPlanarHandle(GhostRenderPayload payload, float3 origin, float3 axisU, float3 axisV, float minExtent, float maxExtent, uint fillColor, uint borderColor)
    {
        var p00 = origin + axisU * minExtent + axisV * minExtent;
        var p10 = origin + axisU * maxExtent + axisV * minExtent;
        var p11 = origin + axisU * maxExtent + axisV * maxExtent;
        var p01 = origin + axisU * minExtent + axisV * maxExtent;

        payload.AddGizmoTriangle(p00, p01, p11, fillColor, overlay: true);
        payload.AddGizmoTriangle(p00, p11, p10, fillColor, overlay: true);

        payload.AddGizmoLine(p00, p10, borderColor, 1.5f, overlay: true, occludedXRay: false);
        payload.AddGizmoLine(p10, p11, borderColor, 1.5f, overlay: true, occludedXRay: false);
        payload.AddGizmoLine(p11, p01, borderColor, 1.5f, overlay: true, occludedXRay: false);
        payload.AddGizmoLine(p01, p00, borderColor, 1.5f, overlay: true, occludedXRay: false);
    }

    private static void DrawRotateGizmo(GhostRenderPayload payload, in GizmoFrame frame, float scale, float3 cameraPos, float3 cameraForward, GizmoHandle highlighted)
    {
        var radius = ROTATE_RADIUS * scale;
        var rxHover = highlighted == GizmoHandle.RotateX;
        var ryHover = highlighted == GizmoHandle.RotateY;
        var rzHover = highlighted == GizmoHandle.RotateZ;
        var rsHover = highlighted == GizmoHandle.RotateScreen;

        DrawRing(payload, frame.Origin, frame.AxisY, frame.AxisZ, radius, 48, rxHover ? COLOR_HOVER : COLOR_X, rxHover ? 3.5f : 2.4f);
        DrawRing(payload, frame.Origin, frame.AxisZ, frame.AxisX, radius, 48, ryHover ? COLOR_HOVER : COLOR_Y, ryHover ? 3.5f : 2.4f);
        DrawRing(payload, frame.Origin, frame.AxisX, frame.AxisY, radius, 48, rzHover ? COLOR_HOVER : COLOR_Z, rzHover ? 3.5f : 2.4f);

        var viewDir = math.normalizesafe(frame.Origin - cameraPos, cameraForward);
        ComputeScreenPlaneBasis(viewDir, out var screenU, out var screenV);
        DrawRing(payload, frame.Origin, screenU, screenV, ROTATE_SCREEN_RADIUS * scale, 48, rsHover ? COLOR_HOVER : COLOR_SCREEN_RING, rsHover ? 2.8f : 1.6f);
    }

    private static void DrawScaleGizmo(GhostRenderPayload payload, float3 origin, float3 axisX, float3 axisY, float3 axisZ, float scale, GizmoHandle highlighted)
    {
        DrawScaleAxis(payload, origin, axisX, axisY, axisZ, scale, highlighted == GizmoHandle.ScaleX ? COLOR_HOVER : COLOR_X, highlighted == GizmoHandle.ScaleX);
        DrawScaleAxis(payload, origin, axisY, axisZ, axisX, scale, highlighted == GizmoHandle.ScaleY ? COLOR_HOVER : COLOR_Y, highlighted == GizmoHandle.ScaleY);
        DrawScaleAxis(payload, origin, axisZ, axisX, axisY, scale, highlighted == GizmoHandle.ScaleZ ? COLOR_HOVER : COLOR_Z, highlighted == GizmoHandle.ScaleZ);

        DrawSolidBox(payload, origin, axisX, axisY, axisZ, SCALE_CENTER_HALF * scale, highlighted == GizmoHandle.ScaleUniform ? COLOR_HOVER : COLOR_CENTER);
    }

    private static void DrawScaleAxis(GhostRenderPayload payload, float3 origin, float3 axis, float3 orthoU, float3 orthoV, float scale, uint color, bool isHighlighted)
    {
        var start = origin + axis * (SCALE_CENTER_HALF * scale);
        var tipCenter = origin + axis * (AXIS_LENGTH * scale);
        payload.AddGizmoLine(start, tipCenter, color, isHighlighted ? 3.5f : 2.5f, overlay: true, occludedXRay: false);
        DrawSolidBox(payload, tipCenter, axis, orthoU, orthoV, SCALE_TIP_HALF * scale, color);
    }

    private static void DrawRing(GhostRenderPayload payload, float3 center, float3 axisU, float3 axisV, float radius, int segments, uint color, float thickness)
    {
        var step = MathF.PI * 2.0f / segments;
        var prev = center + axisU * radius;
        for (var i = 1; i <= segments; i++)
        {
            var angle = i * step;
            var next = center + (axisU * MathF.Cos(angle) + axisV * MathF.Sin(angle)) * radius;
            payload.AddGizmoLine(prev, next, color, thickness, overlay: true, occludedXRay: false);
            prev = next;
        }
    }

    private static void DrawCone(GhostRenderPayload payload, float3 baseCenter, float3 tip, float3 orthoU, float3 orthoV, float radius, int segments, uint color)
    {
        var step = MathF.PI * 2.0f / segments;
        var prev = baseCenter + orthoU * radius;
        for (var i = 1; i <= segments; i++)
        {
            var angle = i * step;
            var next = baseCenter + (orthoU * MathF.Cos(angle) + orthoV * MathF.Sin(angle)) * radius;
            payload.AddGizmoTriangle(prev, next, tip, color, overlay: true);
            payload.AddGizmoTriangle(baseCenter, next, prev, color, overlay: true);
            prev = next;
        }
    }

    private static void DrawSolidBox(GhostRenderPayload payload, float3 center, float3 axisX, float3 axisY, float3 axisZ, float halfExtent, uint color)
    {
        var rx = axisX * halfExtent;
        var uy = axisY * halfExtent;
        var fz = axisZ * halfExtent;

        var p000 = center - rx - uy - fz;
        var p100 = center + rx - uy - fz;
        var p110 = center + rx + uy - fz;
        var p010 = center - rx + uy - fz;
        var p001 = center - rx - uy + fz;
        var p101 = center + rx - uy + fz;
        var p111 = center + rx + uy + fz;
        var p011 = center - rx + uy + fz;

        payload.AddGizmoTriangle(p000, p010, p110, color, overlay: true);
        payload.AddGizmoTriangle(p000, p110, p100, color, overlay: true);

        payload.AddGizmoTriangle(p101, p111, p011, color, overlay: true);
        payload.AddGizmoTriangle(p101, p011, p001, color, overlay: true);

        payload.AddGizmoTriangle(p001, p011, p010, color, overlay: true);
        payload.AddGizmoTriangle(p001, p010, p000, color, overlay: true);

        payload.AddGizmoTriangle(p100, p110, p111, color, overlay: true);
        payload.AddGizmoTriangle(p100, p111, p101, color, overlay: true);

        payload.AddGizmoTriangle(p010, p011, p111, color, overlay: true);
        payload.AddGizmoTriangle(p010, p111, p110, color, overlay: true);

        payload.AddGizmoTriangle(p001, p000, p100, color, overlay: true);
        payload.AddGizmoTriangle(p001, p100, p101, color, overlay: true);
    }
#endif
}
