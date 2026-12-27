using Ghost.Core;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal interface IRayTracingBackend : IDisposable
{
    RayTracingBackendMode BackendType { get; }

    void NotifyMeshBlasNeeded(Handle<Mesh> mesh);
    void NotifyMeshReleased(Handle<Mesh> mesh);
    void OnInstanceRemoved(uint instanceId);
    void BuildPendingBlas(scoped in RenderContext ctx, ICommandBuffer cmd, in RayTracingBudgetSettings budget);
    void UpdateSkinnedBlas(scoped in RenderContext ctx, ICommandBuffer cmd, ReadOnlySpan<SkinnedBlasUpdate> updates, in RayTracingBudgetSettings budget);

    RTSceneResources AddBuildTLASPass(RenderGraph rg, in RTSceneBuildSettings settings, RayTracingManager manager, uint activeInstanceCount, uint maxTraceRayCount);
    void DeclareSceneReads(IRenderGraphBuilder builder, in RTSceneResources scene);
    RTSceneParams GetSceneParams(IComputeRenderContext computeCtx, in RTSceneResources scene);
}
