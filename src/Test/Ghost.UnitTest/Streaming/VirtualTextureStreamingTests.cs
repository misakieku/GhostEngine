#if GHOST_UNITTEST
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
#endif

namespace Ghost.UnitTest.Streaming;

#if GHOST_UNITTEST
[TestClass]
[DoNotParallelize]
public unsafe class VirtualTextureStreamingTests
{
    private sealed class VtTestHarness : IDisposable
    {
        public MockingGraphicsEngine Engine { get; }
        public FrameScheduler Scheduler { get; }
        public ICommandAllocator CopyAllocator { get; }
        public ICommandAllocator GraphicsAllocator { get; }
        public ResourceManager ResourceManager { get; }
        public ShaderLibrary ShaderLibrary { get; }
        public VirtualTextureStreamingManager Manager { get; }
        public MockingCommandQueue CopyQueue => (MockingCommandQueue)Engine.Device.CopyQueue;
        public List<MockingCommandBuffer> RecordedCopyBuffers { get; } = new();

        public VtTestHarness(uint tilePoolSlots = 64, int maxTilesPerFrame = 4, int maxResolvesPerFrame = 16, uint frameBufferCount = 2, bool enableSamplerFeedback = false)
        {
            MockingCommandQueue.GlobalRecordedOps.Clear();
            Engine = new MockingGraphicsEngine();
            if (enableSamplerFeedback && Engine.Device is MockingRenderDevice mockDev)
            {
                mockDev.DeviceFeture = new DeviceFetureSupport { SupportedFeatures = FeatureSupport.SamplerFeedback, SamplerFeedbackTier = SamplerFeedbackTier.Tier1_0 };
            }
            Scheduler = new FrameScheduler(Engine);
            CopyAllocator = Engine.CreateCommandAllocator(CommandBufferType.Copy);
            GraphicsAllocator = Engine.CreateCommandAllocator(CommandBufferType.Graphics);
            ShaderLibrary = new ShaderLibrary(null, Engine.PipelineLibrary, null);
            ResourceManager = new ResourceManager(Engine.Device, Engine.ResourceAllocator, Engine.ResourceDatabase);
            Manager = new VirtualTextureStreamingManager(Engine.Device, Engine.ResourceAllocator, Engine.ResourceDatabase, frameBufferCount, tilePoolSlots, maxTilesPerFrame, maxResolvesPerFrame);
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

            for (var i = 0; i < Engine.AcquiredCommandBuffers.Count; i++)
            {
                var cb = Engine.AcquiredCommandBuffers[i];
                if (cb.Type == CommandBufferType.Copy && !RecordedCopyBuffers.Contains(cb))
                {
                    RecordedCopyBuffers.Add(cb);
                }
            }
        }

        public (uint vtId, Handle<GPUTexture> tex, uint srvIndex, nint payloadPtr) RegisterSyntheticTexture(uint width, uint height, string name, bool makeTilesUniform = false, UInt128 uniformBlock = default)
        {
            const uint dxgiBc7 = 98u;
            const uint tileW = 256u;
            const uint tileH = 256u;
            const uint bytesPerBlock = 16u;

            var mipLevels = 1u + (uint)Math.Log2(Math.Max(width, height));
            var texDesc = new TextureDesc
            {
                Width = width,
                Height = height,
                MipLevels = mipLevels,
                Slice = 1u,
                Format = TextureFormat.BC7_UNorm,
                Dimension = TextureDimension.Texture2D,
                Usage = TextureUsage.ShaderResource,
            };

            var emptyHandle = Engine.ResourceDatabase.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: true), name);
            var tempHandle = Engine.ResourceAllocator.CreateReservedTexture(in texDesc, out var tilingInfo, $"{name}_Reserved");
            var finalHandle = Engine.ResourceDatabase.Replace(emptyHandle, tempHandle.AsResource()).AsTexture();

            var standardMipCount = 0u;
            for (var m = 0u; m < mipLevels; m++)
            {
                var mw = Math.Max(1u, width >> (int)m);
                var mh = Math.Max(1u, height >> (int)m);
                if (mw >= tileW && mh >= tileH)
                {
                    standardMipCount++;
                }
                else
                {
                    break;
                }
            }

            var mipInfos = new UnsafeArray<VirtualTextureMipInfo>((int)standardMipCount, AllocationHandle.Persistent);
            var totalTiles = 0u;
            for (var m = 0u; m < standardMipCount; m++)
            {
                var mw = Math.Max(1u, width >> (int)m);
                var mh = Math.Max(1u, height >> (int)m);
                var tx = Math.Max(1u, (mw + tileW - 1u) / tileW);
                var ty = Math.Max(1u, (mh + tileH - 1u) / tileH);
                mipInfos[(int)m] = new VirtualTextureMipInfo { tilesX = tx, tilesY = ty, firstTileIndex = totalTiles };
                totalTiles += tx * ty;
            }

