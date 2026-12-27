using Ghost.Core;
using Ghost.Engine.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;

namespace Ghost.Engine.RenderPipeline;

internal sealed unsafe class SoftwareRayTracingBackend : IRayTracingBackend
{
    private struct SwBlasEntry
    {
        public Handle<Mesh> mesh;
        public SwPoolAllocation nodes;
        public SwPoolAllocation leaves;
        public SwPoolAllocation leafParents;
        public uint meshBufferSrv;
        public uint vertexByteOffset;
    }

    private struct BuildSwTlasPassData
    {
        public SoftwareRayTracingBackend backend;
        public RayTracingManager manager;
        public RTSceneBuildSettings settings;
        public uint activeInstanceCount;
        public Identifier<RGBuffer> uploadInfos;
        public Identifier<RGBuffer> instanceInfos;
        public Identifier<RGBuffer> topBvh;
        public Identifier<RGBuffer> bottomBvhs;
        public Identifier<RGBuffer> scratchBuffer;
    }

    private struct InstanceCullingJob : IJobParallelFor
    {
        public ReadOnlyView<RTInstanceDesc> instances;
        public ReadOnlyView<uint> activeIndices;
        public ResourceManager resourceManager;
        public UnsafeHashMap<uint, SwBlasEntry> blasMap;
        public UnsafeHashMap<uint, SwBlasEntry> skinnedBlasMap;
        public RTCullingParams culling;

        public uint* pSurvivingCount;
        public SwInstanceInfo* pMapped;

        public void Execute(int loopIndex, ref readonly JobExecutionContext ctx)
        {
            var instanceId = activeIndices[loopIndex];
            if ((int)instanceId >= instances.Length)
            {
                return;
            }

            ref readonly var inst = ref instances[(int)instanceId];
            if (!inst.mesh.IsValid)
            {
                return;
            }

            SwBlasEntry blas;
            if (inst.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE && skinnedBlasMap.TryGetValue(instanceId, out var skinnedBlas) && skinnedBlas.mesh == inst.mesh && skinnedBlas.nodes.IsValid)
            {
                blas = skinnedBlas;
            }
            else if (!blasMap.TryGetValue((uint)inst.mesh.ID, out blas) || blas.mesh != inst.mesh || !blas.nodes.IsValid)
            {
                return;
            }

            var meshRes = resourceManager.GetMeshReference(inst.mesh);
            if (meshRes.IsFailure)
            {
                return;
            }

            var bounds = inst.hasDynamicBounds != 0 ? inst.dynamicLocalBounds : meshRes.Value.BoundingBox;
            if (!RayTracingManager.PassesCulling(in bounds, in inst.localToWorld, in culling))
            {
                return;
            }

            var id = Interlocked.Increment(ref *pSurvivingCount) - 1;
            var localToRws = inst.localToWorld;
            localToRws.c3.xyz -= culling.cameraPosition;

            pMapped[id] = new SwInstanceInfo
            {
                blasOffset = blas.nodes.offset,
                blasLeavesOffset = blas.leaves.offset,
                vertexBufferSrv = blas.meshBufferSrv,
                vertexByteOffset = blas.vertexByteOffset,
                instanceMask = inst.instanceMask & 0xFFu,
                userInstanceId = instanceId,
                flags = (uint)inst.flags,
                worldToLocal = default,
                localToWorld = SwTransform.FromFloat4x4(in localToRws)
            };
        }
    }

    private const uint INITIAL_BLAS_NODE_CAPACITY = 16384u;
    private const uint INITIAL_BLAS_LEAF_CAPACITY = 16384u;

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly ResourceManager _resourceManager;
    private readonly JobScheduler _jobScheduler;
    private readonly RayTracingPipelineResource _shaders;

    private readonly SwGpuSubPool _bottomBvhsPool;
    private readonly SwGpuSubPool _bottomBvhLeavesPool;
    private readonly SwGpuSubPool _skinnedLeafParentsPool;
    private UnsafeHashMap<uint, SwBlasEntry> _blasMap;
    private UnsafeHashMap<uint, SwBlasEntry> _skinnedBlasMap;
    private UnsafeList<Handle<Mesh>> _pendingBlasBuilds;
    private UnsafeHashSet<uint> _pendingBlasSet;
    private UnsafeList<int> _refitIndicesScratch;

