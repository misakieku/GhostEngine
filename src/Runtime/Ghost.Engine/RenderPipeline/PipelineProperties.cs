using Ghost.Core.Graphics;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.Properties.hlsl")]
[StructLayout(LayoutKind.Sequential)]
public struct FrameBuffer
{
    public uint frameIndex;
    public uint sceneBuffer;
    public uint paletteOffsetBuffer;          // bindless index into PaletteOffsetBuffer
    public uint materialIndexBuffer;          // bindless index into MaterialIndexBuffer
    public uint materialBuffer;               // bindless index into Global MaterialPoolBuffer
    public uint punctualLightsBuffer;         // bindless index into GPUPunctualLight buffer
    public uint punctualLightCount;           // number of punctual + area lights gathered this frame
    public uint areaLightCount;               // number of area/tube lights at the tail of punctualLightsBuffer
    public uint directionalLightBuffer;       // bindless index into GPUDirectionalLight buffer
    public uint directionalLightCount;        // number of directional lights gathered this frame
    public int primaryDirectionalLightIndex;  // index of primary shadow-casting directional light (-1 if none)
    public uint activeInstanceIndicesBuffer;  // bindless index into dense active instance indices buffer
    public uint pagePoolBuffer;               // bindless index into Global Page Pool (128KB slabs)
    public uint pageTableBuffer;              // bindless index into Global Page Table (pageID -> physicalSlot)
    public uint vtTableBuffer;                // bindless index into compact vtId-indexed VirtualTextureGpuRecord buffer
    public uint vtTableCount;                 // active vtId slot count + 1
    public uint vtIndirectionBuffer;          // bindless index into srvIndex -> vtId indirection buffer
    public uint vtIndirectionCount;           // highest mapped SRV index + 1
    public uint vtMinMipBuffer;               // bindless index into unified VT minMip ByteAddressBuffer
    public uint vtTouchedBitmaskUav;          // bindless UAV index into 1-bit-per-vtId touched anchor bitmask
    public uint skinInstanceBuffer;           // bindless index into SkinInstanceData structured buffer
    public uint bonePaletteBuffer;            // bindless index into global double-buffered float3x4 bone palette
    public uint decalsBuffer;                 // bindless index into GPUDecal buffer
    public uint decalCount;                   // number of active decals gathered this frame
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.Properties.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ViewBuffer
{
    public float4x4 viewMatrix;
    public float4x4 projectionMatrix;
    public float4x4 viewProjectionMatrix;
    public float4x4 preVPMatrix;
    public float4x4 invViewProjectionMatrix;
    public float3 cameraPositionWS;
    public float nearClip;
    public float3 cameraDirection;
    public float farClip;
    public float4 screenSize; // xy: size, zw: 1/size
    public float4 scaleBias;  // For dynamic resolution and relative mode texture. xy: scale, zw: offset
    public float4 jitterParams; // xy: current UV jitter, zw: previous UV jitter
    public uint renderingLayerMask; // bitmask of enabled rendering layers
    public uint3 _viewDataPad;
    public float4 heightFogParams; // x: extinction, y: heightFalloff, z: baseHeight, w: maxDistance
    [GenerateAsHLSLType("float4", 6)]
    public Frustum frustum;
};
