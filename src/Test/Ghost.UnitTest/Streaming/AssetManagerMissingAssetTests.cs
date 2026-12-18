using Ghost.Engine.Streaming;
using Ghost.Graphics.Services;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.Jobs;

namespace Ghost.UnitTest.Streaming;

[TestClass]
public class AssetManagerMissingAssetTests
{
    [TestMethod]
    public void TryResolveAsset_MissingGuid_ReturnsFalseWithoutThrowing()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 256 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var missingGuid = Guid.NewGuid();
        var resolved = assetManager.TryResolveAsset(missingGuid, out var entry);
        Assert.IsFalse(resolved);
        Assert.IsNull(entry);
    }
}
