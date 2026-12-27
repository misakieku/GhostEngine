using Ghost.Core;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal sealed unsafe class HardwareRayTracingBackend : IRayTracingBackend
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BlasEntry
    {
        public Handle<Mesh> mesh;
        public Handle<GPUBuffer> buffer;
        public ulong gpuAddress;
        public ulong updateScratchSize;
    }

    private struct BuildTLASPassData
    {
        public HardwareRayTracingBackend backend;
        public RayTracingManager manager;
        public RTSceneBuildSettings settings;
        public uint activeInstanceCount;
        public Identifier<RGBuffer> instanceDescBuffer;
        public Identifier<RGBuffer> scratchBuffer;
        public Identifier<RGBuffer> tlasBuffer;
    }

    private struct InstanceCullingJob : IJobParallelFor
    {
        public ReadOnlyView<RTInstanceDesc> instances;
        public ReadOnlyView<uint> activeIndices;
        public ResourceManager resourceManager;
        public UnsafeHashMap<uint, BlasEntry> blasMap;
        public UnsafeHashMap<uint, BlasEntry> skinnedBlasMap;
        public RTCullingParams culling;

        public uint* pSurvivingCount;
        public RaytracingInstanceDesc* pMapped;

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

            BlasEntry blas;
            if (inst.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE && skinnedBlasMap.TryGetValue(instanceId, out var skinnedBlas) && skinnedBlas.mesh == inst.mesh && skinnedBlas.gpuAddress != 0)
            {
                blas = skinnedBlas;
            }
            else if (!blasMap.TryGetValue((uint)inst.mesh.ID, out blas) || blas.mesh != inst.mesh || blas.gpuAddress == 0)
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
            ref var desc = ref pMapped[id];
            var localToRWS = inst.localToWorld;
            localToRWS.c3.xyz -= culling.cameraPosition;
            desc.SetTransform(in localToRWS);
            desc.InstanceID = instanceId;
            desc.InstanceMask = (byte)(inst.instanceMask & 0xFFu);
            desc.HitGroupIndex = 0;
            desc.Flags = MapInstanceFlags(inst.flags);
            desc.accelerationStructure = blas.gpuAddress;
        }
    }

    private readonly IRenderDevice _renderDevice;
    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly ResourceManager _resourceManager;
    private readonly JobScheduler _jobScheduler;

    private struct PendingHwRefit
    {
        public RaytracingGeometryDesc geomDesc;
        public Handle<GPUBuffer> buffer;
        public ulong gpuAddress;
        public ulong scratchOffset;
    }

    private UnsafeHashMap<uint, BlasEntry> _blasMap;
    private UnsafeHashMap<uint, BlasEntry> _skinnedBlasMap;
    private UnsafeList<Handle<Mesh>> _pendingBlasBuilds;
    private UnsafeHashSet<uint> _pendingBlasSet;
    private UnsafeList<PendingHwRefit> _pendingRefitsScratch;
    private UnsafeList<BarrierDesc> _refitPreBarriersScratch;
    private UnsafeList<BarrierDesc> _refitPostBarriersScratch;
    private Handle<GPUBuffer> _sharedBlasScratchBuffer;
    private ulong _sharedBlasScratchCapacity;
    private bool _disposed;

    public RayTracingBackendMode BackendType => RayTracingBackendMode.Hardware;

    public HardwareRayTracingBackend(IRenderDevice device, IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, ResourceManager resourceManager, JobScheduler jobScheduler)
    {
        _renderDevice = device;
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _resourceManager = resourceManager;
        _jobScheduler = jobScheduler;

        _blasMap = new UnsafeHashMap<uint, BlasEntry>(256, AllocationHandle.Persistent);
        _skinnedBlasMap = new UnsafeHashMap<uint, BlasEntry>(64, AllocationHandle.Persistent);
        _pendingBlasBuilds = new UnsafeList<Handle<Mesh>>(64, AllocationHandle.Persistent);
        _pendingBlasSet = new UnsafeHashSet<uint>(64, AllocationHandle.Persistent);
        _pendingRefitsScratch = new UnsafeList<PendingHwRefit>(64, AllocationHandle.Persistent);
        _refitPreBarriersScratch = new UnsafeList<BarrierDesc>(64, AllocationHandle.Persistent);
        _refitPostBarriersScratch = new UnsafeList<BarrierDesc>(64, AllocationHandle.Persistent);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static RaytracingInstanceFlags MapInstanceFlags(RTInstanceFlags flags)
    {
        var result = (flags & RTInstanceFlags.NonOpaque) != 0 ? RaytracingInstanceFlags.ForceNonOpaque : RaytracingInstanceFlags.ForceOpaque;
        if ((flags & RTInstanceFlags.DisableTriangleCulling) != 0)
        {
            result |= RaytracingInstanceFlags.TriangleCullDisable;
        }

        if ((flags & RTInstanceFlags.FrontCounterClockwise) != 0)
        {
            result |= RaytracingInstanceFlags.TriangleFrontCounterClockwise;
        }

        return result;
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

            if (existing.buffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(existing.buffer.AsResource());
            }

            _blasMap.Remove((uint)mesh.ID);
        }

        var meshRes = _resourceManager.GetMeshReference(mesh);
        if (meshRes.IsFailure || meshRes.Value.RayTracingProxyVertexCount == 0)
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
            if (entry.buffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(entry.buffer.AsResource());
            }

            _blasMap.Remove((uint)mesh.ID);
        }
    }

    public void OnInstanceRemoved(uint instanceId)
    {
        if (_skinnedBlasMap.TryGetValue(instanceId, out var entry))
        {
            if (entry.buffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(entry.buffer.AsResource());
            }

            _skinnedBlasMap.Remove(instanceId);
        }
    }

    public void UpdateSkinnedBlas(scoped in RenderContext ctx, ICommandBuffer cmd, ReadOnlySpan<SkinnedBlasUpdate> updates, in RayTracingBudgetSettings budget)
    {
        if (updates.IsEmpty)
        {
            return;
        }

        _pendingRefitsScratch.Clear();
        _refitPreBarriersScratch.Clear();
        _refitPostBarriersScratch.Clear();
        var totalRefitScratch = 0ul;
        var initialBuiltCount = 0u;
        var initialBuiltTriangles = 0u;

        for (var i = 0; i < updates.Length; i++)
        {
            ref readonly var upd = ref updates[i];
            var meshRes = _resourceManager.GetMeshReference(upd.mesh);
            if (meshRes.IsFailure || meshRes.Value.RayTracingProxyIndexCount < 3 || !meshRes.Value.MeshBuffer.IsValid || !upd.skinnedVertexBuffer.IsValid)
            {
                continue;
            }

            ref readonly var mesh = ref meshRes.Value;
            var indexVA = _resourceDatabase.GetGPUVirtualAddress(mesh.MeshBuffer.AsResource()) + mesh.RayTracingProxyIndexBufferOffset;
            var vertexVA = _resourceDatabase.GetGPUVirtualAddress(upd.skinnedVertexBuffer.AsResource());
            if (indexVA == 0 || vertexVA == 0)
            {
                continue;
            }

            var geomDesc = new RaytracingGeometryDesc
            {
                type = RaytracingGeometryType.Triangles,
                flags = RaytracingGeometryFlags.None,
                triangles = new RaytracingGeometryTrianglesDesc
                {
                    transform3x4 = 0,
                    indexFormat = IndexType.UInt32,
                    vertexFormat = TextureFormat.R32G32B32_Float,
                    indexCount = (uint)mesh.RayTracingProxyIndexCount,
                    vertexCount = upd.vertexCount,
                    indexBuffer = indexVA,
                    vertexBuffer = vertexVA,
                    vertexStride = (uint)sizeof(float3)
                }
            };

            var hasValidExisting = _skinnedBlasMap.TryGetValue(upd.instanceId, out var existing) && existing.mesh == upd.mesh && existing.gpuAddress != 0;
            var overBudget = initialBuiltCount > 0u && (initialBuiltCount >= budget.maxSkinnedInitialBlasBuildsPerFrame || initialBuiltTriangles >= budget.maxSkinnedInitialBlasTrianglesPerFrame);
            if (hasValidExisting && (upd.forceRebuild == 0 || overBudget))
            {
                // Queue true in-place DXR BLAS refit (PerformUpdate) with a disjoint scratch slice so all refits execute in parallel.
                var sliceSize = RayTracingManager.Align256(Math.Max(existing.updateScratchSize, 256ul));
                _pendingRefitsScratch.Add(new PendingHwRefit
                {
                    geomDesc = geomDesc,
                    buffer = existing.buffer,
                    gpuAddress = existing.gpuAddress,
                    scratchOffset = totalRefitScratch,
                });
                totalRefitScratch += sliceSize;
                continue;
            }

            if (overBudget)
            {
                continue;
            }

            if (existing.buffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(existing.buffer.AsResource());
                _skinnedBlasMap.Remove(upd.instanceId);
            }

            var buildInputs = new AccelerationStructureBuildInputs
            {
                type = AccelerationStructureType.BottomLevel,
                flags = AccelerationStructureBuildFlags.AllowUpdate | AccelerationStructureBuildFlags.PreferFastBuild,
                numDescs = 1,
                pGeometries = &geomDesc
            };

            var prebuildInfo = _renderDevice.GetAccelerationStructurePrebuildInfo(in buildInputs);
            var alignedResultSize = RayTracingManager.Align256(prebuildInfo.resultDataMaxSizeInBytes);
            var alignedScratchSize = RayTracingManager.Align256(prebuildInfo.scratchDataSizeInBytes);
            var alignedUpdateScratch = RayTracingManager.Align256(Math.Max(prebuildInfo.updateScratchDataSizeInBytes, 256ul));

            var blasDesc = new BufferDesc
            {
                Size = alignedResultSize,
                Stride = 1,
                Usage = BufferUsage.AccelerationStructure,
                HeapType = HeapType.Default
            };

            var blasBuffer = _resourceAllocator.CreateBuffer(in blasDesc, $"SkinnedBLAS_Inst_{upd.instanceId}");
            var blasGpuVA = _resourceDatabase.GetGPUVirtualAddress(blasBuffer.AsResource());

            EnsureBlasScratchBuffer(alignedScratchSize);
            var initialScratchVA = _resourceDatabase.GetGPUVirtualAddress(_sharedBlasScratchBuffer.AsResource());

            cmd.Barrier(
                BarrierDesc.Buffer(blasBuffer, BarrierSync.None, BarrierSync.BuildRaytracingAccelerationStructure, BarrierAccess.NoAccess, BarrierAccess.RaytracingAccelerationStructureWrite, force: true),
                BarrierDesc.Buffer(_sharedBlasScratchBuffer, BarrierSync.All, BarrierSync.BuildRaytracingAccelerationStructure, BarrierAccess.Common, BarrierAccess.UnorderedAccess, force: true));

            var buildDesc = new BuildAccelerationStructureDesc
            {
                inputs = buildInputs,
                destinationAddress = blasGpuVA,
                scratchAddress = initialScratchVA,
                sourceAddress = 0
            };

            cmd.BuildRaytracingAccelerationStructure(in buildDesc);
            cmd.Barrier(BarrierDesc.Buffer(blasBuffer,
                BarrierSync.BuildRaytracingAccelerationStructure, BarrierSync.BuildRaytracingAccelerationStructure | BarrierSync.AllShading,
                BarrierAccess.RaytracingAccelerationStructureWrite, BarrierAccess.RaytracingAccelerationStructureRead, force: true));

            _skinnedBlasMap.Add(upd.instanceId, new BlasEntry
            {
                mesh = upd.mesh,
                buffer = blasBuffer,
                gpuAddress = blasGpuVA,
                updateScratchSize = alignedUpdateScratch
            });
            initialBuiltCount++;
            initialBuiltTriangles += (uint)(mesh.RayTracingProxyIndexCount / 3);
        }

        if (_pendingRefitsScratch.Count > 0)
        {
            EnsureBlasScratchBuffer(totalRefitScratch);
            var scratchGpuVA = _resourceDatabase.GetGPUVirtualAddress(_sharedBlasScratchBuffer.AsResource());

            _refitPreBarriersScratch.Add(BarrierDesc.Buffer(_sharedBlasScratchBuffer, BarrierSync.All, BarrierSync.BuildRaytracingAccelerationStructure, BarrierAccess.Common, BarrierAccess.UnorderedAccess, force: true));
            for (var i = 0; i < _pendingRefitsScratch.Count; i++)
            {
                var buf = _pendingRefitsScratch[i].buffer;
                _refitPreBarriersScratch.Add(BarrierDesc.Buffer(buf, BarrierSync.AllShading | BarrierSync.BuildRaytracingAccelerationStructure, BarrierSync.BuildRaytracingAccelerationStructure, BarrierAccess.RaytracingAccelerationStructureRead, BarrierAccess.RaytracingAccelerationStructureWrite, force: true));
                _refitPostBarriersScratch.Add(BarrierDesc.Buffer(buf, BarrierSync.BuildRaytracingAccelerationStructure, BarrierSync.BuildRaytracingAccelerationStructure | BarrierSync.AllShading, BarrierAccess.RaytracingAccelerationStructureWrite, BarrierAccess.RaytracingAccelerationStructureRead, force: true));
            }

            cmd.Barrier(_refitPreBarriersScratch.AsSpan());
            for (var i = 0; i < _pendingRefitsScratch.Count; i++)
            {
                var entry = _pendingRefitsScratch[i];
                var geom = entry.geomDesc;
                var refitInputs = new AccelerationStructureBuildInputs
                {
                    type = AccelerationStructureType.BottomLevel,
                    flags = AccelerationStructureBuildFlags.AllowUpdate | AccelerationStructureBuildFlags.PreferFastBuild | AccelerationStructureBuildFlags.PerformUpdate,
                    numDescs = 1,
                    pGeometries = &geom
                };
                var refitDesc = new BuildAccelerationStructureDesc
                {
                    inputs = refitInputs,
                    destinationAddress = entry.gpuAddress,
                    scratchAddress = scratchGpuVA + entry.scratchOffset,
                    sourceAddress = entry.gpuAddress
                };
                cmd.BuildRaytracingAccelerationStructure(in refitDesc);
            }
            cmd.Barrier(_refitPostBarriersScratch.AsSpan());
        }
    }

    public void BuildPendingBlas(scoped in RenderContext ctx, ICommandBuffer cmd, in RayTracingBudgetSettings budget)
    {
        if (_pendingBlasBuilds.Count == 0)
        {
            return;
        }

        // Drain pending static BLAS builds within per-frame budget so enabling RT mid-game never freezes large scenes.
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

            if (_blasMap.ContainsKey((uint)meshHandle.ID))
            {
                continue;
            }

            var meshRes = _resourceManager.GetMeshReference(meshHandle);
            if (meshRes.IsFailure)
            {
                continue;
            }

            ref readonly var mesh = ref meshRes.Value;
            if (mesh.RayTracingProxyVertexCount == 0)
            {
                continue;
            }

            var meshBufferGpuVA = _resourceDatabase.GetGPUVirtualAddress(mesh.MeshBuffer.AsResource());
            if (meshBufferGpuVA == 0)
            {
                continue;
            }

            var vertexVA = meshBufferGpuVA + mesh.RayTracingProxyVertexBufferOffset;
            var indexVA = meshBufferGpuVA + mesh.RayTracingProxyIndexBufferOffset;

            var geomDesc = new RaytracingGeometryDesc
            {
                type = RaytracingGeometryType.Triangles,
                flags = RaytracingGeometryFlags.None,
                triangles = new RaytracingGeometryTrianglesDesc
                {
                    transform3x4 = 0,
                    indexFormat = IndexType.UInt32,
                    vertexFormat = TextureFormat.R32G32B32_Float,
                    indexCount = (uint)mesh.RayTracingProxyIndexCount,
                    vertexCount = (uint)mesh.RayTracingProxyVertexCount,
                    indexBuffer = indexVA,
                    vertexBuffer = vertexVA,
                    vertexStride = (uint)sizeof(float3)
                }
            };

            var inputs = new AccelerationStructureBuildInputs
            {
                type = AccelerationStructureType.BottomLevel,
                flags = AccelerationStructureBuildFlags.PreferFastTrace,
                numDescs = 1,
                pGeometries = &geomDesc
            };

            var prebuildInfo = _renderDevice.GetAccelerationStructurePrebuildInfo(in inputs);
            var alignedResultSize = RayTracingManager.Align256(prebuildInfo.resultDataMaxSizeInBytes);
            var alignedScratchSize = RayTracingManager.Align256(prebuildInfo.scratchDataSizeInBytes);

            // TODO: Use D3D12MA::VirtualAllocation to manage BLAS memory instead of one buffer per BLAS.
            var blasDesc = new BufferDesc
            {
                Size = alignedResultSize,
                Stride = 1,
                Usage = BufferUsage.AccelerationStructure,
                HeapType = HeapType.Default
            };

            var blasBuffer = _resourceAllocator.CreateBuffer(in blasDesc, $"BLAS_Mesh_{meshHandle.ID}");
            var blasGpuVA = _resourceDatabase.GetGPUVirtualAddress(blasBuffer.AsResource());

            EnsureBlasScratchBuffer(alignedScratchSize);
            var scratchGpuVA = _resourceDatabase.GetGPUVirtualAddress(_sharedBlasScratchBuffer.AsResource());

            cmd.Barrier(
                BarrierDesc.Buffer(blasBuffer, BarrierSync.None, BarrierSync.BuildRaytracingAccelerationStructure, BarrierAccess.NoAccess, BarrierAccess.RaytracingAccelerationStructureWrite, force: true),
                BarrierDesc.Buffer(_sharedBlasScratchBuffer, BarrierSync.All, BarrierSync.BuildRaytracingAccelerationStructure, BarrierAccess.Common, BarrierAccess.UnorderedAccess, force: true)
            );

            var buildDesc = new BuildAccelerationStructureDesc
            {
                inputs = inputs,
                destinationAddress = blasGpuVA,
                scratchAddress = scratchGpuVA,
                sourceAddress = 0
            };

            cmd.BuildRaytracingAccelerationStructure(in buildDesc);
            cmd.Barrier(BarrierDesc.Buffer(blasBuffer,
                BarrierSync.BuildRaytracingAccelerationStructure, BarrierSync.BuildRaytracingAccelerationStructure | BarrierSync.AllShading,
                BarrierAccess.RaytracingAccelerationStructureWrite, BarrierAccess.RaytracingAccelerationStructureRead, force: true));

            _blasMap.Add((uint)meshHandle.ID, new BlasEntry { mesh = meshHandle, buffer = blasBuffer, gpuAddress = blasGpuVA });
            builtCount++;
            builtTriangles += (uint)(mesh.RayTracingProxyIndexCount / 3);
        }
    }

    public RTSceneResources AddBuildTLASPass(RenderGraph rg, in RTSceneBuildSettings settings, RayTracingManager manager, uint activeInstanceCount, uint maxTraceRayCount)
    {
        if (activeInstanceCount == 0)
        {
            return new RTSceneResources { activeBackend = RayTracingBackendMode.Hardware };
        }

        var inputs = new AccelerationStructureBuildInputs
        {
            type = AccelerationStructureType.TopLevel,
            flags = AccelerationStructureBuildFlags.PreferFastTrace,
            numDescs = activeInstanceCount,
            instanceDescs = 0
        };
        var prebuildInfo = _renderDevice.GetAccelerationStructurePrebuildInfo(in inputs);
        var alignedResultSize = RayTracingManager.Align256(prebuildInfo.resultDataMaxSizeInBytes);
        var alignedScratchSize = RayTracingManager.Align256(prebuildInfo.scratchDataSizeInBytes);

        using var builder = rg.AddComputeRenderPass<BuildTLASPassData>("Build TLAS (HW)");
        builder.EnableAsyncCompute(AsyncComputeMode.Force);

        var instanceDescBuffer = builder.CreateBuffer(new BufferDesc
        {
            Size = activeInstanceCount * (ulong)sizeof(RaytracingInstanceDesc),
            Stride = (uint)sizeof(RaytracingInstanceDesc),
            Usage = BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        }, "TLAS_InstanceDescBuffer");

        var scratchBuffer = builder.CreateBuffer(new BufferDesc
        {
            Size = alignedScratchSize,
            Stride = 1,
            Usage = BufferUsage.AccelerationStructure | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        }, "TLAS_ScratchBuffer");

        var tlasBuffer = builder.CreateBuffer(new BufferDesc
        {
            Size = alignedResultSize,
            Stride = 1,
            Usage = BufferUsage.AccelerationStructure | BufferUsage.ShaderResource,
            HeapType = HeapType.Default
        }, "Scene_TLAS");

        builder.UseBuffer(instanceDescBuffer, AccessFlags.Read);
        builder.UseBuffer(scratchBuffer, AccessFlags.Write);
        builder.UseBuffer(tlasBuffer, AccessFlags.Write);

        builder.SetPassData(new BuildTLASPassData
        {
            backend = this,
            manager = manager,
            settings = settings,
            activeInstanceCount = activeInstanceCount,
            instanceDescBuffer = instanceDescBuffer,
            scratchBuffer = scratchBuffer,
            tlasBuffer = tlasBuffer
        });

        builder.SetRenderFunc<BuildTLASPassData>(static (ref readonly data, computeCtx) =>
        {
            data.backend.BuildTLAS(data.manager, in data.settings, computeCtx, data.instanceDescBuffer, data.scratchBuffer, data.tlasBuffer, data.activeInstanceCount);
        });

        return new RTSceneResources
        {
            activeBackend = RayTracingBackendMode.Hardware,
            hwTlas = tlasBuffer,
            maxTraceRayCount = maxTraceRayCount
        };
    }

    private void BuildTLAS(RayTracingManager manager, in RTSceneBuildSettings settings, IComputeRenderContext computeCtx,
        Identifier<RGBuffer> instanceDescBuffer, Identifier<RGBuffer> scratchBuffer, Identifier<RGBuffer> tlasBuffer, uint activeInstanceCount)
    {
        var activeIndices = manager.ActiveIndices;
        var count = Math.Min((int)activeInstanceCount, activeIndices.Length);
        if (count == 0)
        {
            return;
        }

        var instanceDescResource = computeCtx.GetActualBuffer(instanceDescBuffer).AsResource();
        var pMapped = (RaytracingInstanceDesc*)computeCtx.ResourceDatabase.MapResource(instanceDescResource, 0, null);
        var survivingCount = 0u;

        var culling = new RTCullingParams(in settings);
        var job = new InstanceCullingJob
        {
            instances = manager.Instances,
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

        computeCtx.ResourceDatabase.UnmapResource(instanceDescResource, 0, null);

        var instanceDescsVA = survivingCount > 0u ? computeCtx.ResourceDatabase.GetGPUVirtualAddress(instanceDescResource) : 0ul;
        var tlasGpuVA = computeCtx.ResourceDatabase.GetGPUVirtualAddress(computeCtx.GetActualBuffer(tlasBuffer).AsResource());
        var scratchGpuVA = computeCtx.ResourceDatabase.GetGPUVirtualAddress(computeCtx.GetActualBuffer(scratchBuffer).AsResource());

        var inputs = new AccelerationStructureBuildInputs
        {
            type = AccelerationStructureType.TopLevel,
            flags = AccelerationStructureBuildFlags.PreferFastTrace,
            numDescs = survivingCount,
            instanceDescs = instanceDescsVA
        };

        var buildDesc = new BuildAccelerationStructureDesc
        {
            inputs = inputs,
            destinationAddress = tlasGpuVA,
            scratchAddress = scratchGpuVA,
            sourceAddress = 0
        };

        computeCtx.BuildRaytracingAccelerationStructure(in buildDesc);
    }

    public void DeclareSceneReads(IRenderGraphBuilder builder, in RTSceneResources scene)
    {
        builder.UseBuffer(scene.hwTlas, AccessFlags.Read);
    }

    public RTSceneParams GetSceneParams(IComputeRenderContext computeCtx, in RTSceneResources scene)
    {
        return new RTSceneParams
        {
            hwTlasSrv = computeCtx.GetActualBindlessIndex(scene.hwTlas, BindlessAccess.ShaderResource)
        };
    }

    private void EnsureBlasScratchBuffer(ulong requiredSize)
    {
        if (_sharedBlasScratchBuffer.IsValid && _sharedBlasScratchCapacity >= requiredSize)
        {
            return;
        }

        if (_sharedBlasScratchBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_sharedBlasScratchBuffer.AsResource());
        }

        _sharedBlasScratchCapacity = Math.Max(requiredSize, Math.Max(_sharedBlasScratchCapacity * 2, 65536ul));
        var desc = new BufferDesc
        {
            Size = _sharedBlasScratchCapacity,
            Stride = 1,
            Usage = BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default
        };

        _sharedBlasScratchBuffer = _resourceAllocator.CreateBuffer(in desc, "BLAS_ScratchBuffer");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var kvp in _blasMap)
        {
            if (kvp.Value.buffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(kvp.Value.buffer.AsResource());
            }
        }

        foreach (var kvp in _skinnedBlasMap)
        {
            if (kvp.Value.buffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(kvp.Value.buffer.AsResource());
            }
        }

        _blasMap.Dispose();
        _skinnedBlasMap.Dispose();
        _pendingBlasBuilds.Dispose();
        _pendingBlasSet.Dispose();
        _pendingRefitsScratch.Dispose();
        _refitPreBarriersScratch.Dispose();
        _refitPostBarriersScratch.Dispose();

        if (_sharedBlasScratchBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_sharedBlasScratchBuffer.AsResource());
        }

        _disposed = true;
    }
}
