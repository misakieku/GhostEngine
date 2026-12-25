#ifndef GHOST_VSM_COMMON_HLSL
#define GHOST_VSM_COMMON_HLSL

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Generated/VsmConstants.hlsl"

#define VSM_PAGE_MAPPED_BIT       0x80000000u
#define VSM_PAGE_DIRTY_BIT        0x40000000u
#define VSM_PAGE_COORD_MASK       0x7FFu
#define VSM_PAGES_PER_CLIPMAP     (VSM_LEVEL0_DIM_PAGES_XY * VSM_LEVEL0_DIM_PAGES_XY)
#define VSM_FLAG_MIPS_PER_CLIPMAP 5461u
#define VSM_PAGE_WRAP_MASK        (VSM_LEVEL0_DIM_PAGES_XY - 1u)
#define VSM_META_FREE_INDEX       0xFFFFFFFFu
#define VSM_META_STRIDE_BYTES     16u
#define VSM_META_FLAG_DYNAMIC     0x01u
#define VSM_PAGE_HZB_TILE_SIZE    16u

// Flag bits written to VSM_PageFlags per frame (extending VsmConstants.hlsl)
#define VSM_FLAG_CACHE_HIT        0x80u
#define VSM_FLAG_NEWLY_ALLOCATED  0x100u
#define VSM_FLAG_DYNAMIC_HIT      0x200u
#define VSM_FLAG_DYNAMIC_INVALID  0x400u
#define VSM_FLAG_HZB_CULLED       0x800u
#define VSM_REQ_FREE_DYNAMIC      0x20u

// StatsBuffer dword byte offsets (12 uints = 48 bytes)
#define VSM_STAT_CLEAR_COUNT       0u
#define VSM_STAT_OVERFLOW_COUNT    4u
#define VSM_STAT_REQ_COUNT         8u
#define VSM_STAT_HIT_COUNT         12u
#define VSM_STAT_STATIC_INV_COUNT  16u
#define VSM_STAT_NEW_ALLOC_COUNT   20u
#define VSM_STAT_EVICT_COUNT       24u
#define VSM_STAT_DYN_INV_COUNT     28u
#define VSM_STAT_DYN_COPY_COUNT    32u
#define VSM_STAT_HZB_CULLED_COUNT  36u
#define VSM_STAT_RM_CULLED_COUNT   40u
#define VSM_STAT_HZB_BUILD_COUNT   44u

// Toroidal wrapped page addressing so world-space positions keep the same PageTable slot as the camera moves.
uint2 VsmWrapPageCoord(uint2 virtualPageXY, int2 cornerOffset)
{
    return uint2((int2(virtualPageXY) + cornerOffset) & (int)VSM_PAGE_WRAP_MASK);
}

uint VsmPackPageTableEntry(uint2 physPageXY, bool isDirtyThisFrame)
{
    uint entry = VSM_PAGE_MAPPED_BIT | ((physPageXY.y & VSM_PAGE_COORD_MASK) << 11u) | (physPageXY.x & VSM_PAGE_COORD_MASK);
    if (isDirtyThisFrame)
    {
        entry |= VSM_PAGE_DIRTY_BIT;
    }
    return entry;
}

bool VsmUnpackPageTableEntry(uint entry, out uint2 physPageXY)
{
    physPageXY = uint2(entry & VSM_PAGE_COORD_MASK, (entry >> 11u) & VSM_PAGE_COORD_MASK);
    return (entry & VSM_PAGE_MAPPED_BIT) != 0u;
}

bool VsmUnpackWritablePageTableEntry(uint entry, out uint2 physPageXY)
{
    physPageXY = uint2(entry & VSM_PAGE_COORD_MASK, (entry >> 11u) & VSM_PAGE_COORD_MASK);
    return (entry & (VSM_PAGE_MAPPED_BIT | VSM_PAGE_DIRTY_BIT)) == (VSM_PAGE_MAPPED_BIT | VSM_PAGE_DIRTY_BIT);
}

uint VsmPackPageCoord(uint2 physPageXY)
{
    return ((physPageXY.y & VSM_PAGE_COORD_MASK) << 11u) | (physPageXY.x & VSM_PAGE_COORD_MASK);
}

uint2 VsmUnpackPageCoord(uint packed)
{
    return uint2(packed & VSM_PAGE_COORD_MASK, (packed >> 11u) & VSM_PAGE_COORD_MASK);
}

