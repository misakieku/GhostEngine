using Ghost.Core.Graphics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct TransparentPickingShaderProperties
    {
        public uint visibleMeshletsBufferIndex;
        public uint binOffsetsBufferIndex;
        public uint binIndex;
        public float alphaThreshold;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct PickingSeedShaderProperties
    {
        public uint visBufferIndex;
        public uint visibleMeshletsPass1;
        public uint visibleMeshletsPass2;
        public uint pickingIdUav;
        public uint pixelX;
        public uint pixelY;
        public uint renderWidth;
        public uint renderHeight;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential)]
    private struct PickingResolveShaderProperties
    {
        public uint pickingIdSrv;
        public uint resultBufferUav;
        public uint pixelX;
        public uint pixelY;
        public uint requestToken;
        public uint _pad0;
        public uint _pad1;
        public uint _pad2;
    }
}
