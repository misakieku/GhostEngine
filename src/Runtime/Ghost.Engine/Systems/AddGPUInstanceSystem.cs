using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Utilities;

namespace Ghost.Engine.Systems;

[UpdateAfter<UpdateGPUInstanceSystem>]
internal class AddGPUInstanceSystem : SystemBase
{
    private struct AddGPUInstanceJob : IJobChunk
    {
        public World world;
        public ResourceManager resourceManager;
        public IResourceDatabase resourceDatabase;
        public GhostRenderPayload payload;
        public ComponentLookup<AnimatorRef> animatorRefLookup;

        public void Execute(ChunkView chunk, ref readonly JobExecutionContext ctx)
        {
            var meshInstances = chunk.GetComponentData<MeshInstance>();
            var localToWorlds = chunk.GetComponentData<LocalToWorld>();
            var hasAnimRef = chunk.HasComponent<AnimatorRef>();
            var animRefs = hasAnimRef ? chunk.GetComponentData<AnimatorRef>() : default;
            var hasSkinnedMesh = chunk.HasComponent<SkinnedMesh>();
            var skinnedMeshes = hasSkinnedMesh ? chunk.GetComponentData<SkinnedMesh>() : default;
            var entities = chunk.GetEntities();

            ref var cmd = ref world.GetThreadLocalEntityCommandBufferRef(ctx.ThreadIndex);

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var meshInstance = ref meshInstances.GetElementUnsafe(i);
                var localToWorld = localToWorlds.GetElementUnsafe(i);
                var entity = entities.GetElementUnsafe(i);

                if (meshInstance.mesh.IsInvalid)
                {
                    continue;
                }

                var meshResult = resourceManager.GetMeshReference(meshInstance.mesh);
                if (meshResult.IsFailure)
                {
                    continue;
                }

                ref readonly var mesh = ref meshResult.Value;
                if (mesh.MeshletCount <= 0 || mesh.MeshDataBuffer.IsInvalid)
                {
                    continue;
                }

                var bindlessIndex = resourceDatabase.GetBindlessIndex(mesh.MeshDataBuffer.AsResource());
                if (bindlessIndex == uint.MaxValue)
                {
                    continue;
                }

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
                    if (animatorEntity.IsValid && animatorRefLookup.TryGet(animatorEntity, out var animRef))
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

                var pickingEntityId = entity.ID >= 0 ? (uint)entity.ID + 1u : 0u;
                var index = payload.AddInstance(localToWorld.matrix, in meshInstance, pickingEntityId, skinInstanceIndex, hasDynamicBounds, dynMin, dynMax);
                var materialPalette = meshInstance.materialPalette;

                cmd.AddComponent(entity, new GPUInstanceRef { gpuInstanceIndex = index, materialPalette = materialPalette });
            }
        }
    }

    private RenderEngine _renderEngine = null!;

    private Identifier<EntityQuery> _meshInstanceQueryID;
    private ComponentLookup<AnimatorRef> _animatorRefLookup;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _renderEngine = systemAPI.World.GetService<RenderEngine>();

        _meshInstanceQueryID = QueryBuilder.New()
            .WithAll<MeshInstance, LocalToWorld>()
            .WithOptional<AnimatorRef, SkinnedMesh>()
            .WithAbsent<GPUInstanceRef>()
            .Build(systemAPI.World);

        _animatorRefLookup = systemAPI.GetComponentLookup<AnimatorRef>();

        RequireQueryForUpdate(_meshInstanceQueryID);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var payload = (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex);

        ref var meshInstanceQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_meshInstanceQueryID);
        var job = new AddGPUInstanceJob
        {
            world = systemAPI.World,
            resourceManager = _renderEngine.ResourceManager,
            resourceDatabase = _renderEngine.GraphicsEngine.ResourceDatabase,
            payload = payload,
            animatorRefLookup = _animatorRefLookup,
        };

        meshInstanceQuery.ScheduleChunkParallel(job, 1, parentJob: systemAPI.SelfJobHandle);
    }
}