            var tileEntries = new UnsafeArray<VirtualTextureTileEntry>((int)totalTiles, AllocationHandle.Persistent, AllocationOption.Clear);
            byte* pBase = null;
            if (!makeTilesUniform)
            {
                // Allocate one shared 64 KB raw tile buffer so each non-uniform tile decodes cleanly via None compression.
                pBase = (byte*)System.Runtime.InteropServices.NativeMemory.AllocZeroed(VirtualTextureConstants.TILE_SIZE_BYTES);
                pBase[0] = 0xAA;
                for (var i = 0u; i < totalTiles; i++)
                {
                    tileEntries[(int)i] = new VirtualTextureTileEntry
                    {
                        dataOffset = 0ul,
                        compressedSize = VirtualTextureConstants.TILE_SIZE_BYTES,
                        compressionMethod = VirtualTextureCompressionMethod.None,
                    };
                }
            }
            else
            {
                for (var i = 0u; i < totalTiles; i++)
                {
                    var entry = new VirtualTextureTileEntry
                    {
                        compressionMethod = VirtualTextureCompressionMethod.UniformBlock,
                    };
                    *(UInt128*)entry.uniformBlock = uniformBlock;
                    tileEntries[(int)i] = entry;
                }
            }

            var texHeader = new TextureContentHeader
            {
                version = TextureContentHeader.TILED_VERSION,
                width = width,
                height = height,
                mipLevels = mipLevels,
                dimension = TextureDimension.Texture2D,
            };

            var vtHeader = new VirtualTextureHeader
            {
                dxgiFormat = dxgiBc7,
                arraySize = 1u,
                tileWidthInTexels = tileW,
                tileHeightInTexels = tileH,
                bytesPerBlock = bytesPerBlock,
                standardMipCount = standardMipCount,
                tailMipCount = mipLevels - standardMipCount,
                totalTileCount = totalTiles,
            };

            Assert.IsTrue(Manager.TryMapPackedMipTail(finalHandle, in tilingInfo, standardMipCount, 1u, out var tailSlots));

            var graphicsCmd = Scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            graphicsCmd.Begin(GraphicsAllocator);
            var vtId = Manager.RegisterVirtualTexture(ResourceManager, finalHandle, in texHeader, in vtHeader, pBase, mipInfos, tileEntries, tailSlots, graphicsCmd, name);
            graphicsCmd.End();
            Scheduler.Submit(graphicsCmd);
            Scheduler.Flush();

