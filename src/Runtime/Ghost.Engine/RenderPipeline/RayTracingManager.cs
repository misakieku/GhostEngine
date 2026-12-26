using Ghost.Core;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.RenderPipeline;

public sealed unsafe class RayTracingManager : IDisposable
{
    private readonly IRayTracingBackend _backend;
    private UnsafeList<RTInstanceDesc> _instances;
    private UnsafeList<uint> _activeIndices;
    private bool _disposed;

    public RayTracingBackendMode BackendType => _backend.BackendType;
    internal ReadOnlyView<RTInstanceDesc> Instances => _instances.AsReadOnly();
    internal ReadOnlyView<uint> ActiveIndices => _activeIndices.AsReadOnly();

    internal RayTracingManager(IRayTracingBackend backend)
    {
        _backend = backend;
        _instances = new UnsafeList<RTInstanceDesc>(1024, AllocationHandle.Persistent);
        _activeIndices = new UnsafeList<uint>(1024, AllocationHandle.Persistent);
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

    public void OnInstanceUpdated(uint instanceId, in float4x4 localToWorld, Handle<Mesh> mesh, uint instanceMask = 0xFFu, RTInstanceFlags flags = RTInstanceFlags.None)
    {
        if ((int)instanceId < _instances.Count)
        {
            ref readonly var existing = ref _instances[(int)instanceId];
            if (existing.mesh == mesh && existing.instanceMask == instanceMask && existing.flags == flags && MathUtility.MatrixEquals(in existing.localToWorld, in localToWorld))
            {
                return;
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
            mesh = mesh,
            instanceMask = instanceMask,
            flags = flags
        };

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
    }

    public void BuildPendingBlas(scoped in RenderContext ctx, ICommandBuffer cmd)
    {
        _backend.BuildPendingBlas(in ctx, cmd);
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
        return _backend.GetSceneParams(computeCtx, in scene);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _backend.Dispose();
        _instances.Dispose();
        _activeIndices.Dispose();
        _disposed = true;
    }
}
