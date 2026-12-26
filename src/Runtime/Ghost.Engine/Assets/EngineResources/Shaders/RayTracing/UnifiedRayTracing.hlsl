#ifndef GHOST_UNIFIED_RAY_TRACING_HLSL
#define GHOST_UNIFIED_RAY_TRACING_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Generated/RayTracingTypes.hlsl"

#define RT_SCENE_PARAMS_FROM_PROPS(props) MakeRTSceneParams((props).hwTlasSrv, (props).swTopBvhSrv, (props).swBottomBvhsSrv, (props).swBottomBvhLeavesSrv, (props).swInstanceInfosSrv, (props).swTraceStackUav, (props).swMaxRayCount, (props).rtInstanceMetaSrv, (props).rtAlphaMaskBufferSrv, (props).hasNonOpaqueInstances)

RTSceneParams MakeRTSceneParams(uint hwTlasSrv, uint swTopBvhSrv, uint swBottomBvhsSrv, uint swBottomBvhLeavesSrv, uint swInstanceInfosSrv, uint swTraceStackUav, uint swMaxRayCount, uint rtInstanceMetaSrv, uint rtAlphaMaskBufferSrv, uint hasNonOpaqueInstances)
{
    RTSceneParams p;
    p.hwTlasSrv = hwTlasSrv;
    p.swTopBvhSrv = swTopBvhSrv;
    p.swBottomBvhsSrv = swBottomBvhsSrv;
    p.swBottomBvhLeavesSrv = swBottomBvhLeavesSrv;
    p.swInstanceInfosSrv = swInstanceInfosSrv;
    p.swTraceStackUav = swTraceStackUav;
    p.swMaxRayCount = swMaxRayCount;
    p.rtInstanceMetaSrv = rtInstanceMetaSrv;
    p.rtAlphaMaskBufferSrv = rtAlphaMaskBufferSrv;
    p.hasNonOpaqueInstances = hasNonOpaqueInstances;
    p._pad0 = 0u;
    p._pad1 = 0u;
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

struct StaticAlphaMaskFilter
{
    static const bool IS_OPAQUE = false;
    static const uint IGNORE_HIT = 0u;
    static const uint ACCEPT_HIT = 1u;
    static const uint ACCEPT_HIT_AND_END_SEARCH = 2u;

    uint instanceMetaSrv;
    uint alphaMaskBufferSrv;

    static StaticAlphaMaskFilter Create(RTSceneParams scene)
    {
        StaticAlphaMaskFilter f;
        f.instanceMetaSrv = scene.rtInstanceMetaSrv;
        f.alphaMaskBufferSrv = scene.rtAlphaMaskBufferSrv;
        return f;
    }

    static float2 UnpackHalf2(uint packed)
    {
        return float2(f16tof32(packed & 0xFFFFu), f16tof32(packed >> 16));
    }

    uint OnAnyHit(RTHitContext ctx)
    {
        if (!IS_VALID_BUFFER(instanceMetaSrv) || !IS_VALID_BUFFER(alphaMaskBufferSrv))
        {
            return ACCEPT_HIT;
        }

        StructuredBuffer<RTInstanceMeta> metas = GET_BUFFER(instanceMetaSrv);
        RTInstanceMeta meta = metas[ctx.instanceID];
        if ((meta.flags & RT_INSTANCE_META_FLAG_HAS_ALPHA_MASK) == 0u || meta.proxyUvByteOffset == 0u || !IS_VALID_BUFFER(meta.meshBufferSrv))
        {
            return ACCEPT_HIT;
        }

        ByteAddressBuffer meshBuf = GET_BUFFER(NonUniformResourceIndex(meta.meshBufferSrv));

        uint matSlot = 0u;
        if (meta.proxyMatSlotByteOffset != 0u)
        {
            uint byteAddr = meta.proxyMatSlotByteOffset + ctx.primitiveIndex;
            uint word = meshBuf.Load(byteAddr & ~3u);
            matSlot = (word >> ((byteAddr & 3u) * 8u)) & 0xFFu;
            if (matSlot >= meta.materialSlotCount)
            {
                matSlot = 0u;
            }
        }

        StructuredBuffer<RTAlphaMaskGpuData> masks = GET_BUFFER(alphaMaskBufferSrv);
        RTAlphaMaskGpuData mask = masks[meta.alphaMaskBaseIndex + matSlot];
        if (!IS_VALID_TEXTURE(mask.textureSrv))
        {
            return ACCEPT_HIT;
        }

        uint3 triIndices = meshBuf.Load3(meta.proxyIndexByteOffset + ctx.primitiveIndex * RT_PROXY_INDEX_STRIDE_BYTES);
        float2 uv0 = UnpackHalf2(meshBuf.Load(meta.proxyUvByteOffset + triIndices.x * RT_PROXY_UV_STRIDE_BYTES));
        float2 uv1 = UnpackHalf2(meshBuf.Load(meta.proxyUvByteOffset + triIndices.y * RT_PROXY_UV_STRIDE_BYTES));
        float2 uv2 = UnpackHalf2(meshBuf.Load(meta.proxyUvByteOffset + triIndices.z * RT_PROXY_UV_STRIDE_BYTES));

        float w = 1.0f - ctx.barycentrics.x - ctx.barycentrics.y;
        float2 uv = (uv0 * w + uv1 * ctx.barycentrics.x + uv2 * ctx.barycentrics.y) * mask.uvScaleOffset.xy + mask.uvScaleOffset.zw;

        bool isPoint = (mask.flagsAndChannel & RT_ALPHA_MASK_FLAG_POINT_SAMPLE) != 0u;
        bool isClamp = (mask.flagsAndChannel & RT_ALPHA_MASK_FLAG_CLAMP) != 0u;
        uint samplerId = isPoint
            ? (isClamp ? POINT_CLAMP_SAMPLER : POINT_REPEAT_SAMPLER)
            : (isClamp ? LINEAR_CLAMP_SAMPLER : LINEAR_REPEAT_SAMPLER);
        Texture2D<float4> tex = GET_TEXTURE2D(NonUniformResourceIndex(mask.textureSrv));
        SamplerState samp = GET_SAMPLER(NonUniformResourceIndex(samplerId));
        float4 sampleColor = tex.SampleLevel(samp, uv, 0.0f);

        uint channel = mask.flagsAndChannel & RT_ALPHA_MASK_CHANNEL_MASK;
        float alpha = sampleColor[channel];
        if ((mask.flagsAndChannel & RT_ALPHA_MASK_FLAG_INVERT) != 0u)
        {
            alpha = 1.0f - alpha;
        }

        return (alpha < mask.cutoff) ? IGNORE_HIT : ACCEPT_HIT;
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
