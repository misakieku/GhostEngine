using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    private struct UpdateInstanceData
    {
        public float4x4 localToWorld;
        public uint instanceID;
        public uint meshBuffer;
        public uint materialPaletteIndex;
        public uint renderingLayerMask;
        public uint shadowCastingMode;
        public uint pickingEntityId;
        public uint pad1;
        public uint pad2;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    private struct RemoveInstanceData
    {
        public uint instanceID;
        public uint swapWithInstanceID;
    }

    private unsafe Handle<GPUBuffer> CreateUpdateInstanceBuffer(GhostRenderPayload ghostPayload, ResourceManager resourceManager, IResourceDatabase resourceDatabase, out int count)
    {
        // TODO: This should also include update requests like transform update, material update, etc.
        var totalUpdateCount = ghostPayload.UpdateRequest.Count;

        if (!ghostPayload.UpdateRequest.IsEmpty)
        {
            var addDesc = new BufferDesc
            {
                Size = (nuint)ghostPayload.UpdateRequest.Count * MemoryUtility.SizeOf<UpdateInstanceData>(),
                Stride = (uint)MemoryUtility.SizeOf<UpdateInstanceData>(),
                Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var addBuffer = resourceManager.CreateTransientBuffer(in addDesc, "Add Instance Buffer");
            var pAddData = (UpdateInstanceData*)resourceDatabase.MapResource(addBuffer.AsResource(), 0, null);

            var i = 0;
            while (ghostPayload.UpdateRequest.TryDequeue(out var addRequest))
            {
                var (mesh, error) = resourceManager.GetMeshReference(addRequest.meshInstance.mesh);
                if (error.IsFailure)
                {
                    Logger.Error($"Failed to get mesh reference for mesh instance with ID {addRequest.instanceId}");
                    continue;
                }

                pAddData[i] = new UpdateInstanceData
                {
                    localToWorld = addRequest.localToWorld,
                    instanceID = addRequest.instanceId,
                    meshBuffer = resourceDatabase.GetBindlessIndex(mesh.Get().MeshDataBuffer.AsResource()),
                    materialPaletteIndex = (uint)addRequest.meshInstance.materialPalette.Value,
                    renderingLayerMask = addRequest.meshInstance.renderingLayerMask,
                    shadowCastingMode = (uint)addRequest.meshInstance.shadowCastingMode,
#if GHOST_EDITOR
                    pickingEntityId = addRequest.pickingEntityId,
#endif
                };

                _rayTracingManager.OnInstanceUpdated(addRequest.instanceId, in addRequest.localToWorld, addRequest.meshInstance.mesh);
                var localBounds = mesh.Get().BoundingBox;
                _punctualShadowCache.OnInstanceUpdated(addRequest.instanceId, in addRequest.localToWorld, addRequest.meshInstance.mesh, in localBounds, addRequest.meshInstance.shadowCastingMode);

                i++;
            }

            resourceDatabase.UnmapResource(addBuffer.AsResource(), 0, null);

            count = i;
            return addBuffer;
        }

        count = 0;
        return default;
    }

    private unsafe Handle<GPUBuffer> CreateRemoveInstanceBuffer(GhostRenderPayload ghostPayload, ResourceManager resourceManager, IResourceDatabase resourceDatabase, out int count)
    {
        if (!ghostPayload.RemoveRequest.IsEmpty)
        {
            var addDesc = new BufferDesc
            {
                Size = (nuint)ghostPayload.RemoveRequest.Count * MemoryUtility.SizeOf<RemoveInstanceData>(),
                Stride = (uint)MemoryUtility.SizeOf<RemoveInstanceData>(),
                Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var removeBuffer = resourceManager.CreateTransientBuffer(in addDesc, "Remove Instance Buffer");
            var pRemoveData = (RemoveInstanceData*)resourceDatabase.MapResource(removeBuffer.AsResource(), 0, null);

            var i = 0;
            while (ghostPayload.RemoveRequest.TryDequeue(out var removeRequest))
            {
                pRemoveData[i] = new RemoveInstanceData
                {
                    instanceID = removeRequest.instanceId,
                    swapWithInstanceID = removeRequest.swapWithInstanceId
                };

                _rayTracingManager.OnInstanceRemoved(removeRequest.instanceId, removeRequest.swapWithInstanceId);
                _punctualShadowCache.OnInstanceRemoved(removeRequest.instanceId, removeRequest.swapWithInstanceId);

                i++;
            }

            resourceDatabase.UnmapResource(removeBuffer.AsResource(), 0, null);

            count = i;
            return removeBuffer;
        }

        count = 0;
        return default;
    }

    internal partial class GPUSceneResource : IPipelineResource
    {
        [ResolveAsset("EngineResources/Shaders/UpdateGPUScene")]
        public Handle<ComputeShader> updateGPUSceneShader;
    }

    private void UpdateGPUScene(RenderContext ctx, ICommandBuffer commandBuffer, GhostRenderPayload payload)
    {
        _gpuScene.ResizeIfNeeded(commandBuffer, payload.InstanceCount);

        if (!_gpuSceneResource.updateGPUSceneShader.IsValid)
        {
            return;
        }

        var shaderRef = ctx.ResourceManager.GetComputeShaderReference(_gpuSceneResource.updateGPUSceneShader);
        if (shaderRef.IsFailure)
        {
            return;
        }

        var (_, error) = ctx.ShaderLibrary.GetCompiledHash(shaderRef.Value.UniqueID, 0);
        if (error.IsFailure)
        {
            // Compute shader is not compiled/ready yet; keep update requests in queue.
            return;
        }

        var updateBuffer = CreateUpdateInstanceBuffer(payload, ctx.ResourceManager, ctx.ResourceDatabase, out var updateCount);
        var removeBuffer = CreateRemoveInstanceBuffer(payload, ctx.ResourceManager, ctx.ResourceDatabase, out var removeCount);

        if (updateCount <= 0 && removeCount <= 0)
        {
            return; // No updates needed
        }

        var sceneBufferBindless = ctx.ResourceDatabase.GetBindlessIndex(_gpuScene.SceneBuffer.AsResource(), BindlessAccess.UnorderedAccess);
        var updateBufferBindless = updateBuffer.IsValid ? ctx.ResourceDatabase.GetBindlessIndex(updateBuffer.AsResource()) : 0;
        var removeBufferBindless = removeBuffer.IsValid ? ctx.ResourceDatabase.GetBindlessIndex(removeBuffer.AsResource()) : 0;

        // Apply swaps before updates so moved or reused slots cannot be overwritten out of order within the same dispatch.
        if (removeCount > 0)
        {
            var removeProperty = new InternalUpdateGPUSceneShaderProperties
            {
                gpuSceneBuffer = sceneBufferBindless,
                updateBuffer = 0,
                updateCount = 0,
                removeBuffer = removeBufferBindless,
                removeCount = (uint)removeCount
            };

            var removeGroups = new uint3((uint)Math.Ceiling(removeCount / 64.0), 1, 1);
            ctx.DispatchCompute(commandBuffer, _gpuSceneResource.updateGPUSceneShader, 0, in removeProperty, removeGroups);

            commandBuffer.Barrier(BarrierDesc.Buffer(_gpuScene.SceneBuffer, BarrierSync.ComputeShading, updateCount > 0 ? BarrierSync.ComputeShading : BarrierSync.AllShading, BarrierAccess.UnorderedAccess, updateCount > 0 ? BarrierAccess.UnorderedAccess : BarrierAccess.ShaderResource));
        }

        if (updateCount > 0)
        {
            var updateProperty = new InternalUpdateGPUSceneShaderProperties
            {
                gpuSceneBuffer = sceneBufferBindless,
                updateBuffer = updateBufferBindless,
                updateCount = (uint)updateCount,
                removeBuffer = 0,
                removeCount = 0
            };

            var updateGroups = new uint3((uint)Math.Ceiling(updateCount / 64.0), 1, 1);
            ctx.DispatchCompute(commandBuffer, _gpuSceneResource.updateGPUSceneShader, 0, in updateProperty, updateGroups);

            commandBuffer.Barrier(BarrierDesc.Buffer(_gpuScene.SceneBuffer, BarrierSync.ComputeShading, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource));
        }
    }
}
