#ifndef GHOST_UNIFIED_RAY_TRACING_HLSL
#define GHOST_UNIFIED_RAY_TRACING_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Generated/RayTracingTypes.hlsl"

#define RT_SCENE_PARAMS_FROM_PROPS(props) MakeRTSceneParams((props).hwTlasSrv, (props).swTopBvhSrv, (props).swBottomBvhsSrv, (props).swBottomBvhLeavesSrv, (props).swInstanceInfosSrv, (props).swTraceStackUav, (props).swMaxRayCount)

RTSceneParams MakeRTSceneParams(uint hwTlasSrv, uint swTopBvhSrv, uint swBottomBvhsSrv, uint swBottomBvhLeavesSrv, uint swInstanceInfosSrv, uint swTraceStackUav, uint swMaxRayCount)
{
    RTSceneParams p;
    p.hwTlasSrv = hwTlasSrv;
    p.swTopBvhSrv = swTopBvhSrv;
    p.swBottomBvhsSrv = swBottomBvhsSrv;
    p.swBottomBvhLeavesSrv = swBottomBvhLeavesSrv;
    p.swInstanceInfosSrv = swInstanceInfosSrv;
    p.swTraceStackUav = swTraceStackUav;
    p.swMaxRayCount = swMaxRayCount;
    p._pad0 = 0u;
    return p;
}

struct RTHit
{
    uint instanceID;
    uint clusterID; // 0xFFFFFFFFu on DXR 1.1 / SW; populated by DXR 2.0 CommittedClusterId()
    uint primitiveIndex;
    float2 barycentrics;
    float hitDistance;
    bool isFrontFace;

    bool IsValid()
    {
        return instanceID != 0xFFFFFFFFu;
    }

    static RTHit Invalid()
    {
        RTHit hit = (RTHit)0;
        hit.instanceID = 0xFFFFFFFFu;
        hit.clusterID = RT_CLUSTER_ID_INVALID;
        hit.hitDistance = -1.0f;
        return hit;
    }
};

struct RTHitContext
{
    float3 worldRayOrigin;
    float3 worldRayDirection;
    float3 localRayOrigin;
    float3 localRayDirection;
    float tMin;
    float tCurrent;
    uint instanceID;
    uint clusterID; // 0xFFFFFFFFu on DXR 1.1 / SW; populated by DXR 2.0 CandidateClusterId()
    uint primitiveIndex;
    float2 barycentrics;
    bool isFrontFace;
};

struct OpaqueFilter
{
    static const bool IS_OPAQUE = true;
    static const uint IGNORE_HIT = 0u;
    static const uint ACCEPT_HIT = 1u;
    static const uint ACCEPT_HIT_AND_END_SEARCH = 2u;

    uint OnAnyHit(RTHitContext ctx)
    {
        return ACCEPT_HIT;
    }
};

#if defined(_RT_BACKEND_SW)
    #include "EngineResources/Shaders/RayTracing/SWRTEngine.hlsl"
    typedef SWRTEngine RTEngine;
#else
    #include "EngineResources/Shaders/RayTracing/HWRTEngine.hlsl"
    typedef HWRTEngine RTEngine;
#endif

template<typename TRTEngine, typename TFilter>
float TraceRayShadow(TRTEngine engine, RayDesc ray, uint instanceMask, uint rayFlags, TFilter filter)
{
    return engine.TraceShadow(ray, instanceMask, rayFlags, filter);
}

template<typename TRTEngine>
float TraceRayShadow(TRTEngine engine, RayDesc ray, uint instanceMask = 0xFFu, uint rayFlags = 0u)
{
    OpaqueFilter filter;
    return engine.TraceShadow(ray, instanceMask, rayFlags, filter);
}

template<typename TRTEngine, typename TFilter>
RTHit TraceRayClosest(TRTEngine engine, RayDesc ray, uint instanceMask, uint rayFlags, TFilter filter)
{
    return engine.TraceClosest(ray, instanceMask, rayFlags, filter);
}

template<typename TRTEngine>
RTHit TraceRayClosest(TRTEngine engine, RayDesc ray, uint instanceMask = 0xFFu, uint rayFlags = 0u)
{
    OpaqueFilter filter;
    return engine.TraceClosest(ray, instanceMask, rayFlags, filter);
}

#endif // GHOST_UNIFIED_RAY_TRACING_HLSL
