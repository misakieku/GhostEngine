// ============================================================
// GhostEngine Unified Visibility Pass (Lit / Unlit)
// ============================================================

#ifndef GHOST_TEMPLATE_VISIBILITY
#define GHOST_TEMPLATE_VISIBILITY

#if defined(GHOST_TEMPLATE_LIT)
#include "Lit/Lit_Common.template.hlsl"
#elif defined(GHOST_TEMPLATE_UNLIT)
#include "Unlit/Unlit_Common.template.hlsl"
#else
#error "Unsupported template type for visibility."
#endif

#include "EngineResources/Shaders/Mesh.hlsl"
#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/CullCommon.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/MaterialEncoding.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/VisibilityBufferEncoding.hlsl"
#include "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl"

cbuffer PassProperties : register(b3, space0)
{
    VisibilityShaderProperties g_Properties;
};

struct VisibilityPixelInput
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
    nointerpolation uint visibleMeshletIndex : INSTANCE_ID;
    nointerpolation uint localMaterialIndex : MATERIAL_ID;
    nointerpolation uint materialBufferIndex : CBUFFER_ID;
    nointerpolation uint variantIndex : VARIANT_ID;
};

struct VisibilityPrimitiveOutput
{
    uint primitiveID : SV_PrimitiveID;
    bool cullPrim : SV_CullPrimitive;
};

// Speculative early-Z test via non-atomic 64-bit load
bool VisibilitySpeculativeEarlyZ(uint2 pixelCoord, float depth, TEXTURE2D visBufferIndex, out uint64_t currentPacked)
{
    RWTexture2D<uint64_t> visBuffer = GET_TEXTURE2D(visBufferIndex);
    currentPacked = visBuffer[pixelCoord];

    uint currentDepthInt = (uint)(currentPacked >> VBUFFER_DEPTH_SHIFT);
    uint depthInt = asuint(depth);

    // In Reversed-Z, a closer fragment has a strictly greater depth integer
    return (depthInt > currentDepthInt);
}

// Writes visibility buffer entry via 64-bit atomic max
void VisibilityWritePixelAtomic(TEXTURE2D visBufferIndex, uint2 pixelCoord, float depth, uint visibleMeshletIndex, uint primitiveID)
{
    RWTexture2D<uint64_t> visBuffer = GET_TEXTURE2D(visBufferIndex);
    uint64_t newPacked = PackVisibility64(depth, visibleMeshletIndex, primitiveID);
    InterlockedMax(visBuffer[pixelCoord], newPacked);
}

#define VISIBILITY_MS_THREADS 64

struct SharedMeshletState
{
    float4x4 worldViewProj;
    float3 worldBoundsMin;
    float positionQuantStep;
    uint pageBufferIndex;
    uint pageBase;
    uint vertexOffset;
    uint triangleOffset;
    uint packedQuantOrigin0;
    uint packedQuantOrigin1;
    uint packedFormat;
    uint vertexCount;
    uint triangleCount;
    uint visibleMeshletIndex;
    uint localMaterialIndex;
    uint materialBufferIndex;
    uint variantIndex;
    uint meshFlags;
    uint currBonePaletteOffset;
    float doubleSided;
};

groupshared SharedMeshletState s_Meshlet;
groupshared float4 g_VertexPositions[MAX_VERTICES_PER_MESHLET];

