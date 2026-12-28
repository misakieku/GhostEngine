#if GHOST_UNITTEST
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.Jobs;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
#endif

namespace Ghost.UnitTest.Streaming;

#if GHOST_UNITTEST
[TestClass]
[DoNotParallelize]
public unsafe class MeshletStreamingTests
{
    private sealed class DummyStreamingSettings : StreamingSettings
    {
        private readonly uint _slots;
        private readonly int _maxPages;

        public DummyStreamingSettings(uint slots, int maxPages)
        {
            _slots = slots;
            _maxPages = maxPages;
        }

        public override uint GetPagePoolSlotCount() => _slots;
        public override uint MaxStreamingRequestsPerFrame => 1024;
        public override int MaxStreamingPagesPerFrame => _maxPages;
        public override uint GetVirtualTextureTilePoolSlotCount() => 64;
        public override int MaxVirtualTextureTilesPerFrame => 16;
        public override int MaxVirtualTextureResolvesPerFrame => 16;
    }

    private sealed class MeshletHarness : IDisposable
    {
        public IGraphicsEngine Engine { get; }
        public FrameScheduler Scheduler { get; }
        public ICommandAllocator CopyAllocator { get; }
        public ICommandAllocator GraphicsAllocator { get; }
        public ResourceManager ResourceManager { get; }
        public ShaderLibrary ShaderLibrary { get; }
        public JobScheduler JobScheduler { get; }
        public MockingContentProvider ContentProvider { get; }
        public AssetManager AssetManager { get; }
        public MeshletStreamingManager Manager => AssetManager.MeshletStreamingManager;
        public List<ICommandBuffer> RecordedCopyBuffers { get; } = new();

