using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Utilities;

namespace Ghost.Engine.Systems;

[UpdateAfter<RemoveGPUInstanceSystem>]
[UpdateBefore<AddGPUInstanceSystem>]
internal class UpdateGPUInstanceSystem : SystemBase
{
    private RenderEngine _renderEngine = null!;
    private Identifier<EntityQuery> _gpuInstanceQueryID;
    private ComponentLookup<AnimatorRef> _animatorRefLookup;

    public bool IncludeStatic { get; set; }

    public UpdateGPUInstanceSystem()
        : this(false)
    {
    }

    public UpdateGPUInstanceSystem(bool includeStatic)
    {
        IncludeStatic = includeStatic;
    }

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _renderEngine = systemAPI.World.GetService<RenderEngine>();

        var builder = QueryBuilder.New();
        ref var queryBuilder = ref builder
            .WithAll<LocalToWorld, MeshInstance, GPUInstanceRef>()
            .WithOptional<AnimatorRef, SkinnedMesh>();

        if (!IncludeStatic)
        {
            queryBuilder.WithAbsent<StaticTransform>();
        }

        _gpuInstanceQueryID = queryBuilder.Build(systemAPI.World);
        _animatorRefLookup = systemAPI.GetComponentLookup<AnimatorRef>();

        RequireQueryForUpdate(_gpuInstanceQueryID);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var playload = (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex);

        ref var instanceQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_gpuInstanceQueryID);

        var isFirstRun = LastSystemVersion == uint.MaxValue - 1;
        var entityManager = systemAPI.World.EntityManager;
        foreach (var chunk in instanceQuery.GetChunkIterator())
        {
            var hasAnimRef = chunk.HasComponent<AnimatorRef>();
            var hasSkinnedMesh = chunk.HasComponent<SkinnedMesh>();
            if (!isFirstRun && !hasSkinnedMesh && !chunk.HasChanged<MeshInstance>(LastSystemVersion) && !chunk.HasChanged<LocalToWorld>(LastSystemVersion) && (!hasAnimRef || !chunk.HasChanged<AnimatorRef>(LastSystemVersion)))
            {
                continue;
            }

            var ltws = chunk.GetComponentData<LocalToWorld>();
            var meshs = chunk.GetComponentData<MeshInstance>();
            var gpuInstances = chunk.GetComponentData<GPUInstanceRef>();
            var animRefs = hasAnimRef ? chunk.GetComponentData<AnimatorRef>() : default;
            var skinnedMeshes = hasSkinnedMesh ? chunk.GetComponentData<SkinnedMesh>() : default;
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var ltw = ref ltws.GetElementUnsafe(i);
                ref readonly var mesh = ref meshs.GetElementUnsafe(i);
                ref readonly var instance = ref gpuInstances.GetElementUnsafe(i);
                var entity = entities.GetElementUnsafe(i);
                var pickingEntityId = entity.ID >= 0 ? (uint)entity.ID + 1u : 0u;

                var skinInstanceIndex = GPUSkinManager.INVALID_SKIN_INSTANCE;
                var hasDynamicBounds = false;
                var dynMin = default(Misaki.HighPerformance.Mathematics.float3);
                var dynMax = default(Misaki.HighPerformance.Mathematics.float3);
                if (hasAnimRef)
                {
                    ref readonly var animRef = ref animRefs.GetElementUnsafe(i);
                    skinInstanceIndex = animRef.skinInstanceIndex;
                    if (animRef.initialized != 0)
                    {
                        hasDynamicBounds = true;
                        dynMin = animRef.dynamicBoundsMin;
                        dynMax = animRef.dynamicBoundsMax;
                    }
                }
                else if (hasSkinnedMesh)
                {
                    var animatorEntity = skinnedMeshes.GetElementUnsafe(i).animatorEntity;
                    if (animatorEntity.IsValid && _animatorRefLookup.TryGet(animatorEntity, out var animRef))
                    {
                        skinInstanceIndex = animRef.skinInstanceIndex;
                        if (animRef.initialized != 0)
                        {
                            hasDynamicBounds = true;
                            dynMin = animRef.dynamicBoundsMin;
                            dynMax = animRef.dynamicBoundsMax;
                        }
                    }
                }

                playload.UpdateInstance(instance.gpuInstanceIndex, ltw.matrix, in mesh, pickingEntityId, skinInstanceIndex, hasDynamicBounds, dynMin, dynMax);
            }
        }
    }
}
