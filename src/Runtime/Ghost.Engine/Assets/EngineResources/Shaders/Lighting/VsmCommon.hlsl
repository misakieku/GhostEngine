#ifndef GHOST_VSM_COMMON_HLSL
#define GHOST_VSM_COMMON_HLSL

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Generated/VsmConstants.hlsl"

#define VSM_PAGE_MAPPED_BIT       0x80000000u
#define VSM_PAGE_DIRTY_BIT        0x40000000u
#define VSM_PAGE_COORD_MASK       0x7FFu
#define VSM_PAGES_PER_CLIPMAP     (VSM_LEVEL0_DIM_PAGES_XY * VSM_LEVEL0_DIM_PAGES_XY)
#define VSM_FLAG_MIP1_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 1u)
#define VSM_FLAG_MIP2_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 2u)
#define VSM_FLAG_MIP3_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 3u)
#define VSM_FLAG_MIP4_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 4u)
#define VSM_FLAG_MIP5_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 5u)
#define VSM_FLAG_MIP6_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 6u)
#define VSM_FLAG_MIP7_DIM         (VSM_LEVEL0_DIM_PAGES_XY >> 7u)
#define VSM_FLAG_MIP1_OFFSET      0u
#define VSM_FLAG_MIP2_OFFSET      (VSM_FLAG_MIP1_OFFSET + VSM_FLAG_MIP1_DIM * VSM_FLAG_MIP1_DIM)
#define VSM_FLAG_MIP3_OFFSET      (VSM_FLAG_MIP2_OFFSET + VSM_FLAG_MIP2_DIM * VSM_FLAG_MIP2_DIM)
#define VSM_FLAG_MIP4_OFFSET      (VSM_FLAG_MIP3_OFFSET + VSM_FLAG_MIP3_DIM * VSM_FLAG_MIP3_DIM)
#define VSM_FLAG_MIP5_OFFSET      (VSM_FLAG_MIP4_OFFSET + VSM_FLAG_MIP4_DIM * VSM_FLAG_MIP4_DIM)
#define VSM_FLAG_MIP6_OFFSET      (VSM_FLAG_MIP5_OFFSET + VSM_FLAG_MIP5_DIM * VSM_FLAG_MIP5_DIM)
#define VSM_FLAG_MIP7_OFFSET      (VSM_FLAG_MIP6_OFFSET + VSM_FLAG_MIP6_DIM * VSM_FLAG_MIP6_DIM)
#define VSM_FLAG_MIPS_PER_CLIPMAP (VSM_FLAG_MIP7_OFFSET + VSM_FLAG_MIP7_DIM * VSM_FLAG_MIP7_DIM)
#define VSM_PAGE_WRAP_MASK        (VSM_LEVEL0_DIM_PAGES_XY - 1u)
#define VSM_META_FREE_INDEX       0xFFFFFFFFu
#define VSM_META_STRIDE_BYTES     16u
#define VSM_META_FLAG_DYNAMIC     0x01u
#define VSM_PAGE_HZB_TILE_SIZE    16u

// Flag bits written to VSM_PageFlags per frame (kept disjoint from VSM_REQ_* bits 0..4 in VsmConstants.hlsl)
#define VSM_FLAG_CACHE_HIT        0x200u
#define VSM_FLAG_NEWLY_ALLOCATED  0x400u
#define VSM_FLAG_DYNAMIC_HIT      0x800u
#define VSM_FLAG_DYNAMIC_INVALID  0x1000u
#define VSM_FLAG_HZB_CULLED       0x2000u
#define VSM_REQ_FREE_DYNAMIC      0x10u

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
    if (mipLevel == 1u) return VSM_FLAG_MIP1_OFFSET;
    if (mipLevel == 2u) return VSM_FLAG_MIP2_OFFSET;
    if (mipLevel == 3u) return VSM_FLAG_MIP3_OFFSET;
    if (mipLevel == 4u) return VSM_FLAG_MIP4_OFFSET;
    if (mipLevel == 5u) return VSM_FLAG_MIP5_OFFSET;
    if (mipLevel == 6u) return VSM_FLAG_MIP6_OFFSET;
    return VSM_FLAG_MIP7_OFFSET;
}

