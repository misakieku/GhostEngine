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
        public uint skinInstanceIndex;
        public uint instanceFlags;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    private struct ActiveIndexPatchData
    {
        public uint denseIndex;
        public uint sparseId;
    }

    private unsafe Handle<GPUBuffer> CreateUpdateInstanceBuffer(GhostRenderPayload ghostPayload, ResourceManager resourceManager, IResourceDatabase resourceDatabase, out int count)
    {
        // TODO: This should also include update requests like transform update, material update, etc.
        if (!ghostPayload.UpdateRequest.IsEmpty)
        {
            var updateDesc = new BufferDesc
            {
                Size = (nuint)ghostPayload.UpdateRequest.Count * MemoryUtility.SizeOf<UpdateInstanceData>(),
                Stride = (uint)MemoryUtility.SizeOf<UpdateInstanceData>(),
                Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };

            var addBuffer = resourceManager.CreateTransientBuffer(in updateDesc, "Add Instance Buffer");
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
                    skinInstanceIndex = addRequest.skinInstanceIndex,
                    instanceFlags = addRequest.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE ? 1u : 0u,
#if GHOST_EDITOR
                    pickingEntityId = addRequest.pickingEntityId,
#endif
                };

                var isSkinned = addRequest.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE;
                var localBounds = addRequest.hasDynamicBounds != 0
                    ? new Misaki.HighPerformance.Mathematics.Geometry.AABB(addRequest.dynamicBoundsMin, addRequest.dynamicBoundsMax)
                    : mesh.Get().BoundingBox;
                if (_hardwareFeatures.useRayTracing)
                {
                    _rayTracingManager.OnInstanceUpdated(addRequest.instanceId, in addRequest.localToWorld, addRequest.meshInstance.mesh, addRequest.meshInstance.materialPalette,
                        skinInstanceIndex: addRequest.skinInstanceIndex, hasDynamicBounds: addRequest.hasDynamicBounds != 0, dynamicLocalBounds: localBounds);
                }
                var localMin = localBounds.Min;
                var localMax = localBounds.Max;
                _gpuScene.UpsertInstanceBounds(addRequest.instanceId, in addRequest.localToWorld, in localMin, in localMax, addRequest.meshInstance.renderingLayerMask, (uint)addRequest.meshInstance.shadowCastingMode);
                _punctualShadowCache.OnInstanceUpdated(addRequest.instanceId, in addRequest.localToWorld, addRequest.meshInstance.mesh, in localBounds, addRequest.meshInstance.shadowCastingMode, isSkinned);
                OnVsmInstanceUpdated(addRequest.instanceId, in addRequest.localToWorld, addRequest.meshInstance.mesh, in localBounds, addRequest.meshInstance.shadowCastingMode, isSkinned);

                i++;
            }

            resourceDatabase.UnmapResource(addBuffer.AsResource(), 0, null);

            count = i;
            return addBuffer;
        }

        count = 0;
        return default;
    }

    private void ProcessRemovedInstances(GhostRenderPayload ghostPayload)
    {
        while (ghostPayload.RemoveRequest.TryDequeue(out var removeRequest))
        {
            _gpuScene.RemoveInstanceFromChunks(removeRequest.instanceId);
            if (_hardwareFeatures.useRayTracing)
            {
                _rayTracingManager.OnInstanceRemoved(removeRequest.instanceId);
            }
            _punctualShadowCache.OnInstanceRemoved(removeRequest.instanceId);
            OnVsmInstanceRemoved(removeRequest.instanceId);
        }
    }

    private unsafe Handle<GPUBuffer> CreateActiveIndexPatchBuffer(GhostRenderPayload ghostPayload, ResourceManager resourceManager, IResourceDatabase resourceDatabase, out int count)
    {
        var patches = ghostPayload.ActiveIndexPatches;
        if (_hardwareFeatures.useRayTracing)
        {
            _rayTracingManager.OnActiveIndicesPatched(patches, ghostPayload.InstanceCount);
        }

        if (patches.Length == 0)
        {
            count = 0;
            return default;
        }

        var patchDesc = new BufferDesc
        {
            Size = (nuint)patches.Length * MemoryUtility.SizeOf<ActiveIndexPatchData>(),
            Stride = (uint)MemoryUtility.SizeOf<ActiveIndexPatchData>(),
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var patchBuffer = resourceManager.CreateTransientBuffer(in patchDesc, "Active Index Patch Buffer");
        var pPatchData = (ActiveIndexPatchData*)resourceDatabase.MapResource(patchBuffer.AsResource(), 0, null);

        for (var i = 0; i < patches.Length; i++)
        {
            pPatchData[i] = new ActiveIndexPatchData
            {
                denseIndex = patches[i].denseIndex,
                sparseId = patches[i].sparseId
            };
        }

        resourceDatabase.UnmapResource(patchBuffer.AsResource(), 0, null);

        count = patches.Length;
        return patchBuffer;
    }

    internal partial class GPUSceneResource : IPipelineResource
    {
        [ResolveAsset("EngineResources/Shaders/UpdateGPUScene")]
        public Handle<ComputeShader> updateGPUSceneShader;
    }

    private void UpdateGPUScene(RenderContext ctx, ICommandBuffer commandBuffer, GhostRenderPayload payload)
    {
        _gpuScene.ResizeIfNeeded(commandBuffer, payload.SparseInstanceCount, payload.InstanceCount);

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

        // Process removals before updates so reused sparse IDs are cleared before being populated.
        ProcessRemovedInstances(payload);
        var updateBuffer = CreateUpdateInstanceBuffer(payload, ctx.ResourceManager, ctx.ResourceDatabase, out var updateCount);
        var patchBuffer = CreateActiveIndexPatchBuffer(payload, ctx.ResourceManager, ctx.ResourceDatabase, out var patchCount);
        _gpuScene.FlushInstanceChunks(commandBuffer, ctx.ResourceManager);

        if (updateCount <= 0 && patchCount <= 0)
        {
            return;
        }

        var sceneBufferBindless = updateCount > 0 ? ctx.ResourceDatabase.GetBindlessIndex(_gpuScene.SceneBuffer.AsResource(), BindlessAccess.UnorderedAccess) : 0u;
        var activeIndicesBindless = patchCount > 0 ? ctx.ResourceDatabase.GetBindlessIndex(_gpuScene.ActiveIndicesBuffer.AsResource(), BindlessAccess.UnorderedAccess) : 0u;
        var updateBufferBindless = ctx.ResourceDatabase.GetBindlessIndex(updateBuffer.AsResource());
        var patchBufferBindless = ctx.ResourceDatabase.GetBindlessIndex(patchBuffer.AsResource());

        var properties = new InternalUpdateGPUSceneShaderProperties
        {
            gpuSceneBuffer = sceneBufferBindless,
            activeIndicesBuffer = activeIndicesBindless,
            updateBuffer = updateBufferBindless,
            updateCount = (uint)updateCount,
            patchBuffer = patchBufferBindless,
            patchCount = (uint)patchCount
        };

        var maxCount = Math.Max(updateCount, patchCount);
        var groups = new uint3((uint)Math.Ceiling(maxCount / 64.0), 1, 1);
        ctx.DispatchCompute(commandBuffer, _gpuSceneResource.updateGPUSceneShader, 0, in properties, groups);

        if (updateCount > 0 && patchCount > 0)
        {
            commandBuffer.Barrier(
                BarrierDesc.Buffer(_gpuScene.SceneBuffer, BarrierSync.ComputeShading, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource),
                BarrierDesc.Buffer(_gpuScene.ActiveIndicesBuffer, BarrierSync.ComputeShading, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource));
        }
        else if (updateCount > 0)
        {
            commandBuffer.Barrier(BarrierDesc.Buffer(_gpuScene.SceneBuffer, BarrierSync.ComputeShading, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource));
        }
        else
        {
            commandBuffer.Barrier(BarrierDesc.Buffer(_gpuScene.ActiveIndicesBuffer, BarrierSync.ComputeShading, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource));
        }
    }
}
