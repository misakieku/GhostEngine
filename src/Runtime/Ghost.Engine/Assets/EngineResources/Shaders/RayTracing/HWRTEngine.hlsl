#ifndef GHOST_HW_RT_ENGINE_HLSL
#define GHOST_HW_RT_ENGINE_HLSL

#if !defined(_RT_BACKEND_SW)

// Hardware DXR 1.1 inline RayQuery backend selected when _RT_BACKEND_SW is not defined.
struct HWRTEngine
{
    uint tlasIndex;

    static HWRTEngine Create(RTSceneParams scene, uint globalThreadIndex, uint localThreadIndex)
    {
        HWRTEngine engine;
        engine.tlasIndex = scene.hwTlasSrv;
        return engine;
    }

    template<typename TFilter>
    float TraceShadow(RayDesc ray, uint instanceMask, uint rayFlags, TFilter filter)
    {
        if (!IS_VALID_BUFFER(tlasIndex) || ray.TMax <= ray.TMin)
        {
            return 1.0f;
        }

        RaytracingAccelerationStructure sceneTLAS = ResourceDescriptorHeap[tlasIndex];

        if (TFilter::IS_OPAQUE)
        {
            const uint staticFlags = RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_FORCE_OPAQUE;
            RayQuery<staticFlags> q;
            q.TraceRayInline(sceneTLAS, staticFlags | rayFlags, instanceMask, ray);
            q.Proceed();
            return (q.CommittedStatus() != COMMITTED_NOTHING) ? 0.0f : 1.0f;
        }
        else
        {
            const uint staticFlags = RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH;
            RayQuery<staticFlags> q;
            q.TraceRayInline(sceneTLAS, staticFlags | rayFlags, instanceMask, ray);

            while (q.Proceed())
            {
                if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE)
                {
                    RTHitContext ctx;
                    ctx.worldRayOrigin = q.WorldRayOrigin();
                    ctx.worldRayDirection = q.WorldRayDirection();
                    ctx.localRayOrigin = q.CandidateObjectRayOrigin();
                    ctx.localRayDirection = q.CandidateObjectRayDirection();
                    ctx.tMin = q.RayTMin();
                    ctx.tCurrent = q.CandidateTriangleRayT();
                    ctx.instanceID = q.CandidateInstanceID();
                    ctx.clusterID = RT_CLUSTER_ID_INVALID;
                    ctx.primitiveIndex = q.CandidatePrimitiveIndex();
                    ctx.barycentrics = q.CandidateTriangleBarycentrics();
                    ctx.isFrontFace = q.CandidateTriangleFrontFace();

                    uint decision = filter.OnAnyHit(ctx);
                    if (decision != TFilter::IGNORE_HIT)
                    {
                        q.CommitNonOpaqueTriangleHit();
                        q.Abort();
                        return 0.0f;
                    }
                }
            }

            return (q.CommittedStatus() != COMMITTED_NOTHING) ? 0.0f : 1.0f;
        }
    }

    template<typename TFilter>
    RTHit TraceClosest(RayDesc ray, uint instanceMask, uint rayFlags, TFilter filter)
    {
        if (!IS_VALID_BUFFER(tlasIndex) || ray.TMax <= ray.TMin)
        {
            return RTHit::Invalid();
        }

        RaytracingAccelerationStructure sceneTLAS = ResourceDescriptorHeap[tlasIndex];

        if (TFilter::IS_OPAQUE)
        {
            const uint staticFlags = RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES | RAY_FLAG_FORCE_OPAQUE;
            RayQuery<staticFlags> q;
            q.TraceRayInline(sceneTLAS, staticFlags | rayFlags, instanceMask, ray);
            q.Proceed();

            if (q.CommittedStatus() == COMMITTED_NOTHING)
            {
                return RTHit::Invalid();
            }

            RTHit hit;
            hit.instanceID = q.CommittedInstanceID();
            hit.clusterID = RT_CLUSTER_ID_INVALID;
            hit.primitiveIndex = q.CommittedPrimitiveIndex();
            hit.barycentrics = q.CommittedTriangleBarycentrics();
            hit.hitDistance = q.CommittedRayT();
            hit.isFrontFace = q.CommittedTriangleFrontFace();
            return hit;
        }
        else
        {
            const uint staticFlags = RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES;
            RayQuery<staticFlags> q;
            q.TraceRayInline(sceneTLAS, staticFlags | rayFlags, instanceMask, ray);

            while (q.Proceed())
            {
                if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE)
                {
                    RTHitContext ctx;
                    ctx.worldRayOrigin = q.WorldRayOrigin();
                    ctx.worldRayDirection = q.WorldRayDirection();
                    ctx.localRayOrigin = q.CandidateObjectRayOrigin();
                    ctx.localRayDirection = q.CandidateObjectRayDirection();
                    ctx.tMin = q.RayTMin();
                    ctx.tCurrent = q.CandidateTriangleRayT();
                    ctx.instanceID = q.CandidateInstanceID();
                    ctx.clusterID = RT_CLUSTER_ID_INVALID;
                    ctx.primitiveIndex = q.CandidatePrimitiveIndex();
                    ctx.barycentrics = q.CandidateTriangleBarycentrics();
                    ctx.isFrontFace = q.CandidateTriangleFrontFace();

                    uint decision = filter.OnAnyHit(ctx);
                    if (decision != TFilter::IGNORE_HIT)
                    {
                        q.CommitNonOpaqueTriangleHit();
                    }

                    if (decision == TFilter::ACCEPT_HIT_AND_END_SEARCH)
                    {
                        q.Abort();
                    }
                }
            }

            if (q.CommittedStatus() == COMMITTED_NOTHING)
            {
                return RTHit::Invalid();
            }

            RTHit hit;
            hit.instanceID = q.CommittedInstanceID();
            hit.clusterID = RT_CLUSTER_ID_INVALID;
            hit.primitiveIndex = q.CommittedPrimitiveIndex();
            hit.barycentrics = q.CommittedTriangleBarycentrics();
            hit.hitDistance = q.CommittedRayT();
            hit.isFrontFace = q.CommittedTriangleFrontFace();
            return hit;
        }
    }
};

#endif // !_RT_BACKEND_SW

#endif // GHOST_HW_RT_ENGINE_HLSL