uint VsmGetPageIndex(uint pageTableOffset, uint2 wrappedPageXY)
{
    return pageTableOffset + wrappedPageXY.y * VSM_LEVEL0_DIM_PAGES_XY + wrappedPageXY.x;
}

uint VsmGetWrappedPageIndex(uint pageTableOffset, uint2 virtualPageXY, int2 cornerOffset)
{
    return VsmGetPageIndex(pageTableOffset, VsmWrapPageCoord(virtualPageXY, cornerOffset));
}

// Offset of mip level (1..7) within one clipmap's slice of PageFlagMipsBuffer.
uint VsmGetFlagMipOffset(uint mipLevel)
{
    if (mipLevel == 1u) return 0u;
    if (mipLevel == 2u) return 4096u;
    if (mipLevel == 3u) return 5120u;
    if (mipLevel == 4u) return 5376u;
    if (mipLevel == 5u) return 5440u;
    if (mipLevel == 6u) return 5456u;
    return 5460u;
}

uint VsmComputeClipmapLevel(float3 positionRWS, uint clipmapCount, float firstLevelExtent, float lodBias)
{
    if (clipmapCount <= 1u)
    {
        return 0u;
    }

    float dist = max(length(positionRWS), 0.001f);
    float innerRadius = max(firstLevelExtent * 0.4f, 0.001f);
    float rawLevel = log2(max(dist / innerRadius, 1.0f)) + lodBias;
    uint level = (uint)clamp(ceil(rawLevel), 0.0f, (float)(clipmapCount - 1u));

    float minSafeExtent = dist * 2.5f;
    while (level + 1u < clipmapCount && (firstLevelExtent * exp2((float)level)) < minSafeExtent)
    {
        level += 1u;
    }

    return level;
}

float2 VsmProjectToVirtualUV(float3 positionRWS, VSMProjectionData proj)
{
    float4 clipPos = mul(proj.worldToShadowViewProj, float4(positionRWS, 1.0f));
    return clipPos.xy * float2(0.5f, -0.5f) + 0.5f;
}

bool VsmTryResolvePhysicalPixel(ByteAddressBuffer pageTable, uint pageTableOffset, int2 cornerOffset, int2 virtualPx, out uint2 physPx)
{
    physPx = uint2(0u, 0u);
    if (any(virtualPx < 0) || any(virtualPx >= (int)VSM_VIRTUAL_MAX_RESOLUTION_XY))
    {
        return false;
    }

    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    uint2 localPx = (uint2)virtualPx & (VSM_PAGE_SIZE - 1u);
    uint pageEntry = pageTable.Load(VsmGetWrappedPageIndex(pageTableOffset, vPage, cornerOffset) * 4u);

    uint2 physPageXY;
    if (!VsmUnpackPageTableEntry(pageEntry, physPageXY))
    {
        return false;
    }

    physPx = (physPageXY << VSM_LOG2_PAGE_SIZE) | localPx;
    return true;
}

// Prefers dynamic overlay page when mapped, falling back to cached static page.
bool VsmTryResolveCompositePhysicalPixel(ByteAddressBuffer staticPageTable, ByteAddressBuffer dynamicPageTable, uint pageTableOffset, int2 cornerOffset, int2 virtualPx, out uint2 physPx, out bool fromDynamic)
{
    physPx = uint2(0u, 0u);
    fromDynamic = false;
    if (any(virtualPx < 0) || any(virtualPx >= (int)VSM_VIRTUAL_MAX_RESOLUTION_XY))
    {
        return false;
    }

    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    uint2 localPx = (uint2)virtualPx & (VSM_PAGE_SIZE - 1u);
    uint pageIdx = VsmGetWrappedPageIndex(pageTableOffset, vPage, cornerOffset) * 4u;

    uint2 physPageXY;
    uint dynEntry = dynamicPageTable.Load(pageIdx);
    if (VsmUnpackPageTableEntry(dynEntry, physPageXY))
    {
        physPx = (physPageXY << VSM_LOG2_PAGE_SIZE) | localPx;
        fromDynamic = true;
        return true;
    }

    uint staticEntry = staticPageTable.Load(pageIdx);
    if (VsmUnpackPageTableEntry(staticEntry, physPageXY))
    {
        physPx = (physPageXY << VSM_LOG2_PAGE_SIZE) | localPx;
        return true;
    }

    return false;
}

