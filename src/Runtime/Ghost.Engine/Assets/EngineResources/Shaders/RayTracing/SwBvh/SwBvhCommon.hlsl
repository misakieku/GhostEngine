/*
Copyright (c) 2019-2021 Advanced Micro Devices, Inc. All rights reserved.
Bullet Continuous Collision Detection and Physics Library
Copyright (c) 2003-2011 Erwin Coumans http://bulletphysics.org

Altered for GhostEngine from Unity UnifiedRayTracing's RadeonRays 4.1 port.
See THIRD_PARTY_NOTICES.md for full RadeonRays / Bullet license terms.
*/

#ifndef GHOST_SW_BVH_COMMON_HLSL
#define GHOST_SW_BVH_COMMON_HLSL

#include "EngineResources/Shaders/Generated/RayTracingTypes.hlsl"
#include "EngineResources/Shaders/Generated/SwBvhTypes.hlsl"

#define SW_INVALID_NODE 0xFFFFFFFFu
#define SW_FLT_MAX 3.402823466e+38f
#define SW_FLT_INF asfloat(0x7F800000u)

#define SW_LEAF_NODE_INDEX(i) ((i) | (1u << 31))
#define SW_IS_LEAF_NODE(i) (((i) & (1u << 31)) != 0u)
#define SW_GET_LEAF_FIRST_PRIM(i) ((i) & ~0xE0000000u)
#define SW_GET_LEAF_PRIM_COUNT(i) ((((i) & 0x60000000u) >> 29) + 1u)

struct SwTransform
{
    float4 row0;
    float4 row1;
    float4 row2;
};

struct SwAabb
{
    float3 pmin;
    float3 pmax;
};

// 64-byte BVH2 node (matches C# SwBvhNode / SW_BVH_NODE_SIZE_BYTES)
struct SwBvhNode
{
    uint child0;
    uint child1;
    uint parent;
    uint update;
    uint data[12];

    void SetLeftAabb(float3 minP, float3 maxP)
    {
        data[0] = asuint(minP.x); data[1] = asuint(minP.y); data[2] = asuint(minP.z);
        data[3] = asuint(maxP.x); data[4] = asuint(maxP.y); data[5] = asuint(maxP.z);
    }

    void SetLeftAabb(SwAabb aabb)
    {
        SetLeftAabb(aabb.pmin, aabb.pmax);
    }

    void SetRightAabb(float3 minP, float3 maxP)
    {
        data[6] = asuint(minP.x); data[7] = asuint(minP.y); data[8] = asuint(minP.z);
        data[9] = asuint(maxP.x); data[10] = asuint(maxP.y); data[11] = asuint(maxP.z);
    }

    void SetRightAabb(SwAabb aabb)
    {
        SetRightAabb(aabb.pmin, aabb.pmax);
    }

    float3 LeftAabbMin()
    {
        return float3(asfloat(data[0]), asfloat(data[1]), asfloat(data[2]));
    }

    float3 LeftAabbMax()
    {
        return float3(asfloat(data[3]), asfloat(data[4]), asfloat(data[5]));
    }

    float3 RightAabbMin()
    {
        return float3(asfloat(data[6]), asfloat(data[7]), asfloat(data[8]));
    }

    float3 RightAabbMax()
    {
        return float3(asfloat(data[9]), asfloat(data[10]), asfloat(data[11]));
    }
};

// 128-byte instance record (matches C# SwInstanceInfo / SW_INSTANCE_INFO_SIZE_BYTES)
struct SwInstanceInfo
{
    uint blasOffset;
    uint blasLeavesOffset;
    uint vertexBufferSrv;
    uint vertexByteOffset;
    uint instanceMask;
    uint userInstanceId;
    uint flags;
    uint _pad0;
    SwTransform worldToLocal;
    SwTransform localToWorld;
};

SwAabb SwCreateEmptyAabb()
{
    SwAabb aabb;
    aabb.pmin = float3(SW_FLT_MAX, SW_FLT_MAX, SW_FLT_MAX);
    aabb.pmax = float3(-SW_FLT_MAX, -SW_FLT_MAX, -SW_FLT_MAX);
    return aabb;
}

void SwGrowAabb(float3 p, inout SwAabb aabb)
{
    aabb.pmin = min(aabb.pmin, p);
    aabb.pmax = max(aabb.pmax, p);
}

