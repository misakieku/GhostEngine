using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private UnsafeList<DecalRequest> UploadDecals(ResourceContext ctx, GhostRenderPayload payload, out uint decalsSrv, out uint decalCount)
    {
        decalsSrv = RHIUtility.INVALID_BINDLESS_INDEX;
        decalCount = (uint)payload.Decals.Count;

        if (decalCount == 0u)
        {
            return default;
        }

        var decals = new UnsafeList<DecalRequest>(payload.Decals.Count, AllocationHandle.TempRender);
        while (payload.Decals.TryDequeue(out var item))
        {
            decals.Add(item);
        }

        decals.AsSpan().Sort(static (a, b) =>
        {
            var orderCmp = a.decal.sortOrder.CompareTo(b.decal.sortOrder);
            return orderCmp != 0 ? orderCmp : a.entityKey.CompareTo(b.entityKey);
        });

        var bufferSize = decalCount * (nuint)sizeof(GPUDecal);
        var desc = new BufferDesc
        {
            Size = bufferSize,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var decalBuffer = ctx.ResourceManager.CreateTransientBuffer(in desc, "DecalsBuffer");
        var pData = (GPUDecal*)ctx.ResourceDatabase.MapResource(decalBuffer.AsResource(), 0, null);

        for (var i = 0; i < decals.Count; i++)
        {
            ref readonly var req = ref decals[i];
            var gpuDecal = req.decal;
            gpuDecal.albedoTexSrv = ctx.ResourceDatabase.GetBindlessIndex(req.albedoMap.AsResource(), BindlessAccess.ShaderResource);
            gpuDecal.normalTexSrv = ctx.ResourceDatabase.GetBindlessIndex(req.normalMap.AsResource(), BindlessAccess.ShaderResource);
            gpuDecal.ormTexSrv = ctx.ResourceDatabase.GetBindlessIndex(req.ormMap.AsResource(), BindlessAccess.ShaderResource);
            gpuDecal.emissiveTexSrv = ctx.ResourceDatabase.GetBindlessIndex(req.emissiveMap.AsResource(), BindlessAccess.ShaderResource);
            pData[i] = gpuDecal;
        }

        ctx.ResourceDatabase.UnmapResource(decalBuffer.AsResource(), 0, null);
        decalsSrv = ctx.ResourceDatabase.GetBindlessIndex(decalBuffer.AsResource());

        return decals;
    }

    private struct ClusterDecalCullingPassData
    {
        public Identifier<RGBuffer> clusterDecalGrid;
        public Identifier<RGBuffer> clusterDecalIndexList;
        public Identifier<RGBuffer> clusterDecalCounter;
        public Handle<ComputeShader> shader;
        public uint tilesX;
        public uint tilesY;
        public uint sliceCount;
        public uint maxClusterDecalIndices;
    }

    private ClusterDecalData AddClusterDecalCullingPass(RenderGraph rg, uint2 renderSize)
    {
        var tilesX = (renderSize.x + 15u) / 16u;
        var tilesY = (renderSize.y + 15u) / 16u;
        var sliceCount = PipelineConstants.CLUSTER_SLICE_COUNT;
        var clusterCount = tilesX * tilesY * sliceCount;
        var maxIndices = Math.Min(clusterCount * 16u, PipelineConstants.MAX_CLUSTER_DECAL_INDICES);

        var gridBufferDesc = new BufferDesc
        {
            Size = (nuint)clusterCount * 8u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        var indexBufferDesc = new BufferDesc
        {
            Size = (nuint)maxIndices * 4u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        var counterBufferDesc = new BufferDesc
        {
            Size = 4u,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource,
            HeapType = HeapType.Default
        };

        var clusterDecalGrid = rg.CreateBuffer(in gridBufferDesc, "ClusterDecalGrid");
        var clusterDecalIndexList = rg.CreateBuffer(in indexBufferDesc, "ClusterDecalIndexList");
        var clusterDecalCounter = rg.CreateBuffer(in counterBufferDesc, "ClusterDecalCounter");

        rg.AddClearBufferPass(clusterDecalCounter, _meshPipelineResource.clearBufferShader, 4u, passName: "ClearClusterDecalCounter");

        using var builder = rg.AddComputeRenderPass<ClusterDecalCullingPassData>("ClusterDecalCulling");
        builder.UseBuffer(clusterDecalGrid, AccessFlags.Write);
        builder.UseBuffer(clusterDecalIndexList, AccessFlags.Write);
        builder.UseBuffer(clusterDecalCounter, AccessFlags.ReadWrite);

        builder.SetPassData(new ClusterDecalCullingPassData
        {
            clusterDecalGrid = clusterDecalGrid,
            clusterDecalIndexList = clusterDecalIndexList,
            clusterDecalCounter = clusterDecalCounter,
            shader = _lightingPipelineResource.clusterDecalCullingShader,
            tilesX = tilesX,
            tilesY = tilesY,
            sliceCount = sliceCount,
            maxClusterDecalIndices = maxIndices
        });

        builder.SetRenderFunc<ClusterDecalCullingPassData>(static (ref readonly passData, computeCtx) =>
        {
            if (!passData.shader.IsValid)
            {
                return;
            }

            var props = new InternalClusterDecalCullingShaderProperties
            {
                clusterDecalGridUav = computeCtx.GetActualBindlessIndex(passData.clusterDecalGrid, BindlessAccess.UnorderedAccess),
                clusterDecalIndexListUav = computeCtx.GetActualBindlessIndex(passData.clusterDecalIndexList, BindlessAccess.UnorderedAccess),
                clusterDecalCounterUav = computeCtx.GetActualBindlessIndex(passData.clusterDecalCounter, BindlessAccess.UnorderedAccess),
                tilesX = passData.tilesX,
                tilesY = passData.tilesY,
                sliceCount = passData.sliceCount,
                maxClusterDecalIndices = passData.maxClusterDecalIndices,
                _pad0 = 0u
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(passData.tilesX, passData.tilesY, 1u);
        });

        var clusterData = new ClusterDecalData
        {
            clusterDecalGrid = clusterDecalGrid,
            clusterDecalIndexList = clusterDecalIndexList,
            tilesX = tilesX,
            tilesY = tilesY,
            sliceCount = sliceCount
        };
        rg.Blackboard.Add(ref clusterData);
        return clusterData;
    }
}
