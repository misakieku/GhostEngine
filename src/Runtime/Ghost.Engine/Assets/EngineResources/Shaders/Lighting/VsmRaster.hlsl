#ifndef GHOST_VSM_RASTER_HLSL
#define GHOST_VSM_RASTER_HLSL

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Mesh.hlsl"
#include "EngineResources/Shaders/Utilities/CullCommon.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/MaterialEncoding.hlsl"
#include "EngineResources/Shaders/Lighting/VsmCommon.hlsl"
#include "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl"

cbuffer PassProperties : register(b3, space0)
{
    ShadowRasterShaderProperties g_Properties;
};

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
    uint clipmapIndex;
    uint pageFlagsSrv;
    uint pageFlagMipsSrv;
    uint targetFlagBit;
    int2 cornerOffset;
    uint meshFlags;
    uint currBonePaletteOffset;
    float doubleSided;
};

groupshared SharedVsmShadowMeshletState s_VsmShadowMeshlet;
groupshared float4 g_VsmVertexPositions[MAX_VERTICES_PER_MESHLET];
groupshared uint s_VsmMinPageX;
groupshared uint s_VsmMinPageY;
groupshared uint s_VsmMaxPageX;
groupshared uint s_VsmMaxPageY;
groupshared uint s_VsmHasInvalidW;
groupshared uint s_VsmDirtyTestEnabled;
groupshared uint s_VsmDirtyRectEmpty;
groupshared int4 s_VsmDirtyPageRect;
groupshared float4 s_VsmDirtyClipRect;