void SwGrowAabb(SwAabb other, inout SwAabb aabb)
{
    SwGrowAabb(other.pmin, aabb);
    SwGrowAabb(other.pmax, aabb);
}

float3 SwTransformPoint(float3 p, SwTransform t)
{
    return float3(
        dot(p, t.row0.xyz) + t.row0.w,
        dot(p, t.row1.xyz) + t.row1.w,
        dot(p, t.row2.xyz) + t.row2.w);
}

float3 SwTransformDirection(float3 d, SwTransform t)
{
    return float3(
        dot(d, t.row0.xyz),
        dot(d, t.row1.xyz),
        dot(d, t.row2.xyz));
}

float3x4 SwToFloat3x4(SwTransform t)
{
    float3x4 m;
    m[0] = t.row0;
    m[1] = t.row1;
    m[2] = t.row2;
    return m;
}

SwTransform SwInverseTransform(SwTransform t)
{
    float n11 = t.row0.x, n12 = t.row0.y, n13 = t.row0.z, n14 = t.row0.w;
    float n21 = t.row1.x, n22 = t.row1.y, n23 = t.row1.z, n24 = t.row1.w;
    float n31 = t.row2.x, n32 = t.row2.y, n33 = t.row2.z, n34 = t.row2.w;

    float c11 = n22 * n33 - n23 * n32;
    float c12 = n23 * n31 - n21 * n33;
    float c13 = n21 * n32 - n22 * n31;

    float det = n11 * c11 + n12 * c12 + n13 * c13;
    float idet = abs(det) > 1e-20f ? (1.0f / det) : 0.0f;

    SwTransform inv;
    float r00 = c11 * idet;
    float r01 = (n13 * n32 - n12 * n33) * idet;
    float r02 = (n12 * n23 - n13 * n22) * idet;
    float r10 = c12 * idet;
    float r11 = (n11 * n33 - n13 * n31) * idet;
    float r12 = (n13 * n21 - n11 * n23) * idet;
    float r20 = c13 * idet;
    float r21 = (n12 * n31 - n11 * n32) * idet;
    float r22 = (n11 * n22 - n12 * n21) * idet;

    inv.row0 = float4(r00, r01, r02, -(r00 * n14 + r01 * n24 + r02 * n34));
    inv.row1 = float4(r10, r11, r12, -(r10 * n14 + r11 * n24 + r12 * n34));
    inv.row2 = float4(r20, r21, r22, -(r20 * n14 + r21 * n24 + r22 * n34));
    return inv;
}

SwAabb SwTransformAabb(SwAabb aabb, SwTransform t)
{
    float3 center = 0.5f * (aabb.pmin + aabb.pmax);
    float3 extents = 0.5f * (aabb.pmax - aabb.pmin);
    float3 worldCenter = SwTransformPoint(center, t);
    float3 worldExtents = float3(
        dot(abs(t.row0.xyz), extents),
        dot(abs(t.row1.xyz), extents),
        dot(abs(t.row2.xyz), extents));

    SwAabb result;
    result.pmin = worldCenter - worldExtents;
    result.pmax = worldCenter + worldExtents;
    return result;
}

uint SwExpandBits(uint r)
{
    r = (r * 0x00010001u) & 0xFF0000FFu;
    r = (r * 0x00000101u) & 0x0F00F00Fu;
    r = (r * 0x00000011u) & 0xC30C30C3u;
    r = (r * 0x00000005u) & 0x49249249u;
    return r;
}

uint SwCalculateMortonCode(float3 p)
{
    const float unitSide = 1024.0f;
    float x = clamp(p.x * unitSide, 0.0f, unitSide - 1.0f);
    float y = clamp(p.y * unitSide, 0.0f, unitSide - 1.0f);
    float z = clamp(p.z * unitSide, 0.0f, unitSide - 1.0f);
    return (SwExpandBits(uint(x)) << 2) | (SwExpandBits(uint(y)) << 1) | SwExpandBits(uint(z));
}

// Signed-order-preserving float <-> uint mapping for atomic AABB min/max
uint3 SwFloat3ToUint3(float3 v)
{
    uint3 u = asuint(v);
    u.x ^= ((1u + ~(u.x >> 31)) | 0x80000000u);
    u.y ^= ((1u + ~(u.y >> 31)) | 0x80000000u);
    u.z ^= ((1u + ~(u.z >> 31)) | 0x80000000u);
    return u;
}

