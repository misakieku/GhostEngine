#ifndef GHOST_VSM_RASTER_HLSL
#define GHOST_VSM_RASTER_HLSL

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Mesh.hlsl"
#include "EngineResources/Shaders/Utilities/CullCommon.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/MaterialEncoding.hlsl"
#include "EngineResources/Shaders/Lighting/VsmCommon.hlsl"

struct VsmShadowPixelInput
{
    float4 position : SV_POSITION;
    float4 clipDistances : SV_ClipDistance0;
    nointerpolation uint pageTableOffset : TEXCOORD1;
    nointerpolation uint pageTableSrv : TEXCOORD2;
    nointerpolation int2 cornerOffset : TEXCOORD3;
#if VSM_SHADOW_PIXEL_STAGE
    float2 uv : TEXCOORD0;
    nointerpolation uint materialBufferIndex : CBUFFER_ID;
#endif
};

struct VsmShadowPrimitiveOutput
{
    bool cullPrim : SV_CullPrimitive;
};

#define VSM_SHADOW_MS_THREADS 64

struct SharedVsmShadowMeshletState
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
    uint materialBufferIndex;
    uint pageTableOffset;
    uint pageTableSrv;
    int2 cornerOffset;
    float doubleSided;
};

groupshared SharedVsmShadowMeshletState s_VsmShadowMeshlet;
groupshared float4 g_VsmVertexPositions[MAX_VERTICES_PER_MESHLET];

[numthreads(VSM_SHADOW_MS_THREADS, 1, 1)]
[outputtopology("triangle")]
void MSMain(
    uint groupID : SV_GroupID,
    uint groupThreadID : SV_GroupThreadID,
    out vertices VsmShadowPixelInput outVerts[MAX_VERTICES_PER_MESHLET],
    out indices uint3 outTris[MAX_TRIANGLES_PER_MESHLET],
    out primitives VsmShadowPrimitiveOutput outPrims[MAX_TRIANGLES_PER_MESHLET])
{
    if (groupThreadID == 0)
    {
        STRUCT_BUFFER visibleBufferIndex = g_PushConstantData.userData0;
        uint projBufferSrv = g_PushConstantData.userData1;
        BYTE_ADDRESS_BUFFER binOffsetsIndex = g_PushConstantData.userData2;
        uint targetVariantIndex = g_PushConstantData.userData3 & 0xFFu;

        uint binnedSlot = groupID;
        if (IS_VALID_BUFFER(binOffsetsIndex))
        {
            ByteAddressBuffer binOffsetsBuffer = GET_BUFFER(binOffsetsIndex);
            uint binStartOffset = binOffsetsBuffer.Load(targetVariantIndex * 4u);
            binnedSlot = binStartOffset + groupID;
        }

        StructuredBuffer<UnbinnedMeshletEntry> visibleMeshlets = GET_BUFFER(visibleBufferIndex);
        UnbinnedMeshletEntry visible = visibleMeshlets[binnedSlot];

        uint clipmapIndex = visible.variantIndex & 0x7FFFu;
        bool isDynamicPass = (visible.variantIndex & 0x8000u) != 0u;
        VSMProjectionData proj = LoadDataAtOffset<VSMProjectionData>(projBufferSrv, sizeof(VSMProjectionData) * clipmapIndex);

        InstanceData instanceData = LoadData<InstanceData>(g_FrameData.sceneBuffer, visible.instanceIndex);
        MeshData meshData = LoadData<MeshData>(instanceData.meshBuffer, 0);
        Meshlet meshlet = LoadMeshlet(visible.meshletIndex, meshData);

        uint vertexCount = meshlet.packedCounts & 0xFFu;
        uint triangleCount = (meshlet.packedCounts >> 8) & 0xFFu;

        uint localMaterialIndex = (meshlet.packedCounts >> 16) & 0xFFu;
        uint packedMaterial = LoadMaterialBindlessIndex(g_FrameData.paletteOffsetBuffer, g_FrameData.materialIndexBuffer, instanceData.materialPaletteIndex, localMaterialIndex);
        uint materialBufferIndex = UnpackMaterialByteOffset(packedMaterial);

        ByteAddressBuffer matBuf = GET_BUFFER(g_FrameData.materialBuffer);
        float doubleSided = asfloat(matBuf.Load(materialBufferIndex + 12u));

        float4x4 localToRWS = ApplyCameraTranslationToMatrix(instanceData.localToWorld);
        float4x4 worldViewProj = mul(proj.worldToShadowViewProj, localToRWS);

        BYTE_ADDRESS_BUFFER pageBufferIndex;
        uint pageBase;
        GetMeshletPageBufferAndBase(meshData, meshlet.pageIndex, pageBufferIndex, pageBase);

        s_VsmShadowMeshlet.worldViewProj = worldViewProj;
        s_VsmShadowMeshlet.worldBoundsMin = meshData.worldBoundsMin;
        s_VsmShadowMeshlet.positionQuantStep = meshData.positionQuantStep;
        s_VsmShadowMeshlet.pageBufferIndex = pageBufferIndex;
        s_VsmShadowMeshlet.pageBase = pageBase;
        s_VsmShadowMeshlet.vertexOffset = meshlet.vertexOffset;
        s_VsmShadowMeshlet.triangleOffset = meshlet.triangleOffset;
        s_VsmShadowMeshlet.packedQuantOrigin0 = meshlet.packedQuantOrigin0;
        s_VsmShadowMeshlet.packedQuantOrigin1 = meshlet.packedQuantOrigin1;
        s_VsmShadowMeshlet.packedFormat = meshlet.packedFormat;
        s_VsmShadowMeshlet.vertexCount = vertexCount;
        s_VsmShadowMeshlet.triangleCount = triangleCount;
        s_VsmShadowMeshlet.materialBufferIndex = materialBufferIndex;
        s_VsmShadowMeshlet.pageTableOffset = proj.meta0.x;
        s_VsmShadowMeshlet.pageTableSrv = isDynamicPass ? proj.dynamicPageTableSrv : proj.meta0.w;
        s_VsmShadowMeshlet.cornerOffset = proj.cornerOffset.xy;
        s_VsmShadowMeshlet.doubleSided = doubleSided;
    }

    GroupMemoryBarrierWithGroupSync();

    SetMeshOutputCounts(s_VsmShadowMeshlet.vertexCount, s_VsmShadowMeshlet.triangleCount);

    if (groupThreadID < s_VsmShadowMeshlet.vertexCount)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_VsmShadowMeshlet.pageBufferIndex);
        float3 pos = UnpackMeshletPosition(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.vertexOffset, s_VsmShadowMeshlet.packedQuantOrigin0, s_VsmShadowMeshlet.packedQuantOrigin1, s_VsmShadowMeshlet.packedFormat, s_VsmShadowMeshlet.worldBoundsMin, s_VsmShadowMeshlet.positionQuantStep, groupThreadID);

        float4 clipPos = mul(s_VsmShadowMeshlet.worldViewProj, float4(pos, 1.0f));
        outVerts[groupThreadID].clipDistances = float4(
            clipPos.w + clipPos.x,
            clipPos.w - clipPos.x,
            clipPos.w + clipPos.y,
            clipPos.w - clipPos.y
        );

        g_VsmVertexPositions[groupThreadID] = clipPos;
        outVerts[groupThreadID].position = clipPos;
        outVerts[groupThreadID].pageTableOffset = s_VsmShadowMeshlet.pageTableOffset;
        outVerts[groupThreadID].pageTableSrv = s_VsmShadowMeshlet.pageTableSrv;
        outVerts[groupThreadID].cornerOffset = s_VsmShadowMeshlet.cornerOffset;

