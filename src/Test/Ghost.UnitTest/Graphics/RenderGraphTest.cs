using Ghost.Core;
using Ghost.Engine.Utilities;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.UnitTest.Graphics;

[TestClass]
[DoNotParallelize]
public partial class RenderGraphTest
{
    private struct DepthPassData
    {
        public Identifier<RGTexture> target;
    }

    private struct CullingPassData
    {
        public Identifier<RGBuffer> scene;
        public Identifier<RGBuffer> visibale;
    }

    private struct VBufferPassData
    {
        public Identifier<RGTexture> vbuffer;
        public Identifier<RGBuffer> scene;
        public Identifier<RGBuffer> visibale;
    }

    private struct UnusedPassData
    {
        public Identifier<RGBuffer> unusedBuffer;
    }

    private struct FinalBlitPassData
    {
        public Identifier<RGTexture> source;
        public Identifier<RGTexture> backBuffer;
    }

    private struct AsyncPlannerPassData
    {
        public Identifier<RGBuffer> firstBuffer;
        public Identifier<RGBuffer> secondBuffer;
        public Identifier<RGTexture> target;
    }

    private struct UnallocatedImportPassData
    {
        public Identifier<RGTexture> texture;
    }

    private struct InPlaceReusePassData
    {
        public Identifier<RGTexture> readTexture;
        public Identifier<RGTexture> writeTexture;
    }

    private MockingRenderDevice _renderDevice = null!;
    private MockingResourceDatabase _resourceDatabase = null!;
    private MockingResourceAllocator _resourceAllocator = null!;
    private MockingPipelineLibrary _pipelineLibrary = null!;
    private MockingGraphicsEngine _graphicsEngine = null!;
    private ICommandAllocator _graphicsCommandAllocator = null!;
    private ICommandAllocator _computeCommandAllocator = null!;
    private FrameScheduler _frameScheduler = null!;
    private ResourceManager _resourceManager = null!;
    private ShaderLibrary _shaderLibrary = null!;

    private RenderGraph _renderGraph = null!;
    private RenderGraphExecutionContext _executionContext;

    [TestInitialize]
    public void Setup()
    {
        _renderDevice = new MockingRenderDevice();
        _resourceDatabase = new MockingResourceDatabase();
        _resourceAllocator = new MockingResourceAllocator(_resourceDatabase);
        _pipelineLibrary = new MockingPipelineLibrary();
        _graphicsEngine = new MockingGraphicsEngine(_renderDevice, _resourceDatabase, _resourceAllocator);
        _graphicsCommandAllocator = _graphicsEngine.CreateCommandAllocator(CommandBufferType.Graphics);
        _computeCommandAllocator = _graphicsEngine.CreateCommandAllocator(CommandBufferType.Compute);
        _frameScheduler = new FrameScheduler(_graphicsEngine);
        _resourceManager = new ResourceManager(_renderDevice, _resourceAllocator, _resourceDatabase);
        _shaderLibrary = new ShaderLibrary(null, _pipelineLibrary, string.Empty);
        _executionContext = new RenderGraphExecutionContext(
            _graphicsEngine,
            _frameScheduler,
            _graphicsCommandAllocator,
            _computeCommandAllocator);
#if GHOST_UNITTEST
        MockingCommandQueue.GlobalRecordedOps.Clear();
#endif
        _renderGraph = new RenderGraph(_resourceDatabase, _resourceAllocator, _pipelineLibrary, _resourceManager, _shaderLibrary);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _frameScheduler.Dispose();
        _renderGraph.Dispose();
        _shaderLibrary.Dispose();
        _resourceManager.Dispose();
        _graphicsCommandAllocator.Dispose();
        _computeCommandAllocator.Dispose();
        _graphicsEngine.Dispose();
        _pipelineLibrary.Dispose();
        _resourceAllocator.Dispose();
        _resourceDatabase.Dispose();
        _renderDevice.Dispose();
#if GHOST_UNITTEST
        MockingCommandQueue.GlobalRecordedOps.Clear();
#endif
    }

    private Result<RGExecution, Error> CompileAndExecute(ViewportState viewState, RGFlags flags = RGFlags.Default)
    {
        _graphicsEngine.ResetCommandBufferTracking();
        return _renderGraph.CompileAndExecute(_executionContext, viewState, flags | RGFlags.ForceGraphics);
    }

    private IEnumerable<BarrierDesc> GetRecordedBarriers()
    {
        return _graphicsEngine.AcquiredCommandBuffers.SelectMany(commandBuffer => commandBuffer.RecordedBarriers);
    }

    private int GetDispatchCallCount()
    {
        return _graphicsEngine.AcquiredCommandBuffers.Sum(commandBuffer => commandBuffer.DispatchCallCount);
    }

