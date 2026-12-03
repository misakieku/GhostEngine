using Ghost.Core;
using Ghost.Editor.Core.Rendering;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;

namespace Ghost.Editor.Core.Systems;

/// <summary>
/// Resizes the offscreen Scene View target when requested and submits the <see cref="EditorCamera"/> singleton view to <see cref="GhostRenderPayload"/>.
/// </summary>
[UpdateAfter<AddGPUInstanceSystem>]
[UpdateAfter<AddGPUViewSystem>]
[UpdateAfter<TransformSystem>]
[UpdateBefore<LightGatherSystem>]
public sealed class EditorCameraRenderSystem : SystemBase
{
    private readonly ISceneViewportTarget _viewportTarget;
    private RenderEngine _renderEngine = null!;
    private EditorViewportInputState? _inputState;
    private Identifier<EntityQuery> _volumeQueryID;

    public EditorCameraRenderSystem(ISceneViewportTarget viewportTarget)
    {
        _viewportTarget = viewportTarget;
    }

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _renderEngine = systemAPI.World.GetService<RenderEngine>();
        if (systemAPI.World.TryGetService<EditorViewportInputState>(out var inputState))
        {
            _inputState = inputState;
        }

        _volumeQueryID = QueryBuilder.New()
            .WithAll<RenderVolume, RenderVolumeDataContainer>()
            .Build(systemAPI.World);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var frameIndex = systemAPI.Time.FrameIndex;
        if (!_viewportTarget.EnsureTexture(_renderEngine, frameIndex))
        {
            return;
        }

        var em = systemAPI.World.EntityManager;
        ref var editorCam = ref em.GetOrCreateSingleton(EditorCamera.Default);

        var payload = (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(frameIndex);
        payload.DeltaTime = systemAPI.Time.DeltaTime;

        if (editorCam.viewId == uint.MaxValue)
        {
            editorCam.viewId = payload.AllocateView();
        }

        var targetHandle = _viewportTarget.GetTextureHandle(frameIndex);
        editorCam.camera.swapChainIndex = -1;
        editorCam.camera.colorTarget = targetHandle;
        editorCam.camera.depthTarget = Handle<GPUTexture>.Invalid;

        ref var volumeQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_volumeQueryID);
        var camPos = editorCam.localToWorld.c3.xyz;
        RenderVolumeSystem.EvaluateVolumesForView(em, ref volumeQuery, in camPos, editorCam.camera.renderingLayerMask, editorCam.viewId, payload);

        var renderView = new RenderView
        {
            localToWorld = editorCam.localToWorld,
            nearClipPlane = editorCam.camera.nearClipPlane,
            farClipPlane = editorCam.camera.farClipPlane,
            sensorSize = editorCam.camera.sensorSize,
            gateFit = editorCam.camera.gateFit,
            iso = editorCam.camera.iso,
            shutterSpeed = editorCam.camera.shutterSpeed,
            aperture = editorCam.camera.aperture,
            focalLength = editorCam.camera.focalLength,
            focusDistance = editorCam.camera.focusDistance,
            renderingLayerMask = editorCam.camera.renderingLayerMask,
        };

        var request = new RenderRequest
        {
            view = renderView,
            swapChainIndex = -1,
            colorTarget = targetHandle,
            depthTarget = Handle<GPUTexture>.Invalid,
            viewId = editorCam.viewId,
        };

        payload.AddRenderRequest(in request);
        _inputState?.PickingCoordinator.SubmitPendingForView(payload, editorCam.viewId);

#if GHOST_EDITOR
        if (_inputState?.CollectGizmosCallback != null)
        {
            payload.EnableGizmos = _inputState.ShowGizmos || _inputState.ShowGrid;
            payload.EnableEditorGrid = _inputState.ShowGrid;
            if (payload.EnableGizmos)
            {
                _inputState.CollectGizmosCallback(payload, editorCam, _viewportTarget.GetCurrentSize(frameIndex));
            }
        }
#endif
    }
}