            var srvIndex = Engine.ResourceDatabase.GetBindlessIndex(finalHandle.AsResource());
            return (vtId, finalHandle, srvIndex, (nint)pBase);
        }

        public void Dispose()
        {
            Manager.Dispose();
            ResourceManager.Dispose();
            ShaderLibrary.Dispose();
            GraphicsAllocator.Dispose();
            CopyAllocator.Dispose();
            Scheduler.Dispose();
            Engine.Dispose();
            MockingCommandQueue.GlobalRecordedOps.Clear();
        }
    }

    [TestMethod]
    public void Test_FeedbackScheduling_CoarseToFineAndThrottled()
    {
        // 1024x1024 BC7 => 3 standard mips: mip0=4x4 (16), mip1=2x2 (4), mip2=1x1 (1). Requesting region (0,0) mip 0 queues 3 tiles (mip2, mip1, mip0).
        // With maxTilesPerFrame = 1, coarse-to-fine guarantees mip 2 streams before mip 1, and mip 1 before mip 0.
        using var harness = new VtTestHarness(tilePoolSlots: 64, maxTilesPerFrame: 1);
        var (vtId, _, _, pBase) = harness.RegisterSyntheticTexture(1024, 1024, "Tex_CoarseToFine");
        try
        {
            var feedback = new byte[4 * 4];
            Array.Fill(feedback, (byte)3);
            feedback[0] = 0; // Request mip 0 at tile (0,0)

            harness.Manager.ProcessResolvedFeedback(vtId, feedback);
            Assert.AreEqual(3, harness.Manager.PendingRequestCount);

            // Frame 0 uploads mip 2 (1 tile).
            harness.StepFrame(0);
            Assert.AreEqual(2, harness.Manager.PendingRequestCount);

            // Frame 1 finalizes mip 2 -> MinMip drops 3 -> 2, and schedules mip 1.
            harness.StepFrame(1);
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtId, 20u, out _), "Mip 2 (flat index 20) should stream first.");
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtId, 16u, out _), "Mip 1 should wait until mip 2 is uploaded under budget=1.");
            Assert.AreEqual((byte)2, harness.Manager.GetMinMipValue(vtId, 0, 0, 0));

            // Frame 2 finalizes mip 1 -> MinMip drops 2 -> 1, and schedules mip 0.
            harness.StepFrame(2);
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtId, 16u, out _), "Mip 1 (flat index 16) should stream second.");
            Assert.AreEqual((byte)1, harness.Manager.GetMinMipValue(vtId, 0, 0, 0));

            // Frame 3 finalizes mip 0 -> MinMip drops 1 -> 0.
            harness.StepFrame(3);
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtId, 0u, out _), "Mip 0 (flat index 0) should stream last.");
            Assert.AreEqual((byte)0, harness.Manager.GetMinMipValue(vtId, 0, 0, 0));

            foreach (var cb in harness.RecordedCopyBuffers)
            {
                Assert.IsLessThanOrEqualTo(1, cb.CopyTilesCallCount);
            }
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBase);
        }
    }

    [TestMethod]
    public void Test_ContiguousMinMip_ClampsToFinestContiguousResidentMip()
    {
        // Request mip 0 at (0,0) across frames with budget=1, then release/block mip 1? Even simpler:
        // First request ONLY mip 2 (all fine mips remain nonresident), check MinMip==2.
        // Next request ONLY mip 0 via feedback when pool has room only if mip 2->1->0: instead test eviction hole!
        using var harness = new VtTestHarness(tilePoolSlots: 32, maxTilesPerFrame: 8);
        var (vtId, _, _, pBase) = harness.RegisterSyntheticTexture(1024, 1024, "Tex_Contiguous");
        try
        {
            var feedback = new byte[4 * 4];
            Array.Fill(feedback, (byte)3);
            feedback[0] = 0;

            harness.Manager.ProcessResolvedFeedback(vtId, feedback);
            harness.StepFrame(0); // Uploads mip2(20), mip1(16), mip0(0) together (3 tiles <= budget 8).
            harness.StepFrame(1); // Finalizes batch -> mip0, mip1, mip2 all resident -> MinMip == 0.
            Assert.AreEqual((byte)0, harness.Manager.GetMinMipValue(vtId, 0, 0, 0));

            // Verify when pool is forced to evict mip 1 later (tested via eviction), or simulate via another texture filling remaining slots:
            // Here verify initially unrelated region (1,0) covered by mip1(16) and mip2(20) still has MinMip==1 because mip0(1,0) isn't resident!
            Assert.AreEqual((byte)1, harness.Manager.GetMinMipValue(vtId, 0, 1, 0), "Region (1,0) shares resident mip 1 and mip 2, so MinMip clamps at 1 without mip 0(1,0).");
            Assert.AreEqual((byte)2, harness.Manager.GetMinMipValue(vtId, 0, 3, 3), "Region (3,3) has only resident mip 2, so MinMip clamps at 2.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBase);
        }
    }

    [TestMethod]
    public void Test_PoolExhaustion_LruEvictionAndQuarantineDelay()
    {
        // 512x512 BC7 has standardMipCount = 2 (mip0: 2x2=4 tiles, mip1: 1x1=1 tile [flat=4]) + 1 packed tail slot per texture.
        // With pool = 6 slots: 2 pinned tail slots + 4 TexA tiles (mip1[4], mip0[0..2]) leaves 0 free slots, so TexB triggers LRU eviction.
        using var harness = new VtTestHarness(tilePoolSlots: 6, maxTilesPerFrame: 8, frameBufferCount: 2);
        var (vtA, texA, _, pBaseA) = harness.RegisterSyntheticTexture(512, 512, "TexA_LRU");
        var (vtB, _, _, pBaseB) = harness.RegisterSyntheticTexture(512, 512, "TexB_LRU");
        try
        {
            // Tail slots: 1 per texture = 2 pinned slots; 4 free slots left for standard tiles!
            Assert.AreEqual(4u, harness.Manager.TilePool.FreeCount);

            // Stream mip1 (flat 4) + 3 mip0 tiles of TexA (flat indices 0, 1, 2).
            var feedbackA = new byte[] { 0, 0, 0, 2 };
            harness.Manager.ProcessResolvedFeedback(vtA, feedbackA);
            harness.StepFrame(0);
            harness.StepFrame(1);

            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 4u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 0u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 1u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 2u, out _));
            Assert.AreEqual(0u, harness.Manager.TilePool.FreeCount);
            Assert.AreEqual((byte)0, harness.Manager.GetMinMipValue(vtA, 0, 0, 0));

            // Frame 2: within quarantine window (lastUsedFrame=1, frameQuarantineDepth=2 -> 1+2 >= 3), requesting TexB CANNOT evict yet.
            var feedbackB = new byte[] { 1, 2, 2, 2 };
            harness.Manager.ProcessResolvedFeedback(vtB, feedbackB);
            harness.StepFrame(2); // _currentFrame becomes 3; 1+2 >= 3 still quarantined!
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtB, 4u, out _), "Slots within quarantine depth must not be evicted prematurely.");

            // Keep refreshing ONLY region (0,0) (touches mip1[4] + mip0[0]) so tiles 1 and 2 age out of quarantine while tile 0 & mip 1 stay hot!
            var touchA0 = new byte[] { 0, 2, 2, 2 };
            harness.Manager.ProcessResolvedFeedback(vtA, touchA0);
            harness.StepFrame(3); // _currentFrame = 4 -> tile 0 & mip1 lastUsedFrame=4; tiles 1 & 2 lastUsedFrame=1 (4 > 1+2, eligible!)

            // Now request TexB mip1 (flat 4) after advancing past quarantine window.
            harness.CopyQueue.RecordedTileMappings.Clear();
            harness.Manager.ProcessResolvedFeedback(vtB, feedbackB);
            harness.StepFrame(4);
            harness.StepFrame(5);

            // TexB mip1 (flat 4) must now be resident, an unmapped null TileMappingUpdate must have been emitted, and TexA tile 0 stayed resident!
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtB, 4u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 0u, out _), "LRU eviction must spare recently touched tile 0.");

            var evictedOneOf12 = !harness.Manager.TryGetResidentSlot(vtA, 1u, out _) || !harness.Manager.TryGetResidentSlot(vtA, 2u, out _);
            Assert.IsTrue(evictedOneOf12, "An older cold tile (1 or 2) should have been evicted.");

            var emittedNullMapping = false;
            foreach (var (texture, updates) in harness.CopyQueue.RecordedTileMappings)
            {
                if (texture == texA)
                {
                    foreach (var u in updates)
                    {
                        if (!u.Heap.IsValid)
                        {
                            emittedNullMapping = true;
                        }
                    }
                }
            }
            Assert.IsTrue(emittedNullMapping, "Eviction must emit a NULL UpdateTileMappings call for the evicted tile.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseA);
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseB);
        }
    }

    [TestMethod]
    public void Test_UniformBlockDeduplication_SharesSingleSlotAcrossIdenticalTiles()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 32, maxTilesPerFrame: 8);
        var constantColorBlock = new UInt128(0x1122334455667788ul, 0x99AABBCCDDEEFF00ul);
        var (vtId, _, _, _) = harness.RegisterSyntheticTexture(512, 512, "Tex_Uniform", makeTilesUniform: true, uniformBlock: constantColorBlock);

        // Request 2 identical uniform tiles (0 and 1) in the SAME batch, then tile 2 in a subsequent frame.
        var feedbackBatch1 = new byte[] { 0, 0, 1, 1 };
        harness.Manager.ProcessResolvedFeedback(vtId, feedbackBatch1);
        harness.StepFrame(0); // Uploads only 1 copy to upload ring and maps both tile 0 and tile 1 to the same slot
        harness.StepFrame(1); // Finalizes batch

        Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtId, 0u, out var slot0));
        Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtId, 1u, out var slot1));
        Assert.AreEqual(slot0, slot1, "Same-batch identical uniform tiles must share one physical slot.");

        var totalCopyTilesBefore = 0;
        foreach (var cb in harness.RecordedCopyBuffers)
        {
            totalCopyTilesBefore += cb.CopyTilesCallCount;
        }
        Assert.AreEqual(1, totalCopyTilesBefore, "Uniform deduplication should emit only 1 CopyTiles for identical uniform tiles.");

        // Next frame requests tile 2 (same uniform block) -> zero-upload instant map with 0 extra CopyTiles!
        var feedbackBatch2 = new byte[] { 1, 1, 0, 1 };
        harness.Manager.ProcessResolvedFeedback(vtId, feedbackBatch2);
        harness.StepFrame(2);

        Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtId, 2u, out var slot2));
        Assert.AreEqual(slot0, slot2);
        Assert.AreEqual((byte)0, harness.Manager.GetMinMipValue(vtId, 0, 0, 1));

        var totalCopyTilesAfter = 0;
        foreach (var cb in harness.RecordedCopyBuffers)
        {
            totalCopyTilesAfter += cb.CopyTilesCallCount;
        }
        Assert.AreEqual(1, totalCopyTilesAfter, "Already-resident uniform tile must not emit additional CopyTiles.");
    }

    [TestMethod]
    public void Test_FeedbackGroupPropagation_StreamsCompanionTextureFromAnchor()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 32, maxTilesPerFrame: 8);
        var (anchorId, _, anchorSrv, pBaseA) = harness.RegisterSyntheticTexture(512, 512, "Mat_BaseColor");
        var (compId, _, compSrv, pBaseB) = harness.RegisterSyntheticTexture(512, 512, "Mat_Normal");
        try
        {
            Span<uint> srvs = stackalloc uint[] { anchorSrv, compSrv };
            harness.Manager.RegisterFeedbackGroupBySrv(srvs);

            Assert.AreEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.GetFeedbackUavForSrv(compSrv), "Companion feedback UAV should be suppressed once grouped.");

            // Feed resolved feedback ONLY to the anchor texture; companion tile 0 must stream alongside anchor tile 0.
            var feedback = new byte[] { 0, 1, 1, 1 };
            harness.Manager.ProcessResolvedFeedback(anchorId, feedback);
            harness.StepFrame(0);
            harness.StepFrame(1);

            Assert.IsTrue(harness.Manager.TryGetResidentSlot(anchorId, 0u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(compId, 0u, out _), "Grouped companion texture must stream tile (0,0) from anchor feedback.");
            Assert.AreEqual((byte)0, harness.Manager.GetMinMipValue(compId, 0, 0, 0));
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseA);
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseB);
        }
    }

    [TestMethod]
    public void Test_SteadyStateFeedbackAndUpdate_ZeroManagedAllocations()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 32, maxTilesPerFrame: 8);
        var (vtId, _, _, pBase) = harness.RegisterSyntheticTexture(512, 512, "Tex_ZeroAlloc");
        try
        {
            var feedback = new byte[] { 0, 0, 0, 0 };
            harness.Manager.ProcessResolvedFeedback(vtId, feedback);
            harness.StepFrame(0);
            harness.StepFrame(1);
            harness.StepFrame(2); // Steady state once MinMip is flushed and all tiles are resident.

            // Warm up FrameScheduler / MockingCommandBuffer list growth before measuring allocation.
            for (var warmup = 3; warmup < 6; warmup++)
            {
                harness.Manager.ProcessResolvedFeedback(vtId, feedback);
                harness.StepFrame(warmup);
            }

            var ctx = harness.CreateContext(6);
            var prelude = harness.Scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            prelude.Begin(harness.GraphicsAllocator);

            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            harness.Manager.ProcessResolvedFeedback(vtId, feedback);
            harness.Manager.Update(in ctx, prelude);
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();

            prelude.End();
            harness.Scheduler.Submit(prelude);
            harness.Scheduler.Flush();

            Assert.AreEqual(0L, allocAfter - allocBefore, "Steady-state ProcessResolvedFeedback + Update must perform zero managed allocations.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBase);
        }
    }

    [TestMethod]
    public void Test_SceneReload_QuarantinedPoolYieldsAndEvictsWithoutFailingTail()
    {
        // Pool has 4 slots total: 1 pinned tail + 3 resident tiles leaves 0 free slots.
        using var harness = new VtTestHarness(tilePoolSlots: 4, maxTilesPerFrame: 8, frameBufferCount: 2);
        var (vtA, _, _, pBaseA) = harness.RegisterSyntheticTexture(512, 512, "TexA_Reload");
        try
        {
            var feedback = new byte[] { 0, 0, 1, 2 };
            harness.Manager.ProcessResolvedFeedback(vtA, feedback);
            harness.StepFrame(0);
            harness.StepFrame(1);

            Assert.AreEqual(0u, harness.Manager.TilePool.FreeCount);

            // Advance past quarantine window (frameBufferCount=2): EnsureFreeSlotsForTail should evict cold unpinned tile and succeed.
            harness.StepFrame(2);
            harness.StepFrame(3);
            harness.StepFrame(4);
            Assert.IsTrue(harness.Manager.EnsureFreeSlotsForTail(1u), "Tail reservation should evict idle unpinned tiles when pool has 0 free slots.");

            // Unregister vtA (scene unload): all active + tail slots move to quarantine for frameQuarantineDepth+1 frames.
            harness.Manager.UnregisterVirtualTexture(vtA);
            Assert.IsFalse(harness.Manager.EnsureFreeSlotsForTail(4u), "Tail reservation must defer cleanly while slots remain in GPU quarantine.");

            // Step frames past quarantine depth so quarantined slots drain back to free pool.
            harness.StepFrame(5);
            harness.StepFrame(6);
            harness.StepFrame(7);
            harness.StepFrame(8);
            Assert.IsTrue(harness.Manager.EnsureFreeSlotsForTail(4u), "Once GPU quarantine expires, deferred tail reservation must succeed.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseA);
        }
    }

    [TestMethod]
    public void Test_UnregisterVirtualTexture_RejectsStaleInFlightAndFeedbackOnReusedId()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 16, maxTilesPerFrame: 8, frameBufferCount: 2);
        var (vtOld, _, _, pBaseOld) = harness.RegisterSyntheticTexture(512, 512, "TexOld");
        nint pBaseNew = 0;
        try
        {
            var feedback = new byte[] { 0, 1, 1, 1 };
            harness.Manager.ProcessResolvedFeedback(vtOld, feedback);
            harness.StepFrame(0); // CopyQueue batch is now in-flight for vtOld.

            // Unregister vtOld before FinalizeInFlightBatch runs, then immediately reuse the same vtId slot for vtNew.
            harness.Manager.UnregisterVirtualTexture(vtOld);
            var (vtNew, _, _, rawNewPtr) = harness.RegisterSyntheticTexture(512, 512, "TexNew");
            pBaseNew = rawNewPtr;
            Assert.AreEqual(vtOld, vtNew, "Free vtId slot should be reused immediately.");

            // Finalize in-flight CopyQueue batch: vtNew must ignore vtOld's stale upload completion.
            harness.StepFrame(1);
            Assert.AreEqual((byte)2, harness.Manager.GetMinMipValue(vtNew, 0, 0, 0), "Stale in-flight upload from unloaded texture must not touch reused vtId.");
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtNew, 0u, out _));
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseOld);
            if (pBaseNew != 0)
            {
                System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseNew);
            }
        }
    }

    [TestMethod]
    public void Test_HotPoolOversubscription_TailReservationEvictsFinestMipWithoutStarving()
    {
        // Pool has 4 slots: 1 pinned tail + 3 resident tiles of vtA (mip1[4], mip0[0], mip0[1]).
        using var harness = new VtTestHarness(tilePoolSlots: 4, maxTilesPerFrame: 8, frameBufferCount: 2);
        var (vtA, _, _, pBaseA) = harness.RegisterSyntheticTexture(512, 512, "TexA_HotPool");
        try
        {
            var hotFeedback = new byte[] { 0, 0, 2, 2 };
            harness.Manager.ProcessResolvedFeedback(vtA, hotFeedback);
            harness.StepFrame(0);
            harness.StepFrame(1);

            Assert.AreEqual(0u, harness.Manager.TilePool.FreeCount);
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 4u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 0u, out _));
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 1u, out _));

            // Keep refreshing hot tiles every frame so LRU never ages out; request 2 tail slots for a new VT.
            harness.Manager.ProcessResolvedFeedback(vtA, hotFeedback);
            Assert.IsFalse(harness.Manager.EnsureFreeSlotsForTail(2u), "Pressure eviction must quarantine slots first before granting tail reservation.");
            Assert.AreEqual(2u, harness.Manager.TilePool.QuarantinedCount);
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 4u, out _), "Pressure eviction must spare coarser mip 1 when finer mip 0 tiles are available.");
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtA, 0u, out _));
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtA, 1u, out _));
            Assert.AreEqual((byte)1, harness.Manager.GetMinMipValue(vtA, 0, 0, 0), "Evicted mip 0 regions must immediately clamp MinMip to 1.");

            var acquiredTailSlots = false;
            for (var frame = 2; frame <= 8; frame++)
            {
                harness.Manager.ProcessResolvedFeedback(vtA, hotFeedback);
                harness.StepFrame(frame);
                if (harness.Manager.EnsureFreeSlotsForTail(2u))
                {
                    acquiredTailSlots = true;
                    break;
                }
            }

            Assert.IsTrue(acquiredTailSlots, "Reserved tail slots must survive per-frame feedback streaming and unblock once quarantine expires.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseA);
        }
    }

    [TestMethod]
    public void Test_VirtualTextureTilePool_O1Lru_RespectsTouchAndMipBucketPressureEviction()
    {
        using var mockEngine = new MockingGraphicsEngine();
        using var pool = new VirtualTextureTilePool(mockEngine.ResourceAllocator, mockEngine.ResourceDatabase, slotCount: 4, frameBufferCount: 2);

        Assert.IsTrue(pool.TryAllocateFreeSlot(1u, 10u, 1ul, isPinned: false, out var slotMip0Old, mip: 0));
        pool.MarkSlotResident(slotMip0Old, 1ul);
        Assert.IsTrue(pool.TryAllocateFreeSlot(1u, 11u, 2ul, isPinned: false, out var slotMip0New, mip: 0));
        pool.MarkSlotResident(slotMip0New, 2ul);
        Assert.IsTrue(pool.TryAllocateFreeSlot(1u, 12u, 1ul, isPinned: false, out var slotMip2Old, mip: 2));
        pool.MarkSlotResident(slotMip2Old, 1ul);

        // Touch slotMip0Old at frame 3 so slotMip2Old (frame 1) is the global LRU head.
        pool.TouchSlot(slotMip0Old, 3ul);

        Assert.IsTrue(pool.TrySelectEvictionCandidate(10ul, out var lruVictim, out _, out _));
        Assert.AreEqual(slotMip2Old, lruVictim, "Global LRU eviction must pick oldest slot across all mip buckets.");

        // Pressure eviction with maxMipExclusive=3 must pick finest mip (0) and oldest within that mip (slotMip0New, frame 2 < slotMip0Old, frame 3).
        Assert.IsTrue(pool.TrySelectPressureEvictionCandidate(3, out var pressureVictim, out _, out _, currentFrame: 10ul));
        Assert.AreEqual(slotMip0New, pressureVictim, "Pressure eviction must pick oldest slot in the finest mip bucket.");
    }

    [TestMethod]
    public void Test_VirtualTextureStreamingManager_MinHeap_PrioritizesRecentAndCoarse()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 32, maxTilesPerFrame: 1, maxResolvesPerFrame: 4);
        var (vtA, _, _, pBaseA) = harness.RegisterSyntheticTexture(512, 512, "VtPriority");
        try
        {
            // Frame 1: enqueue coarse mip 1 (tile 4) and fine mip 0 (tile 0..3).
            var feedback = new byte[] { 0, 0, 0, 0 };
            harness.Manager.ProcessResolvedFeedback(vtA, feedback);
            harness.StepFrame(1); // Schedules mip 1 (tile 4) first.
            harness.StepFrame(2); // Finalizes tile 4.
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 4u, out _), "Coarse mip 1 must stream before fine mip 0 on the same frame.");

            // Frame 1 schedules mip 1 (tile 4); Frame 2 finalizes tile 4 and schedules mip 0 tile 0.
            // Frame 3 refreshes tile 3's lastRequestedFrame, finalizes tile 0, and schedules tile 3 ahead of tiles 1 and 2.
            var refreshOnlyTile3 = new byte[] { 255, 255, 255, 0 };
            harness.Manager.ProcessResolvedFeedback(vtA, refreshOnlyTile3);
            harness.StepFrame(3);
            harness.StepFrame(4);
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 0u, out _), "Tile 0 was already scheduled on frame 2.");
            Assert.IsTrue(harness.Manager.TryGetResidentSlot(vtA, 3u, out _), "Most recently requested tile must beat older same-mip tiles 1 and 2.");
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtA, 1u, out _));
            Assert.IsFalse(harness.Manager.TryGetResidentSlot(vtA, 2u, out _));
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)pBaseA);
        }
    }

    [TestMethod]
    public void Test_VT_TouchedBitmask_ResolvesOnlyTouchedAnchorsBeforeSweep()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 64, maxTilesPerFrame: 4, maxResolvesPerFrame: 2, enableSamplerFeedback: true);
        var ptrs = new List<nint>();
        var vtIds = new List<uint>();
        try
        {
            for (var i = 0; i < 6; i++)
            {
                var (vtId, _, _, ptr) = harness.RegisterSyntheticTexture(512, 512, $"VtTouch_{i}");
                vtIds.Add(vtId);
                ptrs.Add(ptr);
            }

            // Mark only texture #5 touched in bitmask.
            var word = 1u << (int)vtIds[5];
            harness.Manager.ApplyTouchedBitmask(stackalloc uint[] { word });
            Assert.AreEqual(1, harness.Manager.TouchedAnchorQueueCount);

            var cmd = (MockingCommandBuffer)harness.Scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            cmd.Begin(harness.GraphicsAllocator);
            harness.Manager.RecordReadbackResolves(cmd, frameIndex: 0);
            cmd.End();
            harness.Scheduler.Submit(cmd);
            harness.Scheduler.Flush();

            Assert.AreEqual(0, harness.Manager.TouchedAnchorQueueCount, "Touched anchor must be drained and resolved immediately.");
        }
        finally
        {
            foreach (var ptr in ptrs)
            {
                System.Runtime.InteropServices.NativeMemory.Free((void*)ptr);
            }
        }
    }

    [TestMethod]
    public void Test_VT_UnifiedMinMipAndIndirection_ReusesSlotsAndUpdatesDirtySlice()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 64, maxTilesPerFrame: 4, maxResolvesPerFrame: 4, enableSamplerFeedback: true);
        var (vt0, _, srv0, ptr0) = harness.RegisterSyntheticTexture(512, 512, "VtMeta0");
        var (vt1, _, srv1, ptr1) = harness.RegisterSyntheticTexture(512, 512, "VtMeta1");
        nint ptr2 = 0;
        try
        {
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.MinMipBufferSrvIndex);
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.IndirectionBufferSrvIndex);
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.TableBufferSrvIndex);
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.TouchedBitmaskUavIndex);

            harness.StepFrame(1);
            Assert.IsGreaterThanOrEqualTo(2u, harness.Manager.TableEntryCount);
            Assert.AreEqual(0u, vt0);
            Assert.AreEqual(1u, vt1);
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.GetFeedbackUavForSrv(srv0));
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.GetFeedbackUavForSrv(srv1));

            harness.Manager.UnregisterVirtualTexture(vt0);
            Assert.AreEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.GetFeedbackUavForSrv(srv0));

            var (vt2, _, srv2, p2) = harness.RegisterSyntheticTexture(512, 512, "VtMeta2");
            ptr2 = p2;
            Assert.AreEqual(vt0, vt2, "Freed vtId must be reused to keep VT_MetadataTable compact.");
            Assert.AreNotEqual(RHIUtility.INVALID_BINDLESS_INDEX, harness.Manager.GetFeedbackUavForSrv(srv2));
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)ptr0);
            System.Runtime.InteropServices.NativeMemory.Free((void*)ptr1);
            if (ptr2 != 0)
            {
                System.Runtime.InteropServices.NativeMemory.Free((void*)ptr2);
            }
        }
    }

    [TestMethod]
    public void Test_VT_SimdFeedbackSkip_IgnoresAllTailFeedback()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 32, maxTilesPerFrame: 4, maxResolvesPerFrame: 4);
        var (vtA, _, _, ptrA) = harness.RegisterSyntheticTexture(2048, 2048, "VtSimdSkip");
        try
        {
            var feedback = new byte[8 * 8];
            Array.Fill(feedback, (byte)0xFF);
            harness.Manager.ProcessResolvedFeedback(vtA, feedback);
            Assert.AreEqual(0, harness.Manager.PendingRequestCount, "All-tail feedback must be skipped without queuing tiles.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)ptrA);
        }
    }

    [TestMethod]
    public void Test_VT_AdaptiveBurstBudget_DrainsLargeBacklog()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 128, maxTilesPerFrame: 4, maxResolvesPerFrame: 4);
        var (vtA, _, _, ptrA) = harness.RegisterSyntheticTexture(2048, 2048, "VtBurst");
        try
        {
            // 8x8 regions requesting mip 0 => 64 + 16 + 4 + 1 = 85 tiles (> 4 * 4 = 16 => burst to 8 tiles/frame).
            var feedback = new byte[8 * 8];
            Array.Fill(feedback, (byte)0);
            harness.Manager.ProcessResolvedFeedback(vtA, feedback);
            harness.StepFrame(1);
            Assert.AreEqual(8, harness.Manager.InFlightBatchCount, "Large backlog should burst up to 2x maxTilesPerFrame.");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free((void*)ptrA);
        }
    }

    [TestMethod]
    public void Test_VT_TilePool_GrowsLazilyPastFirstHeapWhenStreaming()
    {
        using var harness = new VtTestHarness(tilePoolSlots: 2048, maxTilesPerFrame: 64, maxResolvesPerFrame: 4);
        Assert.AreEqual(1024u, harness.Manager.TilePool.ActiveSlotCount);

        var ptrs = new List<nint>();
        try
        {
            // 16 textures x (64 + 16 + 4 + 1 = 85 tiles) = 1360 tiles (> 1024 initial heap capacity).
            var feedback = new byte[8 * 8];
            Array.Fill(feedback, (byte)0);
            for (var i = 0; i < 16; i++)
            {
                var (vtId, _, _, ptr) = harness.RegisterSyntheticTexture(2048, 2048, $"VtGrow_{i}");
                ptrs.Add(ptr);
                harness.Manager.ProcessResolvedFeedback(vtId, feedback);
            }

            for (var f = 1; f <= 30; f++)
            {
                harness.StepFrame(f);
            }

            Assert.AreEqual(2048u, harness.Manager.TilePool.ActiveSlotCount, "Tile pool must grow to the second heap when FreeCount hits 0.");
            Assert.IsGreaterThan(1024u, harness.Manager.TilePool.AllocatedCount, "Streaming must allocate tiles beyond the initial 1024-slot heap.");
        }
        finally
        {
            foreach (var ptr in ptrs)
            {
                System.Runtime.InteropServices.NativeMemory.Free((void*)ptr);
            }
        }
    }
}
#endif
