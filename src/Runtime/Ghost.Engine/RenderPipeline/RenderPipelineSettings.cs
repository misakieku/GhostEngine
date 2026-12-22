using Ghost.Engine.Streaming;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Jobs;

namespace Ghost.Engine.RenderPipeline;

public interface IRenderPipelineSettings
{
    IRenderPipeline CreatePipeline(RenderEngine renderEngine, AssetManager assetManager, JobScheduler jobScheduler);
    void AddSystemsToGroup(SystemGroup renderSystemGroup);
}

/// <summary>
/// Represents a container of pipeline resources (shaders, materials, work graphs, textures)
/// that are automatically resolved from the AssetManager and disposed during pipeline shutdown.
/// </summary>
public interface IPipelineResource : IDisposable
{
    /// <summary>
    /// Resolves all resources decorated with [ResolveAsset] using the provided AssetManager.
    /// </summary>
    void Resolve(AssetManager assetManager);

    /// <summary>
    /// Resolves all resources decorated with [ResolveAsset] using the cached AssetManager.
    /// </summary>
    void Resolve();
}
