using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.D3D12;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static Ghost.Win32.UUID;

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
            Size = 4 * VirtualTextureConstants.TILE_SIZE_BYTES,
            Alignment = VirtualTextureConstants.TILE_SIZE_BYTES,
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
            Size = VirtualTextureConstants.TILE_SIZE_BYTES,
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

        const ulong pageBytes = MeshletPageConstants.PAGE_SIZE; // 128 KB (2 tiles)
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

    [TestMethod]
    public void TestSamplerFeedbackClearAndResolveToReadbackBuffer()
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
        var pDevice = ((D3D12Object<ID3D12Device14>)engine.Device).NativeObject.Get();

        List<string> DrainErrors()
        {
            var list = new List<string>();
            ID3D12InfoQueue* pIq = default;
            if (pDevice->QueryInterface(__uuidof(pIq), (void**)&pIq).SUCCEEDED)
            {
                var count = pIq->GetNumStoredMessages();
                for (ulong i = 0; i < count; i++)
                {
                    nuint len = 0;
                    pIq->GetMessageA(i, null, &len);
                    if (len > 0)
                    {
                        var pMsg = (D3D12_MESSAGE*)NativeMemory.Alloc(len);
                        pIq->GetMessageA(i, pMsg, &len);
                        if (pMsg->Severity is D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_ERROR or D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_CORRUPTION or D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING)
                        {
                            list.Add($"[{(int)pMsg->ID}] {Marshal.PtrToStringAnsi((nint)pMsg->pDescription)}");
                        }
                        NativeMemory.Free(pMsg);
                    }
                }
                pIq->ClearStoredMessages();
                pIq->Release();
            }
            return list;
        }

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

        var reservedA = allocator.CreateReservedTexture(in texDesc, out var tilingA, "VT_ResolveTest_A");
        var reservedB = allocator.CreateReservedTexture(in texDesc, out var tilingB, "VT_ResolveTest_B");
        var fbA = allocator.CreateSamplerFeedbackTexture(reservedA, tilingA.TileWidthInTexels, tilingA.TileHeightInTexels, "VT_FB_A");
        var fbB = allocator.CreateSamplerFeedbackTexture(reservedB, tilingB.TileWidthInTexels, tilingB.TileHeightInTexels, "VT_FB_B");

        var rbBuf = allocator.CreateBuffer(new BufferDesc { Size = 4096, Stride = 4, Usage = BufferUsage.Raw, HeapType = HeapType.Readback }, "VT_RB");
        var r8TexA = allocator.CreateTexture(new TextureDesc { Width = 128, Height = 128, MipLevels = 1, Slice = 1, Format = TextureFormat.R8_UInt, Dimension = TextureDimension.Texture2D, Usage = TextureUsage.None }, "VT_R8_A");
        var r8TexB = allocator.CreateTexture(new TextureDesc { Width = 128, Height = 128, MipLevels = 1, Slice = 1, Format = TextureFormat.R8_UInt, Dimension = TextureDimension.Texture2D, Usage = TextureUsage.None }, "VT_R8_B");

        var gfxAlloc = engine.CreateCommandAllocator(CommandBufferType.Graphics);
        var gfxCmd = engine.CreateCommandBuffer(CommandBufferType.Graphics);
        var fence = engine.CreateFence(0);

        // Pre-fill readback buffer with 0xAA to verify GPU wrote 0xFF into all resolved slices across two waves.
        var pRb = (byte*)database.MapResource(rbBuf.AsResource(), 0, null);
        new Span<byte>(pRb, 4096).Fill(0xAA);
        database.UnmapResource(rbBuf.AsResource(), 0, null);

        // Wave 1: clear + batch-resolve fbA & fbB into independent scratch textures, then copy back-to-back into disjoint offsets of rbBuf.
        // Wave 2: reuse r8TexA to verify multi-wave CopySource -> ResolveDest transition with zero D3D12 errors.
        gfxCmd.Begin(gfxAlloc);
        gfxCmd.Barrier(
            BarrierDesc.Texture(fbA, BarrierSync.None, BarrierSync.ClearUnorderedAccessView, BarrierAccess.NoAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess),
            BarrierDesc.Texture(fbB, BarrierSync.None, BarrierSync.ClearUnorderedAccessView, BarrierAccess.NoAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess));
        gfxCmd.ClearSamplerFeedback(fbA);
        gfxCmd.ClearSamplerFeedback(fbB);

        // Wave 1 pre-resolve batch barrier.
        gfxCmd.Barrier(
            BarrierDesc.Texture(r8TexA, BarrierSync.None, BarrierSync.Resolve, BarrierAccess.NoAccess, BarrierAccess.ResolveDest, BarrierLayout.Common, BarrierLayout.ResolveDest),
            BarrierDesc.Texture(r8TexB, BarrierSync.None, BarrierSync.Resolve, BarrierAccess.NoAccess, BarrierAccess.ResolveDest, BarrierLayout.Common, BarrierLayout.ResolveDest),
            BarrierDesc.Texture(fbA, BarrierSync.ClearUnorderedAccessView, BarrierSync.Resolve, BarrierAccess.UnorderedAccess, BarrierAccess.ResolveSource, BarrierLayout.UnorderedAccess, BarrierLayout.ResolveSource),
            BarrierDesc.Texture(fbB, BarrierSync.ClearUnorderedAccessView, BarrierSync.Resolve, BarrierAccess.UnorderedAccess, BarrierAccess.ResolveSource, BarrierLayout.UnorderedAccess, BarrierLayout.ResolveSource));

        gfxCmd.ResolveSamplerFeedback(r8TexA, 0, 0, 0, fbA, 0);
        gfxCmd.ResolveSamplerFeedback(r8TexB, 0, 0, 0, fbB, 0);

        // Wave 1 post-resolve / pre-copy+clear batch barrier.
        gfxCmd.Barrier(
            BarrierDesc.Texture(r8TexA, BarrierSync.Resolve, BarrierSync.Copy, BarrierAccess.ResolveDest, BarrierAccess.CopySource, BarrierLayout.ResolveDest, BarrierLayout.CopySource),
            BarrierDesc.Texture(r8TexB, BarrierSync.Resolve, BarrierSync.Copy, BarrierAccess.ResolveDest, BarrierAccess.CopySource, BarrierLayout.ResolveDest, BarrierLayout.CopySource),
            BarrierDesc.Texture(fbA, BarrierSync.Resolve, BarrierSync.ClearUnorderedAccessView, BarrierAccess.ResolveSource, BarrierAccess.UnorderedAccess, BarrierLayout.ResolveSource, BarrierLayout.UnorderedAccess),
            BarrierDesc.Texture(fbB, BarrierSync.Resolve, BarrierSync.ClearUnorderedAccessView, BarrierAccess.ResolveSource, BarrierAccess.UnorderedAccess, BarrierLayout.ResolveSource, BarrierLayout.UnorderedAccess),
            BarrierDesc.Buffer(rbBuf, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest));

        gfxCmd.ClearSamplerFeedback(fbA);
        gfxCmd.ClearSamplerFeedback(fbB);
        gfxCmd.CopyTextureToBuffer(rbBuf, 0ul, 256u, r8TexA, new TextureRegion { X = 0, Y = 0, Z = 0, Width = 4, Height = 4, Depth = 1, Subresource = default });
        gfxCmd.CopyTextureToBuffer(rbBuf, 1024ul, 256u, r8TexB, new TextureRegion { X = 0, Y = 0, Z = 0, Width = 4, Height = 4, Depth = 1, Subresource = default });

        gfxCmd.Barrier(
            BarrierDesc.Texture(fbA, BarrierSync.ClearUnorderedAccessView, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess),
            BarrierDesc.Texture(fbB, BarrierSync.ClearUnorderedAccessView, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess));

        // Wave 2: reuse r8TexA for a third copy at offset 2048.
        gfxCmd.Barrier(
            BarrierDesc.Texture(r8TexA, BarrierSync.Copy, BarrierSync.Resolve, BarrierAccess.CopySource, BarrierAccess.ResolveDest, BarrierLayout.CopySource, BarrierLayout.ResolveDest),
            BarrierDesc.Texture(fbA, BarrierSync.AllShading, BarrierSync.Resolve, BarrierAccess.UnorderedAccess, BarrierAccess.ResolveSource, BarrierLayout.UnorderedAccess, BarrierLayout.ResolveSource));
        gfxCmd.ResolveSamplerFeedback(r8TexA, 0, 0, 0, fbA, 0);
        gfxCmd.Barrier(
            BarrierDesc.Texture(r8TexA, BarrierSync.Resolve, BarrierSync.Copy, BarrierAccess.ResolveDest, BarrierAccess.CopySource, BarrierLayout.ResolveDest, BarrierLayout.CopySource),
            BarrierDesc.Texture(fbA, BarrierSync.Resolve, BarrierSync.ClearUnorderedAccessView, BarrierAccess.ResolveSource, BarrierAccess.UnorderedAccess, BarrierLayout.ResolveSource, BarrierLayout.UnorderedAccess));
        gfxCmd.ClearSamplerFeedback(fbA);
        gfxCmd.CopyTextureToBuffer(rbBuf, 2048ul, 256u, r8TexA, new TextureRegion { X = 0, Y = 0, Z = 0, Width = 4, Height = 4, Depth = 1, Subresource = default });
        gfxCmd.Barrier(BarrierDesc.Texture(fbA, BarrierSync.ClearUnorderedAccessView, BarrierSync.AllShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierLayout.UnorderedAccess, BarrierLayout.UnorderedAccess));

        // End-of-frame closing batch barrier.
        gfxCmd.Barrier(
            BarrierDesc.Texture(r8TexA, BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopySource, BarrierAccess.NoAccess, BarrierLayout.CopySource, BarrierLayout.Common),
            BarrierDesc.Texture(r8TexB, BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopySource, BarrierAccess.NoAccess, BarrierLayout.CopySource, BarrierLayout.Common),
            BarrierDesc.Buffer(rbBuf, BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopyDest, BarrierAccess.NoAccess));

        Assert.IsTrue(gfxCmd.End().IsSuccess);
        engine.Device.GraphicsQueue.Submit(gfxCmd);
        engine.Device.GraphicsQueue.Signal(fence, 1);
        fence.WaitForValue(1);

        var errors = DrainErrors();
        pRb = (byte*)database.MapResource(rbBuf.AsResource(), 0, null);
        var allA = true;
        var allB = true;
        var allW2 = true;
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                if (pRb[y * 256 + x] != 0xFF) allA = false;
                if (pRb[1024 + y * 256 + x] != 0xFF) allB = false;
                if (pRb[2048 + y * 256 + x] != 0xFF) allW2 = false;
            }
        }
        database.UnmapResource(rbBuf.AsResource(), 0, null);

        database.ReleaseResourceImmediately(r8TexA.AsResource());
        database.ReleaseResourceImmediately(r8TexB.AsResource());
        database.ReleaseResourceImmediately(rbBuf.AsResource());
        database.ReleaseResourceImmediately(fbA.AsResource());
        database.ReleaseResourceImmediately(fbB.AsResource());
        database.ReleaseResourceImmediately(reservedA.AsResource());
        database.ReleaseResourceImmediately(reservedB.AsResource());
        gfxCmd.Dispose();
        gfxAlloc.Dispose();
        fence.Dispose();

        Assert.IsEmpty(errors, $"D3D12 InfoQueue errors:\n{string.Join("\n", errors)}");
        Assert.IsTrue(allA, "Cleared feedback texture A did not resolve to 0xFF at readback offset 0.");
        Assert.IsTrue(allB, "Cleared feedback texture B did not resolve to 0xFF at readback offset 1024.");
        Assert.IsTrue(allW2, "Wave 2 reused scratch texture did not resolve to 0xFF at readback offset 2048.");
    }
}