        public MeshletHarness(IGraphicsEngine engine, uint pagePoolSlots = 8, int maxPagesPerFrame = 2, uint frameBufferCount = 2)
        {
            MockingCommandQueue.GlobalRecordedOps.Clear();
            Engine = engine;
            Scheduler = new FrameScheduler(engine);
            CopyAllocator = engine.CreateCommandAllocator(CommandBufferType.Copy);
            GraphicsAllocator = engine.CreateCommandAllocator(CommandBufferType.Graphics);
            ShaderLibrary = new ShaderLibrary(null, engine.PipelineLibrary, null);
            ResourceManager = new ResourceManager(engine.Device, engine.ResourceAllocator, engine.ResourceDatabase);
            JobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });
            ContentProvider = new MockingContentProvider();
            AssetManager = new AssetManager(engine.ResourceDatabase, ResourceManager, ContentProvider, new ResourceStreamingProcessor(), JobScheduler, engine, ShaderLibrary, frameBufferCount, new DummyStreamingSettings(pagePoolSlots, maxPagesPerFrame));
        }

        public (MeshAssetEntry entry, nint payloadMem, uint baseGlobalPage) CreateAndRegisterSyntheticMesh(int pageCount, string name, ReadOnlySpan<byte> pageLodLevels = default)
        {
            var pageDirBytes = pageCount * sizeof(PageDirectoryEntry);
            var totalPageBytes = pageCount * MeshletPageConstants.PAGE_SIZE;
            var totalBytes = sizeof(MeshContentHeader) + pageDirBytes + totalPageBytes;

            var pMem = (byte*)NativeMemory.AllocZeroed((nuint)totalBytes);
            var header = (MeshContentHeader*)pMem;
            header->magic = MeshContentHeader.MAGIC;
            header->version = MeshContentHeader.VERSION;
            header->meshletCount = 1;
            header->meshletGroupCount = 1;
            header->meshletHierarchyNodeCount = 1;
            header->pageCount = pageCount;
            header->rootPageCount = 1;
            header->rootMeshletCount = 1;
            header->pageDirectoryOffset = sizeof(MeshContentHeader);
            header->pageDirectorySize = pageDirBytes;
            header->rootPageOffset = sizeof(MeshContentHeader) + pageDirBytes;
            header->rootPageSize = MeshletPageConstants.PAGE_SIZE;
            header->bulkPagesOffset = header->rootPageOffset + MeshletPageConstants.PAGE_SIZE;
            header->bulkPagesSize = (pageCount - 1L) * MeshletPageConstants.PAGE_SIZE;

            var pDirs = (PageDirectoryEntry*)(pMem + header->pageDirectoryOffset);
            for (var p = 0; p < pageCount; p++)
            {
                var pageOffset = header->rootPageOffset + (long)p * MeshletPageConstants.PAGE_SIZE;
                pMem[pageOffset] = (byte)(0x10 + p);
                pDirs[p] = new PageDirectoryEntry
                {
                    fileOffset = (ulong)pageOffset,
                    compressedSize = MeshletPageConstants.PAGE_SIZE,
                    uncompressedSize = MeshletPageConstants.PAGE_SIZE,
                    lodLevel = p < pageLodLevels.Length ? pageLodLevels[p] : (byte)0,
                    compressionMethod = PageCompressionMethod.None,
                };
            }

            var meshEntry = new MeshAssetEntry(AssetManager, Engine.ResourceDatabase, ResourceManager, Guid.NewGuid(), Array.Empty<Guid>(), name);
            var payload = AssetPayload.FromMappedMemory(pMem, totalBytes);
            Assert.IsTrue(meshEntry.OnLoadContent(ref payload).IsSuccess);

            var rootPageSpan = new ReadOnlySpan<byte>(pMem + header->rootPageOffset, MeshletPageConstants.PAGE_SIZE);
            var baseOffset = Manager.RegisterMesh(meshEntry, (uint)pageCount, rootPageSpan);
            return (meshEntry, (nint)pMem, baseOffset);
        }

        public RenderContext CreateContext(int frameIndex)
        {
            return new RenderContext
            {
                FrameScheduler = Scheduler,
                CopyCommandAllocator = CopyAllocator,
                GraphicsCommandAllocator = GraphicsAllocator,
                ResourceManager = ResourceManager,
                ResourceDatabase = Engine.ResourceDatabase,
                ResourceAllocator = Engine.ResourceAllocator,
                PipelineLibrary = Engine.PipelineLibrary,
                SwapChainManager = null!,
                ShaderLibrary = ShaderLibrary,
                FrameIndex = frameIndex,
                FrameBufferCount = 2,
            };
        }

        public void StepFrame(int frameIndex)
        {
            var ctx = CreateContext(frameIndex);
            var prelude = Scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            prelude.Begin(GraphicsAllocator);
            Manager.Update(in ctx, prelude);
            prelude.End();
            Scheduler.Submit(prelude);
            Scheduler.Flush();

            if (Engine is MockingGraphicsEngine mock)
            {
                for (var i = 0; i < mock.AcquiredCommandBuffers.Count; i++)
                {
                    var cb = mock.AcquiredCommandBuffers[i];
                    if (cb.Type == CommandBufferType.Copy && !RecordedCopyBuffers.Contains(cb))
                    {
                        RecordedCopyBuffers.Add(cb);
                    }
                }
            }
        }

        public void Dispose()
        {
            ResourceManager.BeginFrame(999);
            AssetManager.Dispose();
            ResourceManager.Dispose();
            ShaderLibrary.Dispose();
            JobScheduler.Dispose();
            GraphicsAllocator.Dispose();
            CopyAllocator.Dispose();
            Scheduler.Dispose();
            ContentProvider.Dispose();
            Engine.Dispose();
            MockingCommandQueue.GlobalRecordedOps.Clear();
        }
    }

    [TestMethod]
    public void Test_AsyncCopyQueueUpload_DefersResidencyUntilCopyComplete()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 8, maxPagesPerFrame: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "AsyncMesh");
        try
        {
            // Frame 0 uploads pinned Root Page 0 on preludeCmd and initializes GPUPageTable.
            harness.StepFrame(0);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset));
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 1));
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            // Request streaming pages 1 and 2.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2 });

            // Frame 1 decodes into persistent upload ring and submits CopyBuffer batch on CopyQueue.
            // Residency MUST remain false until CopyQueue finishes!
            harness.StepFrame(1);
            Assert.AreEqual(2, harness.Manager.InFlightBatchCount);
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Page 1 must not become resident before CopyQueue completes.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2), "Page 2 must not become resident before CopyQueue completes.");
            Assert.IsNotEmpty(harness.RecordedCopyBuffers, "Streaming batch should have been submitted on CopyQueue.");

            // Frame 2 observes CopyQueue completion and promotes pages 1 and 2 cleanly.
            harness.StepFrame(2);
            Assert.AreEqual(0, harness.Manager.InFlightBatchCount);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1));
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            var uploaded = new List<Handle<Mesh>>();
            harness.Manager.ConsumeUploadedMeshes(uploaded);
            Assert.Contains(meshEntry.MeshHandle, uploaded);
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_LruEviction_RespectsFrameQuarantineAndFlushesDirtyRange()
    {
        using var mockEngine = new MockingGraphicsEngine();
        // Pool has 3 slots total: 1 pinned Root Page 0 + 2 free slots for pages 1 and 2.
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 3, maxPagesPerFrame: 2, frameBufferCount: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "LruMesh");
        try
        {
            harness.StepFrame(0); // Root Page 0 resident (_currentFrame=1)

            // Stream pages 1 and 2 (fills all 2 unpinned pool slots).
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2 });
            harness.StepFrame(1); // Copy submitted (_currentFrame=2)
            harness.StepFrame(2); // Finalized (_currentFrame=3, pages 1 & 2 lastUsedFrame = 3)
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1));
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            // Frame 3 (_currentFrame=4): lastUsedFrame(3) + quarantine(2) = 5 >= 4 -> cannot evict yet!
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(3);
            Assert.AreEqual(0, harness.Manager.InFlightBatchCount, "Slots inside frame quarantine must not be evicted.");

            // Refresh ONLY page 1 on Frame 3's post-step (_currentFrame=4 -> lastUsedFrame=4), then step Frame 4 (_currentFrame=5).
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1 });
            harness.StepFrame(4); // _currentFrame = 5 (3+2 >= 5 still quarantined)

            // Frame 5 (_currentFrame=6): page 2 (lastUsed=3, 3+2 < 6) is eligible for eviction, while page 1 (lastUsed=4, 4+2 >= 6) is protected!
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(5);

            // Eviction MUST immediately clear page 2 in GPUPageTable while page 1 stays resident!
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Hot page 1 must be spared by LRU + quarantine.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2), "Cold page 2 should be evicted immediately in GPUPageTable.");
            Assert.AreEqual(1, harness.Manager.InFlightBatchCount);

            // Frame 6 completes page 3's CopyQueue upload and sets page 3 resident.
            harness.StepFrame(6);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 3));
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    [SupportedOSPlatform("windows10.0.19041.0")]
    public void Test_D3D12DebugLayer_AsyncCopyQueuePagePoolUpload()
    {
        var desc = new GraphicsEngineDesc { PreferredAdapterLuid = null, PipelineLibraryPath = null };
        using var d3dEngine = D3D12GraphicsEngineFactory.Create(desc, enableDebugLayer: true);
        using var harness = new MeshletHarness(d3dEngine, pagePoolSlots: 8, maxPagesPerFrame: 2, frameBufferCount: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "D3D12AsyncMesh");
        try
        {
            harness.StepFrame(0);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2, baseOffset + 3 });

            // Pump several frames through CopyQueue -> IsComplete -> GraphicsQueue barrier + GPUPageTable flush under D3D12 Debug Layer.
            for (var f = 1; f <= 8; f++)
            {
                harness.StepFrame(f);
                Thread.Sleep(5);
            }

            Assert.IsNull(d3dEngine.Device.GetDeviceRemovedReason());
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1));
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 2));
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 3));
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_SteadyState_EnqueueAndUpdate_ZeroManagedAllocations()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 8, maxPagesPerFrame: 2, frameBufferCount: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "ZeroAllocMesh");
        try
        {
            harness.StepFrame(0);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2 });
            Span<uint> warmupReq = stackalloc uint[] { baseOffset + 1 };
            for (var warmup = 1; warmup <= 4; warmup++)
            {
                harness.Manager.EnqueueRequests(warmupReq);
                harness.StepFrame(warmup);
            }

            var ctx = harness.CreateContext(5);
            var prelude = harness.Scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            prelude.Begin(harness.GraphicsAllocator);

            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2 });
            harness.Manager.ApplyResidencyTouches(stackalloc uint[] { 0xFu });
            harness.Manager.Update(in ctx, prelude);
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();

            prelude.End();
            harness.Scheduler.Submit(prelude);
            harness.Scheduler.Flush();

            Assert.AreEqual(0L, allocAfter - allocBefore, "Steady-state EnqueueRequests + Update must perform zero managed allocations.");
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_RequestPriority_CoarseLodAndActiveFramesStreamFirst()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 8, maxPagesPerFrame: 1, frameBufferCount: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(5, "PriorityMesh", stackalloc byte[] { 3, 0, 0, 2, 0 });
        try
        {
            // Frame 0: queue Page 1 (occupies the 1-page CopyQueue batch) and Page 2 (LOD 0, becomes stale at lastRequestedFrame=0).
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2 });
            harness.StepFrame(0); // Finalizes nothing, schedules Page 1.

            // Queue Page 4 (LOD 0) before Page 3 (LOD 2) at _currentFrame=1.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 4, baseOffset + 3 });
            harness.StepFrame(1); // Completes Page 1, must pick active coarse LOD 2 Page 3 over Page 4 and stale Page 2.

            // Keep Page 4 active at _currentFrame=2 while Page 2 stays stale at frame 0.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 4 });
            harness.StepFrame(2); // Completes Page 3, must pick active Page 4 over stale Page 2.
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 3), "Active coarse LOD 2 page should stream before LOD 0 pages.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 4));
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            harness.StepFrame(3); // Completes Page 4, schedules stale Page 2 last.
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 4), "Active page should stream before stale page.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            harness.StepFrame(4); // Completes stale Page 2.
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 2));
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_ResidencyTouchBitmask_RefreshesLruAndSparesHotSlot()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 3, maxPagesPerFrame: 2, frameBufferCount: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "TouchLruMesh");
        try
        {
            harness.StepFrame(0); // Root Page 0 pinned (_currentFrame=1)
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1, baseOffset + 2 });
            harness.StepFrame(1); // Submits Pages 1 & 2 (_currentFrame=2)
            harness.StepFrame(2); // Finalizes Pages 1 & 2 (_currentFrame=3, both lastUsedFrame=3)

            var slot1 = harness.Manager.PageTable.GetPhysicalSlot(baseOffset + 1);
            var slot2 = harness.Manager.PageTable.GetPhysicalSlot(baseOffset + 2);
            Assert.AreNotEqual(GPUPageTable.PAGE_NOT_RESIDENT, slot1);
            Assert.AreNotEqual(GPUPageTable.PAGE_NOT_RESIDENT, slot2);

            // Advance to _currentFrame=4, then simulate GPU residency touch bitmask marking ONLY slot1 as visible.
            harness.StepFrame(3);
            harness.Manager.ApplyResidencyTouches(stackalloc uint[] { 1u << (int)slot1 });
            harness.StepFrame(4); // _currentFrame=5

            // Request Page 3 on Frame 5 (_currentFrame=6): slot2 (lastUsed=3) is evicted while GPU-touched slot1 (lastUsed=4) survives!
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(5);

            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Resident slot touched by GPU bitmask must survive LRU eviction.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2), "Untouched resident slot should be evicted first.");
            Assert.AreEqual(1, harness.Manager.InFlightBatchCount);

            // Verify RecordReadbackCopy executes cleanly without errors and submits CopyBuffer ops for both requests and residency touch bitmask.
            var postCmd = harness.Scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            postCmd.Begin(harness.GraphicsAllocator);
            harness.Manager.RecordReadbackCopy(postCmd, 6);
            postCmd.End();
            var recordedCopies = ((MockingCommandBuffer)postCmd).CopyCallCount;
            harness.Scheduler.Submit(postCmd);
            harness.Scheduler.Flush();

            Assert.AreEqual(2, recordedCopies, "RecordReadbackCopy should copy both the streaming requests buffer and the GPU residency touch bitmask buffer.");
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_DeduplicatedPage_DefersUntilParentResidentAndEnqueuesMissingParent()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 8, maxPagesPerFrame: 2, frameBufferCount: 2);

        // Build a synthetic 3-page mesh where page 2 is a deduplicated disk page depending on parent page 1.
        const int pageCount = 3;
        var pageDirBytes = pageCount * sizeof(PageDirectoryEntry);
        var totalPageBytes = pageCount * MeshletPageConstants.PAGE_SIZE;
        var totalBytes = sizeof(MeshContentHeader) + pageDirBytes + totalPageBytes;

        var pMem = (byte*)NativeMemory.AllocZeroed((nuint)totalBytes);
        var header = (MeshContentHeader*)pMem;
        header->magic = MeshContentHeader.MAGIC;
        header->version = MeshContentHeader.VERSION;
        header->meshletCount = 3;
        header->meshletGroupCount = 3;
        header->meshletHierarchyNodeCount = 1;
        header->pageCount = pageCount;
        header->rootPageCount = 1;
        header->rootMeshletCount = 1;
        header->pageDirectoryOffset = sizeof(MeshContentHeader);
        header->pageDirectorySize = pageDirBytes;
        header->rootPageOffset = sizeof(MeshContentHeader) + pageDirBytes;
        header->rootPageSize = MeshletPageConstants.PAGE_SIZE;
        header->bulkPagesOffset = header->rootPageOffset + MeshletPageConstants.PAGE_SIZE;
        header->bulkPagesSize = (pageCount - 1L) * MeshletPageConstants.PAGE_SIZE;

        var pDirs = (PageDirectoryEntry*)(pMem + header->pageDirectoryOffset);
        // Page 0: root (raw)
        pDirs[0] = new PageDirectoryEntry
        {
            fileOffset = (ulong)header->rootPageOffset,
            compressedSize = MeshletPageConstants.PAGE_SIZE,
            uncompressedSize = MeshletPageConstants.PAGE_SIZE,
            memoryPageSize = MeshletPageConstants.PAGE_SIZE,
            lodLevel = 2,
            isRootPage = 1,
            compressionMethod = PageCompressionMethod.None,
            flags = PageFlags.None,
        };
        // Page 1: parent bulk page (raw)
        pDirs[1] = new PageDirectoryEntry
        {
            fileOffset = (ulong)(header->rootPageOffset + MeshletPageConstants.PAGE_SIZE),
            compressedSize = MeshletPageConstants.PAGE_SIZE,
            uncompressedSize = MeshletPageConstants.PAGE_SIZE,
            memoryPageSize = MeshletPageConstants.PAGE_SIZE,
            lodLevel = 1,
            compressionMethod = PageCompressionMethod.None,
            flags = PageFlags.None,
        };
        // Page 2: deduplicated child disk page referencing parent page 1
        var pDisk = pMem + header->rootPageOffset + 2L * MeshletPageConstants.PAGE_SIZE;
        var diskHeader = new DiskPageHeader
        {
            magic = DiskPageHeader.MAGIC,
            meshletCount = 1,
            parentPageCount = 1,
            memoryPageSize = MeshletPageConstants.PAGE_SIZE,
            meshletOffset = (uint)(sizeof(DiskPageHeader) + sizeof(DiskMeshletHeader)),
            parentTableOffset = (uint)(sizeof(DiskPageHeader) + sizeof(DiskMeshletHeader) + sizeof(Meshlet)),
            ctrlOffset = (uint)(sizeof(DiskPageHeader) + sizeof(DiskMeshletHeader) + sizeof(Meshlet) + sizeof(uint)),
        };
        *(DiskPageHeader*)pDisk = diskHeader;
        *(uint*)(pDisk + diskHeader.parentTableOffset) = 1u;
        var diskSize = diskHeader.ctrlOffset + 4u;

        pDirs[2] = new PageDirectoryEntry
        {
            fileOffset = (ulong)(header->rootPageOffset + 2L * MeshletPageConstants.PAGE_SIZE),
            compressedSize = diskSize,
            uncompressedSize = diskSize,
            memoryPageSize = MeshletPageConstants.PAGE_SIZE,
            meshletStartIndex = 2,
            meshletCount = 1,
            lodLevel = 0,
            compressionMethod = PageCompressionMethod.None,
            flags = PageFlags.Deduplicated,
            parentPageCount = 1,
        };

        var meshEntry = new MeshAssetEntry(harness.AssetManager, mockEngine.ResourceDatabase, harness.ResourceManager, Guid.NewGuid(), Array.Empty<Guid>(), "DedupDepMesh");
        var payload = AssetPayload.FromMappedMemory(pMem, totalBytes);
        Assert.IsTrue(meshEntry.OnLoadContent(ref payload).IsSuccess);
        var baseOffset = harness.Manager.RegisterMesh(meshEntry, pageCount, new ReadOnlySpan<byte>(pMem + header->rootPageOffset, MeshletPageConstants.PAGE_SIZE));

        // Give streaming manager a valid dummy compute shader handle so dedup path executes parent checks.
        var shaderHandle = harness.ResourceManager.CreateComputeShader(null);
        harness.Manager.SetTranscodeShaderForTesting(shaderHandle);

        try
        {
            harness.StepFrame(0);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset));

            // Request ONLY child page 2 while parent page 1 is NOT resident.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(1);

            // Child page 2 MUST stay non-resident and parent page 1 MUST have been auto-enqueued (and cached).
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2), "Child page must wait for missing parent page.");
            Assert.IsTrue(meshEntry.TryGetCachedPageParentIndices(2, out var cachedParents));
            CollectionAssert.AreEqual(new uint[] { 1u }, cachedParents.ToArray());

            // Next frame picks up auto-enqueued parent page 1 on CopyQueue.
            harness.StepFrame(2);
            Assert.IsGreaterThanOrEqualTo(1, harness.Manager.InFlightBatchCount, "Missing parent page 1 should be scheduled automatically.");
        }
        finally
        {
            harness.ResourceManager.ReleaseComputeShader(shaderHandle);
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            meshEntry.DisposeParentIndexCache();
            NativeMemory.Free(pMem);
        }
    }

    [TestMethod]
    public void Test_GPUPageTable_FreePageRange_CoalescesAndReuses()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var table = new GPUPageTable(mockEngine.ResourceAllocator, mockEngine.ResourceDatabase, initialCapacity: 1024);

        var r0 = table.AllocatePageRange(4);
        var r1 = table.AllocatePageRange(6);
        var r2 = table.AllocatePageRange(4);
        Assert.AreEqual(0u, r0);
        Assert.AreEqual(4u, r1);
        Assert.AreEqual(10u, r2);
        Assert.AreEqual(14u, table.AllocatedPages);

        table.SetPageResidency(r1, 42u);
        Assert.IsTrue(table.IsPageResident(r1));

        table.FreePageRange(r1, 6);
        Assert.IsFalse(table.IsPageResident(r1));
        Assert.AreEqual(14u, table.AllocatedPages);

        // Reuse freed middle range (first-fit split).
        var reused = table.AllocatePageRange(4);
        Assert.AreEqual(4u, reused);

        // Free trailing range r2 -> coalesces with the split remainder (8..10) and shrinks high-water mark to 8.
        table.FreePageRange(r2, 4u);
        Assert.AreEqual(8u, table.AllocatedPages);

        // Free r0 and reused -> table shrinks all the way back to 0.
        table.FreePageRange(reused, 4u);
        table.FreePageRange(r0, 4u);
        Assert.AreEqual(0u, table.AllocatedPages);
    }

    [TestMethod]
    public void Test_MeshletStreamingManager_RebindAndUnregister_FreesPageRangeAndPreservesSortedLookup()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 16, maxPagesPerFrame: 2);

        var rootData = new byte[MeshletPageConstants.PAGE_SIZE];
        var meshA = new MeshAssetEntry(harness.AssetManager, mockEngine.ResourceDatabase, harness.ResourceManager, Guid.NewGuid(), Array.Empty<Guid>(), "MeshA");
        var meshB = new MeshAssetEntry(harness.AssetManager, mockEngine.ResourceDatabase, harness.ResourceManager, Guid.NewGuid(), Array.Empty<Guid>(), "MeshB");
        var meshAStaging = new MeshAssetEntry(harness.AssetManager, mockEngine.ResourceDatabase, harness.ResourceManager, meshA.AssetId, Array.Empty<Guid>(), "MeshA_Staging");

        var baseA = harness.Manager.RegisterMesh(meshA, 4, rootData);
        var baseB = harness.Manager.RegisterMesh(meshB, 4, rootData);
        Assert.AreEqual(0u, baseA);
        Assert.AreEqual(4u, baseB);

        // Queue a stale request for meshA and unregister it; range 0..4 should be freed and pending request cleared.
        harness.Manager.EnqueueRequests(stackalloc uint[] { baseA + 1 });
        Assert.AreEqual(1, harness.Manager.PendingRequestCount);
        harness.Manager.UnregisterMesh(baseA);
        Assert.AreEqual(0, harness.Manager.PendingRequestCount);

        // Re-registering a 4-page staging mesh reuses freed range 0..4 and stays sorted before baseB (4..8).
        var baseA2 = harness.Manager.RegisterMesh(meshAStaging, 4, rootData);
        Assert.AreEqual(0u, baseA2);
        harness.Manager.RebindMeshEntry(baseA2, meshA);

        // Binary search lookup for both baseA2 and baseB must succeed.
        harness.Manager.EnqueueRequests(stackalloc uint[] { baseA2 + 2, baseB + 2 });
        Assert.AreEqual(2, harness.Manager.PendingRequestCount);

        harness.Manager.UnregisterMesh(baseA2);
        harness.Manager.UnregisterMesh(baseB);
        Assert.AreEqual(0u, harness.Manager.PageTable.AllocatedPages);

        harness.ResourceManager.ReleaseMesh(meshA.MeshHandle);
        harness.ResourceManager.ReleaseMesh(meshB.MeshHandle);
        harness.ResourceManager.ReleaseMesh(meshAStaging.MeshHandle);
    }

    [TestMethod]
    public void Test_GPUPageTable_FlushUpdates_CoalescesSparseSubRanges()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var scheduler = new FrameScheduler(mockEngine);
        using var gfxAlloc = mockEngine.CreateCommandAllocator(CommandBufferType.Graphics);
        using var resourceManager = new ResourceManager(mockEngine.Device, mockEngine.ResourceAllocator, mockEngine.ResourceDatabase);
        using var table = new GPUPageTable(mockEngine.ResourceAllocator, mockEngine.ResourceDatabase, initialCapacity: 4096);

        // Initial flush initializes the full table.
        table.SetPageResidency(0u, 1u);
        var cmd0 = (MockingCommandBuffer)scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd0.Begin(gfxAlloc);
        table.FlushUpdates(resourceManager, mockEngine.ResourceDatabase, cmd0);
        cmd0.End();
        Assert.HasCount(1, cmd0.RecordedBufferCopies);
        Assert.AreEqual(4096ul * sizeof(uint), cmd0.RecordedBufferCopies[0].numBytes);
        scheduler.Submit(cmd0);
        scheduler.Flush();

        // Sparse update at opposite ends plus one nearby entry within the gap merge threshold (64).
        table.SetPageResidency(10u, 5u);
        table.SetPageResidency(20u, 6u);
        table.SetPageResidency(3000u, 7u);
        var cmd1 = (MockingCommandBuffer)scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd1.Begin(gfxAlloc);
        table.FlushUpdates(resourceManager, mockEngine.ResourceDatabase, cmd1);
        cmd1.End();

        Assert.HasCount(2, cmd1.RecordedBufferCopies, "Nearby dirty pages must coalesce while distant ranges stay separate.");
        Assert.AreEqual(10ul * sizeof(uint), cmd1.RecordedBufferCopies[0].destOffset);
        Assert.AreEqual(11ul * sizeof(uint), cmd1.RecordedBufferCopies[0].numBytes);
        Assert.AreEqual(3000ul * sizeof(uint), cmd1.RecordedBufferCopies[1].destOffset);
        Assert.AreEqual(4ul, cmd1.RecordedBufferCopies[1].numBytes);
        scheduler.Submit(cmd1);
        scheduler.Flush();
    }

    [TestMethod]
    public void Test_MeshletStreamingManager_O1Lru_EvictsOldestUnpinnedAndRespectsTouch()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 3, maxPagesPerFrame: 1, frameBufferCount: 2);
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "LruMesh");
        try
        {
            // Slot 0 pinned by root page 0; fill slots 1 and 2 with pages 1 and 2.
            harness.StepFrame(0);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1 });
            harness.StepFrame(1);
            harness.StepFrame(2); // page 1 resident (older)

            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(3);
            harness.StepFrame(4); // page 2 resident (newer)

            // Touch page 1 so page 2 becomes the true LRU head.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1 });
            harness.StepFrame(5);
            harness.StepFrame(6);
            harness.StepFrame(7);
            harness.StepFrame(8);

            // Request page 3 -> must evict page 2 (LRU), sparing root 0 and touched page 1.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(9);
            harness.StepFrame(10);

            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset), "Root page 0 must remain pinned.");
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Recently touched page 1 must be spared.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2), "Least-recently-used page 2 must be evicted.");
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 3), "New page 3 must be resident.");
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_GPUPageTable_GrowsDynamicallyAndPreservesResidency()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var scheduler = new FrameScheduler(mockEngine);
        using var gfxAlloc = mockEngine.CreateCommandAllocator(CommandBufferType.Graphics);
        using var resourceManager = new ResourceManager(mockEngine.Device, mockEngine.ResourceAllocator, mockEngine.ResourceDatabase);
        using var table = new GPUPageTable(mockEngine.ResourceAllocator, mockEngine.ResourceDatabase, initialCapacity: 1024);

        var firstRange = table.AllocatePageRange(1000u);
        Assert.AreEqual(0u, firstRange);
        table.SetPageResidency(5u, 77u);
        table.SetPageResidency(999u, 88u);

        var cmd0 = (MockingCommandBuffer)scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd0.Begin(gfxAlloc);
        table.FlushUpdates(resourceManager, mockEngine.ResourceDatabase, cmd0);
        cmd0.End();
        scheduler.Submit(cmd0);
        scheduler.Flush();

        var oldBuffer = table.Buffer;
        var secondRange = table.AllocatePageRange(500u); // 1000 + 500 > 1024 => triggers growth
        Assert.AreEqual(1000u, secondRange);
        Assert.IsGreaterThanOrEqualTo(1500u, table.Capacity);
        Assert.AreEqual(77u, table.GetPhysicalSlot(5u));
        Assert.AreEqual(88u, table.GetPhysicalSlot(999u));
        Assert.AreEqual(GPUPageTable.PAGE_NOT_RESIDENT, table.GetPhysicalSlot(1000u));

        var cmd1 = (MockingCommandBuffer)scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd1.Begin(gfxAlloc);
        table.FlushUpdates(resourceManager, mockEngine.ResourceDatabase, cmd1);
        cmd1.End();
        Assert.AreNotEqual(oldBuffer, table.Buffer, "Resized page table must swap to a larger GPU buffer.");
        Assert.HasCount(1, cmd1.RecordedBufferCopies);
        Assert.AreEqual((ulong)table.Capacity * sizeof(uint), cmd1.RecordedBufferCopies[0].numBytes);
        scheduler.Submit(cmd1);
        scheduler.Flush();
    }

    [TestMethod]
    public void Test_GPUPagePool_ReservedBuffer_GrowsLazilyInHeapChunks()
    {
        using var mockEngine = new MockingGraphicsEngine();
        var mockCopyQueue = (MockingCommandQueue)mockEngine.Device.CopyQueue;
        mockCopyQueue.RecordedBufferTileMappings.Clear();

        using var pool = new GPUPagePool(mockEngine.ResourceAllocator, mockEngine.ResourceDatabase, slotCount: GPUPagePool.PAGES_PER_HEAP * 2u, copyQueue: mockCopyQueue, enableReservedBuffer: true);

        Assert.IsTrue(pool.IsReserved);
        Assert.AreEqual(1u, pool.AllocatedHeapCount);
        Assert.AreEqual(GPUPagePool.PAGES_PER_HEAP, pool.ActiveSlotCount);
        Assert.HasCount(1, mockCopyQueue.RecordedBufferTileMappings);
        Assert.AreEqual(GPUPagePool.PAGES_PER_HEAP * 2u, mockCopyQueue.RecordedBufferTileMappings[0].updates[0].TileCount);

        for (var i = 0u; i < GPUPagePool.PAGES_PER_HEAP; i++)
        {
            Assert.IsTrue(pool.TryAllocateSlot(out _));
        }

        Assert.AreEqual(1u, pool.AllocatedHeapCount, "Second heap must not be committed before the first heap fills.");
        Assert.IsTrue(pool.TryAllocateSlot(out var overflowSlot));
        Assert.AreEqual(2u, pool.AllocatedHeapCount);
        Assert.AreEqual(GPUPagePool.PAGES_PER_HEAP * 2u, pool.ActiveSlotCount);
        Assert.IsGreaterThanOrEqualTo(GPUPagePool.PAGES_PER_HEAP, overflowSlot);
        Assert.HasCount(2, mockCopyQueue.RecordedBufferTileMappings);
        Assert.AreEqual(GPUPagePool.PAGES_PER_HEAP * 2u, mockCopyQueue.RecordedBufferTileMappings[1].updates[0].TileX);
    }

    [TestMethod]
    public void Test_MeshletStreamingManager_PressureGuard_ThrottlesLod0AndDecaysBias()
    {
        using var mockEngine = new MockingGraphicsEngine();
        // Pool of 3 slots: slot 0 pinned root, slots 1..2 hold only 2 streaming pages.
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 3, maxPagesPerFrame: 1, frameBufferCount: 1);
        Span<byte> lods = stackalloc byte[] { 2, 1, 1, 0, 0 };
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(5, "PressureMesh", lods);
        try
        {
            harness.StepFrame(0);
            // Fill slots 1 and 2 with pages 1 and 2.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1 });
            harness.StepFrame(1);
            harness.StepFrame(2);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(3);
            harness.StepFrame(4);

            // Trigger 2 consecutive active evictions (frame 5 evicts page 1, frame 6 finalizes page 3 and immediately evicts page 2).
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(5);
            Assert.IsGreaterThanOrEqualTo(1u, harness.Manager.LastFrameActiveEvictions);
            Assert.IsFalse(harness.Manager.IsUnderOversubscriptionPressure, "Single pressure frame should not trigger throttling yet.");

            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 4 });
            harness.StepFrame(6); // finalizes page 3 and schedules page 4
            Assert.IsTrue(harness.Manager.IsUnderOversubscriptionPressure, "Sustained active eviction must engage pressure guard.");
            Assert.IsGreaterThan(0.0f, harness.Manager.DynamicLodErrorBias);
            var peakBias = harness.Manager.DynamicLodErrorBias;

            // With only a LOD 0 request queued under pressure, scheduling skips it and bias decays cleanly.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(7); // finalizes page 4; throttles LOD 0 request for page 3
            Assert.AreEqual(0, harness.Manager.InFlightBatchCount, "LOD 0 request must be throttled while under pressure.");
            Assert.IsLessThan(peakBias, harness.Manager.DynamicLodErrorBias);

            for (var f = 8; f < 14; f++)
            {
                harness.StepFrame(f);
            }

            Assert.AreEqual(0.0f, harness.Manager.DynamicLodErrorBias);
            Assert.IsFalse(harness.Manager.IsUnderOversubscriptionPressure);
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_RegisterMesh_UnpinnedRoot_UsesZeroPoolSlots()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 4, maxPagesPerFrame: 2);
        var meshEntry = new MeshAssetEntry(harness.AssetManager, mockEngine.ResourceDatabase, harness.ResourceManager, Guid.NewGuid(), Array.Empty<Guid>(), "UnpinnedRootMesh");
        try
        {
            var baseOffset = harness.Manager.RegisterMesh(meshEntry, 4u, ReadOnlySpan<byte>.Empty, pinRootInPool: false);
            Assert.AreEqual(0u, harness.Manager.PagePool.AllocatedCount, "Root Page 0 in Mesh_Buffer must not consume a GPUPagePool slot.");
            Assert.AreEqual(MeshletPageConstants.ROOT_PAGE_IN_MESH_BUFFER, harness.Manager.PageTable.GetPhysicalSlot(baseOffset));
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset));
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 1u));

            harness.Manager.UnregisterMesh(baseOffset);
            Assert.AreEqual(0u, harness.Manager.PagePool.AllocatedCount);
            Assert.AreEqual(GPUPageTable.PAGE_NOT_RESIDENT, harness.Manager.PageTable.GetPhysicalSlot(baseOffset));
        }
        finally
        {
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
        }
    }

    [TestMethod]
    public void Test_MeshletStreamingManager_ShadowRequestPriority_CameraPreemptsAndUpgrades()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 8, maxPagesPerFrame: 1, frameBufferCount: 1);
        Span<byte> lods = stackalloc byte[] { 3, 2, 1, 2 };
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "ShadowPriorityMesh", lods);
        try
        {
            // Camera requests LOD1 page 2 first, then shadow requests higher-LOD page 1 on a newer frame.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(0);
            Assert.AreEqual(1, harness.Manager.InFlightBatchCount);
            harness.StepFrame(1);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            // Queue two shadow requests (page 1 LOD2, page 3 LOD2), then upgrade page 3 to camera priority.
            harness.Manager.EnqueueRequests(stackalloc uint[] { (baseOffset + 1) | MeshletStreamingManager.SHADOW_REQUEST_FLAG, (baseOffset + 3) | MeshletStreamingManager.SHADOW_REQUEST_FLAG });
            Assert.AreEqual(2, harness.Manager.PendingRequestCount);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            Assert.AreEqual(2, harness.Manager.PendingRequestCount, "Upgrading a pending shadow request to camera priority must not duplicate it.");

            harness.StepFrame(2);
            harness.StepFrame(3);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 3), "Upgraded camera request must preempt the remaining shadow request.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 1));

            harness.StepFrame(4);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Shadow request must still stream once camera requests drain.");
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_MeshletStreamingManager_PressureGuard_ThrottlesShadowRequests()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 3, maxPagesPerFrame: 1, frameBufferCount: 1);
        Span<byte> lods = stackalloc byte[] { 3, 2, 2, 2, 2 };
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(5, "ShadowPressureMesh", lods);
        try
        {
            harness.StepFrame(0);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1 });
            harness.StepFrame(1);
            harness.StepFrame(2);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(3);
            harness.StepFrame(4);

            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(5);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 4 });
            harness.StepFrame(6);
            Assert.IsTrue(harness.Manager.IsUnderOversubscriptionPressure);

            // Non-LOD0 shadow request must still be throttled while under oversubscription pressure.
            harness.Manager.EnqueueRequests(stackalloc uint[] { (baseOffset + 1) | MeshletStreamingManager.SHADOW_REQUEST_FLAG });
            harness.StepFrame(7);
            Assert.AreEqual(0, harness.Manager.InFlightBatchCount, "Shadow request must be throttled while under pressure.");
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }

    [TestMethod]
    public void Test_MeshletStreamingManager_ParentPageEvictionProtection_EvictsChildBeforeParent()
    {
        using var mockEngine = new MockingGraphicsEngine();
        // Pool of 3 slots: slot 0 pinned root, slots 1..2 hold parent page 1 and child page 2.
        using var harness = new MeshletHarness(mockEngine, pagePoolSlots: 3, maxPagesPerFrame: 1, frameBufferCount: 1);
        Span<byte> lods = stackalloc byte[] { 2, 1, 0, 1 };
        var (meshEntry, pMem, baseOffset) = harness.CreateAndRegisterSyntheticMesh(4, "ParentProtectMesh", lods);
        try
        {
            harness.StepFrame(0);
            // Install older parent page 1 first, then newer child page 2.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 1 });
            harness.StepFrame(1);
            harness.StepFrame(2);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(3);
            harness.StepFrame(4);

            var parentSlot = harness.Manager.PageTable.GetPhysicalSlot(baseOffset + 1);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1));
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 2));

            // Record parent dependency: page 2 depends on page 1.
            Span<uint> parentPages = stackalloc uint[] { 1u };
            meshEntry.CachePageParentIndices(2u, parentPages);
            harness.Manager.RetainParentReferences(baseOffset, parentPages);
            Assert.AreEqual(1u, harness.Manager.GetSlotResidentChildCount(parentSlot));

            // Touching parent while it has a resident child must not re-add it to the evictable LRU head.
            harness.Manager.ApplyResidencyTouches(stackalloc uint[] { 1u << (int)parentSlot });
            Assert.AreEqual(1u, harness.Manager.GetSlotResidentChildCount(parentSlot));

            // Advance past quarantine so child page 2 is eligible for eviction.
            harness.StepFrame(5);
            // Requesting page 3 must evict child page 2 instead of older parent page 1.
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 3 });
            harness.StepFrame(6);
            Assert.IsTrue(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Parent page with resident child must not be evicted.");
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 2), "Leaf child page must be evicted before its parent.");
            Assert.AreEqual(0u, harness.Manager.GetSlotResidentChildCount(parentSlot), "Evicting the child must decrement parent refcount back to 0.");

            // Wait past quarantine and confirm parent page 1 is now evictable again.
            harness.StepFrame(7); // finalizes page 3
            harness.StepFrame(8);
            harness.Manager.EnqueueRequests(stackalloc uint[] { baseOffset + 2 });
            harness.StepFrame(9);
            Assert.IsFalse(harness.Manager.PageTable.IsPageResident(baseOffset + 1), "Parent page must become evictable again once all children are evicted.");
        }
        finally
        {
            harness.Manager.UnregisterMesh(baseOffset);
            meshEntry.DisposeParentIndexCache();
            harness.ResourceManager.ReleaseMesh(meshEntry.MeshHandle);
            NativeMemory.Free((void*)pMem);
        }
    }
}
#endif