bool VsmTryResolveWritablePhysicalPixel(ByteAddressBuffer pageTable, uint pageTableOffset, int2 cornerOffset, int2 virtualPx, out uint2 physPx)
{
    physPx = uint2(0u, 0u);
    if (any(virtualPx < 0) || any(virtualPx >= (int)VSM_VIRTUAL_MAX_RESOLUTION_XY))
    {
        return false;
    }

    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    uint2 localPx = (uint2)virtualPx & (VSM_PAGE_SIZE - 1u);
    uint pageEntry = pageTable.Load(VsmGetWrappedPageIndex(pageTableOffset, vPage, cornerOffset) * 4u);

    uint2 physPageXY;
    if (!VsmUnpackWritablePageTableEntry(pageEntry, physPageXY))
    {
        return false;
    }

    physPx = (physPageXY << VSM_LOG2_PAGE_SIZE) | localPx;
    return true;
}

// Fast O(1) hierarchical uncached-page test in toroidal wrapped space for the specified flag bit (static or dynamic).
bool VsmOverlapsAnyFlagBit(float3 rwsMin, float3 rwsMax, VSMProjectionData proj, ByteAddressBuffer pageFlags, ByteAddressBuffer pageFlagMips, uint flagBit)
{
    uint mipBase = proj.meta0.y * VSM_FLAG_MIPS_PER_CLIPMAP;
    if ((pageFlagMips.Load((mipBase + 5460u) * 4u) & flagBit) == 0u)
    {
        return false;
    }

    float3 center = (rwsMin + rwsMax) * 0.5f;
    float3 extents = (rwsMax - rwsMin) * 0.5f;

    float3 clipCenter = mul(proj.worldToShadowViewProj, float4(center, 1.0f)).xyz;
    float3 clipExtents = abs(proj.worldToShadowViewProj._m00_m10_m20) * extents.x +
                         abs(proj.worldToShadowViewProj._m01_m11_m21) * extents.y +
                         abs(proj.worldToShadowViewProj._m02_m12_m22) * extents.z;

    float3 clipMin = clipCenter - clipExtents;
    float3 clipMax = clipCenter + clipExtents;

    float2 minUV = float2(clipMin.x * 0.5f + 0.5f, clipMax.y * -0.5f + 0.5f);
    float2 maxUV = float2(clipMax.x * 0.5f + 0.5f, clipMin.y * -0.5f + 0.5f);

    if (any(maxUV < 0.0f) || any(minUV > 1.0f))
    {
        return false;
    }

    minUV = saturate(minUV);
    maxUV = saturate(maxUV);

    int2 minPage = clamp((int2)floor(minUV * (float)VSM_LEVEL0_DIM_PAGES_XY), int2(0, 0), int2((int)VSM_LEVEL0_DIM_PAGES_XY - 1, (int)VSM_LEVEL0_DIM_PAGES_XY - 1));
    int2 maxPage = clamp((int2)floor(maxUV * (float)VSM_LEVEL0_DIM_PAGES_XY), minPage, int2((int)VSM_LEVEL0_DIM_PAGES_XY - 1, (int)VSM_LEVEL0_DIM_PAGES_XY - 1));

    if (all(minPage == maxPage))
    {
        return (pageFlags.Load(VsmGetWrappedPageIndex(proj.meta0.x, (uint2)minPage, proj.cornerOffset.xy) * 4u) & flagBit) != 0u;
    }

    int2 wMin = (minPage + proj.cornerOffset.xy) & (int)VSM_PAGE_WRAP_MASK;
    int2 span = maxPage - minPage;

    int xs[2], xSpan[2];
    int xCount = 1;
    xs[0] = wMin.x;
    if (wMin.x + span.x >= (int)VSM_LEVEL0_DIM_PAGES_XY)
    {
        xSpan[0] = (int)VSM_LEVEL0_DIM_PAGES_XY - 1 - wMin.x;
        xs[1] = 0;
        xSpan[1] = (wMin.x + span.x) - (int)VSM_LEVEL0_DIM_PAGES_XY;
        xCount = 2;
    }
    else
    {
        xSpan[0] = span.x;
    }

    int ys[2], ySpan[2];
    int yCount = 1;
    ys[0] = wMin.y;
    if (wMin.y + span.y >= (int)VSM_LEVEL0_DIM_PAGES_XY)
    {
        ySpan[0] = (int)VSM_LEVEL0_DIM_PAGES_XY - 1 - wMin.y;
        ys[1] = 0;
        ySpan[1] = (wMin.y + span.y) - (int)VSM_LEVEL0_DIM_PAGES_XY;
        yCount = 2;
    }
    else
    {
        ySpan[0] = span.y;
    }

    [loop]
    for (int ry = 0; ry < yCount; ++ry)
    {
        [loop]
        for (int rx = 0; rx < xCount; ++rx)
        {
            int2 r0 = int2(xs[rx], ys[ry]);
            int2 r1 = r0 + int2(xSpan[rx], ySpan[ry]);
            int maxDim = max(xSpan[rx], ySpan[ry]);
            uint mip = maxDim > 0 ? min((uint)firstbithigh((uint)maxDim), 7u) : 0u;
            if (any(((r1 >> mip) - (r0 >> mip)) > 1) && mip < 7u)
            {
                mip += 1u;
            }

            if (mip == 0u)
            {
                uint c0 = pageFlags.Load(VsmGetPageIndex(proj.meta0.x, uint2(r0.x, r0.y)) * 4u);
                uint c1 = pageFlags.Load(VsmGetPageIndex(proj.meta0.x, uint2(r1.x, r0.y)) * 4u);
                uint c2 = pageFlags.Load(VsmGetPageIndex(proj.meta0.x, uint2(r0.x, r1.y)) * 4u);
                uint c3 = pageFlags.Load(VsmGetPageIndex(proj.meta0.x, uint2(r1.x, r1.y)) * 4u);
                if (((c0 | c1 | c2 | c3) & flagBit) != 0u)
                {
                    return true;
                }
            }
            else
            {
                uint dim = VSM_LEVEL0_DIM_PAGES_XY >> mip;
                uint off = mipBase + VsmGetFlagMipOffset(mip);
                uint2 c0 = uint2(r0 >> mip);
                uint2 c1 = uint2(r1 >> mip);
                uint f0 = pageFlagMips.Load((off + c0.y * dim + c0.x) * 4u);
                uint f1 = pageFlagMips.Load((off + c0.y * dim + c1.x) * 4u);
                uint f2 = pageFlagMips.Load((off + c1.y * dim + c0.x) * 4u);
                uint f3 = pageFlagMips.Load((off + c1.y * dim + c1.x) * 4u);
                if (((f0 | f1 | f2 | f3) & flagBit) != 0u)
                {
                    return true;
                }
            }
        }
    }

    return false;
}