float3 SwUint3ToFloat3(uint3 u)
{
    u.x ^= (((u.x >> 31) - 1u) | 0x80000000u);
    u.y ^= (((u.y >> 31) - 1u) | 0x80000000u);
    u.z ^= (((u.z >> 31) - 1u) | 0x80000000u);
    return asfloat(u);
}

void SwInitGlobalAabb(RWStructuredBuffer<uint> scratch, uint aabbOffset)
{
    SwAabb empty = SwCreateEmptyAabb();
    uint3 pmin = SwFloat3ToUint3(empty.pmin);
    uint3 pmax = SwFloat3ToUint3(empty.pmax);
    scratch[aabbOffset + 0u] = pmin.x;
    scratch[aabbOffset + 1u] = pmin.y;
    scratch[aabbOffset + 2u] = pmin.z;
    scratch[aabbOffset + 3u] = pmax.x;
    scratch[aabbOffset + 4u] = pmax.y;
    scratch[aabbOffset + 5u] = pmax.z;
}

SwAabb SwReadInternalNodeAabbSync(RWStructuredBuffer<SwBvhNode> bvh, uint addr)
{
    uint3 min0, max0, min1, max1;
    InterlockedAdd(bvh[addr].data[0], 0u, min0.x);
    InterlockedAdd(bvh[addr].data[1], 0u, min0.y);
    InterlockedAdd(bvh[addr].data[2], 0u, min0.z);
    InterlockedAdd(bvh[addr].data[3], 0u, max0.x);
    InterlockedAdd(bvh[addr].data[4], 0u, max0.y);
    InterlockedAdd(bvh[addr].data[5], 0u, max0.z);
    InterlockedAdd(bvh[addr].data[6], 0u, min1.x);
    InterlockedAdd(bvh[addr].data[7], 0u, min1.y);
    InterlockedAdd(bvh[addr].data[8], 0u, min1.z);
    InterlockedAdd(bvh[addr].data[9], 0u, max1.x);
    InterlockedAdd(bvh[addr].data[10], 0u, max1.y);
    InterlockedAdd(bvh[addr].data[11], 0u, max1.z);

    SwAabb aabb = SwCreateEmptyAabb();
    SwGrowAabb(asfloat(min0), aabb);
    SwGrowAabb(asfloat(max0), aabb);
    SwGrowAabb(asfloat(min1), aabb);
    SwGrowAabb(asfloat(max1), aabb);
    return aabb;
}

void SwWriteNodeAabbsSync(RWStructuredBuffer<SwBvhNode> bvh, uint addr, SwAabb aabb0, SwAabb aabb1)
{
    uint oldVal;
    InterlockedExchange(bvh[addr].data[0], asuint(aabb0.pmin.x), oldVal);
    InterlockedExchange(bvh[addr].data[1], asuint(aabb0.pmin.y), oldVal);
    InterlockedExchange(bvh[addr].data[2], asuint(aabb0.pmin.z), oldVal);
    InterlockedExchange(bvh[addr].data[3], asuint(aabb0.pmax.x), oldVal);
    InterlockedExchange(bvh[addr].data[4], asuint(aabb0.pmax.y), oldVal);
    InterlockedExchange(bvh[addr].data[5], asuint(aabb0.pmax.z), oldVal);
    InterlockedExchange(bvh[addr].data[6], asuint(aabb1.pmin.x), oldVal);
    InterlockedExchange(bvh[addr].data[7], asuint(aabb1.pmin.y), oldVal);
    InterlockedExchange(bvh[addr].data[8], asuint(aabb1.pmin.z), oldVal);
    InterlockedExchange(bvh[addr].data[9], asuint(aabb1.pmax.x), oldVal);
    InterlockedExchange(bvh[addr].data[10], asuint(aabb1.pmax.y), oldVal);
    InterlockedExchange(bvh[addr].data[11], asuint(aabb1.pmax.z), oldVal);
}

uint SwDeltaCompare(RWStructuredBuffer<uint> scratch, uint mortonCodesOffset, uint a, uint b)
{
    return scratch[mortonCodesOffset + a] ^ scratch[mortonCodesOffset + b];
}

#endif // GHOST_SW_BVH_COMMON_HLSL