    private void SetupTestRenderPipeline()
    {
        var sceneDataDesc = new BufferDesc();
        var backBufferDesc = new TextureDesc();

        var sceneBuffer = _renderGraph.ImportBuffer(_resourceAllocator.CreateBuffer(in sceneDataDesc));
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("Culling"))
        {
            builder.EnableAsyncCompute(false);

            var cullingData = new CullingPassData
            {
                scene = builder.UseBuffer(sceneBuffer, AccessFlags.Read),
                visibale = builder.CreateBuffer(new BufferDesc
                {
                    Size = 100000
                })
            };

            builder.SetPassData(cullingData, true);
            builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) =>
            {
                Assert.IsTrue(ctx.GetActualBuffer(data.visibale).IsValid);
            });
        }

        Identifier<RGTexture> vbuffer;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("Vbuffer"))
        {
            var cullingData = _renderGraph.Blackboard.GetPassData<CullingPassData>();
            var vbufferData = new VBufferPassData
            {
                scene = builder.UseBuffer(cullingData.scene, AccessFlags.Read),
                visibale = builder.UseBuffer(cullingData.visibale, AccessFlags.Read),
                vbuffer = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm))
            };

            vbuffer = vbufferData.vbuffer;

            builder.SetColorAttachment(vbufferData.vbuffer, 0, AccessFlags.WriteAll);
            builder.SetPassData(vbufferData);
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) =>
            {
                Assert.IsTrue(ctx.GetActualTexture(data.vbuffer).IsValid);
            });
        }

        using (var builder = _renderGraph.AddUnsafeRenderPass<UnusedPassData>("Unused"))
        {
            builder.SetPassData(new UnusedPassData
            {
                unusedBuffer = builder.CreateBuffer(new BufferDesc
                {
                    Size = 100000
                })
            });

            builder.SetRenderFunc<UnusedPassData>(static (ref readonly data, ctx) =>
            {
                Assert.Fail("This pass should be culled.");
            });
        }

        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("FinalBlit"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(vbuffer, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });

            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) =>
            {
                Assert.IsTrue(ctx.GetActualTexture(data.backBuffer).IsValid);
            });
        }
    }

    private Identifier<RGBuffer> AddPlannerGraphicsProducer(string name)
    {
        using var builder = _renderGraph.AddRasterRenderPass<AsyncPlannerPassData>(name);
        builder.AllowPassCulling(false);
        var output = builder.CreateBuffer(new BufferDesc { Size = 1024 }, name + "_Output");
        builder.UseRandomAccessBuffer(output);
        var target = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8B8A8_UNorm), name + "_Target");
        builder.SetColorAttachment(target, 0, AccessFlags.WriteAll);
        builder.SetPassData(new AsyncPlannerPassData { firstBuffer = output, target = target });
        builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => { });
        return output;
    }

    private Identifier<RGBuffer> AddPlannerAsyncCompute(
        string name,
        Identifier<RGBuffer> firstInput,
        Identifier<RGBuffer>? secondInput = null,
        bool reverseDeclarations = false)
    {
        using var builder = _renderGraph.AddComputeRenderPass<AsyncPlannerPassData>(name);
        builder.AllowPassCulling(false);
        builder.EnableAsyncCompute(true);

        if (reverseDeclarations && secondInput.HasValue)
        {
            builder.UseBuffer(secondInput.Value, AccessFlags.Read);
            builder.UseBuffer(firstInput, AccessFlags.Read);
        }
        else
        {
            builder.UseBuffer(firstInput, AccessFlags.Read);
            if (secondInput.HasValue)
            {
                builder.UseBuffer(secondInput.Value, AccessFlags.Read);
            }
        }

        var output = builder.CreateBuffer(new BufferDesc { Size = 1024 }, name + "_Output");
        builder.UseBuffer(output, AccessFlags.Write);
        builder.SetPassData(new AsyncPlannerPassData
        {
            firstBuffer = firstInput,
            secondBuffer = output
        });
        builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => ctx.DispatchCompute(1, 1, 1));
        return output;
    }

    private void AddPlannerRasterPass(
        string name,
        Identifier<RGBuffer>? firstInput = null,
        Identifier<RGBuffer>? secondInput = null)
    {
        using var builder = _renderGraph.AddRasterRenderPass<AsyncPlannerPassData>(name);
        builder.AllowPassCulling(false);
        if (firstInput.HasValue)
        {
            builder.UseBuffer(firstInput.Value, AccessFlags.Read);
        }
        if (secondInput.HasValue)
        {
            builder.UseBuffer(secondInput.Value, AccessFlags.Read);
        }

        var target = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8B8A8_UNorm), name + "_Target");
        builder.SetColorAttachment(target, 0, AccessFlags.WriteAll);
        builder.SetPassData(new AsyncPlannerPassData { target = target });
        builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => { });
    }

    private void AddPlannerUnsafePass(string name)
    {
        using var builder = _renderGraph.AddUnsafeRenderPass<AsyncPlannerPassData>(name);
        builder.AllowPassCulling(false);
        builder.SetPassData(new AsyncPlannerPassData());
        builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => { });
    }

    private void SetupPhase4SplitPipeline(bool throwInComputeCallback = false)
    {
        var producer = AddPlannerGraphicsProducer("Phase4Producer");
        Identifier<RGBuffer> computeOutput;

        if (throwInComputeCallback)
        {
            using var builder = _renderGraph.AddComputeRenderPass<AsyncPlannerPassData>("Phase4Compute");
            builder.AllowPassCulling(false);
            builder.EnableAsyncCompute(true);
            builder.UseBuffer(producer, AccessFlags.Read);
            computeOutput = builder.CreateBuffer(new BufferDesc { Size = 1024 }, "Phase4Compute_Output");
            builder.UseBuffer(computeOutput, AccessFlags.Write);
            builder.SetPassData(new AsyncPlannerPassData { firstBuffer = producer, secondBuffer = computeOutput });
            builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => throw new InvalidOperationException("Injected pass callback failure."));
        }
        else
        {
            computeOutput = AddPlannerAsyncCompute("Phase4Compute", producer);
        }

        AddPlannerRasterPass("Phase4Independent");
        AddPlannerRasterPass("Phase4Join", computeOutput);
    }

    private static int GetCommandBufferSegmentCount(RenderGraphDump dump)
    {
        return dump.GetCommandString().Count(line => line.Contains("CommandBufferSyncPoint", StringComparison.Ordinal)) + 1;
    }

    private RenderGraphDump CompilePlannerDump()
    {
        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(execution.Dump);
        return execution.Dump;
    }

    [TestMethod]
    public void TestRenderGraphCompileAndExecute()
    {
        SetupTestRenderPipeline();

        var execution = CompileAndExecute(new ViewportState
        {
            Size = new uint2(1920, 1080),
            ActualSize = new uint2(1920, 1080)
        }).GetValueOrThrow();

        Assert.IsNull(execution.Dump);
    }

    [TestMethod]
    public void TestRenderGraphDumpAndCulling()
    {
        SetupTestRenderPipeline();

        var execution = CompileAndExecute(new ViewportState
        {
            ActualSize = new uint2(1920, 1080),
            Size = new uint2(1920, 1080)
        }, RGFlags.GenerateDump).GetValueOrThrow();

        Assert.IsNotNull(execution.Dump);

        Assert.AreNotEqual(0UL, execution.Dump.GraphHash, "The dump must expose the compiled graph hash.");
        Assert.HasCount(4, execution.Dump.Passes);
        Assert.HasCount(3, execution.Dump.Passes.Where(p => !p.IsCulled));
        Assert.HasCount(1, execution.Dump.Passes.Where(p => p.NativePassIndex != -1));

        for (var i = 0; i < execution.Dump.Resources.Count; i++)
        {
            Assert.AreEqual(i, execution.Dump.Resources[i].LogicalResourceId, "Resource dump IDs must match logical resource identifiers.");
        }

        var cullingPass = execution.Dump.Passes.First(p => p.Name == "Culling");
        Assert.IsFalse(cullingPass.AsyncRequested);
        Assert.AreEqual(CommandQueueType.Graphics, cullingPass.EffectiveQueue);
        Assert.IsTrue(execution.Dump.GetCommandString().Any(line => line.Contains("AsyncRequested: False, EffectiveQueue: Graphics")));
        Assert.IsTrue(execution.Dump.GetCommandString().Any(line => line.Contains("[Texture #") || line.Contains("[Buffer #")), "Barrier disassembly must include resource type and logical ID.");

        // Verify the unused pass was culled and therefore has no effective execution queue.
        var unusedPass = execution.Dump.Passes.First(p => p.Name == "Unused");
        Assert.IsTrue(unusedPass.IsCulled, "Pass 'Unused' should be culled.");
        Assert.IsNull(unusedPass.EffectiveQueue);

        var html = execution.Dump.ExportHtml();
        Assert.IsNotNull(html);
        Assert.Contains("heapContainer", html);
        Assert.Contains("Heap Memory Map", html);
        Assert.Contains("Linear Address Space", html);
        Assert.Contains("2D Memory Aliasing Map", html);
        Assert.Contains("renderHeapView", html);
    }

    [TestMethod]
    public void TestRenderGraphCacheHit()
    {
        var viewState = new ViewportState
        {
            ActualSize = new uint2(1920, 1080),
            Size = new uint2(1920, 1080)
        };

        // Frame 1: Initial compilation (Cache Miss)
        SetupTestRenderPipeline();
        var execFrame1 = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(execFrame1.Dump);
        Assert.IsFalse(execFrame1.Dump.IsCacheHit, "Frame 1 should be a cache miss.");

        _renderGraph.BeginRecord();

        // Frame 2: Same pipeline setup (Cache Hit)
        SetupTestRenderPipeline();
        var execFrame2 = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(execFrame2.Dump);
        Assert.IsTrue(execFrame2.Dump.IsCacheHit, "Frame 2 should be a cache hit.");

        // Hashes, command bytes, native-pass assignment, and transient placement must be identical.
        Assert.AreNotEqual(0UL, execFrame1.Dump.GraphHash, "The compiled graph hash must be present in diagnostics.");
        Assert.AreEqual(execFrame1.Dump.GraphHash, execFrame2.Dump.GraphHash, "Graph hashes across identical frames should match.");
        Assert.IsTrue(execFrame1.Dump.GetCommandString().SequenceEqual(execFrame2.Dump.GetCommandString()), "Cache hits must replay the exact compiled command stream.");
        Assert.IsTrue(
            execFrame1.Dump.Passes.Select(pass => pass.NativePassIndex).SequenceEqual(execFrame2.Dump.Passes.Select(pass => pass.NativePassIndex)),
            "Cache hits must preserve native-pass assignments.");
        Assert.AreEqual(execFrame1.Dump.TotalHeapSize, execFrame2.Dump.TotalHeapSize, "Cache hits must preserve total transient heap size.");
        Assert.HasCount(execFrame1.Dump.Resources.Count, execFrame2.Dump.Resources);
        for (var i = 0; i < execFrame1.Dump.Resources.Count; i++)
        {
            var freshResource = execFrame1.Dump.Resources[i];
            var cachedResource = execFrame2.Dump.Resources[i];
            Assert.AreEqual(freshResource.LogicalResourceId, cachedResource.LogicalResourceId);
            Assert.AreEqual(freshResource.Type, cachedResource.Type);
            Assert.AreEqual(freshResource.HeapOffset, cachedResource.HeapOffset);
            Assert.AreEqual(freshResource.SizeInBytes, cachedResource.SizeInBytes);
            Assert.IsTrue(
                freshResource.AliasedWithResources.SequenceEqual(cachedResource.AliasedWithResources),
                $"Cache hits must preserve aliases for resource #{freshResource.LogicalResourceId}.");
        }

        var executionWithoutDump = CompileAndExecute(viewState).GetValueOrThrow();
        Assert.IsNull(executionWithoutDump.Dump, "A previous diagnostic request must not leak into later executions.");
    }

    [TestMethod]
    public void TestCompatibleRasterPassesMergeAndCacheIdentically()
    {
        var targetDesc = new TextureDesc
        {
            Width = 1920,
            Height = 1080,
            Format = TextureFormat.R8G8B8A8_UNorm,
            Usage = TextureUsage.RenderTarget
        };
        var target = _resourceAllocator.CreateTexture(in targetDesc);
        var viewState = new ViewportState(1920, 1080, 1920, 1080);

        void SetupMergedPasses()
        {
            var importedTarget = _renderGraph.ImportTexture(target);
            for (var passIndex = 0; passIndex < 2; passIndex++)
            {
                using var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>($"MergedPass{passIndex}");
                builder.AllowPassCulling(false);
                builder.SetColorAttachment(importedTarget, 0, AccessFlags.Write);
                builder.SetPassData(new VBufferPassData());
                builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
            }
        }

        SetupMergedPasses();
        var freshExecution = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(freshExecution.Dump);
        var freshPasses = freshExecution.Dump.Passes.Where(pass => pass.Name.StartsWith("MergedPass", StringComparison.Ordinal)).ToList();
        Assert.HasCount(2, freshPasses);
        Assert.AreNotEqual(-1, freshPasses[0].NativePassIndex);
        Assert.AreEqual(freshPasses[0].NativePassIndex, freshPasses[1].NativePassIndex, "Compatible raster passes must merge into one native pass.");
        Assert.HasCount(1, freshExecution.Dump.GetCommandString().Where(line => line.Contains("BeginNativePass", StringComparison.Ordinal)));

        _renderGraph.BeginRecord();

        SetupMergedPasses();
        var cachedExecution = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(cachedExecution.Dump);
        Assert.IsTrue(cachedExecution.Dump.IsCacheHit);
        var cachedPasses = cachedExecution.Dump.Passes.Where(pass => pass.Name.StartsWith("MergedPass", StringComparison.Ordinal)).ToList();
        Assert.IsTrue(freshPasses.Select(pass => pass.NativePassIndex).SequenceEqual(cachedPasses.Select(pass => pass.NativePassIndex)));
        Assert.IsTrue(freshExecution.Dump.GetCommandString().SequenceEqual(cachedExecution.Dump.GetCommandString()));
    }

    [TestMethod]
    public void TestRenderGraphMemoryAliasing()
    {
        var backBufferDesc = new TextureDesc();
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        Identifier<RGTexture> texA;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("PassA"))
        {
            texA = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "TextureA");
            builder.SetColorAttachment(texA, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        Identifier<RGTexture> texIntermediate;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("PassB"))
        {
            // Read texA, producing texIntermediate. texA lifetime ends in PassB.
            builder.UseTexture(texA, AccessFlags.Read);
            texIntermediate = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "TextureInter");
            builder.SetColorAttachment(texIntermediate, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        Identifier<RGTexture> texB;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("PassC"))
        {
            // Read texIntermediate, producing texB. PassC is after texA is dead.
            builder.UseTexture(texIntermediate, AccessFlags.Read);
            texB = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "TextureB");
            builder.SetColorAttachment(texB, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("PassD"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(texB, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        var exec = CompileAndExecute(new ViewportState
        {
            ActualSize = new uint2(1920, 1080),
            Size = new uint2(1920, 1080)
        }, RGFlags.GenerateDump).GetValueOrThrow();

        Assert.IsNotNull(exec.Dump);

        var resA = exec.Dump.Resources.First(r => r.Name == "TextureA");
        var resB = exec.Dump.Resources.First(r => r.Name == "TextureB");

        Assert.IsFalse(resA.IsImported);
        Assert.IsFalse(resB.IsImported);

        // Memory aliasing verification: Non-overlapping lifetimes can share the same heap offset!
        Assert.AreEqual(resA.HeapOffset, resB.HeapOffset, "TextureA and TextureB should alias the same heap offset.");

        var aliasingLines = exec.Dump.GetCommandString()
            .Where(line => line.Contains("|Aliasing]", StringComparison.Ordinal) && line.Contains($"[Texture #{texB.Value}]", StringComparison.Ordinal))
            .ToList();
        Assert.HasCount(1, aliasingLines, "An aliased texture first use must serialize one final transition.");
        Assert.Contains($"TextureA [Texture #{texA.Value}] -> TextureB [Texture #{texB.Value}]", aliasingLines[0]);
        Assert.Contains("Layout: RenderTarget", aliasingLines[0]);
        Assert.Contains("Access: RenderTarget", aliasingLines[0]);
        Assert.Contains("Sync: RenderTarget", aliasingLines[0]);
        Assert.Contains("FirstUsage", aliasingLines[0]);
        Assert.Contains("Discard", aliasingLines[0]);

        var textureAliasingBarriers = GetRecordedBarriers()
            .Where(barrier => barrier.AccessBefore == BarrierAccess.NoAccess && _resourceDatabase.GetResourceName(barrier.Resource) == "TextureB")
            .ToList();
        Assert.HasCount(1, textureAliasingBarriers, "The texture alias must execute as one aliasing barrier.");
        var textureAliasingBarrier = textureAliasingBarriers[0];
        Assert.AreEqual(BarrierLayout.RenderTarget, textureAliasingBarrier.LayoutAfter);
        Assert.AreEqual(BarrierAccess.RenderTarget, textureAliasingBarrier.AccessAfter);
        Assert.AreEqual(BarrierSync.RenderTarget, textureAliasingBarrier.SyncAfter);
        Assert.IsTrue(textureAliasingBarrier.Discard);
    }

    [TestMethod]
    public void TestAliasedBufferFirstUseEmitsSingleFinalTransition()
    {
        (Identifier<RGBuffer> Before, Identifier<RGBuffer> After) AddAliasingBufferPasses()
        {
            Identifier<RGBuffer> before;
            using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("BufferAliasPassA"))
            {
                builder.AllowPassCulling(false);
                before = builder.CreateBuffer(new BufferDesc { Size = 65536 }, "BufferAliasA");
                builder.UseBuffer(before, AccessFlags.WriteAll);
                builder.SetPassData(new CullingPassData());
                builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
            }

            Identifier<RGBuffer> intermediate;
            using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("BufferAliasPassB"))
            {
                builder.AllowPassCulling(false);
                builder.UseBuffer(before, AccessFlags.Read);
                intermediate = builder.CreateBuffer(new BufferDesc { Size = 131072 }, "BufferAliasIntermediate");
                builder.UseBuffer(intermediate, AccessFlags.WriteAll);
                builder.SetPassData(new CullingPassData());
                builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
            }

            Identifier<RGBuffer> after;
            using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("BufferAliasPassC"))
            {
                builder.AllowPassCulling(false);
                builder.UseBuffer(intermediate, AccessFlags.Read);
                after = builder.CreateBuffer(new BufferDesc { Size = 65536 }, "BufferAliasB");
                builder.UseBuffer(after, AccessFlags.WriteAll);
                builder.SetPassData(new CullingPassData());
                builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
            }

            using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("BufferAliasPassD"))
            {
                builder.AllowPassCulling(false);
                builder.UseBuffer(after, AccessFlags.Read);
                builder.SetPassData(new CullingPassData());
                builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
            }

            return (before, after);
        }

        void AssertAliasingTransition(RGExecution execution, Identifier<RGBuffer> before, Identifier<RGBuffer> after)
        {
            Assert.IsNotNull(execution.Dump);
            var beforeResource = execution.Dump.Resources.Single(resource => resource.LogicalResourceId == before.Value);
            var afterResource = execution.Dump.Resources.Single(resource => resource.LogicalResourceId == after.Value);
            Assert.AreEqual(beforeResource.HeapOffset, afterResource.HeapOffset, "The buffer lifetimes must share one heap offset for this test.");

            var aliasingLines = execution.Dump.GetCommandString()
                .Where(line => line.Contains("|Aliasing]", StringComparison.Ordinal) && line.Contains($"[Buffer #{after.Value}]", StringComparison.Ordinal))
                .ToList();
            Assert.HasCount(1, aliasingLines, "An aliased buffer first use must serialize one final transition.");
            Assert.Contains($"BufferAliasA [Buffer #{before.Value}] -> BufferAliasB [Buffer #{after.Value}]", aliasingLines[0]);
            Assert.Contains("Access: UnorderedAccess", aliasingLines[0]);
            Assert.Contains("Sync: ComputeShading", aliasingLines[0]);
            Assert.Contains("FirstUsage", aliasingLines[0]);
            Assert.Contains("Discard", aliasingLines[0]);

            var aliasingBarriers = GetRecordedBarriers()
                .Where(barrier => barrier.AccessBefore == BarrierAccess.NoAccess && _resourceDatabase.GetResourceName(barrier.Resource) == "BufferAliasB")
                .ToList();
            Assert.HasCount(1, aliasingBarriers, "The buffer alias must execute as one aliasing barrier.");
            Assert.AreEqual(BarrierAccess.UnorderedAccess, aliasingBarriers[0].AccessAfter);
            Assert.AreEqual(BarrierSync.ComputeShading, aliasingBarriers[0].SyncAfter);

            var firstUseTransitions = GetRecordedBarriers()
                .Where(barrier => _resourceDatabase.GetResourceName(barrier.Resource) == "BufferAliasB" && barrier.AccessAfter == BarrierAccess.UnorderedAccess)
                .ToList();
            Assert.HasCount(1, firstUseTransitions, "The aliased buffer first use must not emit a second ordinary UAV transition.");
            Assert.AreEqual(BarrierAccess.NoAccess, firstUseTransitions[0].AccessBefore);
        }

        var (before, after) = AddAliasingBufferPasses();
        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        AssertAliasingTransition(execution, before, after);

        _renderGraph.BeginRecord();

        var (cachedBefore, cachedAfter) = AddAliasingBufferPasses();
        var cachedExecution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(cachedExecution.Dump);
        Assert.IsTrue(cachedExecution.Dump.IsCacheHit, "The second equivalent graph must replay the cached barrier stream.");
        AssertAliasingTransition(cachedExecution, cachedBefore, cachedAfter);
    }

    [TestMethod]
    public void TestRenderGraphResourceExtraction()
    {
        var backBufferDesc = new TextureDesc();
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        // Create a slot in the database for the extracted resource
        var dstSlot = _resourceDatabase.CreateEmpty().AsTexture();

        Identifier<RGTexture> transientTex;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("RenderPass"))
        {
            transientTex = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "ExtractedTexture");
            builder.SetColorAttachment(transientTex, 0, AccessFlags.WriteAll);

            // Queue extraction of transientTex into dstSlot
            builder.QueueTextureExtraction(transientTex, dstSlot);

            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("FinalBlit"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(transientTex, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        var exec = CompileAndExecute(new ViewportState
        {
            ActualSize = new uint2(1920, 1080),
            Size = new uint2(1920, 1080)
        }, RGFlags.GenerateDump).GetValueOrThrow();

        Assert.IsNotNull(exec.Dump);

        var extractedRes = exec.Dump.Resources.First(r => r.Name == "ExtractedTexture");
        Assert.IsTrue(extractedRes.IsExtracted, "Resource should be marked as extracted.");

        // Verify dstSlot now points to a valid GPU resource in the database
        Assert.IsTrue(_resourceDatabase.HasResource(dstSlot.AsResource()), "Destination handle slot should contain a valid extracted resource after execution.");
        Assert.AreEqual(TextureFormat.R8G8_UNorm, _resourceDatabase.GetResourceDescription(dstSlot.AsResource()).Value.TextureDescriptor.Format);
    }

#if GHOST_UNITTEST
    [TestMethod]
    public void TestRenderGraphBarrierGeneration()
    {
        var backBufferDesc = new TextureDesc();
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        Identifier<RGTexture> renderTexture;

        // Pass 1: Render to renderTexture
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("RenderPass"))
        {
            renderTexture = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "RenderTexture");
            builder.SetColorAttachment(renderTexture, 0, AccessFlags.WriteAll);

            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 2: Read renderTexture in Unsafe/Blit pass
        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("BlitPass"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(renderTexture, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        var exec = CompileAndExecute(new ViewportState
        {
            Size = new uint2(1920, 1080),
            ActualSize = new uint2(1920, 1080),
        }).GetValueOrThrow();

        Assert.IsNotEmpty(GetRecordedBarriers(), "Barriers should be issued during graph execution.");

        // Check that at least one barrier transitioned a texture to RenderTarget and ShaderResource
        var hasRenderTargetBarrier = GetRecordedBarriers().Any(b => b.LayoutAfter == BarrierLayout.RenderTarget);
        var hasShaderResourceBarrier = GetRecordedBarriers().Any(b => b.LayoutAfter == BarrierLayout.ShaderResource);

        Assert.IsTrue(hasRenderTargetBarrier, "Must issue a RenderTarget barrier for color attachment.");
        Assert.IsTrue(hasShaderResourceBarrier, "Must issue a ShaderResource barrier when reading texture.");
    }

    [TestMethod]
    public void TestUnsafeDepthTargetEmitsDepthStencilBarriers()
    {
        Identifier<RGTexture> depthTexture;

        using (var builder = _renderGraph.AddUnsafeRenderPass<DepthPassData>("ClearDepthPass"))
        {
            builder.AllowPassCulling(false);
            depthTexture = builder.CreateTexture(RGTextureDesc.RelativeDepth(1.0f), "SceneDepth");
            builder.UseDepthTargetTexture(depthTexture, AccessFlags.WriteAll);
            builder.SetPassData(new DepthPassData { target = depthTexture });
            builder.SetRenderFunc<DepthPassData>(static (ref readonly data, ctx) => { });
        }

        using (var builder = _renderGraph.AddUnsafeRenderPass<DepthPassData>("ReadDepthPass"))
        {
            builder.AllowPassCulling(false);
            builder.UseDepthTargetTexture(depthTexture, AccessFlags.Read);
            builder.SetPassData(new DepthPassData { target = depthTexture });
            builder.SetRenderFunc<DepthPassData>(static (ref readonly data, ctx) => { });
        }

        var exec = CompileAndExecute(new ViewportState
        {
            Size = new uint2(1920, 1080),
            ActualSize = new uint2(1920, 1080),
        }).GetValueOrThrow();

        var hasDepthWriteBarrier = GetRecordedBarriers().Any(b => b.LayoutAfter == BarrierLayout.DepthStencilWrite);
        var hasDepthReadBarrier = GetRecordedBarriers().Any(b => b.LayoutAfter == BarrierLayout.DepthStencilRead);

        Assert.IsTrue(hasDepthWriteBarrier, "Must issue a DepthStencilWrite barrier for unsafe depth write.");
        Assert.IsTrue(hasDepthReadBarrier, "Must issue a DepthStencilRead barrier for unsafe depth read.");
    }

    [TestMethod]
    public void TestClearDepthStencilPassEmitsBarrier()
    {
        Identifier<RGTexture> depthTexture;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("InitPass"))
        {
            builder.AllowPassCulling(false);
            depthTexture = builder.CreateTexture(RGTextureDesc.RelativeDepth(1.0f), "SceneDepth");
            var color = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "Color");
            builder.SetColorAttachment(color, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        _renderGraph.AddClearDepthStencilPass(depthTexture, 1.0f, 0, includeDepth: true, includeStencil: false);

        // Read depth in an unculled pass so ClearDepthStencilPass is not culled
        using (var builder = _renderGraph.AddUnsafeRenderPass<DepthPassData>("ConsumerPass"))
        {
            builder.AllowPassCulling(false);
            builder.UseDepthTargetTexture(depthTexture, AccessFlags.Read);
            builder.SetPassData(new DepthPassData { target = depthTexture });
            builder.SetRenderFunc<DepthPassData>(static (ref readonly data, ctx) => { });
        }

        var exec = CompileAndExecute(new ViewportState
        {
            Size = new uint2(1920, 1080),
            ActualSize = new uint2(1920, 1080),
        }).GetValueOrThrow();

        var hasDepthWriteBarrier = GetRecordedBarriers().Any(b => b.LayoutAfter == BarrierLayout.DepthStencilWrite);
        Assert.IsTrue(hasDepthWriteBarrier, "ClearDepthStencilPass must emit a DepthStencilWrite barrier.");
    }

    [TestMethod]
    public void TestSplitBarrierGeneration_EmitsSplitBeginAndSplitEndPair()
    {
        var backBufferDesc = new TextureDesc();
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        Identifier<RGTexture> renderTexture;

        // Pass 0: Render to renderTexture (RenderTarget layout)
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("ProducerPass"))
        {
            renderTexture = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "RenderTexture");
            builder.SetColorAttachment(renderTexture, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 1: Intervening pass that does not access renderTexture
        using (var builder = _renderGraph.AddUnsafeRenderPass<UnusedPassData>("InterveningPass"))
        {
            builder.AllowPassCulling(false);
            builder.SetPassData(new UnusedPassData());
            builder.SetRenderFunc<UnusedPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 2: Consumer pass that reads renderTexture as ShaderResource
        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("ConsumerPass"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(renderTexture, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        var recordedBarriers = GetRecordedBarriers().ToList();

        var splitBegin = recordedBarriers.FirstOrDefault(b => b.SyncAfter == BarrierSync.Split);
        var splitEnd = recordedBarriers.FirstOrDefault(b => b.SyncBefore == BarrierSync.Split);

        Assert.AreNotEqual(default, splitBegin, "SplitBegin barrier with SyncAfter == BarrierSync.Split must be emitted.");
        Assert.AreNotEqual(default, splitEnd, "SplitEnd barrier with SyncBefore == BarrierSync.Split must be emitted.");

        // D3D12 spec requirement: Layouts and accesses must match across the pair
        Assert.AreEqual(BarrierLayout.RenderTarget, splitBegin.LayoutBefore);
        Assert.AreEqual(BarrierLayout.ShaderResource, splitBegin.LayoutAfter);
        Assert.AreEqual(BarrierLayout.RenderTarget, splitEnd.LayoutBefore);
        Assert.AreEqual(BarrierLayout.ShaderResource, splitEnd.LayoutAfter);

        Assert.AreEqual(splitBegin.AccessBefore, splitEnd.AccessBefore);
        Assert.AreEqual(splitBegin.AccessAfter, splitEnd.AccessAfter);
        Assert.AreEqual(splitBegin.Resource, splitEnd.Resource);

        // Verify dump disassembly contains SplitBegin and SplitEnd
        Assert.IsNotNull(execution.Dump);

        var commandStr = execution.Dump.GetCommandString();
        Assert.IsTrue(commandStr.Any(line => line.Contains("SplitBegin")), "Dump must show SplitBegin barrier.");
        Assert.IsTrue(commandStr.Any(line => line.Contains("SplitEnd")), "Dump must show SplitEnd barrier.");
    }

    [TestMethod]
    public void TestSplitBarrierDisabledWithFlag_EmitsAtomicBarrierOnly()
    {
        var backBufferDesc = new TextureDesc();
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        Identifier<RGTexture> renderTexture;

        // Pass 0: Render to renderTexture
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("ProducerPass"))
        {
            renderTexture = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "RenderTexture");
            builder.SetColorAttachment(renderTexture, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 1: Intervening pass
        using (var builder = _renderGraph.AddUnsafeRenderPass<UnusedPassData>("InterveningPass"))
        {
            builder.AllowPassCulling(false);
            builder.SetPassData(new UnusedPassData());
            builder.SetRenderFunc<UnusedPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 2: Consumer pass
        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("ConsumerPass"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(renderTexture, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.DisableSplitBarriers | RGFlags.GenerateDump).GetValueOrThrow();
        var recordedBarriers = GetRecordedBarriers().ToList();

        var hasSplitBarrier = recordedBarriers.Any(b => b.SyncAfter == BarrierSync.Split || b.SyncBefore == BarrierSync.Split);
        Assert.IsFalse(hasSplitBarrier, "No split barriers should be emitted when RGFlags.DisableSplitBarriers is set.");

        var atomicTransition = recordedBarriers.FirstOrDefault(b => b.LayoutBefore == BarrierLayout.RenderTarget && b.LayoutAfter == BarrierLayout.ShaderResource);
        Assert.AreNotEqual(default, atomicTransition, "Standard atomic transition must be emitted instead.");
    }

    [TestMethod]
    public void TestAdjacentPasses_DoNotEmitSplitBarriers()
    {
        var backBufferDesc = new TextureDesc();
        var backBuffer = _renderGraph.ImportTexture(_resourceAllocator.CreateTexture(in backBufferDesc));

        Identifier<RGTexture> renderTexture;

        // Pass 0: Render to renderTexture
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("ProducerPass"))
        {
            renderTexture = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "RenderTexture");
            builder.SetColorAttachment(renderTexture, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 1: Immediate consumer pass (adjacent, distance = 1)
        using (var builder = _renderGraph.AddUnsafeRenderPass<FinalBlitPassData>("ConsumerPass"))
        {
            builder.SetPassData(new FinalBlitPassData
            {
                source = builder.UseTexture(renderTexture, AccessFlags.Read),
                backBuffer = builder.UseRenderTargetTexture(backBuffer, AccessFlags.WriteAll)
            });
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080)).GetValueOrThrow();
        var recordedBarriers = GetRecordedBarriers().ToList();

        var hasSplitBarrier = recordedBarriers.Any(b => b.SyncAfter == BarrierSync.Split || b.SyncBefore == BarrierSync.Split);
        Assert.IsFalse(hasSplitBarrier, "Adjacent passes with distance 1 must not emit split barriers.");

        var atomicTransition = recordedBarriers.FirstOrDefault(b => b.LayoutBefore == BarrierLayout.RenderTarget && b.LayoutAfter == BarrierLayout.ShaderResource);
        Assert.AreNotEqual(default, atomicTransition, "Standard atomic transition must be emitted for adjacent passes.");
    }

    [TestMethod]
    public void TestSplitBarrier_WithMergedConsumerPasses_EmitsBeforeBeginNativePass()
    {
        var targetDesc = new TextureDesc
        {
            Width = 1920,
            Height = 1080,
            Format = TextureFormat.R8G8B8A8_UNorm,
            Usage = TextureUsage.RenderTarget
        };
        var target = _resourceAllocator.CreateTexture(in targetDesc);
        var importedTarget = _renderGraph.ImportTexture(target);

        Identifier<RGTexture> renderTexture;

        // Pass 0: Producer raster pass writes renderTexture
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("ProducerPass"))
        {
            renderTexture = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "RenderTexture");
            builder.SetColorAttachment(renderTexture, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 1: Intervening pass
        using (var builder = _renderGraph.AddUnsafeRenderPass<UnusedPassData>("InterveningPass"))
        {
            builder.AllowPassCulling(false);
            builder.SetPassData(new UnusedPassData());
            builder.SetRenderFunc<UnusedPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 2: Merged pass 0 reads renderTexture and writes importedTarget
        using (var builder = _renderGraph.AddRasterRenderPass<FinalBlitPassData>("MergedPass0"))
        {
            builder.AllowPassCulling(false);
            builder.SetColorAttachment(importedTarget, 0, AccessFlags.Write);
            builder.UseTexture(renderTexture, AccessFlags.Read);
            builder.SetPassData(new FinalBlitPassData());
            builder.SetRenderFunc<FinalBlitPassData>(static (ref readonly data, ctx) => { });
        }

        // Pass 3: Merged pass 1 also writes importedTarget
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("MergedPass1"))
        {
            builder.AllowPassCulling(false);
            builder.SetColorAttachment(importedTarget, 0, AccessFlags.Write);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        var recordedBarriers = GetRecordedBarriers().ToList();

        var splitBegin = recordedBarriers.FirstOrDefault(b => b.SyncAfter == BarrierSync.Split);
        var splitEnd = recordedBarriers.FirstOrDefault(b => b.SyncBefore == BarrierSync.Split);

        Assert.AreNotEqual(default, splitBegin, "SplitBegin must be emitted before intervening pass.");
        Assert.AreNotEqual(default, splitEnd, "SplitEnd must be emitted before merged native pass.");

        Assert.AreEqual(BarrierLayout.RenderTarget, splitBegin.LayoutBefore);
        Assert.AreEqual(BarrierLayout.ShaderResource, splitBegin.LayoutAfter);
        Assert.AreEqual(BarrierLayout.RenderTarget, splitEnd.LayoutBefore);
        Assert.AreEqual(BarrierLayout.ShaderResource, splitEnd.LayoutAfter);

        Assert.IsNotNull(execution.Dump);

        var commandStr = execution.Dump.GetCommandString();
        Assert.IsTrue(commandStr.Any(line => line.Contains("SplitBegin")));
        Assert.IsTrue(commandStr.Any(line => line.Contains("SplitEnd")));
    }

    [TestMethod]
    public void TestComputeReadWriteEmitsSingleBarrier()
    {
        Identifier<RGBuffer> readWriteBuffer;
        using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("ReadWriteCompute"))
        {
            builder.AllowPassCulling(false);
            readWriteBuffer = builder.CreateBuffer(new BufferDesc { Size = 1024 }, "ReadWriteBuffer");
            builder.UseBuffer(readWriteBuffer, AccessFlags.ReadWrite);
            builder.SetPassData(new CullingPassData());
            builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(execution.Dump);

        var resourceLabel = $"[Buffer #{readWriteBuffer.Value}]";
        var barriers = execution.Dump.GetCommandString().Where(line => line.Contains(resourceLabel)).ToList();
        Assert.HasCount(1, barriers, "A pass must emit one transition per whole resource.");
        Assert.Contains("Access: UnorderedAccess", barriers[0]);
    }

    [TestMethod]
    public void TestRepeatedResourceReadDeclarationIsUnique()
    {
        var backingBuffer = _resourceAllocator.CreateBuffer(new BufferDesc { Size = 1024 });
        PassRenderFunc<CullingPassData, IComputeRenderContext> renderFunc = static (ref readonly data, ctx) => { };

        Identifier<RGBuffer> SetupReadPass(bool repeatDeclaration)
        {
            var importedBuffer = _renderGraph.ImportBuffer(backingBuffer);
            using var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("RepeatedRead");
            builder.AllowPassCulling(false);
            builder.UseBuffer(importedBuffer, AccessFlags.Read);
            if (repeatDeclaration)
            {
                builder.UseBuffer(importedBuffer, AccessFlags.Read);
            }
            builder.SetPassData(new CullingPassData());
            builder.SetRenderFunc(renderFunc);
            return importedBuffer;
        }

        var repeatedBuffer = SetupReadPass(repeatDeclaration: true);
        var repeatedExecution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(repeatedExecution.Dump);

        var repeatedPass = repeatedExecution.Dump.Passes.Single(pass => pass.Name == "RepeatedRead");
        Assert.HasCount(1, repeatedPass.ResourceReads.Where(id => id == repeatedBuffer.Value), "Repeated reads must produce one dependency entry.");
        var repeatedResource = repeatedExecution.Dump.Resources.Single(resource => resource.LogicalResourceId == repeatedBuffer.Value);
        Assert.HasCount(1, repeatedResource.ConsumerPasses, "Repeated reads must register the pass as one consumer.");
        Assert.IsTrue(repeatedResource.ConsumerPasses.Contains(repeatedPass.Index));

        _renderGraph.BeginRecord();

        SetupReadPass(repeatDeclaration: false);
        var singleExecution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(singleExecution.Dump);
        Assert.AreEqual(repeatedExecution.Dump.GraphHash, singleExecution.Dump.GraphHash, "Duplicate declarations must not alter the structural graph hash.");
        Assert.IsTrue(singleExecution.Dump.IsCacheHit, "Canonical declarations must reuse the compilation cached for the equivalent graph.");
    }

    [TestMethod]
    public void TestRepeatedRandomAccessDeclarationIsUnique()
    {
        var randomAccessBuffer = _renderGraph.ImportBuffer(_resourceAllocator.CreateBuffer(new BufferDesc { Size = 1024 }));
        Identifier<RGTexture> target;
        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("RepeatedRandomAccess"))
        {
            builder.AllowPassCulling(false);
            builder.UseRandomAccessBuffer(randomAccessBuffer);
            builder.UseRandomAccessBuffer(randomAccessBuffer);
            target = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "RandomAccessTarget");
            builder.SetColorAttachment(target, 0, AccessFlags.WriteAll);
            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("ConsumeRandomAccessTarget"))
        {
            builder.AllowPassCulling(false);
            builder.UseTexture(target, AccessFlags.Read);
            builder.SetPassData(new CullingPassData());
            builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(execution.Dump);

        var pass = execution.Dump.Passes.Single(item => item.Name == "RepeatedRandomAccess");
        Assert.HasCount(1, pass.ResourceReads.Where(id => id == randomAccessBuffer.Value), "Random access must retain one read dependency.");
        Assert.HasCount(1, pass.ResourceWrites.Where(id => id == randomAccessBuffer.Value), "Random access must retain one write dependency.");

        var resource = execution.Dump.Resources.Single(item => item.LogicalResourceId == randomAccessBuffer.Value);
        Assert.HasCount(1, resource.ConsumerPasses, "Repeated random access must register one consumer.");
        Assert.HasCount(1, resource.ProducerPass, "Repeated random access must register one producer.");

        var resourceLabel = $"[Buffer #{randomAccessBuffer.Value}]";
        Assert.HasCount(1, execution.Dump.GetCommandString().Where(line => line.Contains(resourceLabel)), "Repeated random access must emit one explicit UAV declaration in Step 3.");
    }

    [TestMethod]
    public void TestCanonicalDeclarationsPreserveRawWarAndWawDependencies()
    {
        var sharedBuffer = _renderGraph.ImportBuffer(_resourceAllocator.CreateBuffer(new BufferDesc { Size = 1024 }));
        PassRenderFunc<CullingPassData, IComputeRenderContext> renderFunc = static (ref readonly data, ctx) => { };

        void AddPass(string name, AccessFlags accessFlags)
        {
            using var builder = _renderGraph.AddComputeRenderPass<CullingPassData>(name);
            builder.AllowPassCulling(false);
            builder.UseBuffer(sharedBuffer, accessFlags);
            builder.UseBuffer(sharedBuffer, accessFlags);
            builder.SetPassData(new CullingPassData());
            builder.SetRenderFunc(renderFunc);
        }

        AddPass("WriteA", AccessFlags.Write);
        AddPass("ReadB", AccessFlags.Read);
        AddPass("WriteC", AccessFlags.Write);
        AddPass("WriteD", AccessFlags.Write);

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(execution.Dump);

        var executionOrder = execution.Dump.GetCommandString().Where(line => line.Contains("ExecutePass")).ToList();
        Assert.HasCount(4, executionOrder);
        Assert.Contains("'WriteA'", executionOrder[0]);
        Assert.Contains("'ReadB'", executionOrder[1]);
        Assert.Contains("'WriteC'", executionOrder[2]);
        Assert.Contains("'WriteD'", executionOrder[3]);

        var resource = execution.Dump.Resources.Single(item => item.LogicalResourceId == sharedBuffer.Value);
        Assert.HasCount(3, resource.ProducerPass, "Writers must be registered once per pass.");
        Assert.HasCount(1, resource.ConsumerPasses, "Readers must be registered once per pass.");

        foreach (var pass in execution.Dump.Passes)
        {
            Assert.IsFalse(pass.IsCulled);
            Assert.HasCount(pass.ResourceReads.Distinct().Count(), pass.ResourceReads, $"Pass '{pass.Name}' contains duplicate read declarations.");
            Assert.HasCount(pass.ResourceWrites.Distinct().Count(), pass.ResourceWrites, $"Pass '{pass.Name}' contains duplicate write declarations.");
        }
    }

    [TestMethod]
    public void TestResourceDeclarationOrderDoesNotAffectHashOrCache()
    {
        var firstBufferHandle = _resourceAllocator.CreateBuffer(new BufferDesc { Size = 1024 });
        var secondBufferHandle = _resourceAllocator.CreateBuffer(new BufferDesc { Size = 2048 });
        var viewState = new ViewportState(1920, 1080, 1920, 1080);

        void SetupPipeline(bool reverseDeclarationOrder)
        {
            var firstBuffer = _renderGraph.ImportBuffer(firstBufferHandle);
            var secondBuffer = _renderGraph.ImportBuffer(secondBufferHandle);

            using var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("CanonicalResourceOrder");
            builder.AllowPassCulling(false);
            if (reverseDeclarationOrder)
            {
                builder.UseBuffer(secondBuffer, AccessFlags.Read);
                builder.UseBuffer(firstBuffer, AccessFlags.Read);
            }
            else
            {
                builder.UseBuffer(firstBuffer, AccessFlags.Read);
                builder.UseBuffer(secondBuffer, AccessFlags.Read);
            }
            builder.SetPassData(new CullingPassData());
            builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => { });
        }

        SetupPipeline(false);
        var firstExecution = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(firstExecution.Dump);
        Assert.IsFalse(firstExecution.Dump.IsCacheHit);

        _renderGraph.BeginRecord();

        SetupPipeline(true);
        var secondExecution = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(secondExecution.Dump);
        Assert.IsTrue(secondExecution.Dump.IsCacheHit);
        Assert.AreEqual(firstExecution.Dump.GraphHash, secondExecution.Dump.GraphHash);
        Assert.IsTrue(firstExecution.Dump.GetCommandString().SequenceEqual(secondExecution.Dump.GetCommandString()));
    }

#if GHOST_UNITTEST
    [TestMethod]
    public void TestAsyncComputeEligibilityExecutesOnGraphicsQueue()
    {
        MockingCommandQueue.GlobalRecordedOps.Clear();

        Identifier<RGBuffer> computeOutputBuffer;
        using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("AsyncComputeCulling"))
        {
            builder.AllowPassCulling(false);
            builder.EnableAsyncCompute(true);

            computeOutputBuffer = builder.CreateBuffer(new BufferDesc { Size = 1024 }, "CullingBuffer");
            builder.UseBuffer(computeOutputBuffer, AccessFlags.Write);

            builder.SetPassData(new CullingPassData());
            builder.SetRenderFunc<CullingPassData>(static (ref readonly data, ctx) => ctx.DispatchCompute(1, 1, 1));
        }

        using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("RasterPass"))
        {
            builder.AllowPassCulling(false);
            builder.UseBuffer(computeOutputBuffer, AccessFlags.Read);
            var vbuffer = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "VBuffer");
            builder.SetColorAttachment(vbuffer, 0, AccessFlags.WriteAll);

            builder.SetPassData(new VBufferPassData());
            builder.SetRenderFunc<VBufferPassData>(static (ref readonly data, ctx) => { });
        }

        var execResult = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump);

        Assert.IsTrue(execResult.IsSuccess, "Async-eligible compute should execute successfully on the graphics queue.");
        var exec = execResult.Value;
        Assert.IsNotNull(exec.Dump, "Execution dump should not be null.");

        var commandStr = exec.Dump.GetCommandString();
        var asyncPass = exec.Dump.Passes.First(p => p.Name == "AsyncComputeCulling");
        Assert.IsTrue(asyncPass.AsyncCompute, "AsyncComputeCulling should retain the compatibility flag.");
        Assert.IsTrue(asyncPass.AsyncRequested, "AsyncComputeCulling should retain async scheduling intent.");
        Assert.AreEqual(CommandQueueType.Graphics, asyncPass.EffectiveQueue, "Async-eligible compute must execute on Graphics during containment.");
        Assert.AreEqual(1, GetDispatchCallCount(), "The compute callback must dispatch through the graphics command buffer.");
        Assert.IsEmpty(MockingCommandQueue.GlobalRecordedOps, "The contained render graph must not submit, signal, or wait on queues.");
        Assert.IsTrue(commandStr.Any(line => line.Contains("AsyncComputeCulling") && line.Contains("AsyncRequested: True, EffectiveQueue: Graphics")));
        var hasQueueOperation = commandStr.Any(line => line.Contains("SignalFence") || line.Contains("SubmitQueue") || line.Contains("GPUWait"));
        Assert.IsFalse(hasQueueOperation, "The command stream must not contain graph-owned queue synchronization.");
    }
#endif

    [TestMethod]
    public void TestAsyncComputeEligibilityAffectsGraphHash()
    {
        PassRenderFunc<CullingPassData, IComputeRenderContext> computeRenderFunc = static (ref readonly data, ctx) => { };
        PassRenderFunc<VBufferPassData, IRasterRenderContext> rasterRenderFunc = static (ref readonly data, ctx) => { };
        var viewState = new ViewportState(1920, 1080, 1920, 1080);

        void SetupComputePass(bool asyncRequested)
        {
            Identifier<RGBuffer> output;
            using (var builder = _renderGraph.AddComputeRenderPass<CullingPassData>("HashComputePass"))
            {
                builder.AllowPassCulling(false);
                builder.EnableAsyncCompute(asyncRequested);
                output = builder.CreateBuffer(new BufferDesc { Size = 1024 }, "HashOutput");
                builder.UseBuffer(output, AccessFlags.Write);
                builder.SetPassData(new CullingPassData());
                builder.SetRenderFunc(computeRenderFunc);
            }

            using (var builder = _renderGraph.AddRasterRenderPass<VBufferPassData>("HashRasterPass"))
            {
                builder.AllowPassCulling(false);
                builder.UseBuffer(output, AccessFlags.Read);
                var target = builder.CreateTexture(RGTextureDesc.Relative(1.0f, TextureFormat.R8G8_UNorm), "HashTarget");
                builder.SetColorAttachment(target, 0, AccessFlags.WriteAll);
                builder.SetPassData(new VBufferPassData());
                builder.SetRenderFunc(rasterRenderFunc);
            }
        }

        SetupComputePass(asyncRequested: true);
        var asyncExecution = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(asyncExecution.Dump);

        _renderGraph.BeginRecord();

        SetupComputePass(asyncRequested: false);
        var graphicsExecution = CompileAndExecute(viewState, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(graphicsExecution.Dump);

        Assert.AreNotEqual(asyncExecution.Dump.GraphHash, graphicsExecution.Dump.GraphHash, "Async scheduling intent must remain part of the graph hash.");
        var asyncPass = asyncExecution.Dump.Passes.Single(pass => pass.Name == "HashComputePass");
        var graphicsPass = graphicsExecution.Dump.Passes.Single(pass => pass.Name == "HashComputePass");
        Assert.IsTrue(asyncPass.AsyncRequested);
        Assert.IsFalse(graphicsPass.AsyncRequested);
        Assert.AreEqual(CommandQueueType.Graphics, asyncPass.EffectiveQueue);
        Assert.AreEqual(CommandQueueType.Graphics, graphicsPass.EffectiveQueue);
    }
#endif

    // ------------------------------------------------------------------------------------------
    // Phase 2: Dependency-window sync-point planning
    // ------------------------------------------------------------------------------------------

    [TestMethod]
    public void TestAsyncPlanner_EligibleForkJoinEmitsStructuralOverlapWindow()
    {
        var producerOutput = AddPlannerGraphicsProducer("PlannerProducer");
        var computeOutput = AddPlannerAsyncCompute("PlannerCompute", producerOutput);
        AddPlannerRasterPass("PlannerIndependent");
        AddPlannerRasterPass("PlannerConsumer", computeOutput);

        var dump = CompilePlannerDump();
        var markers = dump.GetCommandString().Where(line => line.Contains("CommandBufferSyncPoint")).ToList();
        Assert.HasCount(3, markers);
        Assert.Contains("SourceType: Graphics, NextType: Compute", markers[0]);
        Assert.Contains("DependsOn: [0]", markers[0]);
        Assert.Contains("SourceType: Compute, NextType: Graphics", markers[1]);
        Assert.Contains("DependsOn: [none]", markers[1]);
        Assert.Contains("SourceType: Graphics, NextType: Graphics", markers[2]);
        Assert.Contains("DependsOn: [1]", markers[2]);

        var producer = dump.Passes.Single(pass => pass.Name == "PlannerProducer");
        var compute = dump.Passes.Single(pass => pass.Name == "PlannerCompute");
        var independent = dump.Passes.Single(pass => pass.Name == "PlannerIndependent");
        var consumer = dump.Passes.Single(pass => pass.Name == "PlannerConsumer");

        Assert.AreEqual(CommandQueueType.Graphics, producer.EffectiveQueue);
        Assert.AreEqual(CommandQueueType.Compute, compute.EffectiveQueue);
        Assert.AreEqual(CommandQueueType.Graphics, independent.EffectiveQueue);
        Assert.AreEqual(CommandQueueType.Graphics, consumer.EffectiveQueue);
        Assert.AreEqual(RGQueueDecision.AsyncComputeSelected, compute.QueueDecision);
        Assert.IsTrue(compute.SyncBoundaryBefore.HasValue);
        Assert.IsTrue(compute.SyncBoundaryAfter.HasValue);
        Assert.IsTrue(consumer.SyncBoundaryBefore.HasValue);
        Assert.AreEqual(CommandQueueType.Graphics, compute.SyncBoundaryBefore.Value.SourceType);
        Assert.AreEqual(CommandQueueType.Compute, compute.SyncBoundaryBefore.Value.DestinationType);
        Assert.AreEqual(CommandQueueType.Compute, consumer.SyncBoundaryBefore.Value.ProducerTypes[0]);
        Assert.AreEqual(1, GetDispatchCallCount(), "Phase 2 must still record Compute callbacks into the Graphics command buffer.");
    }

    [TestMethod]
    public void TestAsyncPlanner_SerialComputeWithoutIndependentGraphicsIsDemoted()
    {
        var producerOutput = AddPlannerGraphicsProducer("SerialProducer");
        var computeOutput = AddPlannerAsyncCompute("SerialCompute", producerOutput);
        AddPlannerRasterPass("SerialConsumer", computeOutput);

        var dump = CompilePlannerDump();
        Assert.IsFalse(dump.GetCommandString().Any(line => line.Contains("CommandBufferSyncPoint")));

        var compute = dump.Passes.Single(pass => pass.Name == "SerialCompute");
        Assert.AreEqual(CommandQueueType.Graphics, compute.EffectiveQueue);
        Assert.AreEqual(RGQueueDecision.NoLegalOverlapWindow, compute.QueueDecision);
    }

    [TestMethod]
    public void TestAsyncPlanner_CompatibleComputePassesShareOneRegion()
    {
        var producerOutput = AddPlannerGraphicsProducer("GroupedProducer");
        var firstOutput = AddPlannerAsyncCompute("GroupedComputeA", producerOutput);
        var secondOutput = AddPlannerAsyncCompute("GroupedComputeB", producerOutput);
        AddPlannerRasterPass("GroupedIndependent");
        AddPlannerRasterPass("GroupedConsumer", firstOutput, secondOutput);

        var dump = CompilePlannerDump();
        Assert.HasCount(3, dump.GetCommandString().Where(line => line.Contains("CommandBufferSyncPoint")));
        Assert.AreEqual(CommandQueueType.Compute, dump.Passes.Single(pass => pass.Name == "GroupedComputeA").EffectiveQueue);
        Assert.AreEqual(CommandQueueType.Compute, dump.Passes.Single(pass => pass.Name == "GroupedComputeB").EffectiveQueue);
    }

    [TestMethod]
    public void TestAsyncPlanner_OverlappingCandidatesSplitComputeCommandBuffers()
    {
        var producerOutput = AddPlannerGraphicsProducer("ConflictProducer");
        var firstOutput = AddPlannerAsyncCompute("ConflictComputeA", producerOutput);
        var secondOutput = AddPlannerAsyncCompute("ConflictComputeB", producerOutput);
        AddPlannerRasterPass("ConflictIndependent");
        AddPlannerRasterPass("ConflictConsumerA", firstOutput);
        AddPlannerRasterPass("ConflictConsumerB", secondOutput);

        var dump = CompilePlannerDump();
        var first = dump.Passes.Single(pass => pass.Name == "ConflictComputeA");
        var second = dump.Passes.Single(pass => pass.Name == "ConflictComputeB");
        var consumerA = dump.Passes.Single(pass => pass.Name == "ConflictConsumerA");
        var consumerB = dump.Passes.Single(pass => pass.Name == "ConflictConsumerB");

        Assert.AreEqual(CommandQueueType.Compute, first.EffectiveQueue);
        Assert.AreEqual(RGQueueDecision.AsyncComputeSelected, first.QueueDecision);
        Assert.AreEqual(CommandQueueType.Compute, second.EffectiveQueue);
        Assert.AreEqual(RGQueueDecision.AsyncComputeSelected, second.QueueDecision);

        Assert.IsTrue(first.SyncBoundaryBefore.HasValue);
        Assert.IsTrue(second.SyncBoundaryBefore.HasValue);
        Assert.IsTrue(consumerA.SyncBoundaryBefore.HasValue);
        Assert.IsTrue(consumerB.SyncBoundaryBefore.HasValue);
        Assert.AreEqual(CommandQueueType.Compute, second.SyncBoundaryBefore.Value.DestinationType);
        CollectionAssert.AreEqual(new[] { 1 }, consumerA.SyncBoundaryBefore.Value.ProducerCommandBufferIds);
        CollectionAssert.AreEqual(new[] { 2 }, consumerB.SyncBoundaryBefore.Value.ProducerCommandBufferIds);
    }

    [TestMethod]
    public void TestAsyncPlanner_UnsafeOverlapAndImportedSideEffectsAreDemoted()
    {
        var producerOutput = AddPlannerGraphicsProducer("UnsafeProducer");
        var computeOutput = AddPlannerAsyncCompute("UnsafeCompute", producerOutput);
        AddPlannerUnsafePass("UnsafeOverlap");
        AddPlannerRasterPass("UnsafeIndependent");
        AddPlannerRasterPass("UnsafeConsumer", computeOutput);

        var unsafeDump = CompilePlannerDump();
        Assert.AreEqual(CommandQueueType.Graphics, unsafeDump.Passes.Single(pass => pass.Name == "UnsafeCompute").EffectiveQueue);
        Assert.AreEqual(CommandQueueType.Graphics, unsafeDump.Passes.Single(pass => pass.Name == "UnsafeOverlap").EffectiveQueue);
        Assert.IsFalse(unsafeDump.GetCommandString().Any(line => line.Contains("CommandBufferSyncPoint")));

        _renderGraph.BeginRecord();
        var importedOutput = _renderGraph.ImportBuffer(_resourceAllocator.CreateBuffer(new BufferDesc { Size = 1024 }));
        producerOutput = AddPlannerGraphicsProducer("SideEffectProducer");
        using (var builder = _renderGraph.AddComputeRenderPass<AsyncPlannerPassData>("SideEffectCompute"))
        {
            builder.AllowPassCulling(false);
            builder.EnableAsyncCompute(true);
            builder.UseBuffer(producerOutput, AccessFlags.Read);
            builder.UseBuffer(importedOutput, AccessFlags.Write);
            builder.SetPassData(new AsyncPlannerPassData { firstBuffer = producerOutput, secondBuffer = importedOutput });
            builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => ctx.DispatchCompute(1, 1, 1));
        }
        AddPlannerRasterPass("SideEffectIndependent");
        AddPlannerRasterPass("SideEffectConsumer", importedOutput);

        var sideEffectDump = CompilePlannerDump();
        var sideEffectCompute = sideEffectDump.Passes.Single(pass => pass.Name == "SideEffectCompute");
        Assert.AreEqual(CommandQueueType.Graphics, sideEffectCompute.EffectiveQueue);
        Assert.AreEqual(RGQueueDecision.NoLegalOverlapWindow, sideEffectCompute.QueueDecision);
        Assert.IsFalse(sideEffectDump.GetCommandString().Any(line => line.Contains("CommandBufferSyncPoint")));
    }

    [TestMethod]
    public void TestAsyncPlanner_DeclarationOrderAndCachePreserveMarkers()
    {
        var secondInputHandle = _resourceAllocator.CreateBuffer(new BufferDesc { Size = 1024 });

        void SetupPipeline(bool reverseDeclarations)
        {
            var secondInput = _renderGraph.ImportBuffer(secondInputHandle);
            var producerOutput = AddPlannerGraphicsProducer("CacheProducer");
            var computeOutput = AddPlannerAsyncCompute("CacheCompute", producerOutput, secondInput, reverseDeclarations);
            AddPlannerRasterPass("CacheIndependent");
            AddPlannerRasterPass("CacheConsumer", computeOutput);
        }

        SetupPipeline(reverseDeclarations: false);
        var freshDump = CompilePlannerDump();
        Assert.IsFalse(freshDump.IsCacheHit);

        _renderGraph.BeginRecord();
        SetupPipeline(reverseDeclarations: true);
        var cachedDump = CompilePlannerDump();
        Assert.IsTrue(cachedDump.IsCacheHit);
        Assert.AreEqual(freshDump.GraphHash, cachedDump.GraphHash);
        Assert.IsTrue(freshDump.GetCommandString().SequenceEqual(cachedDump.GetCommandString()));
        Assert.HasCount(3, cachedDump.GetCommandString().Where(line => line.Contains("CommandBufferSyncPoint")));
    }

    [TestMethod]
    public void TestImportedTextureWithFinalBarrierState_EmitsClosingTransitionToPresent()
    {
        var backBufferDesc = new TextureDesc
        {
            Width = 1920,
            Height = 1080,
            Format = TextureFormat.R8G8B8A8_UNorm,
            Usage = TextureUsage.RenderTarget
        };
        var presentBarrier = new ResourceBarrierData(BarrierLayout.Present, BarrierAccess.NoAccess, BarrierSync.None);
        var backBufferHandle = _resourceAllocator.CreateTexture(in backBufferDesc);
        var backBuffer = _renderGraph.ImportTexture(
            backBufferHandle,
            initialState: presentBarrier,
            finalState: presentBarrier,
            clearColor: new Ghost.Core.Graphics.Color128(0.05f, 0.05f, 0.05f, 1.0f),
            clearAtFirstUse: true);

        using (var builder = _renderGraph.AddRasterRenderPass<AsyncPlannerPassData>("ForwardPass"))
        {
            builder.AllowPassCulling(false);
            builder.SetColorAttachment(backBuffer, 0);
            builder.SetPassData(new AsyncPlannerPassData { target = backBuffer });
            builder.SetRenderFunc<AsyncPlannerPassData>(static (ref readonly data, ctx) => { });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080)).GetValueOrThrow();

        var recordedBarriers = GetRecordedBarriers().ToList();
        var presentBarriers = recordedBarriers
            .Where(b => b.Resource == backBufferHandle.AsResource() && b.LayoutAfter == BarrierLayout.Present)
            .ToList();

        Assert.IsNotEmpty(presentBarriers);
        Assert.AreEqual(BarrierLayout.RenderTarget, presentBarriers[0].LayoutBefore);
        Assert.AreEqual(BarrierLayout.Present, presentBarriers[0].LayoutAfter);
    }

    [TestMethod]
    public void TestUnallocatedExternalTextureImport()
    {
        var unallocatedHandle = _resourceDatabase.CreateEmpty(needEmptySrv: false).AsTexture();
        Assert.IsFalse(_resourceDatabase.IsAllocated(unallocatedHandle.AsResource()));

        var importedTex = _renderGraph.ImportTexture(unallocatedHandle, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var readBindlessIndex = uint.MaxValue;

        using (var builder = _renderGraph.AddComputeRenderPass<UnallocatedImportPassData>("TestUnallocatedPass"))
        {
            builder.AllowPassCulling(false);
            builder.UseTexture(importedTex, AccessFlags.Read);
            builder.SetPassData(new UnallocatedImportPassData { texture = importedTex });
            builder.SetRenderFunc<UnallocatedImportPassData>((ref readonly data, ctx) =>
            {
                var actual = ctx.GetActualTexture(data.texture);
                readBindlessIndex = ctx.ResourceDatabase.GetBindlessIndex(actual.AsResource(), BindlessAccess.ShaderResource);
            });
        }

        var execution = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
        Assert.AreEqual(0u, readBindlessIndex, "Unallocated external texture must yield bindless index 0.");

        var recordedBarriers = GetRecordedBarriers().ToList();
        var barriersOnUnallocated = recordedBarriers.Where(b => b.Resource == unallocatedHandle.AsResource()).ToList();
        Assert.IsEmpty(barriersOnUnallocated, "No barrier should be emitted for an unallocated resource.");
    }

    [TestMethod]
    public void TestInPlaceExtractionReuse_BetweenFrames()
    {
        var persistentSlot = _resourceDatabase.CreateEmpty(needEmptySrv: false).AsTexture();
        var texDesc = RGTextureDesc.Absolute(960, 540, TextureFormat.R32_Float, usage: TextureUsage.UnorderedAccess | TextureUsage.ShaderResource);

        void BuildFramePasses(Identifier<RGTexture> historyTex)
        {
            using (var builder = _renderGraph.AddComputeRenderPass<InPlaceReusePassData>("EarlyPass"))
            {
                builder.AllowPassCulling(false);
                builder.UseTexture(historyTex, AccessFlags.Read);
                builder.SetPassData(new InPlaceReusePassData { readTexture = historyTex });
                builder.SetRenderFunc<InPlaceReusePassData>(static (ref readonly data, ctx) => { });
            }

            using (var builder = _renderGraph.AddComputeRenderPass<InPlaceReusePassData>("BuildPass"))
            {
                builder.AllowPassCulling(false);
                var currentTex = builder.CreateTexture(in texDesc, "CurrentHzb");
                builder.UseTexture(currentTex, AccessFlags.Write);
                builder.QueueTextureExtraction(currentTex, persistentSlot, ResourceExtractionFlags.ReleaseAfterExtract);
                builder.SetPassData(new InPlaceReusePassData { writeTexture = currentTex });
                builder.SetRenderFunc<InPlaceReusePassData>(static (ref readonly data, ctx) => { });
            }
        }

        // Frame 0: unallocated import, transient extracted to persistentSlot
        {
            var historyTex = _renderGraph.ImportTexture(persistentSlot, ResourceBarrierData.Common, ResourceBarrierData.Common);
            BuildFramePasses(historyTex);

            var execF0 = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
            Assert.IsNotNull(execF0.Dump);
            Assert.IsFalse(execF0.Dump.IsCacheHit);
        }

        // Frame 0 retired: persistentSlot should now be allocated
        Assert.IsTrue(_resourceDatabase.IsAllocated(persistentSlot.AsResource()), "persistentSlot must be allocated after Frame 0 extraction.");

        // Frame 1: allocated import, transient extracted to persistentSlot -> IN-PLACE REUSE
        {
            _renderGraph.BeginRecord();
            var historyTex = _renderGraph.ImportTexture(persistentSlot, ResourceBarrierData.Common, ResourceBarrierData.Common);
            BuildFramePasses(historyTex);

            var execF1 = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
            Assert.IsNotNull(execF1.Dump);
            Assert.IsFalse(execF1.Dump.IsCacheHit, "Frame 1 has allocated resource so graph hash differs from Frame 0.");

            var historyRes = execF1.Dump.Resources.First(r => r.IsImported);
            var currentRes = execF1.Dump.Resources.First(r => r.Name == "CurrentHzb");

            var f1HistoryBacking = historyRes.BackingResource;
            var f1CurrentBacking = currentRes.BackingResource;

            // In-place reuse verification!
            Assert.AreEqual(f1HistoryBacking, f1CurrentBacking, "In-place extraction must reuse the exact same backing resource as the imported predecessor.");
            Assert.AreEqual(persistentSlot.AsResource(), f1CurrentBacking, "Backing resource must be the persistent slot handle.");

            // Verify barrier chaining:
            // Transition on the shared resource from Common to ShaderResource (for EarlyPass)
            // Transition from ShaderResource to UnorderedAccess (for BuildPass) - NO discard
            // Closing transition to Common
            var recordedBarriers = GetRecordedBarriers().Where(b => b.Resource == persistentSlot.AsResource()).ToList();
            Assert.HasCount(3, recordedBarriers, "Expected exactly 3 chained transitions (Common->SRV, SRV->UAV, UAV->Common) for in-place reused resource.");

            var inPlaceTransition = recordedBarriers.First(b => b.LayoutBefore == BarrierLayout.ShaderResource && b.LayoutAfter == BarrierLayout.UnorderedAccess);
            Assert.IsFalse(inPlaceTransition.Discard, "In-place reuse transition must NOT specify Discard.");
        }

        // Frame 2: Cache hit test
        {
            _renderGraph.BeginRecord();
            var historyTex = _renderGraph.ImportTexture(persistentSlot, ResourceBarrierData.Common, ResourceBarrierData.Common);
            BuildFramePasses(historyTex);

            var execF2 = CompileAndExecute(new ViewportState(1920, 1080, 1920, 1080), RGFlags.GenerateDump).GetValueOrThrow();
            Assert.IsNotNull(execF2.Dump);
            Assert.IsTrue(execF2.Dump.IsCacheHit, "Frame 2 must be a cache hit.");

            var currentResF2 = execF2.Dump.Resources.First(r => r.Name == "CurrentHzb");
            Assert.AreEqual(persistentSlot.AsResource(), currentResF2.BackingResource, "Cache hit must preserve in-place backing resource.");
        }
    }

    [TestMethod]
    public void RenderGraph_ActiveRegistryAndCacheSafeDump_WorksCorrectly()
    {
        using var namedGraph = new RenderGraph(_resourceDatabase, _resourceAllocator, _pipelineLibrary, _resourceManager, _shaderLibrary, "NamedTestView");
        Assert.IsGreaterThan(0, namedGraph.Id);
        Assert.AreEqual("NamedTestView", namedGraph.Name);
        Assert.IsTrue(RenderGraph.ActiveGraphs.Contains(namedGraph));

        void BuildSimplePass(RenderGraph rg)
        {
            using var builder = rg.AddComputeRenderPass<DepthPassData>("SimplePass");
            builder.AllowPassCulling(false);
            var texDesc = RGTextureDesc.Absolute(64, 64, TextureFormat.R8G8B8A8_UNorm, usage: TextureUsage.UnorderedAccess);
            var tex = builder.CreateTexture(in texDesc, "OutColor");
            builder.UseTexture(tex, AccessFlags.Write);
            builder.SetPassData(new DepthPassData { target = tex });
            builder.SetRenderFunc<DepthPassData>(static (ref readonly data, ctx) => { });
        }

        var viewport = new ViewportState(64, 64, 64, 64);

        namedGraph.BeginRecord();
        BuildSimplePass(namedGraph);
        var exec1 = namedGraph.CompileAndExecute(_executionContext, viewport, RGFlags.Default).GetValueOrThrow();
        Assert.IsNull(exec1.Dump);

        namedGraph.BeginRecord();
        BuildSimplePass(namedGraph);
        var exec2 = namedGraph.CompileAndExecute(_executionContext, viewport, RGFlags.GenerateDump).GetValueOrThrow();
        Assert.IsNotNull(exec2.Dump);
        Assert.IsTrue(exec2.Dump.IsCacheHit, "GenerateDump must not invalidate RenderGraphCompilationCache.");

        var snapshot = exec2.Dump.ToSnapshot(namedGraph.Id, namedGraph.Name, 99UL);
        Assert.AreEqual(namedGraph.Id, snapshot.GraphId);
        Assert.AreEqual("NamedTestView", snapshot.GraphName);
        Assert.AreEqual(99UL, snapshot.FrameIndex);
        Assert.IsNotEmpty(snapshot.Passes);
        Assert.IsNotEmpty(snapshot.Resources);

        namedGraph.Dispose();
        Assert.IsFalse(RenderGraph.ActiveGraphs.Contains(namedGraph));
    }
}