#if VSM_SHADOW_PIXEL_STAGE
        outVerts[groupThreadID].uv = LoadMeshletUVOnly(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.packedFormat, groupThreadID);
        outVerts[groupThreadID].materialBufferIndex = s_VsmShadowMeshlet.materialBufferIndex;
#endif
    }

    GroupMemoryBarrierWithGroupSync();

    [unroll(2)]
    for (uint primId = groupThreadID; primId < s_VsmShadowMeshlet.triangleCount; primId += VSM_SHADOW_MS_THREADS)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_VsmShadowMeshlet.pageBufferIndex);
        uint3 indices = UnpackMeshletTriangleIndices(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.triangleOffset, primId);

        float4 v0 = g_VsmVertexPositions[indices.x];
        float4 v1 = g_VsmVertexPositions[indices.y];
        float4 v2 = g_VsmVertexPositions[indices.z];

        outTris[primId] = indices;

        bool isCulled = false;
        if (s_VsmShadowMeshlet.doubleSided == 0.0f)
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

#if VSM_SHADOW_PIXEL_STAGE
void PSMain(VsmShadowPixelInput input)
{
    uint physPoolUav = g_PushConstantData.userData3 >> 8u;
    uint targetVariantIndex = g_PushConstantData.userData3 & 0xFFu;

    int2 virtualPx = (int2)input.position.xy;
    ByteAddressBuffer pageTable = GET_BUFFER(input.pageTableSrv);

    uint2 physPx;
    if (!VsmTryResolveWritablePhysicalPixel(pageTable, input.pageTableOffset, input.cornerOffset, virtualPx, physPx))
    {
        return;
    }

    float depth = saturate(input.position.z);
    uint depthInt = asuint(depth);

    RWTexture2D<uint> physPool = GET_TEXTURE2D(physPoolUav);
    if (depthInt <= physPool[physPx])
    {
        return;
    }

    if (targetVariantIndex > 0u)
    {
        ByteAddressBuffer matBuf = GET_BUFFER(g_FrameData.materialBuffer);
        float alphaClipThreshold = asfloat(matBuf.Load(input.materialBufferIndex + 20u));
        ALPHA_STRATEGY strategy = ALPHA_STRATEGY::Create();
        float coverage = strategy.GetAlphaCoverage(input.materialBufferIndex, input.uv, false);
        if (coverage < alphaClipThreshold)
        {
            return;
        }
    }

    InterlockedMax(physPool[physPx], depthInt);
}
#endif

#endif // GHOST_VSM_RASTER_HLSL