uint2 VsmClipPosToClampedPage(float4 clipPos)
{
    float2 ndc = clipPos.xy / max(clipPos.w, 1e-6f);
    float2 uv = saturate(ndc * float2(0.5f, -0.5f) + 0.5f);
    int maxPage = (int)VSM_LEVEL0_DIM_PAGES_XY - 1;
    return (uint2)clamp((int2)floor(uv * (float)VSM_LEVEL0_DIM_PAGES_XY), int2(0, 0), int2(maxPage, maxPage));
}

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
        STRUCT_BUFFER visibleBufferIndex = g_Properties.visibleBufferIndex;
        uint projBufferSrv = g_Properties.viewsBufferSrv;
        BYTE_ADDRESS_BUFFER binOffsetsIndex = g_Properties.binOffsetsIndex;
        uint targetVariantIndex = g_Properties.targetVariantIndex;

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
        GetMeshletPageBufferAndBase(meshData, UnpackMeshletPageIndex(meshlet.pageIndex), pageBufferIndex, pageBase);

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
        s_VsmShadowMeshlet.clipmapIndex = clipmapIndex;
        s_VsmShadowMeshlet.pageFlagsSrv = proj.pageFlagsSrv;
        s_VsmShadowMeshlet.pageFlagMipsSrv = proj.pageFlagMipsSrv;
        s_VsmShadowMeshlet.targetFlagBit = isDynamicPass ? VSM_FLAG_DYNAMIC_UNCACHED : VSM_FLAG_STATIC_UNCACHED;
        uint currBonePaletteOffset = INVALID_SKIN_INSTANCE;
        if (proj.cornerOffset.z == 0 && instanceData.skinInstanceIndex != INVALID_SKIN_INSTANCE && (meshData.meshFlags & MESH_FLAG_SKINNED) != 0u && IS_VALID_BUFFER(g_FrameData.skinInstanceBuffer))
        {
            StructuredBuffer<SkinInstanceData> skinBuf = GET_BUFFER(g_FrameData.skinInstanceBuffer);
            currBonePaletteOffset = skinBuf[instanceData.skinInstanceIndex].currBonePaletteOffset;
        }

        s_VsmShadowMeshlet.cornerOffset = proj.cornerOffset.xy;
        s_VsmShadowMeshlet.meshFlags = meshData.meshFlags;
        s_VsmShadowMeshlet.currBonePaletteOffset = currBonePaletteOffset;
        s_VsmShadowMeshlet.doubleSided = doubleSided;

        s_VsmMinPageX = VSM_LEVEL0_DIM_PAGES_XY - 1u;
        s_VsmMinPageY = VSM_LEVEL0_DIM_PAGES_XY - 1u;
        s_VsmMaxPageX = 0u;
        s_VsmMaxPageY = 0u;
        s_VsmHasInvalidW = 0u;
        s_VsmDirtyTestEnabled = 0u;
        s_VsmDirtyRectEmpty = 0u;
        s_VsmDirtyClipRect = float4(-1.0f, 1.0f, -1.0f, 1.0f);
    }

    GroupMemoryBarrierWithGroupSync();

    SetMeshOutputCounts(s_VsmShadowMeshlet.vertexCount, s_VsmShadowMeshlet.triangleCount);

    uint2 laneMinPage = uint2(VSM_LEVEL0_DIM_PAGES_XY - 1u, VSM_LEVEL0_DIM_PAGES_XY - 1u);
    uint2 laneMaxPage = uint2(0u, 0u);
    uint laneInvalidW = 0u;
    float4 localClipPos = 0.0f;

    if (groupThreadID < s_VsmShadowMeshlet.vertexCount)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_VsmShadowMeshlet.pageBufferIndex);
        float3 pos = UnpackMeshletPosition(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.vertexOffset, s_VsmShadowMeshlet.packedQuantOrigin0, s_VsmShadowMeshlet.packedQuantOrigin1, s_VsmShadowMeshlet.packedFormat, s_VsmShadowMeshlet.worldBoundsMin, s_VsmShadowMeshlet.positionQuantStep, groupThreadID);
        pos = SkinMeshletPosition(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.packedFormat, s_VsmShadowMeshlet.meshFlags, s_VsmShadowMeshlet.currBonePaletteOffset, groupThreadID, pos);

        localClipPos = mul(s_VsmShadowMeshlet.worldViewProj, float4(pos, 1.0f));
        if (localClipPos.w <= 0.0f)
        {
            laneInvalidW = 1u;
        }
        else
        {
            uint2 vPage = VsmClipPosToClampedPage(localClipPos);
            laneMinPage = vPage;
            laneMaxPage = vPage;
        }

        g_VsmVertexPositions[groupThreadID] = localClipPos;
        outVerts[groupThreadID].position = localClipPos;
        outVerts[groupThreadID].pageTableOffset = s_VsmShadowMeshlet.pageTableOffset;
        outVerts[groupThreadID].pageTableSrv = s_VsmShadowMeshlet.pageTableSrv;
        outVerts[groupThreadID].cornerOffset = s_VsmShadowMeshlet.cornerOffset;

#if VSM_SHADOW_PIXEL_STAGE
        outVerts[groupThreadID].uv = LoadMeshletUVOnly(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.packedFormat, s_VsmShadowMeshlet.meshFlags, groupThreadID);
        outVerts[groupThreadID].materialBufferIndex = s_VsmShadowMeshlet.materialBufferIndex;
