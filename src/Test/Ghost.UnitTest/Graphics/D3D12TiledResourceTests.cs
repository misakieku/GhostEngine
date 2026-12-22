using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using System.Runtime.Versioning;

namespace Ghost.UnitTest.Graphics;

[TestClass]
[DoNotParallelize]
[SupportedOSPlatform("windows10.0.19041.0")]
public unsafe class D3D12TiledResourceTests
{
    [TestMethod]
    public void TestDescriptorHeapPartitionAndReservedTextureLifecycle()
    {
        var desc = new GraphicsEngineDesc
        {
            PreferredAdapterLuid = null,
            PipelineLibraryPath = null,
        };

        using var engine = D3D12GraphicsEngineFactory.Create(desc, enableDebugLayer: true);
        var features = engine.Device.DeviceFeture;
        if (features.TiledResourcesTier < TiledResourcesTier.Tier1 || !features.SupportedFeatures.HasFlag(FeatureSupport.SamplerFeedback))
        {
            Assert.Inconclusive("GPU does not support D3D12 Tiled Resources and Sampler Feedback.");
            return;
        }

        var allocator = engine.ResourceAllocator;
        var database = engine.ResourceDatabase;

        // Persistent VT empty SRV allocates from reserved low range (< 16385), resident texture empty SRV and buffers from general range (> 16384).
        var emptyTex = database.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: true), "VT_EmptySlot");
        var residentEmptyTex = database.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: false), "Resident_EmptySlot");
        var cubeEmptyTex = database.CreateEmpty(new EmptySrvDesc { Format = TextureFormat.R16G16B16A16_Float, Dimension = TextureDimension.TextureCube, MipLevels = 1, ArraySize = 6, UseReservedRange = false }, "Cube_EmptySlot");
        var generalBuffer = allocator.CreateBuffer(new BufferDesc
        {
            Size = 256,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        }, "VT_GeneralBuffer");

        var emptySrv = database.GetBindlessIndex(emptyTex);
        var residentEmptySrv = database.GetBindlessIndex(residentEmptyTex);
        var cubeEmptySrv = database.GetBindlessIndex(cubeEmptyTex);
        var bufferSrv = database.GetBindlessIndex(generalBuffer.AsResource());
        Assert.IsGreaterThan(0u, emptySrv);
        Assert.IsLessThanOrEqualTo(16384u, emptySrv);
        Assert.IsGreaterThan(16384u, residentEmptySrv);
        Assert.IsGreaterThan(16384u, cubeEmptySrv);
        Assert.IsGreaterThan(16384u, bufferSrv);
        database.ReleaseResource(residentEmptyTex);
        database.ReleaseResource(cubeEmptyTex);

        // Allocate physical 64 KB tile pool heap (4 tiles = 256 KB)
        var heap = allocator.Allocate(new AllocationDesc
        {
            Size = (ulong)(4 * VirtualTextureConstants.TILE_SIZE_BYTES),
            Alignment = (ulong)VirtualTextureConstants.TILE_SIZE_BYTES,
            HeapType = HeapType.Default,
            HeapFlags = HeapFlags.AllowOnlyTextures,
        }, "VT_TestTilePool");
        Assert.IsTrue(heap.IsValid);

        // Create 1024x1024 BC7 reserved texture
        var texDesc = new TextureDesc
        {
            Width = 1024,
            Height = 1024,
            MipLevels = 11,
            Slice = 1,
            Format = TextureFormat.BC7_UNorm,
            Dimension = TextureDimension.Texture2D,
            Usage = TextureUsage.ShaderResource,
        };

        var reservedTex = allocator.CreateReservedTexture(in texDesc, out var tilingInfo, "VT_ReservedBC7");
        Assert.IsTrue(reservedTex.IsValid);
        Assert.AreEqual(256u, tilingInfo.TileWidthInTexels);
        Assert.AreEqual(256u, tilingInfo.TileHeightInTexels);
        Assert.AreEqual(3u, tilingInfo.StandardMipCount);
        Assert.AreEqual(8u, tilingInfo.PackedMipCount);

        // Replace emptyTex with reservedTex and verify persistent low SRV index is preserved
        var replaced = database.Replace(emptyTex, reservedTex.AsResource());
        Assert.AreEqual(emptySrv, database.GetBindlessIndex(replaced));
        var activeTex = replaced.AsTexture();

        // Create paired Sampler Feedback texture and verify UAV descriptor
        var feedbackTex = allocator.CreateSamplerFeedbackTexture(activeTex, tilingInfo.TileWidthInTexels, tilingInfo.TileHeightInTexels, "VT_FeedbackTest");
        Assert.IsTrue(feedbackTex.IsValid);
        var feedbackUav = database.GetBindlessIndex(feedbackTex.AsResource(), BindlessAccess.UnorderedAccess);
        Assert.IsGreaterThan(16384u, feedbackUav);

        // Create upload buffer (1 tile = 64 KB) + resolve buffer (4x4 regions = 16 bytes)
        var uploadBuffer = allocator.CreateBuffer(new BufferDesc
        {
            Size = (ulong)VirtualTextureConstants.TILE_SIZE_BYTES,
            Stride = 1,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        }, "VT_TileUpload");
        var resolveBuffer = allocator.CreateBuffer(new BufferDesc
        {
            Size = 256,
            Stride = 1,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        }, "VT_FeedbackResolveDst");

        // Map tile (0,0) of mip 0 and packed mip tile
        var mapUpdates = new TileMappingUpdate[]
        {
            new TileMappingUpdate { Subresource = 0, TileX = 0, TileY = 0, TileCount = 1, Heap = heap, HeapTileOffset = 0 },
            new TileMappingUpdate { Subresource = tilingInfo.StandardMipCount, TileX = 0, TileY = 0, TileCount = tilingInfo.PackedTileCount, Heap = heap, HeapTileOffset = 1 },
        };
        engine.Device.CopyQueue.UpdateTileMappings(activeTex, mapUpdates);

        var copyAlloc = engine.CreateCommandAllocator(CommandBufferType.Copy);
        var copyCmd = engine.CreateCommandBuffer(CommandBufferType.Copy);
        copyCmd.Begin(copyAlloc);
        copyCmd.CopyTiles(activeTex, 0, 0, 0, 1, 1, uploadBuffer, 0);
        Assert.IsTrue(copyCmd.End().IsSuccess);
        engine.Device.CopyQueue.Submit(copyCmd);

        var gfxAlloc = engine.CreateCommandAllocator(CommandBufferType.Graphics);
        var gfxCmd = engine.CreateCommandBuffer(CommandBufferType.Graphics);
        var fence = engine.CreateFence(0);

        engine.Device.CopyQueue.Signal(fence, 1);
        engine.Device.GraphicsQueue.Wait(fence, 1);

        gfxCmd.Begin(gfxAlloc);
        gfxCmd.Barrier(
            BarrierDesc.Texture(feedbackTex, BarrierSync.None, BarrierSync.Resolve, BarrierAccess.NoAccess, BarrierAccess.ResolveSource, BarrierLayout.UnorderedAccess, BarrierLayout.ResolveSource),
            BarrierDesc.Buffer(resolveBuffer, BarrierSync.None, BarrierSync.Resolve, BarrierAccess.NoAccess, BarrierAccess.ResolveDest));
        gfxCmd.ResolveSamplerFeedback(resolveBuffer, 0, feedbackTex);
        gfxCmd.Barrier(
            BarrierDesc.Texture(feedbackTex, BarrierSync.Resolve, BarrierSync.None, BarrierAccess.ResolveSource, BarrierAccess.NoAccess, BarrierLayout.ResolveSource, BarrierLayout.UnorderedAccess),
            BarrierDesc.Buffer(resolveBuffer, BarrierSync.Resolve, BarrierSync.None, BarrierAccess.ResolveDest, BarrierAccess.Common));
        Assert.IsTrue(gfxCmd.End().IsSuccess);
        engine.Device.GraphicsQueue.Submit(gfxCmd);

        engine.Device.GraphicsQueue.Signal(fence, 2);
        fence.WaitForValue(2);

        // Unmap tile (0,0) back to NULL
        var unmapUpdates = new TileMappingUpdate[]
        {
            new TileMappingUpdate { Subresource = 0, TileX = 0, TileY = 0, TileCount = 1, IsNullMapping = true },
        };
        engine.Device.CopyQueue.UpdateTileMappings(activeTex, unmapUpdates);
        engine.Device.CopyQueue.Signal(fence, 3);
        fence.WaitForValue(3);

        database.ReleaseResourceImmediately(resolveBuffer.AsResource());
        database.ReleaseResourceImmediately(uploadBuffer.AsResource());
        database.ReleaseResourceImmediately(feedbackTex.AsResource());
        database.ReleaseResourceImmediately(activeTex.AsResource());
        database.ReleaseResourceImmediately(generalBuffer.AsResource());
        database.ReleaseResourceImmediately(heap);

        gfxCmd.Dispose();
        gfxAlloc.Dispose();
        copyCmd.Dispose();
        copyAlloc.Dispose();
        fence.Dispose();
    }

    [TestMethod]
    public void TestReservedBufferLifecycle()
    {
        var desc = new GraphicsEngineDesc
        {
            PreferredAdapterLuid = null,
            PipelineLibraryPath = null,
        };

        using var engine = D3D12GraphicsEngineFactory.Create(desc, enableDebugLayer: true);
        if (engine.Device.DeviceFeture.TiledResourcesTier < TiledResourcesTier.Tier1)
        {
            Assert.Inconclusive("GPU does not support D3D12 Tiled Resources.");
            return;
        }

        var allocator = engine.ResourceAllocator;
        var database = engine.ResourceDatabase;

        const ulong pageBytes = (ulong)MeshletPageConstants.PAGE_SIZE; // 128 KB (2 tiles)
        const ulong totalBytes = pageBytes * 2ul; // 256 KB (4 tiles)

        var reservedBuf = allocator.CreateReservedBuffer(new BufferDesc
        {
            Size = totalBytes,
            Stride = 4,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource | BufferUsage.UnorderedAccess,
            HeapType = HeapType.Default,
        }, "Test_ReservedPagePool");
        Assert.IsTrue(reservedBuf.IsValid);

        var heap = allocator.Allocate(new AllocationDesc
        {
            Size = totalBytes,
            Alignment = 65536ul,
            HeapType = HeapType.Default,
            HeapFlags = HeapFlags.AllowOnlyBuffers,
        }, "Test_ReservedPagePoolHeap");
        Assert.IsTrue(heap.IsValid);

        var uploadBuf = allocator.CreateBuffer(new BufferDesc
        {
            Size = pageBytes,
            Stride = 4,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        }, "Test_ReservedUpload");
        var readbackBuf = allocator.CreateBuffer(new BufferDesc
        {
            Size = pageBytes,
            Stride = 4,
            Usage = BufferUsage.Raw,
            HeapType = HeapType.Readback,
        }, "Test_ReservedReadback");

        var pUpload = (uint*)database.MapResource(uploadBuf.AsResource(), 0, null);
        pUpload[0] = 0xDEADBEEFu;
        pUpload[1] = 0x12345678u;
        database.UnmapResource(uploadBuf.AsResource(), 0, null);

        var mapUpdates = new TileMappingUpdate[]
        {
            new TileMappingUpdate { Subresource = 0, TileX = 0, TileY = 0, TileCount = 4, Heap = heap, HeapTileOffset = 0 },
        };
        engine.Device.CopyQueue.UpdateTileMappings(reservedBuf, mapUpdates);

        var copyAlloc = engine.CreateCommandAllocator(CommandBufferType.Copy);
        var copyCmd = engine.CreateCommandBuffer(CommandBufferType.Copy);
        var fence = engine.CreateFence(0);

        copyCmd.Begin(copyAlloc);
        copyCmd.CopyBuffer(reservedBuf, uploadBuf, pageBytes, 0ul, pageBytes);
        copyCmd.CopyBuffer(readbackBuf, reservedBuf, 0ul, pageBytes, pageBytes);
        Assert.IsTrue(copyCmd.End().IsSuccess);
        engine.Device.CopyQueue.Submit(copyCmd);
        engine.Device.CopyQueue.Signal(fence, 1);
        fence.WaitForValue(1);

        var pReadback = (uint*)database.MapResource(readbackBuf.AsResource(), 0, null);
        Assert.AreEqual(0xDEADBEEFu, pReadback[0]);
        Assert.AreEqual(0x12345678u, pReadback[1]);
        database.UnmapResource(readbackBuf.AsResource(), 0, null);

        var unmapUpdates = new TileMappingUpdate[]
        {
            new TileMappingUpdate { Subresource = 0, TileX = 0, TileY = 0, TileCount = 4, IsNullMapping = true },
        };
        engine.Device.CopyQueue.UpdateTileMappings(reservedBuf, unmapUpdates);
        engine.Device.CopyQueue.Signal(fence, 2);
        fence.WaitForValue(2);

        database.ReleaseResourceImmediately(readbackBuf.AsResource());
        database.ReleaseResourceImmediately(uploadBuf.AsResource());
        database.ReleaseResourceImmediately(reservedBuf.AsResource());
        database.ReleaseResourceImmediately(heap);

        copyCmd.Dispose();
        copyAlloc.Dispose();
        fence.Dispose();
    }
}