[numthreads(VISIBILITY_MS_THREADS, 1, 1)]
[outputtopology("triangle")]
void MSMain(
    uint groupID : SV_GroupID,
    uint groupThreadID : SV_GroupThreadID,
    out vertices VisibilityPixelInput outVerts[MAX_VERTICES_PER_MESHLET],
    out indices uint3 outTris[MAX_TRIANGLES_PER_MESHLET],
    out primitives VisibilityPrimitiveOutput outPrims[MAX_TRIANGLES_PER_MESHLET])
{
    if (groupThreadID == 0)
    {
        ByteAddressBuffer matBuf = GET_BUFFER(g_FrameData.materialBuffer);

        BYTE_ADDRESS_BUFFER visibleBufferIndex = g_Properties.visibleBufferIndex;
        BYTE_ADDRESS_BUFFER binOffsetsIndex = g_Properties.binOffsetsIndex;
        uint targetVariantIndex = g_Properties.packedBinAndPass >> 1u;
        uint passBit = (g_Properties.packedBinAndPass & 1u) << 23u;

        ByteAddressBuffer binOffsetsBuffer = GET_BUFFER(binOffsetsIndex);

        uint binStartOffset = binOffsetsBuffer.Load(targetVariantIndex * 4u);
        uint binnedSlot = binStartOffset + groupID;

        StructuredBuffer<VisibleMeshletEntry> visibleMeshlets = GET_BUFFER(visibleBufferIndex);
        VisibleMeshletEntry visible = visibleMeshlets[binnedSlot];

        InstanceData instanceData = LoadData<InstanceData>(g_FrameData.sceneBuffer, visible.instanceIndex);
        MeshData meshData = LoadData<MeshData>(instanceData.meshBuffer, 0);
        Meshlet meshlet = LoadMeshlet(visible.meshletIndex, meshData);

        uint vertexCount = meshlet.packedCounts & 0xFFu;
        uint triangleCount = (meshlet.packedCounts >> 8) & 0xFFu;
        uint localMaterialIndex = (meshlet.packedCounts >> 16) & 0xFFu;

        uint packedMaterial = LoadMaterialBindlessIndex(g_FrameData.paletteOffsetBuffer, g_FrameData.materialIndexBuffer, instanceData.materialPaletteIndex, localMaterialIndex);

        uint materialBufferIndex = UnpackMaterialByteOffset(packedMaterial);
        uint variantIndex = UnpackMaterialVariantIndex(packedMaterial);

        float doubleSided = asfloat(matBuf.Load(materialBufferIndex + 12u));

        float4x4 localToRWS = ApplyCameraTranslationToMatrix(instanceData.localToWorld);
        float4x4 worldViewProj = mul(g_ViewData.viewProjectionMatrix, localToRWS);

        BYTE_ADDRESS_BUFFER pageBufferIndex;
        uint pageBase;
        GetMeshletPageBufferAndBase(meshData, UnpackMeshletPageIndex(meshlet.pageIndex), pageBufferIndex, pageBase);

        s_Meshlet.worldViewProj = worldViewProj;
        s_Meshlet.worldBoundsMin = meshData.worldBoundsMin;
        s_Meshlet.positionQuantStep = meshData.positionQuantStep;
        s_Meshlet.pageBufferIndex = pageBufferIndex;
        s_Meshlet.pageBase = pageBase;
        s_Meshlet.vertexOffset = meshlet.vertexOffset;
        s_Meshlet.triangleOffset = meshlet.triangleOffset;
        s_Meshlet.packedQuantOrigin0 = meshlet.packedQuantOrigin0;
        s_Meshlet.packedQuantOrigin1 = meshlet.packedQuantOrigin1;
        s_Meshlet.packedFormat = meshlet.packedFormat;
        s_Meshlet.vertexCount = vertexCount;
        s_Meshlet.triangleCount = triangleCount;
        s_Meshlet.visibleMeshletIndex = (binnedSlot & 0x7FFFFFu) | passBit;
        s_Meshlet.localMaterialIndex = localMaterialIndex;
        uint currBonePaletteOffset = INVALID_SKIN_INSTANCE;
        if (instanceData.skinInstanceIndex != INVALID_SKIN_INSTANCE && (meshData.meshFlags & MESH_FLAG_SKINNED) != 0u && IS_VALID_BUFFER(g_FrameData.skinInstanceBuffer))
        {
            StructuredBuffer<SkinInstanceData> skinBuf = GET_BUFFER(g_FrameData.skinInstanceBuffer);
            currBonePaletteOffset = skinBuf[instanceData.skinInstanceIndex].currBonePaletteOffset;
        }

        s_Meshlet.materialBufferIndex = materialBufferIndex;
        s_Meshlet.variantIndex = variantIndex;
        s_Meshlet.meshFlags = meshData.meshFlags;
        s_Meshlet.currBonePaletteOffset = currBonePaletteOffset;
        s_Meshlet.doubleSided = doubleSided;
    }

    GroupMemoryBarrierWithGroupSync();

    SetMeshOutputCounts(s_Meshlet.vertexCount, s_Meshlet.triangleCount);

    if (groupThreadID < s_Meshlet.vertexCount)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_Meshlet.pageBufferIndex);

        float3 pos = UnpackMeshletPosition(pageBuffer, s_Meshlet.pageBase, s_Meshlet.vertexOffset, s_Meshlet.packedQuantOrigin0, s_Meshlet.packedQuantOrigin1, s_Meshlet.packedFormat, s_Meshlet.worldBoundsMin, s_Meshlet.positionQuantStep, groupThreadID);
        pos = SkinMeshletPosition(pageBuffer, s_Meshlet.pageBase, s_Meshlet.packedFormat, s_Meshlet.meshFlags, s_Meshlet.currBonePaletteOffset, groupThreadID, pos);
        float2 uv = LoadMeshletUVOnly(pageBuffer, s_Meshlet.pageBase, s_Meshlet.packedFormat, s_Meshlet.meshFlags, groupThreadID);

        float4 clipPos = mul(s_Meshlet.worldViewProj, float4(pos, 1.0f));

        g_VertexPositions[groupThreadID] = clipPos;

        outVerts[groupThreadID].position = clipPos;
        outVerts[groupThreadID].uv = uv;
        outVerts[groupThreadID].visibleMeshletIndex = s_Meshlet.visibleMeshletIndex;
        outVerts[groupThreadID].localMaterialIndex = s_Meshlet.localMaterialIndex;
        outVerts[groupThreadID].materialBufferIndex = s_Meshlet.materialBufferIndex;
        outVerts[groupThreadID].variantIndex = s_Meshlet.variantIndex;
    }

    GroupMemoryBarrierWithGroupSync();

    [unroll(2)]
    for (uint primId = groupThreadID; primId < s_Meshlet.triangleCount; primId += VISIBILITY_MS_THREADS)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_Meshlet.pageBufferIndex);
        uint3 indices = UnpackMeshletTriangleIndices(pageBuffer, s_Meshlet.pageBase, s_Meshlet.triangleOffset, primId);

        float4 v0 = g_VertexPositions[indices.x];
        float4 v1 = g_VertexPositions[indices.y];
        float4 v2 = g_VertexPositions[indices.z];

        outTris[primId] = indices;
        outPrims[primId].primitiveID = primId;

        bool isCulled = false;
        if (s_Meshlet.doubleSided == 0.0f)
        {
            isCulled = !IsTriangleFrontFacing(v0, v1, v2);
        }
        
        if (!isCulled)
        {
            isCulled = IsTriangleOutsideFrustum(v0, v1, v2);
        }

        outPrims[primId].cullPrim = isCulled;
    }
}

