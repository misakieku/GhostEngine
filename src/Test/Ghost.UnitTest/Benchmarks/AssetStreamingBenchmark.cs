using BenchmarkDotNet.Attributes;
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.InteropServices;

namespace Ghost.UnitTest.Benchmarks;

[MemoryDiagnoser]
[SimpleJob(warmupCount: 2, iterationCount: 5)]
public unsafe class AssetStreamingBenchmark
{
    private const uint MESHLET_POOL_SLOTS = 8_192u; // 1 GB (8,192 * 128 KB)
    private const uint MESHLET_PAGE_TABLE_CAP = 65_536u;
    private const int MESHLET_BATCH_SIZE = 64;
    private const uint VT_POOL_SLOTS = 32_768u; // 2 GB (32,768 * 64 KB)
    private const int VT_BATCH_SIZE = 32;
    private const int VT_PENDING_COUNT = 4_096;

    private sealed class BenchmarkPipelineSettings : IRenderPipelineSettings
    {
        public uint GetPagePoolSlotCount() => MESHLET_POOL_SLOTS;
        public uint MaxStreamingRequestsPerFrame => 16_384u;
        public int MaxStreamingPagesPerFrame => MESHLET_BATCH_SIZE;
        public uint GetVirtualTextureTilePoolSlotCount() => VT_POOL_SLOTS;
        public int MaxVirtualTextureTilesPerFrame => VT_BATCH_SIZE;
        public int MaxVirtualTextureResolvesPerFrame => 64;
        public IRenderPipeline CreatePipeline(RenderEngine renderEngine, AssetManager assetManager, JobScheduler jobScheduler) => throw new NotSupportedException();
    }

    private MockingGraphicsEngine _engine = null!;
    private FrameScheduler _scheduler = null!;
    private ICommandAllocator _copyAllocator = null!;
    private ICommandAllocator _graphicsAllocator = null!;
    private ResourceManager _resourceManager = null!;
    private ShaderLibrary _shaderLibrary = null!;
    private JobScheduler _jobScheduler = null!;
    private MockingContentProvider _contentProvider = null!;
    private AssetManager _assetManager = null!;

    private GPUPageTable _pageTable = null!;
    private VirtualTextureTilePool _vtTilePool = null!;
    private ulong _vtPoolFrame = 100ul;
    private uint _vtNextTileId = VT_POOL_SLOTS;

    private VirtualTextureStreamingManager _vtQueueManager = null!;
    private nint _vtPayloadPtr;
    private uint _vtQueueVtId;
    private int _vtQueueFrame = 10;
    private uint[] _vtRequeueBuffer = null!;
    private byte[] _vtFeedbackBuffer = null!;

    private nint _meshPayloadPtr;
    private uint _meshBaseOffset;
    private int _meshFrame = 10;
    private uint _meshNextPageOffset;
    private uint[] _meshRequestBuffer = null!;

    private ulong _groupBenchFrame = 1ul;

    [GlobalSetup(Target = nameof(GPUPageTable_FlushSparseDirty_64In64K))]
    public void SetupPageTable()
    {
        InitCore();
        SetupPageTableBenchmark();
    }

    [GlobalSetup(Target = nameof(VT_TilePool_Evict64_Full32KPool))]
    public void SetupVtEvict()
    {
        InitCore();
        SetupVtTilePoolBenchmark();
    }

    [GlobalSetup(Target = nameof(VT_TilePool_PressureEvict64_Full32KPool))]
    public void SetupVtPressureEvict()
    {
        InitCore();
        SetupVtTilePoolBenchmark();
    }

    [GlobalSetup(Target = nameof(VT_ScheduleBatch_4096Pending))]
    public void SetupVtQueue()
    {
        InitCore();
        SetupVtQueueBenchmark();
    }

    [GlobalSetup(Target = nameof(Meshlet_FullPool_EvictAndSchedule64))]
    public void SetupMeshletPool()
    {
        InitCore();
        SetupMeshletFullPoolBenchmark();
    }

