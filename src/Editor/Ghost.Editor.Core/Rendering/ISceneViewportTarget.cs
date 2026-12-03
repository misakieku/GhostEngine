using Ghost.Core;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Editor.Core.Rendering;

/// <summary>
/// UI-agnostic offscreen Scene View render target contract consumed by <see cref="Systems.EditorCameraRenderSystem"/>
/// and <see cref="Systems.EditorRenderSystemGroup"/> across different editor host backends.
/// </summary>
public interface ISceneViewportTarget
{
    bool EnsureTexture(RenderEngine renderEngine, int frameIndex = 0);

    Handle<GPUTexture> GetTextureHandle(int frameIndex = 0);

    uint2 GetCurrentSize(int frameIndex = 0);
}