    private Handle<GPUBuffer> _sharedBlasScratchBuffer;
    private uint _sharedBlasScratchDwords;
    private bool _poolsInitialized;
    private bool _shadersReady;
    private bool _disposed;

    public RayTracingBackendMode BackendType => RayTracingBackendMode.Software;

    public SoftwareRayTracingBackend(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, ResourceManager resourceManager, JobScheduler jobScheduler, RayTracingPipelineResource shaders)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _resourceManager = resourceManager;
        _jobScheduler = jobScheduler;
        _shaders = shaders;

        _bottomBvhsPool = new SwGpuSubPool(resourceAllocator, resourceDatabase, "SW_RT_BottomBvhs", SwBvhConstants.SW_BVH_NODE_SIZE_BYTES, INITIAL_BLAS_NODE_CAPACITY);
        _bottomBvhLeavesPool = new SwGpuSubPool(resourceAllocator, resourceDatabase, "SW_RT_BottomBvhLeaves", SwBvhConstants.SW_BVH_LEAF_SIZE_BYTES, INITIAL_BLAS_LEAF_CAPACITY);
        _skinnedLeafParentsPool = new SwGpuSubPool(resourceAllocator, resourceDatabase, "SW_RT_SkinnedLeafParents", sizeof(uint), INITIAL_BLAS_LEAF_CAPACITY);
        _blasMap = new UnsafeHashMap<uint, SwBlasEntry>(256, AllocationHandle.Persistent);
        _skinnedBlasMap = new UnsafeHashMap<uint, SwBlasEntry>(64, AllocationHandle.Persistent);
        _pendingBlasBuilds = new UnsafeList<Handle<Mesh>>(64, AllocationHandle.Persistent);
        _pendingBlasSet = new UnsafeHashSet<uint>(64, AllocationHandle.Persistent);
        _refitIndicesScratch = new UnsafeList<int>(64, AllocationHandle.Persistent);
    }

    private bool AreShadersReady(scoped in RenderContext ctx)
    {
        if (!_shaders.swBvhBuildHlbvhBlasShader.IsValid || !_shaders.swBvhBuildHlbvhTlasShader.IsValid || !_shaders.swBvhRadixSortShader.IsValid || !_shaders.swBvhScanShader.IsValid)
        {
            _shadersReady = false;
            return false;
        }

        var blasRef = ctx.ResourceManager.GetComputeShaderReference(_shaders.swBvhBuildHlbvhBlasShader);
        var tlasRef = ctx.ResourceManager.GetComputeShaderReference(_shaders.swBvhBuildHlbvhTlasShader);
        var sortRef = ctx.ResourceManager.GetComputeShaderReference(_shaders.swBvhRadixSortShader);
        var scanRef = ctx.ResourceManager.GetComputeShaderReference(_shaders.swBvhScanShader);
        if (blasRef.IsFailure || tlasRef.IsFailure || sortRef.IsFailure || scanRef.IsFailure)
        {
            _shadersReady = false;
            return false;
        }

        _shadersReady = ctx.ShaderLibrary.GetCompiledHash(blasRef.Value.UniqueID, 0).Error.IsSuccess
            && ctx.ShaderLibrary.GetCompiledHash(blasRef.Value.UniqueID, 4).Error.IsSuccess
            && ctx.ShaderLibrary.GetCompiledHash(tlasRef.Value.UniqueID, 0).Error.IsSuccess
            && ctx.ShaderLibrary.GetCompiledHash(sortRef.Value.UniqueID, 0).Error.IsSuccess
            && ctx.ShaderLibrary.GetCompiledHash(scanRef.Value.UniqueID, 0).Error.IsSuccess;
        return _shadersReady;
    }

    public void NotifyMeshBlasNeeded(Handle<Mesh> mesh)
    {
        if (!mesh.IsValid)
        {
            return;
        }

        if (_blasMap.TryGetValue((uint)mesh.ID, out var existing))
        {
            if (existing.mesh == mesh)
            {
                return;
            }

            _bottomBvhsPool.Free(existing.nodes);
            _bottomBvhLeavesPool.Free(existing.leaves);
            _blasMap.Remove((uint)mesh.ID);
        }

        var meshRes = _resourceManager.GetMeshReference(mesh);
        if (meshRes.IsFailure || meshRes.Value.RayTracingProxyIndexCount < 3)
        {
            return;
        }

        if (_pendingBlasSet.Add((uint)mesh.ID))
        {
            _pendingBlasBuilds.Add(mesh);
        }
    }

    public void NotifyMeshReleased(Handle<Mesh> mesh)
    {
        if (!mesh.IsValid)
        {
            return;
        }

        if (_pendingBlasSet.Remove((uint)mesh.ID))
        {
            for (var i = _pendingBlasBuilds.Count - 1; i >= 0; i--)
            {
                if (_pendingBlasBuilds[i].ID == mesh.ID)
                {
                    _pendingBlasBuilds.RemoveAt(i);
                }
            }
        }

        if (_blasMap.TryGetValue((uint)mesh.ID, out var entry))
        {
            _bottomBvhsPool.Free(entry.nodes);
            _bottomBvhLeavesPool.Free(entry.leaves);
            _blasMap.Remove((uint)mesh.ID);
        }
    }

    public void OnInstanceRemoved(uint instanceId)
    {
        if (_skinnedBlasMap.TryGetValue(instanceId, out var entry))
        {
            _bottomBvhsPool.Free(entry.nodes);
            _bottomBvhLeavesPool.Free(entry.leaves);
            _skinnedLeafParentsPool.Free(entry.leafParents);
            _skinnedBlasMap.Remove(instanceId);
        }
    }

    public void UpdateSkinnedBlas(scoped in RenderContext ctx, ICommandBuffer cmd, ReadOnlySpan<SkinnedBlasUpdate> updates, in RayTracingBudgetSettings budget)
    {
        if (updates.IsEmpty || !_poolsInitialized || !AreShadersReady(in ctx))
        {
            return;
        }

        // First pass: build HLBVH for newly added, mesh-swapped, or periodic SAH-rebuilt skinned instances (time-sliced per frame).
        _refitIndicesScratch.Clear();
        var anyBuilt = false;
        var builtCount = 0u;
        var builtTriangles = 0u;
        for (var i = 0; i < updates.Length; i++)
        {
            ref readonly var upd = ref updates[i];
            var hasValidExisting = _skinnedBlasMap.TryGetValue(upd.instanceId, out var existing) && existing.mesh == upd.mesh && existing.nodes.IsValid;
            var overBudget = builtCount > 0u && (builtCount >= budget.maxSkinnedInitialBlasBuildsPerFrame || builtTriangles >= budget.maxSkinnedInitialBlasTrianglesPerFrame);
            if (hasValidExisting && (upd.forceRebuild == 0 || overBudget))
            {
                _refitIndicesScratch.Add(i);
                continue;
            }

            if (overBudget)
            {
                continue;
            }

            var meshRes = _resourceManager.GetMeshReference(upd.mesh);
            if (meshRes.IsFailure)
            {
                continue;
            }

            ref readonly var mesh = ref meshRes.Value;
            var triangleCount = (uint)(mesh.RayTracingProxyIndexCount / 3);
            if (triangleCount == 0u || !mesh.MeshBuffer.IsValid || !upd.skinnedVertexBuffer.IsValid)
            {
                continue;
            }

            if (!anyBuilt)
            {
                cmd.Barrier(
                    BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.AllShading, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true),
                    BarrierDesc.Buffer(_bottomBvhLeavesPool.Buffer, BarrierSync.AllShading, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true),
                    BarrierDesc.Buffer(_skinnedLeafParentsPool.Buffer, BarrierSync.AllShading, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true));
                anyBuilt = true;
            }

            if (existing.nodes.IsValid)
            {
                _bottomBvhsPool.Free(existing.nodes);
                _bottomBvhLeavesPool.Free(existing.leaves);
                _skinnedLeafParentsPool.Free(existing.leafParents);
                _skinnedBlasMap.Remove(upd.instanceId);
            }

            var nodeCount = SwBvhMath.GetBlasNodeCount(triangleCount);
            var nodesAlloc = _bottomBvhsPool.Allocate(nodeCount, cmd);
            var leavesAlloc = _bottomBvhLeavesPool.Allocate(triangleCount, cmd);
            var leafParentsAlloc = _skinnedLeafParentsPool.Allocate(triangleCount, cmd);

            var layout = SwBlasScratchLayout.Create(triangleCount);
            EnsureBlasScratchBuffer(layout.totalDwords, cmd);

            SwHlbvhDispatcher.BuildBlas(in ctx, cmd, _shaders,
                mesh.MeshBuffer, upd.skinnedVertexBuffer, 0u, (uint)mesh.RayTracingProxyIndexBufferOffset, triangleCount,
                _bottomBvhsPool.Buffer, nodesAlloc.offset, _bottomBvhLeavesPool.Buffer, leavesAlloc.offset, _sharedBlasScratchBuffer,
                _skinnedLeafParentsPool.Buffer, leafParentsAlloc.offset);

            var skinnedVertSrv = _resourceDatabase.GetBindlessIndex(upd.skinnedVertexBuffer.AsResource(), BindlessAccess.ShaderResource);
            _skinnedBlasMap[upd.instanceId] = new SwBlasEntry
            {
                mesh = upd.mesh,
                nodes = nodesAlloc,
                leaves = leavesAlloc,
                leafParents = leafParentsAlloc,
                meshBufferSrv = skinnedVertSrv,
                vertexByteOffset = 0u
            };
            builtCount++;
            builtTriangles += triangleCount;
        }

        if (anyBuilt)
        {
            cmd.Barrier(
                BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource, force: true),
                BarrierDesc.Buffer(_bottomBvhLeavesPool.Buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource, force: true),
                BarrierDesc.Buffer(_skinnedLeafParentsPool.Buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource, force: true));
        }

        // Steady-state path: refit all existing skinned BLASes in-place with 1 dispatch per instance and ZERO inter-instance barriers (disjoint pool slices).
        var anyRefit = false;
        for (var r = 0; r < _refitIndicesScratch.Count; r++)
        {
            ref readonly var upd = ref updates[_refitIndicesScratch[r]];
            if (!_skinnedBlasMap.TryGetValue(upd.instanceId, out var existing) || existing.mesh != upd.mesh || !existing.nodes.IsValid || !upd.skinnedVertexBuffer.IsValid)
            {
                continue;
            }

            var meshRes = _resourceManager.GetMeshReference(upd.mesh);
            if (meshRes.IsFailure)
            {
                continue;
            }

            var triangleCount = (uint)(meshRes.Value.RayTracingProxyIndexCount / 3);
            if (triangleCount == 0u)
            {
                continue;
            }

            if (!anyRefit)
            {
                cmd.Barrier(BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.AllShading, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true));
                anyRefit = true;
            }

            SwHlbvhDispatcher.RefitBlas(in ctx, cmd, _shaders,
                upd.skinnedVertexBuffer, 0u, triangleCount,
                _bottomBvhsPool.Buffer, existing.nodes.offset, _bottomBvhLeavesPool.Buffer, existing.leaves.offset, _skinnedLeafParentsPool.Buffer, existing.leafParents.offset);

            var skinnedVertSrv = _resourceDatabase.GetBindlessIndex(upd.skinnedVertexBuffer.AsResource(), BindlessAccess.ShaderResource);
            if (existing.meshBufferSrv != skinnedVertSrv)
            {
                existing.meshBufferSrv = skinnedVertSrv;
                _skinnedBlasMap[upd.instanceId] = existing;
            }
        }

        if (anyRefit)
        {
            cmd.Barrier(BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource, force: true));
        }
    }

    public void BuildPendingBlas(scoped in RenderContext ctx, ICommandBuffer cmd, in RayTracingBudgetSettings budget)
    {
        if (!_poolsInitialized)
        {
            cmd.Barrier(
                BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.None, BarrierSync.AllShading, BarrierAccess.NoAccess, BarrierAccess.ShaderResource, force: true),
                BarrierDesc.Buffer(_bottomBvhLeavesPool.Buffer, BarrierSync.None, BarrierSync.AllShading, BarrierAccess.NoAccess, BarrierAccess.ShaderResource, force: true),
                BarrierDesc.Buffer(_skinnedLeafParentsPool.Buffer, BarrierSync.None, BarrierSync.AllShading, BarrierAccess.NoAccess, BarrierAccess.ShaderResource, force: true));
            _poolsInitialized = true;
        }

        if (_pendingBlasBuilds.Count == 0 || !AreShadersReady(in ctx))
        {
            return;
        }

        // Drain pending static BLAS builds within per-frame budget so enabling RT mid-game never freezes large scenes.
        var anyBuilt = false;
        var builtCount = 0u;
        var builtTriangles = 0u;
        while (_pendingBlasBuilds.Count > 0)
        {
            if (builtCount > 0u && (builtCount >= budget.maxStaticBlasBuildsPerFrame || builtTriangles >= budget.maxStaticBlasTrianglesPerFrame))
            {
                break;
            }

            var lastIdx = _pendingBlasBuilds.Count - 1;
            var meshHandle = _pendingBlasBuilds[lastIdx];
            _pendingBlasBuilds.UnsafeSetCount(lastIdx);
            _pendingBlasSet.Remove((uint)meshHandle.ID);

            if (_blasMap.TryGetValue((uint)meshHandle.ID, out var existing) && existing.mesh == meshHandle)
            {
                continue;
            }

            var meshRes = _resourceManager.GetMeshReference(meshHandle);
            if (meshRes.IsFailure)
            {
                continue;
            }

            ref readonly var mesh = ref meshRes.Value;
            var triangleCount = (uint)(mesh.RayTracingProxyIndexCount / 3);
            if (triangleCount == 0u || !mesh.MeshBuffer.IsValid)
            {
                continue;
            }

            if (!anyBuilt)
            {
                cmd.Barrier(
                    BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.AllShading, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true),
                    BarrierDesc.Buffer(_bottomBvhLeavesPool.Buffer, BarrierSync.AllShading, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true));
                anyBuilt = true;
            }

            var nodeCount = SwBvhMath.GetBlasNodeCount(triangleCount);
            var nodesAlloc = _bottomBvhsPool.Allocate(nodeCount, cmd);
            var leavesAlloc = _bottomBvhLeavesPool.Allocate(triangleCount, cmd);

            var layout = SwBlasScratchLayout.Create(triangleCount);
            EnsureBlasScratchBuffer(layout.totalDwords, cmd);

            SwHlbvhDispatcher.BuildBlas(in ctx, cmd, _shaders,
                mesh.MeshBuffer, mesh.MeshBuffer, (uint)mesh.RayTracingProxyVertexBufferOffset, (uint)mesh.RayTracingProxyIndexBufferOffset, triangleCount,
                _bottomBvhsPool.Buffer, nodesAlloc.offset, _bottomBvhLeavesPool.Buffer, leavesAlloc.offset, _sharedBlasScratchBuffer);

            var meshSrv = _resourceDatabase.GetBindlessIndex(mesh.MeshBuffer.AsResource(), BindlessAccess.ShaderResource);
            _blasMap.Add((uint)meshHandle.ID, new SwBlasEntry
            {
                mesh = meshHandle,
                nodes = nodesAlloc,
                leaves = leavesAlloc,
                meshBufferSrv = meshSrv,
                vertexByteOffset = (uint)mesh.RayTracingProxyVertexBufferOffset
            });
            builtCount++;
            builtTriangles += triangleCount;
        }

        if (anyBuilt)
        {
            cmd.Barrier(
                BarrierDesc.Buffer(_bottomBvhsPool.Buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource, force: true),
                BarrierDesc.Buffer(_bottomBvhLeavesPool.Buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading | BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.ShaderResource, force: true));
        }
    }

    public RTSceneResources AddBuildTLASPass(RenderGraph rg, in RTSceneBuildSettings settings, RayTracingManager manager, uint activeInstanceCount, uint maxTraceRayCount)
    {
        if (activeInstanceCount == 0u || !_shadersReady)
        {
            return new RTSceneResources { activeBackend = RayTracingBackendMode.Software };
        }

        var topBvhNodeCount = SwBvhMath.GetTlasNodeCount(activeInstanceCount);
        var scratchLayout = SwTlasScratchLayout.Create(activeInstanceCount);
        var safeRayCount = Math.Max(maxTraceRayCount, 1u);

        var bottomBvhs = rg.ImportBuffer(_bottomBvhsPool.Buffer, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource);
        var bottomBvhLeaves = rg.ImportBuffer(_bottomBvhLeavesPool.Buffer, ResourceBarrierData.ShaderResource, ResourceBarrierData.ShaderResource);

        var traceStack = rg.CreateBuffer(new BufferDesc
        {
            Size = (ulong)safeRayCount * SwBvhConstants.SW_GLOBAL_STACK_SIZE * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        }, "SW_RT_TraceStack");

        using var builder = rg.AddUnsafeRenderPass<BuildSwTlasPassData>("Build TLAS (SW HLBVH)");

        var uploadInfos = builder.CreateBuffer(new BufferDesc
        {
            Size = activeInstanceCount * (ulong)SwBvhConstants.SW_INSTANCE_INFO_SIZE_BYTES,
            Stride = SwBvhConstants.SW_INSTANCE_INFO_SIZE_BYTES,
            Usage = BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        }, "SW_TLAS_UploadInstanceInfos");

        var instanceInfos = builder.CreateBuffer(new BufferDesc
        {
            Size = activeInstanceCount * (ulong)SwBvhConstants.SW_INSTANCE_INFO_SIZE_BYTES,
            Stride = SwBvhConstants.SW_INSTANCE_INFO_SIZE_BYTES,
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        }, "SW_TLAS_InstanceInfos");

        var topBvh = builder.CreateBuffer(new BufferDesc
        {
            Size = topBvhNodeCount * (ulong)SwBvhConstants.SW_BVH_NODE_SIZE_BYTES,
            Stride = SwBvhConstants.SW_BVH_NODE_SIZE_BYTES,
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        }, "SW_Scene_TLAS");

        var scratchBuffer = builder.CreateBuffer(new BufferDesc
        {
            Size = Math.Max((ulong)scratchLayout.totalDwords, 16ul) * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        }, "SW_TLAS_ScratchBuffer");

        builder.UseBuffer(uploadInfos, AccessFlags.Read);
        builder.UseBuffer(bottomBvhs, AccessFlags.Read);
        builder.UseRandomAccessBuffer(instanceInfos);
        builder.UseRandomAccessBuffer(topBvh);
        builder.UseRandomAccessBuffer(scratchBuffer);

        builder.SetPassData(new BuildSwTlasPassData
        {
            backend = this,
            manager = manager,
            settings = settings,
            activeInstanceCount = activeInstanceCount,
            uploadInfos = uploadInfos,
            instanceInfos = instanceInfos,
            topBvh = topBvh,
            bottomBvhs = bottomBvhs,
            scratchBuffer = scratchBuffer
        });

        builder.SetRenderFunc<BuildSwTlasPassData>(static (ref readonly data, unsafeCtx) =>
        {
            data.backend.BuildTLAS(in data, unsafeCtx);
        });

        return new RTSceneResources
        {
            activeBackend = RayTracingBackendMode.Software,
            swTopBvh = topBvh,
            swInstanceInfos = instanceInfos,
            swBottomBvhs = bottomBvhs,
            swBottomBvhLeaves = bottomBvhLeaves,
            swTraceStack = traceStack,
            maxTraceRayCount = safeRayCount
        };
    }

    private void BuildTLAS(in BuildSwTlasPassData data, IUnsafeRenderContext computeCtx)
    {
        if (!_shadersReady)
        {
            return;
        }

        var activeIndices = data.manager.ActiveIndices;
        var count = Math.Min((int)data.activeInstanceCount, activeIndices.Length);
        if (count == 0)
        {
            SwHlbvhDispatcher.BuildEmptyTlas(computeCtx, _shaders, data.topBvh);
            return;
        }

        var uploadHandle = computeCtx.GetActualBuffer(data.uploadInfos);
        var uploadResource = uploadHandle.AsResource();
        var pMapped = (SwInstanceInfo*)computeCtx.ResourceDatabase.MapResource(uploadResource, 0, null);
        var survivingCount = 0u;

        var culling = new RTCullingParams(in data.settings);
        var job = new InstanceCullingJob
        {
            instances = data.manager.Instances,
            activeIndices = activeIndices,
            resourceManager = _resourceManager,
            blasMap = _blasMap,
            skinnedBlasMap = _skinnedBlasMap,
            culling = culling,
            pSurvivingCount = &survivingCount,
            pMapped = pMapped
        };

        var handle = _jobScheduler.ScheduleParallelFor(ref job, count, 128, JobPriority.High);
        _jobScheduler.Wait(handle);

        computeCtx.ResourceDatabase.UnmapResource(uploadResource, 0, null);

        if (survivingCount == 0u)
        {
            SwHlbvhDispatcher.BuildEmptyTlas(computeCtx, _shaders, data.topBvh);
            return;
        }

        var dstInfos = computeCtx.GetActualBuffer(data.instanceInfos);
        var cmd = computeCtx.GetCommandBufferUnsafe();
        cmd.Barrier(BarrierDesc.Buffer(dstInfos, BarrierSync.ComputeShading, BarrierSync.Copy, BarrierAccess.UnorderedAccess, BarrierAccess.CopyDest, force: true));
        cmd.CopyBuffer(dstInfos, uploadHandle, 0ul, 0ul, (ulong)survivingCount * SwBvhConstants.SW_INSTANCE_INFO_SIZE_BYTES);
        cmd.Barrier(BarrierDesc.Buffer(dstInfos, BarrierSync.Copy, BarrierSync.ComputeShading, BarrierAccess.CopyDest, BarrierAccess.UnorderedAccess, force: true));

        SwHlbvhDispatcher.BuildTlas(computeCtx, _shaders, data.topBvh, data.bottomBvhs, data.instanceInfos, data.scratchBuffer, survivingCount);
    }

    public void DeclareSceneReads(IRenderGraphBuilder builder, in RTSceneResources scene)
    {
        builder.UseBuffer(scene.swTopBvh, AccessFlags.Read);
        builder.UseBuffer(scene.swBottomBvhs, AccessFlags.Read);
        builder.UseBuffer(scene.swBottomBvhLeaves, AccessFlags.Read);
        builder.UseBuffer(scene.swInstanceInfos, AccessFlags.Read);
        builder.UseBuffer(scene.swTraceStack, AccessFlags.ReadWrite);
    }

    public RTSceneParams GetSceneParams(IComputeRenderContext computeCtx, in RTSceneResources scene)
    {
        return new RTSceneParams
        {
            swTopBvhSrv = computeCtx.GetActualBindlessIndex(scene.swTopBvh, BindlessAccess.ShaderResource),
            swBottomBvhsSrv = computeCtx.GetActualBindlessIndex(scene.swBottomBvhs, BindlessAccess.ShaderResource),
            swBottomBvhLeavesSrv = computeCtx.GetActualBindlessIndex(scene.swBottomBvhLeaves, BindlessAccess.ShaderResource),
            swInstanceInfosSrv = computeCtx.GetActualBindlessIndex(scene.swInstanceInfos, BindlessAccess.ShaderResource),
            swTraceStackUav = computeCtx.GetActualBindlessIndex(scene.swTraceStack, BindlessAccess.UnorderedAccess),
            swMaxRayCount = scene.maxTraceRayCount
        };
    }

    private void EnsureBlasScratchBuffer(uint requiredDwords, ICommandBuffer cmd)
    {
        if (_sharedBlasScratchBuffer.IsValid && _sharedBlasScratchDwords >= requiredDwords)
        {
            return;
        }

        if (_sharedBlasScratchBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_sharedBlasScratchBuffer.AsResource());
        }

        _sharedBlasScratchDwords = Math.Max(requiredDwords, Math.Max(_sharedBlasScratchDwords * 2u, 65536u));
        var desc = new BufferDesc
        {
            Size = (ulong)_sharedBlasScratchDwords * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        _sharedBlasScratchBuffer = _resourceAllocator.CreateBuffer(in desc, "SW_BLAS_ScratchBuffer");
        cmd.Barrier(BarrierDesc.Buffer(_sharedBlasScratchBuffer, BarrierSync.None, BarrierSync.ComputeShading, BarrierAccess.NoAccess, BarrierAccess.UnorderedAccess, force: true));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _blasMap.Dispose();
        _skinnedBlasMap.Dispose();
        _pendingBlasBuilds.Dispose();
        _pendingBlasSet.Dispose();
        _refitIndicesScratch.Dispose();
        _bottomBvhsPool.Dispose();
        _bottomBvhLeavesPool.Dispose();
        _skinnedLeafParentsPool.Dispose();

        if (_sharedBlasScratchBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_sharedBlasScratchBuffer.AsResource());
        }

        _disposed = true;
    }
}