    [GlobalSetup(Target = nameof(VT_RegisterMaterialGroups_256Groups))]
    public void SetupVtGroups()
    {
        InitCore();
    }

    private void InitCore()
    {
        AllocationManager.Initialize();

        _engine = new MockingGraphicsEngine();
        _scheduler = new FrameScheduler(_engine);
        _copyAllocator = _engine.CreateCommandAllocator(CommandBufferType.Copy);
        _graphicsAllocator = _engine.CreateCommandAllocator(CommandBufferType.Graphics);
        _shaderLibrary = new ShaderLibrary(null, _engine.PipelineLibrary, null);
        _resourceManager = new ResourceManager(_engine.Device, _engine.ResourceAllocator, _engine.ResourceDatabase);
        _jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });
        _contentProvider = new MockingContentProvider();
        _assetManager = new AssetManager(_engine.ResourceDatabase, _resourceManager, _contentProvider, new ResourceStreamingProcessor(), _jobScheduler, _engine, _shaderLibrary, 2u, new BenchmarkPipelineSettings());
    }

    private void SetupPageTableBenchmark()
    {
        _pageTable = new GPUPageTable(_engine.ResourceAllocator, _engine.ResourceDatabase, MESHLET_PAGE_TABLE_CAP);
        _pageTable.SetPageResidency(0u, 1u);
        var cmd = _scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd.Begin(_graphicsAllocator);
        _pageTable.FlushUpdates(_resourceManager, _engine.ResourceDatabase, cmd);
        cmd.End();
        _scheduler.Submit(cmd);
        _scheduler.Flush();
        ResetMockLogs();
    }

    private void SetupVtTilePoolBenchmark()
    {
        _vtTilePool = new VirtualTextureTilePool(_engine.ResourceAllocator, _engine.ResourceDatabase, VT_POOL_SLOTS, frameBufferCount: 2u);
        for (var i = 0u; i < VT_POOL_SLOTS; i++)
        {
            _vtTilePool.TryAllocateFreeSlot(i & 255u, i, currentFrame: 1ul, isPinned: false, out var slot, mip: (byte)(i % 6u));
            _vtTilePool.MarkSlotResident(slot, 1ul);
        }
    }

    private void SetupVtQueueBenchmark()
    {
        _vtQueueManager = new VirtualTextureStreamingManager(_engine.Device, _engine.ResourceAllocator, _engine.ResourceDatabase, frameBufferCount: 2u, tilePoolSlots: 8192u, maxTilesPerFrame: VT_BATCH_SIZE, maxResolvesPerFrame: 16);

        const uint width = 16384u; // 64x64 regions at 256x256 tile size => 4096 mip-0 tiles
        const uint height = 16384u;
        const uint tileW = 256u;
        const uint tileH = 256u;
        const uint bytesPerBlock = 16u;
        var mipLevels = 1u + (uint)Math.Log2(width);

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

        var emptyHandle = _engine.ResourceDatabase.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: true), "BenchVT");
        var tempHandle = _engine.ResourceAllocator.CreateReservedTexture(in texDesc, out _, "BenchVT_Reserved");
        var finalHandle = _engine.ResourceDatabase.Replace(emptyHandle, tempHandle.AsResource()).AsTexture();

        var standardMipCount = 0u;
        for (var m = 0u; m < mipLevels; m++)
        {
            if ((width >> (int)m) >= tileW && (height >> (int)m) >= tileH)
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
            var tx = (width >> (int)m) / tileW;
            var ty = (height >> (int)m) / tileH;
            mipInfos[(int)m] = new VirtualTextureMipInfo { firstTileIndex = totalTiles, tilesX = tx, tilesY = ty };
            totalTiles += tx * ty;
        }

        var tileEntries = new UnsafeArray<VirtualTextureTileEntry>((int)totalTiles, AllocationHandle.Persistent);
        var pTileMem = (byte*)NativeMemory.AllocZeroed(VirtualTextureConstants.TILE_SIZE_BYTES);
        _vtPayloadPtr = (nint)pTileMem;
        for (var i = 0; i < (int)totalTiles; i++)
        {
            tileEntries[i] = new VirtualTextureTileEntry
            {
                dataOffset = 0ul,
                compressedSize = VirtualTextureConstants.TILE_SIZE_BYTES,
                compressionMethod = VirtualTextureCompressionMethod.None,
            };
        }

        var texHeader = new TextureContentHeader { magic = TextureContentHeader.MAGIC, version = TextureContentHeader.TILED_VERSION, width = width, height = height, mipLevels = mipLevels, arraySize = 1u, dimension = TextureDimension.Texture2D, dxgiFormat = 98u };
        var vtHeader = new VirtualTextureHeader { dxgiFormat = 98u, tileWidthInTexels = tileW, tileHeightInTexels = tileH, bytesPerBlock = bytesPerBlock, standardMipCount = standardMipCount, totalTileCount = totalTiles, arraySize = 1u };

        var ctx = CreateContext(0);
        var cmd = _scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd.Begin(_graphicsAllocator);
        _vtQueueVtId = _vtQueueManager.RegisterVirtualTexture(_resourceManager, finalHandle, in texHeader, in vtHeader, pTileMem, mipInfos, tileEntries, default, cmd, "BenchVT");
        cmd.End();
        _scheduler.Submit(cmd);
        _scheduler.Flush();

        _vtFeedbackBuffer = new byte[64 * 64];
        Array.Fill(_vtFeedbackBuffer, (byte)0);
        _vtQueueManager.ProcessResolvedFeedback(_vtQueueVtId, _vtFeedbackBuffer);
        _vtRequeueBuffer = new uint[VT_BATCH_SIZE];
        ResetMockLogs();
    }

    private void SetupMeshletFullPoolBenchmark()
    {
        const int pageCount = (int)MESHLET_POOL_SLOTS + MESHLET_BATCH_SIZE * 4;
        var pageDirBytes = pageCount * sizeof(PageDirectoryEntry);
        // Reuse a single 128 KB dummy page body across all directory entries to keep setup RAM small.
        var totalBytes = sizeof(MeshContentHeader) + pageDirBytes + MeshletPageConstants.PAGE_SIZE;
        var pMem = (byte*)NativeMemory.AllocZeroed((nuint)totalBytes);
        _meshPayloadPtr = (nint)pMem;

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

        var pDirs = (PageDirectoryEntry*)(pMem + header->pageDirectoryOffset);
        var sharedPageOffset = (ulong)header->rootPageOffset;
        for (var p = 0; p < pageCount; p++)
        {
            pDirs[p] = new PageDirectoryEntry
            {
                fileOffset = sharedPageOffset,
                compressedSize = MeshletPageConstants.PAGE_SIZE,
                uncompressedSize = MeshletPageConstants.PAGE_SIZE,
                lodLevel = (byte)(p & 3),
                compressionMethod = PageCompressionMethod.None,
            };
        }

        var meshEntry = new MeshAssetEntry(_assetManager, _engine.ResourceDatabase, _resourceManager, Guid.NewGuid(), Array.Empty<Guid>(), "BenchMesh");
        var payload = AssetPayload.FromMappedMemory(pMem, totalBytes);
        meshEntry.OnLoadContent(ref payload).ThrowIfFailed();
        _meshBaseOffset = _assetManager.MeshletStreamingManager.RegisterMesh(meshEntry, (uint)pageCount, new ReadOnlySpan<byte>(pMem + header->rootPageOffset, MeshletPageConstants.PAGE_SIZE));

        _meshRequestBuffer = new uint[MESHLET_BATCH_SIZE];
        var manager = _assetManager.MeshletStreamingManager;
        // Fill the entire 16,384-slot pool in batches so subsequent updates hit the eviction path.
        var cursor = 1u;
        var filled = 1u;
        while (filled < MESHLET_POOL_SLOTS)
        {
            var count = (int)Math.Min((uint)MESHLET_BATCH_SIZE, MESHLET_POOL_SLOTS - filled);
            for (var i = 0; i < count; i++)
            {
                _meshRequestBuffer[i] = _meshBaseOffset + cursor++;
            }
            manager.EnqueueRequests(_meshRequestBuffer.AsSpan(0, count));
            StepMeshletFrame(_meshFrame++);
            StepMeshletFrame(_meshFrame++);
            filled += (uint)count;
        }

        // Advance past quarantine window so all resident slots are eviction-eligible.
        for (var i = 0; i < 4; i++)
        {
            StepMeshletFrame(_meshFrame++);
        }

        _meshNextPageOffset = cursor;
        ResetMockLogs();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _vtQueueManager?.Dispose();
        _vtTilePool?.Dispose();
        _pageTable?.Dispose();
        _resourceManager.BeginFrame(99999);
        _assetManager.Dispose();
        _resourceManager.Dispose();
        _shaderLibrary.Dispose();
        _jobScheduler.Dispose();
        _graphicsAllocator.Dispose();
        _copyAllocator.Dispose();
        _scheduler.Dispose();
        _contentProvider.Dispose();
        _engine.Dispose();

        if (_vtPayloadPtr != 0)
        {
            NativeMemory.Free((void*)_vtPayloadPtr);
            _vtPayloadPtr = 0;
        }
        if (_meshPayloadPtr != 0)
        {
            NativeMemory.Free((void*)_meshPayloadPtr);
            _meshPayloadPtr = 0;
        }

#if GHOST_UNITTEST
        MockingCommandQueue.GlobalRecordedOps.Clear();
#endif
    }

    [Benchmark]
    public void GPUPageTable_FlushSparseDirty_64In64K()
    {
        _resourceManager.BeginFrame(_groupBenchFrame++);
        for (var i = 0u; i < 64u; i++)
        {
            _pageTable.SetPageResidency(i * 1000u, (uint)_groupBenchFrame + i);
        }

        var cmd = _scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd.Begin(_graphicsAllocator);
        _pageTable.FlushUpdates(_resourceManager, _engine.ResourceDatabase, cmd);
        cmd.End();
        _scheduler.Submit(cmd);
        _scheduler.Flush();
        ResetMockLogs();
    }

    [Benchmark]
    public int VT_TilePool_Evict64_Full32KPool()
    {
        var evicted = 0;
        _vtPoolFrame++;
        for (var i = 0; i < 64; i++)
        {
            if (_vtTilePool.TrySelectEvictionCandidate(_vtPoolFrame, out var victimSlot, out _, out _))
            {
                _vtTilePool.ReassignEvictedSlot(victimSlot, 1u, _vtNextTileId++, _vtPoolFrame, mip: (byte)(i % 6));
                _vtTilePool.MarkSlotResident(victimSlot, _vtPoolFrame);
                evicted++;
            }
        }
        return evicted;
    }

    [Benchmark]
    public int VT_TilePool_PressureEvict64_Full32KPool()
    {
        var evicted = 0;
        _vtPoolFrame++;
        for (var i = 0; i < 64; i++)
        {
            if (_vtTilePool.TrySelectPressureEvictionCandidate(4, out var victimSlot, out _, out _, _vtPoolFrame, allowSameMipOldest: false))
            {
                _vtTilePool.ReassignEvictedSlot(victimSlot, 1u, _vtNextTileId++, _vtPoolFrame, mip: 0);
                _vtTilePool.MarkSlotResident(victimSlot, _vtPoolFrame);
                evicted++;
            }
        }
        return evicted;
    }

    [Benchmark]
    public int VT_ScheduleBatch_4096Pending()
    {
        // Keep ~4096 pending requests queued across iterations to measure selection/sort cost.
        if (_vtQueueManager.PendingRequestCount < VT_PENDING_COUNT)
        {
            _vtQueueManager.ProcessResolvedFeedback(_vtQueueVtId, _vtFeedbackBuffer);
        }

        _resourceManager.BeginFrame((ulong)_vtQueueFrame);
        var ctx = CreateContext(_vtQueueFrame++);
        var cmd = _scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd.Begin(_graphicsAllocator);
        _vtQueueManager.Update(in ctx, cmd);
        cmd.End();
        _scheduler.Submit(cmd);
        _scheduler.Flush();

        // Finalize in-flight batch on next lightweight update so every iteration schedules again.
        ctx = CreateContext(_vtQueueFrame++);
        cmd = _scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd.Begin(_graphicsAllocator);
        _vtQueueManager.Update(in ctx, cmd);
        cmd.End();
        _scheduler.Submit(cmd);
        _scheduler.Flush();

        ResetMockLogs();
        return _vtQueueManager.PendingRequestCount;
    }

    [Benchmark]
    public int Meshlet_FullPool_EvictAndSchedule64()
    {
        var manager = _assetManager.MeshletStreamingManager;
        // Pick 64 guaranteed non-resident pages cycling past the current resident working set.
        var assigned = 0;
        var maxLocalPage = MESHLET_POOL_SLOTS + (uint)(MESHLET_BATCH_SIZE * 4);
        while (assigned < MESHLET_BATCH_SIZE)
        {
            var local = _meshNextPageOffset++;
            if (_meshNextPageOffset >= maxLocalPage)
            {
                _meshNextPageOffset = 1u;
            }

            var globalId = _meshBaseOffset + local;
            if (!manager.PageTable.IsPageResident(globalId))
            {
                _meshRequestBuffer[assigned++] = globalId;
            }
        }

        manager.EnqueueRequests(_meshRequestBuffer.AsSpan());
        StepMeshletFrame(_meshFrame++);
        // Finalize CopyQueue batch so next iteration enters SchedulePageUploadBatch cleanly.
        StepMeshletFrame(_meshFrame++);
        ResetMockLogs();
        return manager.InFlightBatchCount;
    }

    [Benchmark]
    public int VT_RegisterMaterialGroups_256Groups()
    {
        using var vtManager = new VirtualTextureStreamingManager(_engine.Device, _engine.ResourceAllocator, _engine.ResourceDatabase, frameBufferCount: 2u, tilePoolSlots: 64u, maxTilesPerFrame: 8, maxResolvesPerFrame: 8);
        Span<uint> srvs = stackalloc uint[4];
        for (var g = 0u; g < 256u; g++)
        {
            var baseSrv = 100u + g * 4u;
            srvs[0] = baseSrv;
            srvs[1] = baseSrv + 1u;
            srvs[2] = baseSrv + 2u;
            srvs[3] = baseSrv + 3u;
            vtManager.RegisterFeedbackGroupBySrv(srvs);
        }
        return vtManager.PendingRequestCount;
    }

    private RenderContext CreateContext(int frameIndex)
    {
        return new RenderContext
        {
            FrameScheduler = _scheduler,
            CopyCommandAllocator = _copyAllocator,
            GraphicsCommandAllocator = _graphicsAllocator,
            ResourceManager = _resourceManager,
            ResourceDatabase = _engine.ResourceDatabase,
            ResourceAllocator = _engine.ResourceAllocator,
            PipelineLibrary = _engine.PipelineLibrary,
            SwapChainManager = null!,
            ShaderLibrary = _shaderLibrary,
            FrameIndex = frameIndex,
            FrameBufferCount = 2,
        };
    }

    private void StepMeshletFrame(int frameIndex)
    {
        _resourceManager.BeginFrame((ulong)frameIndex);
        var ctx = CreateContext(frameIndex);
        var cmd = _scheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
        cmd.Begin(_graphicsAllocator);
        _assetManager.MeshletStreamingManager.Update(in ctx, cmd);
        cmd.End();
        _scheduler.Submit(cmd);
        _scheduler.Flush();
    }

    private void ResetMockLogs()
    {
        _engine.AcquiredCommandBuffers.Clear();
        _engine.ReturnedCommandBuffers.Clear();
#if GHOST_UNITTEST
        MockingCommandQueue.GlobalRecordedOps.Clear();
#endif
    }
}