void PSMain(VisibilityPixelInput input, uint primitiveID : SV_PrimitiveID)
{
    uint visBufferIndex = g_Properties.visBufferIndex;
    uint targetVariantIndex = g_Properties.packedBinAndPass >> 1u;
    uint2 pixelCoord = (uint2)input.position.xy;
    uint64_t currentVal;

    // Speculative early-Z test (non-atomic read)
    if (!VisibilitySpeculativeEarlyZ(pixelCoord, input.position.z, visBufferIndex, currentVal))
    {
        return;
    }

    if (targetVariantIndex > 0u)
    {
        ByteAddressBuffer matBuf = GET_BUFFER(g_FrameData.materialBuffer);
        float alphaClipThreshold = asfloat(matBuf.Load(input.materialBufferIndex + 20u));
        bool writeFeedback = (((pixelCoord.x & 3u) | ((pixelCoord.y & 3u) << 2u)) == (g_FrameData.frameIndex & 15u));
        ALPHA_STRATEGY strategy = ALPHA_STRATEGY::Create();
        float coverage = strategy.GetAlphaCoverage(input.materialBufferIndex, input.uv, writeFeedback);
        if (coverage < alphaClipThreshold)
        {
            discard;
        }
    }

    // 64-bit atomic max write
    VisibilityWritePixelAtomic(visBufferIndex, pixelCoord, input.position.z, input.visibleMeshletIndex, primitiveID);
}

#endif // GHOST_TEMPLATE_VISIBILITY
