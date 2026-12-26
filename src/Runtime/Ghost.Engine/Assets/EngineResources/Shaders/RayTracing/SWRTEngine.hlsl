/*
Copyright (c) 2019-2021 Advanced Micro Devices, Inc. All rights reserved.
Altered for GhostEngine from Unity UnifiedRayTracing's RayQuerySoftware.hlsl / RadeonRays 4.1 port.
See THIRD_PARTY_NOTICES.md for full license terms.
*/

#ifndef GHOST_SW_RT_ENGINE_HLSL
#define GHOST_SW_RT_ENGINE_HLSL

#if defined(_RT_BACKEND_SW)

#include "EngineResources/Shaders/RayTracing/SwBvh/SwBvhCommon.hlsl"

#ifndef SW_RT_LDS_STACK_SIZE
#define SW_RT_LDS_STACK_SIZE 8u
#endif

#define SW_RT_SPILL_STRIDE (SW_RT_LDS_STACK_SIZE - 1u)

#ifndef SW_RT_GROUP_SIZE
#error "Define SW_RT_GROUP_SIZE to match the shader's [numthreads] group thread count before including UnifiedRayTracing.hlsl."
#endif

#define SW_RT_TOP_LEVEL_SENTINEL 0xFFFFFFFEu

// Global-scope LDS traversal stack so SW allocation never affects HW variants
groupshared uint g_swRtLdsStack[SW_RT_LDS_STACK_SIZE * SW_RT_GROUP_SIZE];

struct SwRtTraversalStack
{
    uint ldsBegin;
    uint ldsPtr;
    uint globalBegin;
    uint globalPtr;
    uint globalLimit;

    void Init(uint globalThreadIndex, uint localThreadIndex, uint maxRayCount)
    {
        uint clampedGlobal = min(globalThreadIndex, max(maxRayCount, 1u) - 1u);
        globalBegin = SW_GLOBAL_STACK_SIZE * clampedGlobal;
        globalPtr = globalBegin;
        globalLimit = globalBegin + SW_GLOBAL_STACK_SIZE;

        ldsBegin = localThreadIndex * SW_RT_LDS_STACK_SIZE;
        ldsPtr = ldsBegin;
        g_swRtLdsStack[ldsPtr++] = SW_INVALID_NODE;
    }

    void Push(RWStructuredBuffer<uint> stackBuf, uint addr)
    {
        if (ldsPtr - ldsBegin >= SW_RT_LDS_STACK_SIZE)
        {
            if (globalPtr + SW_RT_SPILL_STRIDE > globalLimit)
            {
                // Stack exhausted: drop the incoming far node rather than overwriting closer entries on LDS.
                return;
            }

            for (uint i = 0u; i < SW_RT_SPILL_STRIDE; ++i)
            {
                stackBuf[globalPtr + i] = g_swRtLdsStack[ldsBegin + 1u + i];
            }

            globalPtr += SW_RT_SPILL_STRIDE;
            ldsPtr = ldsBegin + 1u;
        }

        g_swRtLdsStack[ldsPtr++] = addr;
    }

    uint Pop(RWStructuredBuffer<uint> stackBuf)
    {
        uint addr = g_swRtLdsStack[--ldsPtr];
        if (addr == SW_INVALID_NODE && globalPtr > globalBegin)
        {
            globalPtr -= SW_RT_SPILL_STRIDE;
            for (uint i = 0u; i < SW_RT_SPILL_STRIDE; ++i)
            {
                g_swRtLdsStack[ldsBegin + 1u + i] = stackBuf[globalPtr + i];
            }

            ldsPtr = ldsBegin + SW_RT_LDS_STACK_SIZE;
            addr = g_swRtLdsStack[--ldsPtr];
        }

        return addr;
    }
};

uint SwRtGetRayCullMode(uint rayFlags)
{
    uint cullMode = (rayFlags & RAY_FLAG_CULL_BACK_FACING_TRIANGLES) << 27;
    if ((rayFlags & (RAY_FLAG_CULL_FRONT_FACING_TRIANGLES | RAY_FLAG_CULL_BACK_FACING_TRIANGLES)) == 0u)
    {
        cullMode |= (1u << 30);
    }

    return cullMode;
}

