using Ghost.Editor.Core.Rendering;
using Ghost.Engine.Systems;

namespace Ghost.Editor.Core.Systems;

/// <summary>
/// Editor render system group coordinating transform dirty propagation, GPU instance updates, and Scene View camera rendering.
/// </summary>
public sealed class EditorRenderSystemGroup : CoreRenderSystemGroup
{
    public EditorRenderSystemGroup(ISceneViewportTarget viewportTarget) : base(false, false)
    {
        AddSystem(new EditorTransformSystem());
        AddSystem(new EditorUpdateGPUInstanceSystem());
        AddSystem(new EditorCameraRenderSystem(viewportTarget));

        SortSystems();
    }
}