uint VsmComputeClipmapLevel(float3 positionRWS, uint clipmapCount, float firstLevelExtent, float lodBias)
{
    if (clipmapCount <= 1u)
    {
        return 0u;
    }

    float dist = max(length(positionRWS), 0.001f);
    float innerRadius = max(firstLevelExtent * 0.4f, 0.001f);
    // Apply lodBias before clamping so small positive biases shrink level 0 smoothly instead of eliminating it via ceil.
    float rawLevel = log2(dist / innerRadius) + lodBias;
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

// Prefers dynamic overlay page when mapped, falling back to cached static page.
// Issues both page-table loads without a branch when dynamic table is valid so the GPU overlaps their latency.
bool VsmTryResolveCompositePage(ByteAddressBuffer staticPageTable, uint dynamicPageTableSrv, uint pageTableOffset, int2 cornerOffset, uint2 vPage, out uint2 physPageXY, out bool fromDynamic)
{
    uint pageIdx = VsmGetWrappedPageIndex(pageTableOffset, vPage, cornerOffset) * 4u;
    uint dynEntry = 0u;
    if (IS_VALID_BUFFER(dynamicPageTableSrv))
    {
        ByteAddressBuffer dynamicPageTable = GET_BUFFER(dynamicPageTableSrv);
        dynEntry = dynamicPageTable.Load(pageIdx);
    }
    uint staticEntry = staticPageTable.Load(pageIdx);
    bool dynMapped = (dynEntry & VSM_PAGE_MAPPED_BIT) != 0u;
    uint entry = dynMapped ? dynEntry : staticEntry;
    fromDynamic = dynMapped;
    return VsmUnpackPageTableEntry(entry, physPageXY);
}

// Prefers dynamic overlay page when mapped, falling back to cached static page.
bool VsmTryResolveCompositePhysicalPixel(ByteAddressBuffer staticPageTable, uint dynamicPageTableSrv, uint pageTableOffset, int2 cornerOffset, int2 virtualPx, out uint2 physPx, out bool fromDynamic)
{
    physPx = uint2(0u, 0u);
    fromDynamic = false;
    if (any(virtualPx < 0) || any(virtualPx >= (int)VSM_VIRTUAL_MAX_RESOLUTION_XY))
    {
        return false;
    }

    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    uint2 localPx = (uint2)virtualPx & (VSM_PAGE_SIZE - 1u);
    uint2 physPageXY;
    if (!VsmTryResolveCompositePage(staticPageTable, dynamicPageTableSrv, pageTableOffset, cornerOffset, vPage, physPageXY, fromDynamic))
    {
        return false;
    }

    physPx = (physPageXY << VSM_LOG2_PAGE_SIZE) | localPx;
    return true;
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

// Fast O(1) hierarchical flag-bit test over a virtual page rectangle [minPage, maxPage] in toroidal wrapped space.
bool VsmPageRectOverlapsFlagBit(int2 minPage, int2 maxPage, uint pageTableOffset, uint clipmapIndex, int2 cornerOffset, ByteAddressBuffer pageFlags, ByteAddressBuffer pageFlagMips, uint flagBit)
{
    uint mipBase = clipmapIndex * VSM_FLAG_MIPS_PER_CLIPMAP;
    if (all(minPage == maxPage))
    {
        return (pageFlags.Load(VsmGetWrappedPageIndex(pageTableOffset, (uint2)minPage, cornerOffset) * 4u) & flagBit) != 0u;
    }

    int2 wMin = (minPage + cornerOffset) & (int)VSM_PAGE_WRAP_MASK;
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
                uint c0 = pageFlags.Load(VsmGetPageIndex(pageTableOffset, uint2(r0.x, r0.y)) * 4u);
                uint c1 = pageFlags.Load(VsmGetPageIndex(pageTableOffset, uint2(r1.x, r0.y)) * 4u);
                uint c2 = pageFlags.Load(VsmGetPageIndex(pageTableOffset, uint2(r0.x, r1.y)) * 4u);
                uint c3 = pageFlags.Load(VsmGetPageIndex(pageTableOffset, uint2(r1.x, r1.y)) * 4u);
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

// Fast O(1) hierarchical uncached-page test in toroidal wrapped space for the specified flag bit (static or dynamic).
bool VsmOverlapsAnyFlagBit(float3 rwsMin, float3 rwsMax, VSMProjectionData proj, ByteAddressBuffer pageFlags, ByteAddressBuffer pageFlagMips, uint flagBit)
{
    uint mipBase = proj.meta0.y * VSM_FLAG_MIPS_PER_CLIPMAP;
    if ((pageFlagMips.Load((mipBase + VSM_FLAG_MIP7_OFFSET) * 4u) & flagBit) == 0u)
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

    return VsmPageRectOverlapsFlagBit(minPage, maxPage, proj.meta0.x, proj.meta0.y, proj.cornerOffset.xy, pageFlags, pageFlagMips, flagBit);
}

// Pre-resolved 2x2 virtual page neighborhood covering any radius < 64 texels (half a 128x128 page).
// Packs each physical page coordinate into one uint to keep VGPR usage low.
struct VsmQuadPageCache
{
    uint packedCenterVPage; // x: 16 low bits, y: 16 high bits
    uint4 packedPhysPages;  // x: 00, y: 10, z: 01, w: 11 (VsmPackPageCoord)
    uint mappedMask;        // bit 0: 00, bit 1: 10, bit 2: 01, bit 3: 11
};

bool VsmQuadResolvePixel(VsmQuadPageCache cache, int2 virtualPx, out uint2 physPx)
{
    physPx = uint2(0u, 0u);
    if (any((uint2)virtualPx >= VSM_VIRTUAL_MAX_RESOLUTION_XY))
    {
        return false;
    }

    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    uint2 localPx = (uint2)virtualPx & (VSM_PAGE_SIZE - 1u);
    uint cx = cache.packedCenterVPage & 0xFFFFu;
    uint cy = cache.packedCenterVPage >> 16u;
    bool dx = (vPage.x != cx);
    bool dy = (vPage.y != cy);
    uint idx = (dx ? 1u : 0u) | (dy ? 2u : 0u);
    if ((cache.mappedMask & (1u << idx)) == 0u)
    {
        return false;
    }

    uint packed = dy ? (dx ? cache.packedPhysPages.w : cache.packedPhysPages.z) : (dx ? cache.packedPhysPages.y : cache.packedPhysPages.x);
    physPx = (VsmUnpackPageCoord(packed) << VSM_LOG2_PAGE_SIZE) | localPx;
    return true;
}

VsmQuadPageCache VsmBuildQuadPageCache(
    ByteAddressBuffer staticPageTable,
    uint dynamicPageTableSrv,
    uint pageTableOffset,
    int2 cornerOffset,
    int2 centerPx,
    int radiusPx)
{
    VsmQuadPageCache cache = (VsmQuadPageCache)0;
    uint2 centerVPage = (uint2)centerPx >> VSM_LOG2_PAGE_SIZE;
    int2 centerLocalPx = centerPx & (int)(VSM_PAGE_SIZE - 1u);
    int sx = (centerLocalPx.x < (int)(VSM_PAGE_SIZE / 2u)) ? -1 : 1;
    int sy = (centerLocalPx.y < (int)(VSM_PAGE_SIZE / 2u)) ? -1 : 1;

    int2 pageX = int2((int)centerVPage.x + sx, (int)centerVPage.y);
    int2 pageY = int2((int)centerVPage.x, (int)centerVPage.y + sy);
    int2 pageXY = int2((int)centerVPage.x + sx, (int)centerVPage.y + sy);

    bool crossX = (sx < 0) ? (centerLocalPx.x < radiusPx) : (centerLocalPx.x >= (int)VSM_PAGE_SIZE - radiusPx);
    bool crossY = (sy < 0) ? (centerLocalPx.y < radiusPx) : (centerLocalPx.y >= (int)VSM_PAGE_SIZE - radiusPx);
    crossX = crossX && (uint)pageX.x < VSM_LEVEL0_DIM_PAGES_XY;
    crossY = crossY && (uint)pageY.y < VSM_LEVEL0_DIM_PAGES_XY;

    cache.packedCenterVPage = centerVPage.x | (centerVPage.y << 16u);

    uint2 physXY;
    bool fromDyn;
    if (VsmTryResolveCompositePage(staticPageTable, dynamicPageTableSrv, pageTableOffset, cornerOffset, centerVPage, physXY, fromDyn))
    {
        cache.packedPhysPages.x = VsmPackPageCoord(physXY);
        cache.mappedMask |= 1u;
    }
    if (crossX && VsmTryResolveCompositePage(staticPageTable, dynamicPageTableSrv, pageTableOffset, cornerOffset, (uint2)pageX, physXY, fromDyn))
    {
        cache.packedPhysPages.y = VsmPackPageCoord(physXY);
        cache.mappedMask |= 2u;
    }
    if (crossY && VsmTryResolveCompositePage(staticPageTable, dynamicPageTableSrv, pageTableOffset, cornerOffset, (uint2)pageY, physXY, fromDyn))
    {
        cache.packedPhysPages.z = VsmPackPageCoord(physXY);
        cache.mappedMask |= 4u;
    }
    if (crossX && crossY && VsmTryResolveCompositePage(staticPageTable, dynamicPageTableSrv, pageTableOffset, cornerOffset, (uint2)pageXY, physXY, fromDyn))
    {
        cache.packedPhysPages.w = VsmPackPageCoord(physXY);
        cache.mappedMask |= 8u;
    }

    return cache;
}

bool VsmQuadCompareBilinear(VsmQuadPageCache cache, Texture2D<float> physPool, SamplerState ptSamp, float2 invPoolSize, float2 virtPxF, float receiverDepth, out float outLit)
{
    outLit = 1.0f;
    int2 basePx = (int2)floor(virtPxF);
    float2 fracPx = virtPxF - (float2)basePx;

    if (all((uint2)basePx < (VSM_VIRTUAL_MAX_RESOLUTION_XY - 1u)))
    {
        uint2 localPx = (uint2)basePx & (VSM_PAGE_SIZE - 1u);
        if (localPx.x < (VSM_PAGE_SIZE - 1u) && localPx.y < (VSM_PAGE_SIZE - 1u))
        {
            uint2 physPx;
            if (!VsmQuadResolvePixel(cache, basePx, physPx))
            {
                return false;
            }

            // One GatherRed loads the full 2x2 neighborhood inside a page interior (4x fewer texture requests than Load).
            float2 gatherUv = ((float2)physPx + 1.0f) * invPoolSize;
            float4 depths = physPool.GatherRed(ptSamp, gatherUv);
            float s00 = (depths.w <= receiverDepth) ? 1.0f : 0.0f;
            float s10 = (depths.z <= receiverDepth) ? 1.0f : 0.0f;
            float s01 = (depths.x <= receiverDepth) ? 1.0f : 0.0f;
            float s11 = (depths.y <= receiverDepth) ? 1.0f : 0.0f;
            outLit = lerp(lerp(s00, s10, fracPx.x), lerp(s01, s11, fracPx.x), fracPx.y);
            return true;
        }
    }

    float w00 = (1.0f - fracPx.x) * (1.0f - fracPx.y);
    float w10 = fracPx.x * (1.0f - fracPx.y);
    float w01 = (1.0f - fracPx.x) * fracPx.y;
    float w11 = fracPx.x * fracPx.y;

    uint2 p00, p10, p01, p11;
    bool v00 = VsmQuadResolvePixel(cache, basePx + int2(0, 0), p00);
    bool v10 = VsmQuadResolvePixel(cache, basePx + int2(1, 0), p10);
    bool v01 = VsmQuadResolvePixel(cache, basePx + int2(0, 1), p01);
    bool v11 = VsmQuadResolvePixel(cache, basePx + int2(1, 1), p11);

    float d00 = v00 ? physPool.Load(int3(p00, 0)) : 0.0f;
    float d10 = v10 ? physPool.Load(int3(p10, 0)) : 0.0f;
    float d01 = v01 ? physPool.Load(int3(p01, 0)) : 0.0f;
    float d11 = v11 ? physPool.Load(int3(p11, 0)) : 0.0f;

    float litSum = 0.0f;
    float weightSum = 0.0f;
    if (v00) { litSum += ((d00 <= receiverDepth) ? 1.0f : 0.0f) * w00; weightSum += w00; }
    if (v10) { litSum += ((d10 <= receiverDepth) ? 1.0f : 0.0f) * w10; weightSum += w10; }
    if (v01) { litSum += ((d01 <= receiverDepth) ? 1.0f : 0.0f) * w01; weightSum += w01; }
    if (v11) { litSum += ((d11 <= receiverDepth) ? 1.0f : 0.0f) * w11; weightSum += w11; }

    if (weightSum <= 0.0f)
    {
        return false;
    }

    outLit = litSum / weightSum;
    return true;
}

#if defined(_SHADOW_VIRTUALSHADOWMAP)
// When the preferred clipmap's center page is unmapped (e.g. pool overflow), search up to 4 coarser levels before falling back to lit.
#define VSM_MAX_COARSE_FALLBACK_LEVELS 4u

float VsmComputeReceiverNormalBias(float3 positionRWS, float texelNormalBias, float normalBiasScale)
{
    if (normalBiasScale <= 0.0f)
    {
        return texelNormalBias;
    }

    float camDist = length(positionRWS);
    float projScale = max(abs(g_ViewData.projectionMatrix[1][1]) * g_ViewData.screenSize.y, 1.0f);
    float mainCamWorldPixel = (2.0f * camDist) / projScale;
    return max(texelNormalBias, normalBiasScale * mainCamWorldPixel);
}

bool VsmTryFindCoarserMappedClipmap(
    float3 positionRWS,
    float3 N,
    float normalBiasScale,
    ByteAddressBuffer projBuffer,
    ByteAddressBuffer staticPageTable,
    uint dynamicPageTableSrv,
    uint startLevel,
    uint clipmapCount,
    inout uint sampledLevel,
    inout VSMProjectionData proj,
    inout float4 clipPos,
    inout float2 uv)
{
    uint maxLevel = min(startLevel + VSM_MAX_COARSE_FALLBACK_LEVELS, clipmapCount - 1u);
    for (uint fallbackLevel = startLevel + 1u; fallbackLevel <= maxLevel; ++fallbackLevel)
    {
        VSMProjectionData fbProj = projBuffer.Load<VSMProjectionData>(fallbackLevel * sizeof(VSMProjectionData));
        float fbNormalBias = VsmComputeReceiverNormalBias(positionRWS, fbProj.params0.y, normalBiasScale);
        float3 fbPosRWS = positionRWS + N * fbNormalBias;
        float4 fbClipPos = mul(fbProj.worldToShadowViewProj, float4(fbPosRWS, 1.0f));
        float2 fbUv = fbClipPos.xy * float2(0.5f, -0.5f) + 0.5f;
        if (any(fbUv < 0.0f) || any(fbUv >= 1.0f))
        {
            continue;
        }

        uint2 fbVPage = (uint2)(fbUv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY) >> VSM_LOG2_PAGE_SIZE;
        uint2 dummyPhys;
        bool dummyDyn;
        if (VsmTryResolveCompositePage(staticPageTable, dynamicPageTableSrv, fbProj.meta0.x, fbProj.cornerOffset.xy, fbVPage, dummyPhys, dummyDyn))
        {
            sampledLevel = fallbackLevel;
            proj = fbProj;
            clipPos = fbClipPos;
            uv = fbUv;
            return true;
        }
    }

    return false;
}

struct VsmSmrtParams
{
    float sunHalfAngleTan;
    float rayLengthScale;
    float texelDitherScale;
    float extrapolateMaxSlope;
    uint rayCount;
    uint samplesPerRay;
    uint adaptiveRayCount;
    uint jitterFrameIndex;
    uint stbnTextureSrv;
    uint2 pixelCoord;
};

struct VsmSmrtRayState
{
    float3 rayStartUVZ;
    float3 rayStepUVZ;
    float extrapolateSlope;
    int2 quadCenterPage;
    int2 quadStep;
    VsmQuadPageCache quadCache;
};

struct VsmSmrtResult
{
    bool bValidHit;
    float hitDepth;
};

float2 VsmUniformSampleDiskConcentric(float2 E)
{
    float2 p = 2.0f * E - 1.0f;
    float2 radiusAndAngle;
    if (all(p == 0.0f))
    {
        return float2(0.0f, 0.0f);
    }
    if (abs(p.x) > abs(p.y))
    {
        radiusAndAngle.x = p.x;
        radiusAndAngle.y = 0.78539816339f * (p.y / p.x);
    }
    else
    {
        radiusAndAngle.x = p.y;
        radiusAndAngle.y = 1.57079632679f - 0.78539816339f * (p.x / p.y);
    }
    return radiusAndAngle.x * float2(cos(radiusAndAngle.y), sin(radiusAndAngle.y));
}

float3 VsmGetRandomDirectionalRayDir(float3 lightDirToLight, float sunHalfAngleTan, float2 E)
{
    float2 diskUV = VsmUniformSampleDiskConcentric(E) * sunHalfAngleTan;
    float3 n = lightDirToLight;
    float3 dPdu = normalize(cross(n, (abs(n.x) > 1e-6f) ? float3(1.0f, 0.0f, 0.0f) : float3(0.0f, 1.0f, 0.0f)));
    float3 dPdv = cross(dPdu, n);
    return normalize(n + dPdu * diskUV.x + dPdv * diskUV.y);
}

// Converts world-space normal into shadow UV depth slope using the column-vector ortho view-projection matrix.
float2 VsmComputeDepthSlopeUV(float3 normalWS, VSMProjectionData proj)
{
    float3 r0 = proj.worldToShadowViewProj[0].xyz;
    float3 r1 = proj.worldToShadowViewProj[1].xyz;
    float3 r2 = proj.worldToShadowViewProj[2].xyz;

    float len0Sq = max(dot(r0, r0), 1e-12f);
    float len1Sq = max(dot(r1, r1), 1e-12f);
    float len2Sq = max(dot(r2, r2), 1e-12f);

    float n0 = dot(r0, normalWS) / len0Sq;
    float n1 = dot(r1, normalWS) / len1Sq;
    float n2 = dot(r2, normalWS) / len2Sq;

    if (abs(n2) < 1e-6f)
    {
        return float2(0.0f, 0.0f);
    }

    float invN2 = rcp(n2);
    float2 depthSlopeUV = float2(-2.0f * n0 * invN2, 2.0f * n1 * invN2);
    return clamp(depthSlopeUV, -0.05f, 0.05f);
}

bool VsmTrySampleCompositeClipmapDepth(
    VsmQuadPageCache quadCache,
    int2 quadCenterPage,
    int2 quadStep,
    ByteAddressBuffer staticPageTable,
    uint dynamicPageTableSrv,
    Texture2D<float> physPool,
    VSMProjectionData proj,
    float2 uv,
    out float depth)
{
    depth = 0.0f;
    if (any(uv < 0.0f) || any(uv >= 1.0f))
    {
        return false;
    }

    int2 virtualPx = (int2)(uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY);
    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    int2 pageDiff = int2(vPage) - quadCenterPage;
    bool inQuad = (pageDiff.x == 0 || pageDiff.x == quadStep.x) && (pageDiff.y == 0 || pageDiff.y == quadStep.y);
    uint2 physPx;
    if (inQuad && VsmQuadResolvePixel(quadCache, virtualPx, physPx))
    {
        depth = physPool.Load(int3(physPx, 0));
        return true;
    }

    bool fromDynamic;
    if (VsmTryResolveCompositePhysicalPixel(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, virtualPx, physPx, fromDynamic))
    {
        depth = physPool.Load(int3(physPx, 0));
        return true;
    }

    return false;
}

VsmSmrtResult VsmSmrtRayCast(
    inout VsmSmrtRayState rayState,
    ByteAddressBuffer staticPageTable,
    uint dynamicPageTableSrv,
    Texture2D<float> physPool,
    VSMProjectionData proj,
    uint numSteps,
    float stepOffset)
{
    const float depthHistoryNotSet = -10000.0f;
    float depthHistory = depthHistoryNotSet;
    float depthHistoryTime = -1.0f;
    float depthSlope = 0.0f;

    float timeScale = -1.0f / (float)numSteps;
    float timeBias = 1.0f + (1.0f - stepOffset) * timeScale;
    float prevReferenceDepth = -1.0f;

    // March light -> receiver with cubic spacing so 8 steps cover both ~3 cm contact shadows and distant occluders.
    for (uint i = 0u; i <= numSteps; ++i)
    {
        float t = timeScale * (float)i + timeBias;
        float sampleTime = (i == numSteps) ? 0.0f : (t * t * t);
        float3 sampleUVZ = rayState.rayStartUVZ + rayState.rayStepUVZ * sampleTime;
        float referenceDepth = sampleUVZ.z;

        float sampleDepth;
        if (!VsmTrySampleCompositeClipmapDepth(rayState.quadCache, rayState.quadCenterPage, rayState.quadStep, staticPageTable, dynamicPageTableSrv, physPool, proj, sampleUVZ.xy, sampleDepth))
        {
            continue;
        }

        if (depthHistory == depthHistoryNotSet)
        {
            depthHistory = sampleDepth;
            depthHistoryTime = sampleTime;
            if (sampleDepth > referenceDepth)
            {
                VsmSmrtResult hitResult;
                hitResult.bValidHit = true;
                hitResult.hitDepth = sampleDepth;
                return hitResult;
            }
        }
        else
        {
            float deltaReferenceDepth = referenceDepth - prevReferenceDepth;
            float compareTolerance = abs(deltaReferenceDepth) * 1.05f;
            bool bBehind = (sampleDepth - referenceDepth) > compareTolerance;
            float depthForComparison = sampleDepth;
            float deltaHistoryTime = sampleTime - depthHistoryTime;

            if (bBehind)
            {
                depthForComparison = depthSlope * deltaHistoryTime + depthHistory;
            }
            else if (sampleDepth != depthHistory && abs(deltaHistoryTime) > 1e-6f)
            {
                float slopeClamp = rayState.extrapolateSlope;
                depthSlope = clamp((sampleDepth - depthHistory) / deltaHistoryTime, -slopeClamp, slopeClamp);
                depthHistory = sampleDepth;
                depthHistoryTime = sampleTime;
            }

            float depthDiff = referenceDepth - depthForComparison;
            float halfCompareTolerance = 0.5f * compareTolerance;
            if (abs(depthDiff + halfCompareTolerance) < halfCompareTolerance)
            {
                VsmSmrtResult hitResult;
                hitResult.bValidHit = true;
                hitResult.hitDepth = depthForComparison;
                return hitResult;
            }
        }

        prevReferenceDepth = referenceDepth;
    }

    VsmSmrtResult missResult;
    missResult.bValidHit = false;
    missResult.hitDepth = -1.0f;
    return missResult;
}

float SampleVsmDirectionalSMRT(
    float3 positionRWS,
    float3 N,
    float3 lightDirToLight,
    ByteAddressBuffer projBuffer,
    ByteAddressBuffer staticPageTable,
    uint dynamicPageTableSrv,
    Texture2D<float> physPool,
    uint clipmapCount,
    float firstLevelExtent,
    float lodBias,
    VsmSmrtParams smrtParams,
    out uint sampledLevel,
    out bool wasMapped,
    float normalBiasScale = 0.0f,
    float rayStartOffset = 0.0f)
{
    sampledLevel = 0u;
    wasMapped = false;

    if (clipmapCount == 0u || smrtParams.rayCount == 0u || smrtParams.samplesPerRay == 0u)
    {
        return 1.0f;
    }

    uint preferredLevel = VsmComputeClipmapLevel(positionRWS, clipmapCount, firstLevelExtent, lodBias);
    sampledLevel = preferredLevel;
    VSMProjectionData proj = projBuffer.Load<VSMProjectionData>(sampledLevel * sizeof(VSMProjectionData));

    float receiverNormalBias = VsmComputeReceiverNormalBias(positionRWS, proj.params0.y, normalBiasScale);
    float3 biasedPosRWS = positionRWS + N * receiverNormalBias;
    float4 clipPos = mul(proj.worldToShadowViewProj, float4(biasedPosRWS, 1.0f));
    float2 uv = clipPos.xy * float2(0.5f, -0.5f) + 0.5f;
    if (any(uv < 0.0f) || any(uv >= 1.0f))
    {
        if (!VsmTryFindCoarserMappedClipmap(positionRWS, N, normalBiasScale, projBuffer, staticPageTable, dynamicPageTableSrv, preferredLevel, clipmapCount, sampledLevel, proj, clipPos, uv))
        {
            return 1.0f;
        }
        receiverNormalBias = VsmComputeReceiverNormalBias(positionRWS, proj.params0.y, normalBiasScale);
        biasedPosRWS = positionRWS + N * receiverNormalBias;
    }

    float invRes = rcp((float)VSM_VIRTUAL_MAX_RESOLUTION_XY);
    int2 centerPx = (int2)(uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY);
    float distanceFromViewOrigin = max(length(positionRWS), 0.001f);
    // Floor rayLength so close-up cameras still capture distant occluder penumbras instead of collapsing the sun cone.
    float rayLength = max(smrtParams.rayLengthScale * distanceFromViewOrigin, max(firstLevelExtent, 1.0f));

    float maxRayUv = (rayLength * smrtParams.sunHalfAngleTan) / max(proj.clipmapCenterAndExtent.w, 1e-4f);
    int cacheRadiusPx = clamp((int)ceil(maxRayUv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY) + 2, 2, 48);

    VsmQuadPageCache quadCache = VsmBuildQuadPageCache(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, centerPx, cacheRadiusPx);
    if ((quadCache.mappedMask & 1u) == 0u && sampledLevel + 1u < clipmapCount)
    {
        if (VsmTryFindCoarserMappedClipmap(positionRWS, N, normalBiasScale, projBuffer, staticPageTable, dynamicPageTableSrv, sampledLevel, clipmapCount, sampledLevel, proj, clipPos, uv))
        {
            receiverNormalBias = VsmComputeReceiverNormalBias(positionRWS, proj.params0.y, normalBiasScale);
            biasedPosRWS = positionRWS + N * receiverNormalBias;
            centerPx = (int2)(uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY);
            maxRayUv = (rayLength * smrtParams.sunHalfAngleTan) / max(proj.clipmapCenterAndExtent.w, 1e-4f);
            cacheRadiusPx = clamp((int)ceil(maxRayUv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY) + 2, 2, 48);
            quadCache = VsmBuildQuadPageCache(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, centerPx, cacheRadiusPx);
        }
    }

    wasMapped = (quadCache.mappedMask != 0u);
    if (!wasMapped)
    {
        return 1.0f;
    }

    int2 quadCenterPage = int2((int)(quadCache.packedCenterVPage & 0xFFFFu), (int)(quadCache.packedCenterVPage >> 16u));
    int2 centerLocalPx = centerPx & (int)(VSM_PAGE_SIZE - 1u);
    int2 quadStep = int2(
        (centerLocalPx.x < (int)(VSM_PAGE_SIZE / 2u)) ? -1 : 1,
        (centerLocalPx.y < (int)(VSM_PAGE_SIZE / 2u)) ? -1 : 1);

    float ndcDepthScale = max(abs(proj.params0.w), 1e-6f);
    float2 depthSlopeUV = VsmComputeDepthSlopeUV(N, proj);
    float extrapolateSlope = smrtParams.extrapolateMaxSlope * ndcDepthScale;
    float ditherScale = 0.0f;
    if (smrtParams.texelDitherScale > 0.0f)
    {
        float levelExtent = max(firstLevelExtent * exp2((float)sampledLevel - lodBias), 0.001f);
        float ditherTexels = smrtParams.texelDitherScale * clamp((distanceFromViewOrigin * 2.5f) / levelExtent, 0.5f, 1.0f);
        ditherScale = ditherTexels * invRes;
    }

    float stepOffset = SampleStbn1D(smrtParams.stbnTextureSrv, smrtParams.pixelCoord + uint2(11u, 53u), smrtParams.jitterFrameIndex);
    float rayStartBiasAbs = abs(rayStartOffset * ndcDepthScale);
    float minZeroOffsetBias = (rayStartOffset <= 0.0f) ? (8.0f / 16777216.0f) : 0.0f;

    uint maxRayCount = smrtParams.rayCount;
    uint missCount = 0u;
    uint i = 0u;
    const float2 r2 = float2(0.7548776662f, 0.5698402910f);
    for (; i < maxRayCount; ++i)
    {
        // Keep all rays on the same STBN temporal slice using R2 spatial offsets (matching UE5) to preserve spatio-temporal blue-noise properties.
        uint2 offset1 = uint2(frac(r2 * (float)i) * (float)STBN_SIZE);
        uint2 offset2 = uint2(frac(r2 * (float)(i + maxRayCount)) * (float)STBN_SIZE);
        float2 randDisk = SampleStbn2D(smrtParams.stbnTextureSrv, smrtParams.pixelCoord + offset1, smrtParams.jitterFrameIndex);
        float2 randDither = SampleStbn2D(smrtParams.stbnTextureSrv, smrtParams.pixelCoord + offset2, smrtParams.jitterFrameIndex);

        float3 rayDir = VsmGetRandomDirectionalRayDir(lightDirToLight, smrtParams.sunHalfAngleTan, randDisk);
        float2 texelOffset = (randDither - 0.5f) * ditherScale;

        float3 rayStart = biasedPosRWS + rayDir * rayStartOffset;
        float3 rayVector = rayDir * rayLength;
        float3 rayStartUVZ = mul(proj.worldToShadowViewProj, float4(rayStart, 1.0f)).xyz;
        rayStartUVZ.xy = rayStartUVZ.xy * float2(0.5f, -0.5f) + 0.5f;
        float3 rayStepUVZ = mul((float3x3)proj.worldToShadowViewProj, rayVector);
        rayStepUVZ.xy *= float2(0.5f, -0.5f);

        float optimalBias = 2.0f * max(0.0f, dot(depthSlopeUV, texelOffset));
        optimalBias = max(minZeroOffsetBias, optimalBias - rayStartBiasAbs);
        rayStartUVZ.xy += texelOffset;
        rayStartUVZ.z += optimalBias;

        VsmSmrtRayState rayState;
        rayState.rayStartUVZ = rayStartUVZ;
        rayState.rayStepUVZ = rayStepUVZ;
        rayState.extrapolateSlope = extrapolateSlope;
        rayState.quadCenterPage = quadCenterPage;
        rayState.quadStep = quadStep;
        rayState.quadCache = quadCache;

        VsmSmrtResult smrtResult = VsmSmrtRayCast(rayState, staticPageTable, dynamicPageTableSrv, physPool, proj, smrtParams.samplesPerRay, stepOffset);
        if (!smrtResult.bValidHit)
        {
            ++missCount;
        }

        if (smrtParams.adaptiveRayCount > 0u)
        {
            if (i == 0u)
            {
                if (WaveActiveAllTrue(!smrtResult.bValidHit))
                {
                    break;
                }
            }
            else if (i >= smrtParams.adaptiveRayCount)
            {
                if (WaveActiveAllTrue(missCount == 0u))
                {
                    break;
                }
            }
        }
    }

    uint rayCount = min(i + 1u, maxRayCount);
    return (float)missCount / (float)rayCount;
}
#endif

#endif // GHOST_VSM_COMMON_HLSL