float3 SwRtSafeInvDir(float3 rayDir)
{
    float3 absDir = abs(rayDir);
    float3 safeDir = select(absDir > 1e-20f, rayDir, select(rayDir >= 0.0f, 1e-20f, -1e-20f));
    return 1.0f / safeDir;
}

float2 SwRtIntersectBox(float3 rayOrigin, float3 rayInvDir, float3 boxMin, float3 boxMax, float tMin, float tMax)
{
    float3 f = (boxMax - rayOrigin) * rayInvDir;
    float3 n = (boxMin - rayOrigin) * rayInvDir;
    float3 hi = max(f, n);
    float3 lo = min(f, n);
    float maxT = min(min(hi.x, min(hi.y, hi.z)), tMax);
    float minT = max(max(lo.x, max(lo.y, lo.z)), tMin);
    return float2(minT, maxT);
}

uint2 SwRtIntersectInternalNode(SwBvhNode node, float3 invDir, float3 origin, float tMin, float tMax)
{
    float2 s0 = SwRtIntersectBox(origin, invDir, node.LeftAabbMin(), node.LeftAabbMax(), tMin, tMax);
    float2 s1 = SwRtIntersectBox(origin, invDir, node.RightAabbMin(), node.RightAabbMax(), tMin, tMax);

    uint t0 = (s0.x <= s0.y) ? node.child0 : SW_INVALID_NODE;
    uint t1 = (s1.x <= s1.y) ? node.child1 : SW_INVALID_NODE;

    if (t0 == SW_INVALID_NODE)
    {
        return uint2(t1, SW_INVALID_NODE);
    }

    if (t1 == SW_INVALID_NODE)
    {
        return uint2(t0, SW_INVALID_NODE);
    }

    return (s0.x <= s1.x) ? uint2(t0, t1) : uint2(t1, t0);
}

bool SwRtIntersectTriangle(uint4 leafNode, uint meshBufferSrv, uint vertexByteOffset, uint cullMode, bool frontCCW,
    float3 rayDir, float3 rayOrigin, float tMin, float tMax,
    out float outT, out float2 outUv, out bool outFrontFace)
{
    outT = 0.0f;
    outUv = 0.0f;
    outFrontFace = false;

    ByteAddressBuffer vb = GET_BUFFER(NonUniformResourceIndex(meshBufferSrv));
    float3 v0 = asfloat(vb.Load3(vertexByteOffset + leafNode.x * SW_PROXY_VERTEX_STRIDE_BYTES));
    float3 v1 = asfloat(vb.Load3(vertexByteOffset + leafNode.y * SW_PROXY_VERTEX_STRIDE_BYTES));
    float3 v2 = asfloat(vb.Load3(vertexByteOffset + leafNode.z * SW_PROXY_VERTEX_STRIDE_BYTES));

    float3 e1 = v1 - v0;
    float3 e2 = v2 - v0;
    float3 s1 = cross(rayDir, e2);
    float det = dot(s1, e1);
    float invd = rcp(det);

    float3 d = rayOrigin - v0;
    float u = dot(d, s1) * invd;
    uint detSignBit = asuint(det) & 0x80000000u;

    if ((u < 0.0f) || (u > 1.0f) || (det == 0.0f) || (detSignBit == cullMode))
    {
        return false;
    }

    float3 s2 = cross(d, e1);
    float v = dot(rayDir, s2) * invd;
    if ((v < 0.0f) || (u + v > 1.0f))
    {
        return false;
    }

    float t = dot(e2, s2) * invd;
    if ((t < tMin) || (t > tMax))
    {
        return false;
    }

    outT = t;
    outUv = float2(u, v);
    outFrontFace = (detSignBit == 0u) ^ frontCCW;
    return true;
}

struct SWRTEngine
{
    RTSceneParams scene;
    uint globalThreadIndex;
    uint localThreadIndex;

    static SWRTEngine Create(RTSceneParams scene, uint globalThreadIndex, uint localThreadIndex)
    {
        SWRTEngine engine;
        engine.scene = scene;
        engine.globalThreadIndex = globalThreadIndex;
        engine.localThreadIndex = localThreadIndex;
        return engine;
    }

