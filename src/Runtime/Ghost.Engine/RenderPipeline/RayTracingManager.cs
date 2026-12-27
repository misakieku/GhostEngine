using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.RenderPipeline;

public struct RayTracingBudgetSettings
{
    public uint maxStaticBlasBuildsPerFrame;
    public uint maxStaticBlasTrianglesPerFrame;
    public uint maxSkinnedInitialBlasBuildsPerFrame;
    public uint maxSkinnedInitialBlasTrianglesPerFrame;
    public uint maxSkinnedRefitsBeforeRebuild;

    public static RayTracingBudgetSettings Default => new()
    {
        maxStaticBlasBuildsPerFrame = 16u,
        maxStaticBlasTrianglesPerFrame = 65536u,
        maxSkinnedInitialBlasBuildsPerFrame = 16u,
        maxSkinnedInitialBlasTrianglesPerFrame = 32768u,
        maxSkinnedRefitsBeforeRebuild = 64u,
    };
}

public sealed unsafe class RayTracingManager : IDisposable
{
    public RayTracingBudgetSettings BudgetSettings { get; set; } = RayTracingBudgetSettings.Default;

    internal const uint MAX_STATIC_BLAS_BUILDS_PER_FRAME = 16u;
    internal const uint MAX_STATIC_BLAS_TRIANGLES_PER_FRAME = 65536u;
    internal const uint MAX_SKINNED_INITIAL_BLAS_BUILDS_PER_FRAME = 16u;
    internal const uint MAX_SKINNED_INITIAL_BLAS_TRIANGLES_PER_FRAME = 32768u;

    private struct SkinnedProxyBufferEntry
    {
        public Handle<Mesh> mesh;
        public Handle<GPUBuffer> vertexBuffer;
        public uint vertexCount;
        public ulong lastSkinnedVersion;
        public uint refitCount;
        public byte initialized;
    }

    private readonly IRayTracingBackend _backend;
    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly ResourceManager _resourceManager;
    private readonly RayTracingPipelineResource _shaders;

    private UnsafeList<RTInstanceDesc> _instances;
    private UnsafeList<uint> _activeIndices;
    private UnsafeList<RTInstanceMeta> _instanceMetaCpu;
    private UnsafeList<RTAlphaMaskDesc> _alphaMaskCpu;
    private UnsafeHashMap<int, uint> _paletteAlphaMaskBaseMap;
    private UnsafeHashMap<uint, SkinnedProxyBufferEntry> _skinnedProxyBuffers;
    private UnsafeList<SkinnedBlasUpdate> _skinnedUpdatesScratch;
    private UnsafeList<BarrierDesc> _skinnedPreBarriersScratch;
    private UnsafeList<BarrierDesc> _skinnedPostBarriersScratch;
    private UnsafeList<InternalSkinRayTracingProxyShaderProperties> _skinnedPropsScratch;

    private Handle<GPUBuffer> _instanceMetaBuffer;
    private uint _instanceMetaCapacity;
    private Handle<GPUBuffer> _alphaMaskBuffer;
    private uint _alphaMaskCapacity;

    private uint _lastAlphaMaskVersion = uint.MaxValue;
    private bool _metadataDirty;
    private bool _hasNonOpaqueInstances;
    private bool _disposed;

    public RayTracingBackendMode BackendType => _backend.BackendType;
    public bool HasNonOpaqueInstances => _hasNonOpaqueInstances;
    internal ReadOnlyView<RTInstanceDesc> Instances => _instances.AsReadOnly();
    internal ReadOnlyView<uint> ActiveIndices => _activeIndices.AsReadOnly();

