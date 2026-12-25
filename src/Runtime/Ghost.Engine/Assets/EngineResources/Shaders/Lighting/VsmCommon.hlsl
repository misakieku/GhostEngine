#ifndef GHOST_VSM_COMMON_HLSL
#define GHOST_VSM_COMMON_HLSL

#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Generated/VsmConstants.hlsl"

#define VSM_PAGE_MAPPED_BIT 0x80000000u
#define VSM_PAGE_COORD_MASK 0x7FFu
#define VSM_PAGES_PER_CLIPMAP (VSM_LEVEL0_DIM_PAGES_XY * VSM_LEVEL0_DIM_PAGES_XY)

uint VsmPackPageTableEntry(uint2 physPageXY)
{
    return VSM_PAGE_MAPPED_BIT | ((physPageXY.y & VSM_PAGE_COORD_MASK) << 11u) | (physPageXY.x & VSM_PAGE_COORD_MASK);
}

bool VsmUnpackPageTableEntry(uint entry, out uint2 physPageXY)
{
    physPageXY = uint2(entry & VSM_PAGE_COORD_MASK, (entry >> 11u) & VSM_PAGE_COORD_MASK);
    return (entry & VSM_PAGE_MAPPED_BIT) != 0u;
}

uint VsmPackPageCoord(uint2 physPageXY)
{
    return ((physPageXY.y & VSM_PAGE_COORD_MASK) << 11u) | (physPageXY.x & VSM_PAGE_COORD_MASK);
}

uint2 VsmUnpackPageCoord(uint packed)
{
    return uint2(packed & VSM_PAGE_COORD_MASK, (packed >> 11u) & VSM_PAGE_COORD_MASK);
}

uint VsmGetPageIndex(uint pageTableOffset, uint2 virtualPageXY)
{
    return pageTableOffset + virtualPageXY.y * VSM_LEVEL0_DIM_PAGES_XY + virtualPageXY.x;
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

    // Clamp up if negative lodBias would place positionRWS outside the clipmap level's safe extent.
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

float VsmProjectToDepth(float3 positionRWS, VSMProjectionData proj)
{
    float4 clipPos = mul(proj.worldToShadowViewProj, float4(positionRWS, 1.0f));
    return clipPos.z;
}

bool VsmTryResolvePhysicalPixel(ByteAddressBuffer pageTable, uint pageTableOffset, int2 virtualPx, out uint2 physPx)
{
    physPx = uint2(0u, 0u);
    if (any(virtualPx < 0) || any(virtualPx >= (int)VSM_VIRTUAL_MAX_RESOLUTION_XY))
    {
        return false;
    }

    uint2 vPage = (uint2)virtualPx >> VSM_LOG2_PAGE_SIZE;
    uint2 localPx = (uint2)virtualPx & (VSM_PAGE_SIZE - 1u);
    uint pageEntry = pageTable.Load(VsmGetPageIndex(pageTableOffset, vPage) * 4u);

    uint2 physPageXY;
    if (!VsmUnpackPageTableEntry(pageEntry, physPageXY))
    {
        return false;
    }

    physPx = (physPageXY << VSM_LOG2_PAGE_SIZE) | localPx;
    return true;
}

float SampleVsmDirectionalPCF3x3(
    float3 positionRWS,
    float3 N,
    float clampedSlope,
    ByteAddressBuffer projBuffer,
    ByteAddressBuffer pageTable,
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
            if (VsmTryResolvePhysicalPixel(pageTable, proj.meta0.x, basePx + int2(dx, dy), physPx))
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