    template<typename TFilter>
    RTHit TraceInternal(RayDesc ray, uint instanceMask, uint rayFlags, bool acceptFirstHit, TFilter filter)
    {
        if (!IS_VALID_BUFFER(scene.swTopBvhSrv) || !IS_VALID_BUFFER(scene.swTraceStackUav) || ray.TMax <= ray.TMin)
        {
            return RTHit::Invalid();
        }

        StructuredBuffer<SwBvhNode> topBvh = GET_BUFFER(scene.swTopBvhSrv);
        StructuredBuffer<SwBvhNode> bottomBvhs = GET_BUFFER(scene.swBottomBvhsSrv);
        StructuredBuffer<uint4> bottomLeaves = GET_BUFFER(scene.swBottomBvhLeavesSrv);
        StructuredBuffer<SwInstanceInfo> instanceInfos = GET_BUFFER(scene.swInstanceInfosSrv);
        RWStructuredBuffer<uint> stackBuf = GET_BUFFER(scene.swTraceStackUav);

        SwRtTraversalStack stack;
        stack.Init(globalThreadIndex, localThreadIndex, scene.swMaxRayCount);

        uint currentNode = topBvh[0].parent;
        uint currentInstanceIdx = SW_INVALID_NODE;
        SwInstanceInfo currentInfo = (SwInstanceInfo)0;
        uint currentCullMode = 0u;
        bool currentNonOpaque = false;

        uint rayCullMode = SwRtGetRayCullMode(rayFlags);
        float3 rayOrigin = ray.Origin;
        float3 rayDir = ray.Direction;
        float3 rayInvDir = SwRtSafeInvDir(rayDir);
        float closestT = ray.TMax;

        RTHit closestHit = RTHit::Invalid();

        [allow_uav_condition]
        while (currentNode != SW_INVALID_NODE)
        {
            bool skipPop = false;
            bool isLeaf = SW_IS_LEAF_NODE(currentNode);

            if (!isLeaf)
            {
                SwBvhNode node;
                if (currentInstanceIdx == SW_INVALID_NODE)
                {
                    node = topBvh[1u + currentNode];
                }
                else
                {
                    node = bottomBvhs[currentInfo.blasOffset + 1u + currentNode];
                }

                uint2 res = SwRtIntersectInternalNode(node, rayInvDir, rayOrigin, ray.TMin, closestT);
                if (res.y != SW_INVALID_NODE)
                {
                    stack.Push(stackBuf, res.y);
                }

                if (res.x != SW_INVALID_NODE)
                {
                    currentNode = res.x;
                    skipPop = true;
                }
            }
            else if (currentInstanceIdx == SW_INVALID_NODE)
            {
                uint instIdx = SW_GET_LEAF_FIRST_PRIM(currentNode);
                SwInstanceInfo info = instanceInfos[instIdx];

                bool isNonOpaque = (info.flags & RT_INSTANCE_FLAG_NON_OPAQUE) != 0u;
                if ((rayFlags & RAY_FLAG_FORCE_NON_OPAQUE) != 0u) { isNonOpaque = true; }
                if ((rayFlags & RAY_FLAG_FORCE_OPAQUE) != 0u) { isNonOpaque = false; }

                bool culled = ((info.instanceMask & instanceMask & 0xFFu) == 0u)
                    || (isNonOpaque && ((rayFlags & RAY_FLAG_CULL_NON_OPAQUE) != 0u))
                    || (!isNonOpaque && ((rayFlags & RAY_FLAG_CULL_OPAQUE) != 0u));

                if (!culled)
                {
                    stack.Push(stackBuf, SW_RT_TOP_LEVEL_SENTINEL);
                    currentInstanceIdx = instIdx;
                    currentInfo = info;
                    currentNonOpaque = isNonOpaque;

                    uint invertBit = ((info.flags & RT_INSTANCE_FLAG_FRONT_CCW) != 0u) ? 0x80000000u : 0u;
                    uint disableBit = ((info.flags & RT_INSTANCE_FLAG_DISABLE_CULL) != 0u) ? 0x40000000u : 0u;
                    currentCullMode = (rayCullMode ^ invertBit) | disableBit;

                    currentNode = bottomBvhs[info.blasOffset].parent;
                    rayOrigin = SwTransformPoint(ray.Origin, info.worldToLocal);
                    rayDir = SwTransformDirection(ray.Direction, info.worldToLocal);
                    rayInvDir = SwRtSafeInvDir(rayDir);
                    skipPop = true;
                }
            }
            else
            {
                uint firstPrim = SW_GET_LEAF_FIRST_PRIM(currentNode);
                uint primCount = SW_GET_LEAF_PRIM_COUNT(currentNode);

                for (uint p = 0u; p < primCount; ++p)
                {
                    uint4 leaf = bottomLeaves[currentInfo.blasLeavesOffset + firstPrim + p];
                    float hitT;
                    float2 hitUv;
                    bool isFrontFace;

                    bool frontCCW = (currentInfo.flags & RT_INSTANCE_FLAG_FRONT_CCW) != 0u;
                    if (SwRtIntersectTriangle(leaf, currentInfo.vertexBufferSrv, currentInfo.vertexByteOffset, currentCullMode, frontCCW,
                        rayDir, rayOrigin, ray.TMin, closestT, hitT, hitUv, isFrontFace))
                    {
                        bool accepted = true;
                        bool abortSearch = acceptFirstHit;

                        if (!TFilter::IS_OPAQUE && currentNonOpaque && ((rayFlags & (RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_CULL_NON_OPAQUE)) == 0u))
                        {
                            RTHitContext ctx;
                            ctx.worldRayOrigin = ray.Origin;
                            ctx.worldRayDirection = ray.Direction;
                            ctx.localRayOrigin = rayOrigin;
                            ctx.localRayDirection = rayDir;
                            ctx.tMin = ray.TMin;
                            ctx.tCurrent = hitT;
                            ctx.instanceID = currentInfo.userInstanceId;
                            ctx.clusterID = RT_CLUSTER_ID_INVALID;
                            ctx.primitiveIndex = leaf.w;
                            ctx.barycentrics = hitUv;
                            ctx.isFrontFace = isFrontFace;

                            uint decision = filter.OnAnyHit(ctx);
                            accepted = (decision != TFilter::IGNORE_HIT);
                            abortSearch = abortSearch || (decision == TFilter::ACCEPT_HIT_AND_END_SEARCH);
                        }

                        if (accepted)
                        {
                            closestT = hitT;
                            closestHit.instanceID = currentInfo.userInstanceId;
                            closestHit.clusterID = RT_CLUSTER_ID_INVALID;
                            closestHit.primitiveIndex = leaf.w;
                            closestHit.barycentrics = hitUv;
                            closestHit.hitDistance = hitT;
                            closestHit.isFrontFace = isFrontFace;

                            if (abortSearch)
                            {
                                return closestHit;
                            }
                        }
                    }
                }
            }

            if (skipPop)
            {
                continue;
            }

            currentNode = stack.Pop(stackBuf);
            if (currentNode == SW_RT_TOP_LEVEL_SENTINEL)
            {
                currentNode = stack.Pop(stackBuf);
                currentInstanceIdx = SW_INVALID_NODE;
                rayOrigin = ray.Origin;
                rayDir = ray.Direction;
                rayInvDir = SwRtSafeInvDir(rayDir);
            }
        }

        return closestHit;
    }

    template<typename TFilter>
    float TraceShadow(RayDesc ray, uint instanceMask, uint rayFlags, TFilter filter)
    {
        RTHit hit = TraceInternal<TFilter>(ray, instanceMask, rayFlags | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, true, filter);
        return hit.IsValid() ? 0.0f : 1.0f;
    }

    template<typename TFilter>
    RTHit TraceClosest(RayDesc ray, uint instanceMask, uint rayFlags, TFilter filter)
    {
        bool firstHit = (rayFlags & RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH) != 0u;
        return TraceInternal<TFilter>(ray, instanceMask, rayFlags, firstHit, filter);
    }
};

#endif // _RT_BACKEND_SW

#endif // GHOST_SW_RT_ENGINE_HLSL
