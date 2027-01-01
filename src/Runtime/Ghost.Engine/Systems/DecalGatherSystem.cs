using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Systems;

internal class DecalGatherSystem : ISystem
{
    private struct GatherDecalJob : IJobChunk
    {
        public GhostRenderPayload payload;

        public void Execute(ChunkView chunk, ref readonly JobExecutionContext ctx)
        {
            var entities = chunk.GetEntities();
            var decals = chunk.GetComponentData<Decal>();
            var transforms = chunk.GetComponentData<LocalToWorld>();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var entity = entities[i];
                var entityKey = (uint)entity.ID | ((ulong)(uint)entity.Generation << 32);
                ref readonly var decal = ref decals[i];
                ref readonly var transform = ref transforms[i];

                if (decal.fadeFactor <= 0.0f || decal.flags == DecalFlags.None || decal.drawDistance <= 0.0f)
                {
                    continue;
                }

                if (decal.size.x <= 1e-4f || decal.size.y <= 1e-4f || decal.size.z <= 1e-4f)
                {
                    continue;
                }

                var axisX = transform.matrix.c0.xyz * decal.size.x;
                var axisY = transform.matrix.c1.xyz * decal.size.y;
                var axisZ = transform.matrix.c2.xyz * decal.size.z;
                var basis = new float3x3(axisX, axisY, axisZ);
                var det = math.determinant(basis);
                if (math.abs(det) <= 1e-12f)
                {
                    continue;
                }

                var invBasis = math.inverse(basis);
                var row0 = new float3(invBasis.c0.x, invBasis.c1.x, invBasis.c2.x);
                var row1 = new float3(invBasis.c0.y, invBasis.c1.y, invBasis.c2.y);
                var row2 = new float3(invBasis.c0.z, invBasis.c1.z, invBasis.c2.z);

                var forwardLenSq = math.lengthsq(transform.matrix.c2.xyz);
                var projectionAxisWS = forwardLenSq > 1e-6f ? -math.normalize(transform.matrix.c2.xyz) : new float3(0.0f, 0.0f, -1.0f);

                var angleFadeScale = 0.0f;
                var angleFadeOffset = 1.0f;
                if (decal.angleFadeStart > decal.angleFadeEnd)
                {
                    angleFadeScale = 1.0f / math.max(decal.angleFadeStart - decal.angleFadeEnd, 1e-4f);
                    angleFadeOffset = -decal.angleFadeEnd * angleFadeScale;
                }

                var boxHalfExtentsWS = 0.5f * (math.abs(axisX) + math.abs(axisY) + math.abs(axisZ));

                var cols = math.clamp(decal.flipbookCols, 1u, 255u);
                var rows = math.clamp(decal.flipbookRows, 1u, 255u);
                var frameCount = cols * rows;
                var frameIndex = frameCount > 1u ? ((uint)math.max(decal.flipbookFrame, 0.0f) % frameCount) : 0u;
                var flipbookPacked = (cols & 0xFFu) | ((rows & 0xFFu) << 8) | ((frameIndex & 0xFFFFu) << 16);

                var gpuDecal = new GPUDecal
                {
                    positionWS = transform.matrix.c3.xyz,
                    fadeFactor = math.saturate(decal.fadeFactor),
                    boxHalfExtentsWS = boxHalfExtentsWS,
                    flags = (uint)decal.flags,
                    worldToLocalRow0 = new float4(row0, decal.uvScale.x),
                    worldToLocalRow1 = new float4(row1, decal.uvScale.y),
                    worldToLocalRow2 = new float4(row2, angleFadeScale),
                    projectionAxisWS = projectionAxisWS,
                    angleFadeOffset = angleFadeOffset,
                    baseColor = decal.baseColor,
                    emissiveColor = decal.emissiveColor * math.max(decal.emissiveIntensity, 0.0f),
                    fadeDistanceSq = decal.drawDistance * decal.drawDistance,
                    uvOffset = decal.uvOffset,
                    normalScale = decal.normalScale,
                    roughnessScale = decal.roughnessScale,
                    metallicScale = decal.metallicScale,
                    occlusionScale = decal.occlusionScale,
                    spreadProgress = math.saturate(decal.spreadProgress),
                    edgeSoftness = math.max(decal.edgeSoftness, 1e-4f),
                    edgeEmissiveColor = decal.edgeEmissiveColor,
                    edgeEmissiveWidth = math.max(decal.edgeEmissiveWidth, 0.0f),
                    albedoTexSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    normalTexSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    ormTexSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    emissiveTexSrv = RHIUtility.INVALID_BINDLESS_INDEX,
                    renderingLayerMask = decal.renderingLayerMask,
                    flipbookPacked = flipbookPacked,
                    sortOrder = decal.sortOrder,
                    _pad0 = 0u,
                };

                payload.AddDecal(new DecalRequest
                {
                    entityKey = entityKey,
                    decal = gpuDecal,
                    albedoMap = decal.albedoMap,
                    normalMap = decal.normalMap,
                    ormMap = decal.ormMap,
                    emissiveMap = decal.emissiveMap,
                });
            }
        }
    }

    private RenderEngine _renderEngine = null!;
    private Identifier<EntityQuery> _decalQueryID;

    public void Initialize(scoped in SystemAPI systemAPI)
    {
        _renderEngine = systemAPI.World.GetService<RenderEngine>();

        var builder = QueryBuilder.New();
        _decalQueryID = builder
            .WithAll<Decal, LocalToWorld>()
            .Build(systemAPI.World);
    }

    public void Update(scoped in SystemUpdateAPI systemAPI)
    {
        var payload = (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex);

        ref var decalQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_decalQueryID);
        if (!decalQuery.HasMatchingEntity())
        {
            return;
        }

        var job = new GatherDecalJob
        {
            payload = payload
        };

        decalQuery.ScheduleChunkParallel(job, 1, parentJob: systemAPI.SelfJobHandle);
    }

    public void Cleanup(scoped in SystemAPI systemAPI)
    {
    }
}