#endif
    }

    uint waveMinX = WaveActiveMin(laneMinPage.x);
    uint waveMinY = WaveActiveMin(laneMinPage.y);
    uint waveMaxX = WaveActiveMax(laneMaxPage.x);
    uint waveMaxY = WaveActiveMax(laneMaxPage.y);
    bool waveInvalidW = WaveActiveAnyTrue(laneInvalidW != 0u);
    if (WaveIsFirstLane())
    {
        InterlockedMin(s_VsmMinPageX, waveMinX);
        InterlockedMin(s_VsmMinPageY, waveMinY);
        InterlockedMax(s_VsmMaxPageX, waveMaxX);
        InterlockedMax(s_VsmMaxPageY, waveMaxY);
        if (waveInvalidW)
        {
            s_VsmHasInvalidW = 1u;
        }
    }

    GroupMemoryBarrierWithGroupSync();

    // Tighten SV_ClipDistance0 to the meshlet's dirty-page bounding box so large triangles skip clean/unmapped pages before PSMain.
    // NOTE: Tier 3 (for huge open-world scenes if Tier 1 still shows VsmRasterHw overdraw in Nsight):
    // expand visible meshlets into per-(meshlet, dirtyPage) records in VsmCullGraph, scissor/clip strictly to each 128x128 page
    // (solves the opposite-dirty-corners case), and pass a constant physical page coord to drop the per-pixel pageTable.Load() in PSMain.
    if (groupThreadID == 0)
    {
        bool hasFlagBuffers = IS_VALID_BUFFER(s_VsmShadowMeshlet.pageFlagsSrv) && IS_VALID_BUFFER(s_VsmShadowMeshlet.pageFlagMipsSrv);
        int2 minPage = int2((int)s_VsmMinPageX, (int)s_VsmMinPageY);
        int2 maxPage = int2((int)s_VsmMaxPageX, (int)s_VsmMaxPageY);
        if (s_VsmHasInvalidW == 0u && hasFlagBuffers && any(maxPage > minPage))
        {
            ByteAddressBuffer pageFlags = GET_BUFFER(s_VsmShadowMeshlet.pageFlagsSrv);
            ByteAddressBuffer pageFlagMips = GET_BUFFER(s_VsmShadowMeshlet.pageFlagMipsSrv);
            uint ptOff = s_VsmShadowMeshlet.pageTableOffset;
            uint clipIdx = s_VsmShadowMeshlet.clipmapIndex;
            int2 cOff = s_VsmShadowMeshlet.cornerOffset;
            uint flagBit = s_VsmShadowMeshlet.targetFlagBit;

            if (!VsmPageRectOverlapsFlagBit(minPage, maxPage, ptOff, clipIdx, cOff, pageFlags, pageFlagMips, flagBit))
            {
                s_VsmDirtyRectEmpty = 1u;
            }
            else
            {
                s_VsmDirtyTestEnabled = 1u;

                int lo = minPage.x;
                int hi = maxPage.x;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (VsmPageRectOverlapsFlagBit(int2(lo, minPage.y), int2(mid, maxPage.y), ptOff, clipIdx, cOff, pageFlags, pageFlagMips, flagBit)) { hi = mid; }
                    else { lo = mid + 1; }
                }
                int dirtyMinX = lo;

                lo = dirtyMinX;
                hi = maxPage.x;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) >> 1;
                    if (VsmPageRectOverlapsFlagBit(int2(mid, minPage.y), int2(hi, maxPage.y), ptOff, clipIdx, cOff, pageFlags, pageFlagMips, flagBit)) { lo = mid; }
                    else { hi = mid - 1; }
                }
                int dirtyMaxX = lo;

                lo = minPage.y;
                hi = maxPage.y;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (VsmPageRectOverlapsFlagBit(int2(dirtyMinX, lo), int2(dirtyMaxX, mid), ptOff, clipIdx, cOff, pageFlags, pageFlagMips, flagBit)) { hi = mid; }
                    else { lo = mid + 1; }
                }
                int dirtyMinY = lo;

                lo = dirtyMinY;
                hi = maxPage.y;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) >> 1;
                    if (VsmPageRectOverlapsFlagBit(int2(dirtyMinX, mid), int2(dirtyMaxX, hi), ptOff, clipIdx, cOff, pageFlags, pageFlagMips, flagBit)) { lo = mid; }
                    else { hi = mid - 1; }
                }
                int dirtyMaxY = lo;

                s_VsmDirtyPageRect = int4(dirtyMinX, dirtyMinY, dirtyMaxX, dirtyMaxY);

                float invDim = rcp((float)VSM_LEVEL0_DIM_PAGES_XY);
                float halfTexelNdc = rcp((float)VSM_VIRTUAL_MAX_RESOLUTION_XY);
                s_VsmDirtyClipRect = float4(
                    (float)dirtyMinX * invDim * 2.0f - 1.0f - halfTexelNdc,
                    (float)(dirtyMaxX + 1) * invDim * 2.0f - 1.0f + halfTexelNdc,
                    1.0f - (float)(dirtyMaxY + 1) * invDim * 2.0f - halfTexelNdc,
                    1.0f - (float)dirtyMinY * invDim * 2.0f + halfTexelNdc
                );
            }
        }
    }

    GroupMemoryBarrierWithGroupSync();

    if (groupThreadID < s_VsmShadowMeshlet.vertexCount)
    {
        float4 cr = s_VsmDirtyClipRect;
        outVerts[groupThreadID].clipDistances = float4(
            localClipPos.x - cr.x * localClipPos.w,
            cr.y * localClipPos.w - localClipPos.x,
            localClipPos.y - cr.z * localClipPos.w,
            cr.w * localClipPos.w - localClipPos.y
        );
    }

    bool doTriDirtyCull = (s_VsmDirtyTestEnabled != 0u);
    bool dropAllPrims = (s_VsmDirtyRectEmpty != 0u);
    int4 dirtyRect = s_VsmDirtyPageRect;

    [unroll(2)]
    for (uint primId = groupThreadID; primId < s_VsmShadowMeshlet.triangleCount; primId += VSM_SHADOW_MS_THREADS)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_VsmShadowMeshlet.pageBufferIndex);
        uint3 indices = UnpackMeshletTriangleIndices(pageBuffer, s_VsmShadowMeshlet.pageBase, s_VsmShadowMeshlet.triangleOffset, primId);

        float4 v0 = g_VsmVertexPositions[indices.x];
        float4 v1 = g_VsmVertexPositions[indices.y];
        float4 v2 = g_VsmVertexPositions[indices.z];

        outTris[primId] = indices;

        bool isCulled = dropAllPrims;
        if (!isCulled && s_VsmShadowMeshlet.doubleSided == 0.0f)
        {
            isCulled = !IsTriangleFrontFacing(v0, v1, v2);
        }

        if (!isCulled)
        {
            isCulled = IsTriangleOutsideFrustum(v0, v1, v2);
        }

        if (!isCulled && doTriDirtyCull && v0.w > 0.0f && v1.w > 0.0f && v2.w > 0.0f)
        {
            uint2 p0 = VsmClipPosToClampedPage(v0);
            uint2 p1 = VsmClipPosToClampedPage(v1);
            uint2 p2 = VsmClipPosToClampedPage(v2);
            int2 triMinPage = (int2)min(min(p0, p1), p2);
            int2 triMaxPage = (int2)max(max(p0, p1), p2);

            if (triMaxPage.x < dirtyRect.x || triMinPage.x > dirtyRect.z || triMaxPage.y < dirtyRect.y || triMinPage.y > dirtyRect.w)
            {
                isCulled = true;
            }
            else
            {
                triMinPage = max(triMinPage, dirtyRect.xy);
                triMaxPage = min(triMaxPage, dirtyRect.zw);
                ByteAddressBuffer pageFlags = GET_BUFFER(s_VsmShadowMeshlet.pageFlagsSrv);
                ByteAddressBuffer pageFlagMips = GET_BUFFER(s_VsmShadowMeshlet.pageFlagMipsSrv);
                isCulled = !VsmPageRectOverlapsFlagBit(triMinPage, triMaxPage, s_VsmShadowMeshlet.pageTableOffset, s_VsmShadowMeshlet.clipmapIndex, s_VsmShadowMeshlet.cornerOffset, pageFlags, pageFlagMips, s_VsmShadowMeshlet.targetFlagBit);
            }
        }

        outPrims[primId].cullPrim = isCulled;
    }
}

#if VSM_SHADOW_PIXEL_STAGE
void PSMain(VsmShadowPixelInput input)
{
    uint physPoolUav = g_Properties.atlasUav;
    uint targetVariantIndex = g_Properties.targetVariantIndex;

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