float SampleVsmDirectionalPCF3x3(
    float3 positionRWS,
    float3 N,
    float clampedSlope,
    ByteAddressBuffer projBuffer,
    ByteAddressBuffer staticPageTable,
    ByteAddressBuffer dynamicPageTable,
    Texture2D<float> physPool,
    uint clipmapCount,
    float firstLevelExtent,
    float lodBias,
    out uint sampledLevel,
    out bool wasMapped)
{
    sampledLevel = 0u;
    wasMapped = false;

    if (clipmapCount == 0u)
    {
        return 1.0f;
    }

    sampledLevel = VsmComputeClipmapLevel(positionRWS, clipmapCount, firstLevelExtent, lodBias);
    VSMProjectionData proj = projBuffer.Load<VSMProjectionData>(sampledLevel * sizeof(VSMProjectionData));

    float3 biasedPosRWS = positionRWS + N * proj.params0.y;
    float4 clipPos = mul(proj.worldToShadowViewProj, float4(biasedPosRWS, 1.0f));
    float2 uv = clipPos.xy * float2(0.5f, -0.5f) + 0.5f;
    if (any(uv < 0.0f) || any(uv > 1.0f))
    {
        return 1.0f;
    }

    float receiverDepth = clipPos.z + (1.0f / 65536.0f) + (proj.params0.z * clampedSlope);
    float2 virtPxF = uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY - 0.5f;
    int2 basePx = (int2)floor(virtPxF);

    float litSum = 0.0f;
    float weightSum = 0.0f;

    [unroll]
    for (int dy = -1; dy <= 1; ++dy)
    {
        [unroll]
        for (int dx = -1; dx <= 1; ++dx)
        {
            uint2 physPx;
            bool fromDyn;
            if (VsmTryResolveCompositePhysicalPixel(staticPageTable, dynamicPageTable, proj.meta0.x, proj.cornerOffset.xy, basePx + int2(dx, dy), physPx, fromDyn))
            {
                wasMapped = true;
                float storedDepth = physPool.Load(int3(physPx, 0));
                litSum += (storedDepth <= receiverDepth) ? 1.0f : 0.0f;
                weightSum += 1.0f;
            }
        }
    }

    return weightSum > 0.0f ? (litSum / weightSum) : 1.0f;
}

#endif // GHOST_VSM_COMMON_HLSL
