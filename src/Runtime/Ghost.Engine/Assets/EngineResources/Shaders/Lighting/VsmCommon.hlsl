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

float SampleVsmDirectionalPCSS(
    float3 positionRWS,
    float3 N,
    float clampedSlope,
    ByteAddressBuffer projBuffer,
    ByteAddressBuffer staticPageTable,
    uint dynamicPageTableSrv,
    Texture2D<float> physPool,
    uint clipmapCount,
    float firstLevelExtent,
    float lodBias,
    DirectionalPcssParams pcssParams,
    out uint sampledLevel,
    out bool wasMapped,
    float normalBiasScale = 0.0f,
    float rayStartOffset = 0.0f)
{
    sampledLevel = 0u;
    wasMapped = false;

    if (clipmapCount == 0u)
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
    }

    uint poolW, poolH;
    physPool.GetDimensions(poolW, poolH);
    float2 invPoolSize = float2(rcp((float)poolW), rcp((float)poolH));
    SamplerState ptSamp = GET_SAMPLER(POINT_CLAMP_SAMPLER);
    float invRes = rcp((float)VSM_VIRTUAL_MAX_RESOLUTION_XY);
    float2 centerPxF = uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY;
    int2 centerPx = (int2)centerPxF;

    if (pcssParams.blockerSampleCount == 0u || pcssParams.filterSampleCount == 0u || pcssParams.params0.x <= 0.0f)
    {
        VsmQuadPageCache singleCache = VsmBuildQuadPageCache(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, centerPx, 2);
        if ((singleCache.mappedMask & 1u) == 0u && sampledLevel + 1u < clipmapCount)
        {
            if (VsmTryFindCoarserMappedClipmap(positionRWS, N, normalBiasScale, projBuffer, staticPageTable, dynamicPageTableSrv, sampledLevel, clipmapCount, sampledLevel, proj, clipPos, uv))
            {
                centerPxF = uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY;
                centerPx = (int2)centerPxF;
                singleCache = VsmBuildQuadPageCache(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, centerPx, 2);
            }
        }
        float worldTexelSize0 = proj.params0.x;
        float ndcDepthScale0 = max(abs(proj.params0.w), 1e-6f);
        float baseBias0 = max(8.0f / 16777216.0f, 1.5f * worldTexelSize0 * ndcDepthScale0);
        float receiverDepth0 = clipPos.z + max(rayStartOffset * ndcDepthScale0, baseBias0 + (proj.params0.z * clampedSlope));
        float lit;
        wasMapped = VsmQuadCompareBilinear(singleCache, physPool, ptSamp, invPoolSize, centerPxF - 0.5f, receiverDepth0, lit);
        return wasMapped ? lit : 1.0f;
    }

    // Reversed-Z float32 bias scaled to the clipmap's world texel size, superseded (never stacked) by the screen-space ray offset.
    float worldTexelSize = proj.params0.x;
    float ndcDepthScale = max(abs(proj.params0.w), 1e-6f);
    float baseBias = max(8.0f / 16777216.0f, 1.5f * worldTexelSize * ndcDepthScale);
    float receiverDepth = clipPos.z + max(rayStartOffset * ndcDepthScale, baseBias + (proj.params0.z * clampedSlope));

    float shadowMapDepth2RadialScale = max(0.5f * abs(proj.lightDirAndProj11.w) / ndcDepthScale, 1e-6f);
    float depth2RadialScale = pcssParams.params0.x * shadowMapDepth2RadialScale;
    float maxSampleZDistance = pcssParams.params0.z * ndcDepthScale;
    float maxPCSSOffset = pcssParams.params0.w * ndcDepthScale;
    float minFilterRadius = invRes * pcssParams.params1.x;
    float minFilterRadial2DepthScale = pcssParams.params1.y / shadowMapDepth2RadialScale;
    float blockerRadial2DepthScale = pcssParams.params1.z / shadowMapDepth2RadialScale;
    float blockerClumpSampleExponent = pcssParams.params1.w;

    float sampleJitterAngle = InterleavedGradientNoise(pcssParams.pixelCoord, (int)pcssParams.jitterFrameIndex) * TWO_PI;
    float2 sampleJitter = float2(sin(sampleJitterAngle), cos(sampleJitterAngle));

    // Cap search radius to 48 texels (< 64 = half page) so the 2x2 page cache covers 100% of all taps with zero in-loop page-table loads.
    float maxSearchUv = 48.0f * invRes;
    float blockerSearchFilterSize = min(max(min(1.0f - receiverDepth, maxSampleZDistance) * depth2RadialScale, minFilterRadius), maxSearchUv);
    float searchPx = blockerSearchFilterSize * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY;
    int radiusPx = (int)ceil(searchPx) + 2;

    VsmQuadPageCache pageCache = VsmBuildQuadPageCache(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, centerPx, radiusPx);
    if ((pageCache.mappedMask & 1u) == 0u && sampledLevel + 1u < clipmapCount)
    {
        if (VsmTryFindCoarserMappedClipmap(positionRWS, N, normalBiasScale, projBuffer, staticPageTable, dynamicPageTableSrv, sampledLevel, clipmapCount, sampledLevel, proj, clipPos, uv))
        {
            worldTexelSize = proj.params0.x;
            ndcDepthScale = max(abs(proj.params0.w), 1e-6f);
            baseBias = max(8.0f / 16777216.0f, 1.5f * worldTexelSize * ndcDepthScale);
            receiverDepth = clipPos.z + max(rayStartOffset * ndcDepthScale, baseBias + (proj.params0.z * clampedSlope));

            shadowMapDepth2RadialScale = max(0.5f * abs(proj.lightDirAndProj11.w) / ndcDepthScale, 1e-6f);
            depth2RadialScale = pcssParams.params0.x * shadowMapDepth2RadialScale;
            maxSampleZDistance = pcssParams.params0.z * ndcDepthScale;
            maxPCSSOffset = pcssParams.params0.w * ndcDepthScale;
            minFilterRadial2DepthScale = pcssParams.params1.y / shadowMapDepth2RadialScale;
            blockerRadial2DepthScale = pcssParams.params1.z / shadowMapDepth2RadialScale;
            blockerSearchFilterSize = min(max(min(1.0f - receiverDepth, maxSampleZDistance) * depth2RadialScale, minFilterRadius), maxSearchUv);
            searchPx = blockerSearchFilterSize * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY;
            radiusPx = (int)ceil(searchPx) + 2;

            centerPxF = uv * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY;
            centerPx = (int2)centerPxF;
            pageCache = VsmBuildQuadPageCache(staticPageTable, dynamicPageTableSrv, proj.meta0.x, proj.cornerOffset.xy, centerPx, radiusPx);
        }
    }
    wasMapped = (pageCache.mappedMask != 0u);
    if (!wasMapped)
    {
        return 1.0f;
    }

    uint blockerCount = min(pcssParams.blockerSampleCount, (uint)PCSS_DISK_SAMPLE_COUNT);
    float blockerCountInv = rcp((float)blockerCount);
    float blockerSum = 0.0f;
    float blockerHits = 0.0f;

    // 2-way batched blocker search keeps memory latency overlapped while keeping VGPRs low for high occupancy.
    uint i = 0u;
    for (; i + 1u < blockerCount; i += 2u)
    {
        float d0n, d1n;
        float2 o0 = ComputePcssSpiralSampleClumped(i + 0u, blockerCountInv, blockerClumpSampleExponent, d0n);
        float2 o1 = ComputePcssSpiralSampleClumped(i + 1u, blockerCountInv, blockerClumpSampleExponent, d1n);
        o0 = float2(o0.x * sampleJitter.y + o0.y * sampleJitter.x, o0.x * -sampleJitter.x + o0.y * sampleJitter.y) * searchPx;
        o1 = float2(o1.x * sampleJitter.y + o1.y * sampleJitter.x, o1.x * -sampleJitter.x + o1.y * sampleJitter.y) * searchPx;

        uint2 p0, p1;
        bool v0 = VsmQuadResolvePixel(pageCache, (int2)(centerPxF + o0), p0);
        bool v1 = VsmQuadResolvePixel(pageCache, (int2)(centerPxF + o1), p1);

        float sd0 = v0 ? physPool.Load(int3(p0, 0)) : 0.0f;
        float sd1 = v1 ? physPool.Load(int3(p1, 0)) : 0.0f;

        float r0 = blockerSearchFilterSize * d0n;
        float r1 = blockerSearchFilterSize * d1n;
        float z0 = receiverDepth + r0 * (r0 < minFilterRadius ? minFilterRadial2DepthScale : blockerRadial2DepthScale);
        float z1 = receiverDepth + r1 * (r1 < minFilterRadius ? minFilterRadial2DepthScale : blockerRadial2DepthScale);

        if (v0 && sd0 > z0) { blockerSum += sd0; blockerHits += 1.0f; }
        if (v1 && sd1 > z1) { blockerSum += sd1; blockerHits += 1.0f; }
    }
    if (i < blockerCount)
    {
        float sampleDistNorm;
        float2 offset = ComputePcssSpiralSampleClumped(i, blockerCountInv, blockerClumpSampleExponent, sampleDistNorm);
        offset = float2(offset.x * sampleJitter.y + offset.y * sampleJitter.x, offset.x * -sampleJitter.x + offset.y * sampleJitter.y) * searchPx;
        uint2 p;
        if (VsmQuadResolvePixel(pageCache, (int2)(centerPxF + offset), p))
        {
            float sd = physPool.Load(int3(p, 0));
            float radialOffset = blockerSearchFilterSize * sampleDistNorm;
            float zOffset = radialOffset * (radialOffset < minFilterRadius ? minFilterRadial2DepthScale : blockerRadial2DepthScale);
            if (sd > receiverDepth + zOffset)
            {
                blockerSum += sd;
                blockerHits += 1.0f;
            }
        }
    }

    if (blockerHits <= 0.0f)
    {
        return 1.0f;
    }

    float averageBlocker = blockerSum / blockerHits;
    float blockerDistance = min(abs(averageBlocker - receiverDepth) * 0.9f, maxSampleZDistance);
    float filterSize = blockerDistance * depth2RadialScale;
    float samplingFilterSize = min(max(filterSize, minFilterRadius), maxSearchUv);
    float filterPx = samplingFilterSize * (float)VSM_VIRTUAL_MAX_RESOLUTION_XY;
    maxPCSSOffset = min(maxPCSSOffset, blockerDistance * 0.25f);

    uint filterCount = min(pcssParams.filterSampleCount, (uint)PCSS_DISK_SAMPLE_COUNT);
    float filterCountInv = rcp((float)filterCount);
    float filterCountBias = 0.5f * filterCountInv;
    float litSum = 0.0f;
    float totalSamples = 0.0f;

    for (uint j = 0u; j < filterCount; ++j)
    {
        float sampleDistNorm;
        float2 offset = ComputePcssSpiralSampleUniform(j, filterCountInv, filterCountBias, sampleDistNorm);
        offset = float2(offset.x * sampleJitter.y + offset.y * sampleJitter.x, offset.x * -sampleJitter.x + offset.y * sampleJitter.y) * filterPx;

        float zOffset = filterSize * sampleDistNorm * minFilterRadial2DepthScale;
        float coordZ = receiverDepth + min(zOffset, maxPCSSOffset);
        float sampleLit;
        if (VsmQuadCompareBilinear(pageCache, physPool, ptSamp, invPoolSize, centerPxF + offset - 0.5f, coordZ, sampleLit))
        {
            litSum += sampleLit;
            totalSamples += 1.0f;
        }
    }

    return totalSamples > 0.0f ? (litSum / totalSamples) : 1.0f;
}
#endif

#endif // GHOST_VSM_COMMON_HLSL
