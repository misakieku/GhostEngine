#ifndef GHOST_PROPERTIES_HLSL
#define GHOST_PROPERTIES_HLSL

#include "Common.hlsl"

#define GLOBAL_BINDLESS_SIG \
    "RootFlags(ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT | " \
    "CBV_SRV_UAV_HEAP_DIRECTLY_INDEXED | " \
    "SAMPLER_HEAP_DIRECTLY_INDEXED), " \
    "RootConstants(num32BitConstants=4, b0, space=0), " \
    "CBV(b1, space=0, flags=DATA_STATIC_WHILE_SET_AT_EXECUTE), " \
    "CBV(b2, space=0, flags=DATA_STATIC_WHILE_SET_AT_EXECUTE), " \
    "CBV(b3, space=0, flags=DATA_STATIC_WHILE_SET_AT_EXECUTE)"

// TODO: This should be auto generated to match the c# side.

struct Frustum
{
    float4 planes[6];
};

struct PushConstantData
{
    uint userData0;
    uint userData1;
    uint userData2;
    uint userData3;
};

struct FrameData
{
    BYTE_ADDRESS_BUFFER sceneBuffer;
    BYTE_ADDRESS_BUFFER paletteOffsetBuffer;          // global PaletteOffsetBuffer
    BYTE_ADDRESS_BUFFER materialIndexBuffer;          // global MaterialIndexBuffer
    BYTE_ADDRESS_BUFFER materialBuffer;               // global MaterialPoolBuffer
    BYTE_ADDRESS_BUFFER punctualLightsBuffer;         // global GPUPunctualLight buffer
    uint punctualLightCount;                          // number of punctual lights
    BYTE_ADDRESS_BUFFER directionalLightBuffer;       // global GPUDirectionalLight buffer
    uint directionalLightCount;                       // number of directional lights
    int primaryDirectionalLightIndex;                 // index of primary shadow-casting directional light (-1 if none)
    BYTE_ADDRESS_BUFFER activeInstanceIndicesBuffer;  // dense active instance indices -> sparse sceneBuffer index
    BYTE_ADDRESS_BUFFER pagePoolBuffer;               // global 128KB Page Pool buffer
    BYTE_ADDRESS_BUFFER pageTableBuffer;              // global Page Table buffer (pageID -> physicalSlot)
};

struct ViewData
{
    float4x4 viewMatrix;
    float4x4 projectionMatrix;
    float4x4 viewProjectionMatrix;
    float4x4 preVPMatrix;
    float4x4 invViewProjectionMatrix;
    float3 cameraPositionWS;
    float nearClip;
    float3 cameraDirection;
    float farClip;
    float4 screenSize;  // xy: size, zw: 1/size
    float4 scaleBias;   // For dynamic resolution and relative mode texture. xy: scale, zw: offset
    float4 jitterParams; // xy: current UV jitter, zw: previous UV jitter
    uint frameIndex;
    uint3 _viewDataPad;
    float4 heightFogParams; // x: extinction, y: heightFalloff, z: baseHeight, w: maxDistance
    Frustum frustum;
};

struct InstanceData
{
    float4x4 localToWorld;
    BYTE_ADDRESS_BUFFER meshBuffer;
    uint materialPaletteIndex;  // index into PaletteOffsetBuffer
    uint pickingEntityId;       // 1-based Entity.ID for editor picking (0 in shipping builds)
    uint pad1;
};

cbuffer PushConstants : register(b0)
{
    PushConstantData g_PushConstantData;
};

cbuffer cbViewData : register(b1)
{
    ViewData g_ViewData;
};

cbuffer cbFrameData : register(b2)
{
    FrameData g_FrameData;
};

template<typename T>
T LoadMaterialData(uint byteOffset)
{
    ByteAddressBuffer buf = GET_BUFFER(g_FrameData.materialBuffer);
    return buf.Load<T>(byteOffset);
}

#endif // GHOST_PROPERTIES_HLSL