    internal RayTracingManager(IRayTracingBackend backend, IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, ResourceManager resourceManager, RayTracingPipelineResource shaders)
    {
        _backend = backend;
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;
        _resourceManager = resourceManager;
        _shaders = shaders;

        _instances = new UnsafeList<RTInstanceDesc>(1024, AllocationHandle.Persistent);
        _activeIndices = new UnsafeList<uint>(1024, AllocationHandle.Persistent);
        _instanceMetaCpu = new UnsafeList<RTInstanceMeta>(1024, AllocationHandle.Persistent);
        _alphaMaskCpu = new UnsafeList<RTAlphaMaskDesc>(64, AllocationHandle.Persistent);
        _paletteAlphaMaskBaseMap = new UnsafeHashMap<int, uint>(64, AllocationHandle.Persistent);
        _skinnedProxyBuffers = new UnsafeHashMap<uint, SkinnedProxyBufferEntry>(64, AllocationHandle.Persistent);
        _skinnedUpdatesScratch = new UnsafeList<SkinnedBlasUpdate>(64, AllocationHandle.Persistent);
        _skinnedPreBarriersScratch = new UnsafeList<BarrierDesc>(64, AllocationHandle.Persistent);
        _skinnedPostBarriersScratch = new UnsafeList<BarrierDesc>(64, AllocationHandle.Persistent);
        _skinnedPropsScratch = new UnsafeList<InternalSkinRayTracingProxyShaderProperties>(64, AllocationHandle.Persistent);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Align256(ulong size) => (size + 255ul) & ~255ul;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool PassesCulling(in AABB localBounds, in float4x4 localToWorld, in RTCullingParams culling)
    {
        var center = (localBounds.Min + localBounds.Max) * 0.5f;
        var localRadius = math.length(localBounds.Max - center);
        if (localRadius < 0.001f)
        {
            localRadius = 1.0f;
        }

        var maxScale = math.max(math.length(localToWorld.c0.xyz), math.max(math.length(localToWorld.c1.xyz), math.length(localToWorld.c2.xyz)));
        var worldRadius = localRadius * maxScale;
        var worldRadiusSq = worldRadius * worldRadius;

        var worldCenter = math.mul(localToWorld, new float4(center, 1.0f)).xyz;
        var rwsCenter = worldCenter - culling.cameraPosition;
        var distSq = math.lengthsq(rwsCenter);

        switch (culling.cullMode)
        {
            case RayTracingCullMode.ExtendedFrustum:
                var sphere = new SphereBounds(rwsCenter, worldRadius);
                return culling.extendedFrustum.Overlaps(sphere);
            case RayTracingCullMode.Sphere:
                var maxAllowedDist = culling.sphereCullDistance + worldRadius;
                return distSq <= maxAllowedDist * maxAllowedDist;
            case RayTracingCullMode.SolidAngle:
                return worldRadiusSq >= distSq * culling.solidAngle;
            default:
                return true;
        }
    }

    public void OnInstanceUpdated(uint instanceId, in float4x4 localToWorld, Handle<Mesh> mesh, Identifier<MaterialPalette> materialPalette = default, uint instanceMask = 0xFFu, RTInstanceFlags flags = RTInstanceFlags.None, uint skinInstanceIndex = GPUSkinManager.INVALID_SKIN_INSTANCE, bool hasDynamicBounds = false, AABB dynamicLocalBounds = default)
    {
        var dynFlag = hasDynamicBounds ? (byte)1 : (byte)0;
        if ((int)instanceId < _instances.Count)
        {
            ref readonly var existing = ref _instances[(int)instanceId];
            var baseFlags = existing.flags & ~RTInstanceFlags.NonOpaque;
            if (existing.mesh == mesh && existing.materialPalette == materialPalette && existing.instanceMask == instanceMask && baseFlags == flags
                && existing.skinInstanceIndex == skinInstanceIndex && existing.hasDynamicBounds == dynFlag
                && (!hasDynamicBounds || (math.all(existing.dynamicLocalBounds.Min == dynamicLocalBounds.Min) && math.all(existing.dynamicLocalBounds.Max == dynamicLocalBounds.Max)))
                && MathUtility.MatrixEquals(in existing.localToWorld, in localToWorld))
            {
                return;
            }

            if (existing.skinInstanceIndex != GPUSkinManager.INVALID_SKIN_INSTANCE
                && (skinInstanceIndex == GPUSkinManager.INVALID_SKIN_INSTANCE || existing.mesh != mesh))
            {
                ReleaseSkinnedProxyBuffer(instanceId);
                _backend.OnInstanceRemoved(instanceId);
            }
        }

        if ((int)instanceId >= _instances.Capacity)
        {
            var newCap = Math.Max((int)instanceId + 1, _instances.Capacity * 2);
            _instances.Resize(newCap);
        }

        if ((int)instanceId >= _instances.Count)
        {
            var oldCount = _instances.Count;
            _instances.UnsafeSetCount((int)instanceId + 1);
            _instances.AsSpan().Slice(oldCount, (int)instanceId + 1 - oldCount).Clear();
        }

        _instances[(int)instanceId] = new RTInstanceDesc
        {
            localToWorld = localToWorld,
            dynamicLocalBounds = dynamicLocalBounds,
            mesh = mesh,
            materialPalette = materialPalette,
            instanceMask = instanceMask,
            skinInstanceIndex = skinInstanceIndex,
            flags = flags,
            hasDynamicBounds = dynFlag,
        };

        _metadataDirty = true;

        if (mesh.IsValid)
        {
            _backend.NotifyMeshBlasNeeded(mesh);
        }
    }

    public void OnInstanceRemoved(uint instanceId)
    {
        if ((int)instanceId < _instances.Count)
        {
            _instances[(int)instanceId] = default;
            _metadataDirty = true;
        }

        ReleaseSkinnedProxyBuffer(instanceId);

        _backend.OnInstanceRemoved(instanceId);
    }

    private void ReleaseSkinnedProxyBuffer(uint instanceId)
    {
        if (_skinnedProxyBuffers.TryGetValue(instanceId, out var proxyBuf))
        {
            if (proxyBuf.vertexBuffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(proxyBuf.vertexBuffer.AsResource());
            }
            _skinnedProxyBuffers.Remove(instanceId);
        }
    }

    public void OnMeshReleased(Handle<Mesh> mesh)
    {
        _backend.NotifyMeshReleased(mesh);
    }

    public void OnMeshesInvalidated(ReadOnlySpan<Handle<Mesh>> meshes)
    {
        for (var i = 0; i < meshes.Length; i++)
        {
            var mesh = meshes[i];
            _backend.NotifyMeshReleased(mesh);
            if (mesh.IsValid)
            {
                _backend.NotifyMeshBlasNeeded(mesh);
            }
        }

        _metadataDirty = true;
    }

    internal void OnActiveIndicesPatched(ReadOnlySpan<GPUScene.ActiveIndexPatch> patches, uint activeCount)
    {
        if ((int)activeCount > _activeIndices.Capacity)
        {
            _activeIndices.Resize(Math.Max((int)activeCount, _activeIndices.Capacity * 2));
        }

        _activeIndices.UnsafeSetCount((int)activeCount);

        for (var i = 0; i < patches.Length; i++)
        {
            var patch = patches[i];
            if (patch.denseIndex < activeCount)
            {
                _activeIndices[(int)patch.denseIndex] = patch.sparseId;
            }
        }

        _metadataDirty = true;
    }

    public void PrepareInstanceMetadata(scoped in RenderContext ctx, ICommandBuffer cmd)
    {
        var currentAlphaMaskVersion = _resourceManager.RTAlphaMaskVersion;
        if (!_metadataDirty && _lastAlphaMaskVersion == currentAlphaMaskVersion)
        {
            return;
        }

        _metadataDirty = false;
        _lastAlphaMaskVersion = currentAlphaMaskVersion;
        _alphaMaskCpu.Clear();
        _paletteAlphaMaskBaseMap.Clear();
        _hasNonOpaqueInstances = false;

        var instanceCount = _instances.Count;
        if (instanceCount > _instanceMetaCpu.Capacity)
        {
            _instanceMetaCpu.Resize(Math.Max(instanceCount, _instanceMetaCpu.Capacity * 2));
        }

        _instanceMetaCpu.UnsafeSetCount(instanceCount);
        _instanceMetaCpu.AsSpan().Clear();

        for (var i = 0; i < _activeIndices.Count; i++)
        {
            var instanceId = _activeIndices[i];
            if ((int)instanceId >= instanceCount)
            {
                continue;
            }

            ref var inst = ref _instances[(int)instanceId];
            if (!inst.mesh.IsValid)
            {
                continue;
            }

            inst.flags &= ~RTInstanceFlags.NonOpaque;

            if (!inst.materialPalette.IsValid || !_resourceManager.HasMaterialPalette(inst.materialPalette))
            {
                continue;
            }

            var palette = _resourceManager.GetMaterialPaletteInfo(inst.materialPalette);
            var slotCount = palette.materials.Length;
            if (slotCount == 0)
            {
                continue;
            }

            var paletteKey = inst.materialPalette.Value;
            if (!_paletteAlphaMaskBaseMap.TryGetValue(paletteKey, out var baseIndex))
            {
                var anyAlphaMask = false;
                for (var s = 0; s < slotCount; s++)
                {
                    var matHandle = palette.materials[s];
                    var matRes = _resourceManager.GetMaterialReference(matHandle);
                    if (matRes.IsSuccess && matRes.Value.RTAlphaMask.IsValid)
                    {
                        anyAlphaMask = true;
                        break;
                    }
                }

                if (!anyAlphaMask)
                {
                    _paletteAlphaMaskBaseMap.Add(paletteKey, uint.MaxValue);
                    continue;
                }

                baseIndex = (uint)_alphaMaskCpu.Count;
                for (var s = 0; s < slotCount; s++)
                {
                    var matHandle = palette.materials[s];
                    var matRes = _resourceManager.GetMaterialReference(matHandle);
                    _alphaMaskCpu.Add(matRes.IsSuccess ? matRes.Value.RTAlphaMask : default);
                }

                _paletteAlphaMaskBaseMap.Add(paletteKey, baseIndex);
            }
            else if (baseIndex == uint.MaxValue)
            {
                continue;
            }

            var meshRes = _resourceManager.GetMeshReference(inst.mesh);
            if (meshRes.IsFailure || !meshRes.Value.MeshBuffer.IsValid || meshRes.Value.RayTracingProxyUvBufferOffset == 0ul)
            {
                continue;
            }

            ref readonly var mesh = ref meshRes.Value;
            var meshSrv = _resourceDatabase.GetBindlessIndex(mesh.MeshBuffer.AsResource(), BindlessAccess.ShaderResource);
            _instanceMetaCpu[(int)instanceId] = new RTInstanceMeta
            {
                meshBufferSrv = meshSrv,
                proxyIndexByteOffset = (uint)mesh.RayTracingProxyIndexBufferOffset,
                proxyUvByteOffset = (uint)mesh.RayTracingProxyUvBufferOffset,
                proxyMatSlotByteOffset = (uint)mesh.RayTracingProxyMaterialSlotBufferOffset,
                alphaMaskBaseIndex = baseIndex,
                materialSlotCount = (uint)slotCount,
                flags = RTConstants.RT_INSTANCE_META_FLAG_HAS_ALPHA_MASK
            };

            inst.flags |= RTInstanceFlags.NonOpaque;
            _hasNonOpaqueInstances = true;
        }

        if (_hasNonOpaqueInstances && _instanceMetaCpu.Count > 0)
        {
            UploadStructuredBuffer(in ctx, cmd, ref _instanceMetaBuffer, ref _instanceMetaCapacity, _instanceMetaCpu.GetUnsafePtr(), (uint)_instanceMetaCpu.Count, (uint)sizeof(RTInstanceMeta), "RT_InstanceMetaBuffer");
            UploadStructuredBuffer(in ctx, cmd, ref _alphaMaskBuffer, ref _alphaMaskCapacity, _alphaMaskCpu.GetUnsafePtr(), (uint)_alphaMaskCpu.Count, (uint)sizeof(RTAlphaMaskDesc), "RT_AlphaMaskBuffer");
        }
    }

    private void UploadStructuredBuffer(scoped in RenderContext ctx, ICommandBuffer cmd, ref Handle<GPUBuffer> dstBuffer, ref uint capacityElements, void* pData, uint elementCount, uint stride, string debugName)
    {
        if (elementCount == 0u)
        {
            return;
        }

        if (!dstBuffer.IsValid || capacityElements < elementCount)
        {
            if (dstBuffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(dstBuffer.AsResource());
            }

            capacityElements = Math.Max(elementCount, Math.Max(capacityElements * 2u, 64u));
            var desc = new BufferDesc
            {
                Size = (ulong)capacityElements * stride,
                Stride = stride,
                Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
                HeapType = HeapType.Default
            };

            dstBuffer = _resourceAllocator.CreateBuffer(in desc, debugName);
        }

        var byteSize = (nuint)elementCount * stride;
        var uploadDesc = new BufferDesc
        {
            Size = byteSize,
            Stride = stride,
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var uploadBuffer = ctx.ResourceManager.CreateTransientBuffer(in uploadDesc, $"{debugName}_Upload");
        var pMapped = _resourceDatabase.MapResource(uploadBuffer.AsResource(), 0, null);
        MemoryUtility.MemCpy(pMapped, pData, byteSize);
        _resourceDatabase.UnmapResource(uploadBuffer.AsResource(), 0, null);

        cmd.Barrier(BarrierDesc.Buffer(dstBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.Common, BarrierAccess.CopyDest, force: true));
        cmd.CopyBuffer(dstBuffer, uploadBuffer, 0ul, 0ul, byteSize);
        cmd.Barrier(BarrierDesc.Buffer(dstBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource, force: true));
    }

    public void BuildPendingBlas(scoped in RenderContext ctx, ICommandBuffer cmd)
    {
        var budget = BudgetSettings;
        _backend.BuildPendingBlas(in ctx, cmd, in budget);
    }

    /// <summary>
    /// Dispatches GPU compute skinning for every active skinned RT proxy instance and refits/updates its per-instance BLAS.
    /// </summary>
    internal void UpdateSkinnedBlas(scoped in RenderContext ctx, ICommandBuffer cmd, GPUSkinManager skinManager)
    {
        if (!_shaders.skinRayTracingProxyShader.IsValid)
        {
            return;
        }

        var skinShaderRef = ctx.ResourceManager.GetComputeShaderReference(_shaders.skinRayTracingProxyShader);
        if (skinShaderRef.IsFailure || ctx.ShaderLibrary.GetCompiledHash(skinShaderRef.Value.UniqueID, 0).Error.IsFailure)
        {
            return;
        }

        var skinInstSrv = skinManager.SkinInstanceBufferSrvIndex;
        var bonePaletteSrv = skinManager.BonePaletteBufferSrvIndex;
        if (skinInstSrv == RHIUtility.INVALID_BINDLESS_INDEX || bonePaletteSrv == RHIUtility.INVALID_BINDLESS_INDEX)
        {
            return;
        }

        _skinnedUpdatesScratch.Clear();
        _skinnedPreBarriersScratch.Clear();
        _skinnedPostBarriersScratch.Clear();
        _skinnedPropsScratch.Clear();

        for (var i = 0; i < _activeIndices.Count; i++)
        {
            var instanceId = _activeIndices[i];
            if ((int)instanceId >= _instances.Count)
            {
                continue;
            }

            ref readonly var inst = ref _instances[(int)instanceId];
            if (inst.skinInstanceIndex == GPUSkinManager.INVALID_SKIN_INSTANCE || !inst.mesh.IsValid)
            {
                continue;
            }

            var meshRes = _resourceManager.GetMeshReference(inst.mesh);
            if (meshRes.IsFailure)
            {
                continue;
            }

            ref readonly var mesh = ref meshRes.Value;
            if (!mesh.MeshBuffer.IsValid || mesh.RayTracingProxyVertexCount <= 0 || mesh.RayTracingProxySkinWeightsBufferOffset == 0ul)
            {
                continue;
            }

            var vCount = (uint)mesh.RayTracingProxyVertexCount;
            var skinVersion = skinManager.GetSkinUploadVersion(inst.skinInstanceIndex);
            var hasExistingProxy = _skinnedProxyBuffers.TryGetValue(instanceId, out var proxyEntry)
                && proxyEntry.mesh == inst.mesh
                && proxyEntry.vertexCount == vCount
                && proxyEntry.vertexBuffer.IsValid;

            // Skip GPU skinning & BLAS refit for paused or URO-throttled instances whose bone palette did not change this frame.
            if (hasExistingProxy && proxyEntry.initialized != 0 && skinVersion != 0ul && proxyEntry.lastSkinnedVersion == skinVersion)
            {
                continue;
            }

            if (!hasExistingProxy)
            {
                if (proxyEntry.vertexBuffer.IsValid)
                {
                    _resourceDatabase.ReleaseResource(proxyEntry.vertexBuffer.AsResource());
                }

                var desc = new BufferDesc
                {
                    Size = (ulong)vCount * (ulong)sizeof(float3),
                    Stride = sizeof(uint),
                    Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
                    HeapType = HeapType.Default
                };
                proxyEntry = new SkinnedProxyBufferEntry
                {
                    mesh = inst.mesh,
                    vertexBuffer = _resourceAllocator.CreateBuffer(in desc, $"SkinnedRTProxyVerts_{instanceId}"),
                    vertexCount = vCount,
                    lastSkinnedVersion = 0ul,
                    refitCount = 0u,
                    initialized = 0,
                };
            }

            var forceRebuild = false;
            if (proxyEntry.initialized == 0)
            {
                _skinnedPreBarriersScratch.Add(BarrierDesc.Buffer(proxyEntry.vertexBuffer, BarrierSync.None, BarrierSync.ComputeShading, BarrierAccess.NoAccess, BarrierAccess.UnorderedAccess, force: true));
                proxyEntry.initialized = 1;
                proxyEntry.refitCount = 0u;
            }
            else
            {
                _skinnedPreBarriersScratch.Add(BarrierDesc.Buffer(proxyEntry.vertexBuffer, BarrierSync.AllShading | BarrierSync.BuildRaytracingAccelerationStructure, BarrierSync.ComputeShading, BarrierAccess.ShaderResource, BarrierAccess.UnorderedAccess, force: true));
                var maxRefits = BudgetSettings.maxSkinnedRefitsBeforeRebuild;
                if (maxRefits > 0u && proxyEntry.refitCount >= maxRefits)
                {
                    forceRebuild = true;
                    proxyEntry.refitCount = 0u;
                }
                else
                {
                    proxyEntry.refitCount++;
                }
            }

            proxyEntry.lastSkinnedVersion = skinVersion;
            _skinnedProxyBuffers[instanceId] = proxyEntry;

            _skinnedPropsScratch.Add(new InternalSkinRayTracingProxyShaderProperties
            {
                meshBufferSrv = _resourceDatabase.GetBindlessIndex(mesh.MeshBuffer.AsResource(), BindlessAccess.ShaderResource),
                srcVertexByteOffset = (uint)mesh.RayTracingProxyVertexBufferOffset,
                srcSkinWeightsByteOffset = (uint)mesh.RayTracingProxySkinWeightsBufferOffset,
                vertexCount = vCount,
                skinInstanceIndex = inst.skinInstanceIndex,
                use16BitBones = (mesh.MeshFlags & MeshFlags.Skin16BitBones) != 0 ? 1u : 0u,
                skinInstanceBufferSrv = skinInstSrv,
                bonePaletteSrv = bonePaletteSrv,
                dstVertexBufferUav = _resourceDatabase.GetBindlessIndex(proxyEntry.vertexBuffer.AsResource(), BindlessAccess.UnorderedAccess),
                dstVertexByteOffset = 0u,
            });

            _skinnedPostBarriersScratch.Add(BarrierDesc.Buffer(proxyEntry.vertexBuffer,
                BarrierSync.ComputeShading,
                BarrierSync.ComputeShading | BarrierSync.BuildRaytracingAccelerationStructure | BarrierSync.AllShading,
                BarrierAccess.UnorderedAccess,
                BarrierAccess.ShaderResource,
                force: true));

            _skinnedUpdatesScratch.Add(new SkinnedBlasUpdate
            {
                instanceId = instanceId,
                mesh = inst.mesh,
                skinnedVertexBuffer = proxyEntry.vertexBuffer,
                vertexCount = vCount,
                forceRebuild = forceRebuild ? (byte)1 : (byte)0,
            });
        }

        if (_skinnedUpdatesScratch.Count > 0)
        {
            // Batch all pre-skinning transitions, dispatch every proxy back-to-back with zero inter-instance barriers, then batch all post-skinning transitions.
            cmd.Barrier(_skinnedPreBarriersScratch.AsSpan());
            for (var i = 0; i < _skinnedPropsScratch.Count; i++)
            {
                ref readonly var props = ref _skinnedPropsScratch[i];
                var groups = (props.vertexCount + SkinningConstants.SKIN_RT_PROXY_GROUP_SIZE - 1u) / SkinningConstants.SKIN_RT_PROXY_GROUP_SIZE;
                ctx.DispatchCompute(cmd, _shaders.skinRayTracingProxyShader, 0, in props, new uint3(groups, 1u, 1u));
            }
            cmd.Barrier(_skinnedPostBarriersScratch.AsSpan());

            var budget = BudgetSettings;
            _backend.UpdateSkinnedBlas(in ctx, cmd, _skinnedUpdatesScratch.AsSpan(), in budget);
        }
    }

    public RTSceneResources AddBuildTLASPass(RenderGraph rg, in RTSceneBuildSettings settings, uint activeInstanceCount, uint maxTraceRayCount)
    {
        return _backend.AddBuildTLASPass(rg, in settings, this, activeInstanceCount, maxTraceRayCount);
    }

    public void DeclareSceneReads(IRenderGraphBuilder builder, in RTSceneResources scene)
    {
        _backend.DeclareSceneReads(builder, in scene);
    }

    public RTSceneParams GetSceneParams(IComputeRenderContext computeCtx, in RTSceneResources scene)
    {
        var sceneParams = _backend.GetSceneParams(computeCtx, in scene);
        if (_hasNonOpaqueInstances && _instanceMetaBuffer.IsValid && _alphaMaskBuffer.IsValid)
        {
            sceneParams.rtInstanceMetaSrv = _resourceDatabase.GetBindlessIndex(_instanceMetaBuffer.AsResource(), BindlessAccess.ShaderResource);
            sceneParams.rtAlphaMaskBufferSrv = _resourceDatabase.GetBindlessIndex(_alphaMaskBuffer.AsResource(), BindlessAccess.ShaderResource);
            sceneParams.hasNonOpaqueInstances = 1u;
        }

        return sceneParams;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var kvp in _skinnedProxyBuffers)
        {
            if (kvp.Value.vertexBuffer.IsValid)
            {
                _resourceDatabase.ReleaseResource(kvp.Value.vertexBuffer.AsResource());
            }
        }

        _skinnedProxyBuffers.Dispose();
        _skinnedUpdatesScratch.Dispose();
        _skinnedPreBarriersScratch.Dispose();
        _skinnedPostBarriersScratch.Dispose();
        _skinnedPropsScratch.Dispose();
        _backend.Dispose();
        _instances.Dispose();
        _activeIndices.Dispose();
        _instanceMetaCpu.Dispose();
        _alphaMaskCpu.Dispose();
        _paletteAlphaMaskBaseMap.Dispose();

        if (_instanceMetaBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_instanceMetaBuffer.AsResource());
        }

        if (_alphaMaskBuffer.IsValid)
        {
            _resourceDatabase.ReleaseResource(_alphaMaskBuffer.AsResource());
        }

        _disposed = true;
    }
}
