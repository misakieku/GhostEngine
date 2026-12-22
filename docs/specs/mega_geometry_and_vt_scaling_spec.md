# GhostEngine — Mega-Geometry & Massive Virtual Texturing Scaling Spec

## Target Workload

This specification defines the remaining architectural requirements to run a tech-demo-scale scene in GhostEngine:

- **Geometry**: **18 billion instanced triangles**, **3 billion unique triangles**
- **Textures**: **4,000 × 4K virtual textures**

The goal is bounded, predictable **VRAM** and **System RAM** usage, zero steady-state frame jitter/thrashing, and fast convergence under rapid camera movement.

---

## Current Baseline (Completed)

The following streaming foundations are already implemented in the engine:

- **Virtual Texturing (`VirtualTextureStreamingManager` & `VirtualTextureTilePool`)**:
  - D3D12 Sampler Feedback + 64 KB Reserved Textures + material group feedback sharing (`groupAnchorVtId`).
  - `VirtualTextureTilePool` lazy 64 MB heap growth (`SLOTS_PER_HEAP = 1024`), LRU/quarantine eviction, uniform-block deduplication, and finest-mip pressure eviction (`TrySelectPressureEvictionCandidate` / `TryQuarantineEvictFinestTile`).
  - Parallel decode to persistent upload ring on `CopyQueue` (default `32 tiles/frame` / `2 MB/frame` budget, `64 resolves/frame`).
- **Meshlet Streaming (`MeshletStreamingManager` & `PagePacker`)**:
  - `PagePacker` coarse-to-fine + 3D Morton bulk page sorting and material-matched `childPageCount` bounds.
  - Deduplicated disk pages (`DPAG` / `DiskPageCodec`) with GPU compute transcoding via `MeshletPageTranscode.gcomp`.
  - Zero-copy persistent `HeapType.Upload` ring + async `CopyQueue` batching + frame-quarantined slot eviction + contiguous dirty-range `GPUPageTable` flush.
  - Zero-allocation priority request queue (`lastRequestedFrame` desc, `lodLevel` desc, `globalPageID` asc) + `64 pages/frame` (`8 MB/frame`) default budget (`512 MB` default `MeshletStreamingPoolSizeMB` in `GhostRenderPipelineSettings`; `256 MB` internal fallback `DEFAULT_PAGE_POOL_SLOTS = 2048` in `MeshletStreamingManager`).
  - GPU residency touch bitmask (`residencyTouchBitmaskUav` → `ApplyResidencyTouches`) tracking active resident pool slots for true LRU eviction.
- **Content Mapping (`PackFileMapping` & `RuntimeContentProvider`)**:
  - OS memory-mapped pack files (`MemoryMappedFile.CreateFromFile`) returning direct mapped pointers (`AssetPayload.FromMappedMemory`) when `CompressionMethod.None`.
  - Both `MeshBaker` (`CompressOutput => false`) and `TextureBaker` (VT path) already disable pack-level compression so bulk pages/tiles are OS-demand-paged rather than copied into heap RAM.

---

## Remaining Requirements Specification

Each item below is an independent module/milestone to design, implement, test, and profile incrementally.

### 1. Virtual Address Space & Reserved-Buffer `GPUPagePool`

- **Problem**:
  - `GPUPageTable` is fixed-size (`DEFAULT_PAGE_TABLE_CAPACITY = 65_536`, `8 GB` max virtual meshlet pages across the entire scene) and hits `Logger.DebugAssert(_allocatedPages <= _capacity)` if exceeded.
  - `MeshletGroup.childPageIndex` and `MeshletGroup.childPageCount` are `ushort` (max `65,535` pages per single mesh asset).
  - `GPUPagePool` allocates one monolithic contiguous `GPUBuffer` (`512 MB` default, `2,048 MB` max), requiring a single large GPU heap allocation. `IResourceAllocator` / `D3D12ResourceAllocator` currently only implements `CreateReservedTexture`, not `CreateReservedBuffer`.
- **Specification**:
  1. Make `GPUPageTable` dynamically growable (or configurable up to `524_288`–`1_048_576` entries = `64–128 GB` virtual pages, `2–4 MB` GPU buffer) with safe `CopyBuffer` growth when meshes register. Resize `_streamingRequestsBitmaskGpuBuffer` and `_zeroBitmaskBuffer` in lockstep.
  2. Widen `MeshletGroup` child page references (or support 32-bit `uint` page indices for assets exceeding `65,535` pages) if single monolithic mesh assets exceed `8 GB`.
  3. Add `CreateReservedBuffer` to the RHI/D3D12 allocator and migrate `GPUPagePool` from a single committed buffer to a **D3D12 Reserved Buffer** with 64 KB tile heaps (`2` D3D12 tiles per `128 KB` page) so multi-GB physical pools can grow and commit/decommit in heap chunks. Resize `_slotInfos`, `_residencyTouchBitmaskGpuBuffer`, `_zeroTouchBitmaskBuffer`, and `_residencyTouchReadbackBuffers` and update `pagePoolSlotCount` in culling shaders when the pool grows.
- **Target Files**: [GPUPageTable.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/GPUPageTable.cs), [GPUPagePool.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/GPUPagePool.cs), [Meshlet.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/Meshlet.cs), [MeshletStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshletStreamingManager.cs), [IResourceAllocator.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Graphics.RHI/IResourceAllocator.cs), [D3D12ResourceAllocator.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Graphics.D3D12/D3D12ResourceAllocator.cs).

### 2. Pool Oversubscription & Thrash-Pressure Guard (Meshlet Streaming)

- **Problem**: While VT already has finest-mip pressure eviction (`TrySelectPressureEvictionCandidate`), `MeshletStreamingManager.TryAllocateOrEvictSlot` has no eviction-age tracking or LOD throttling. If a single stationary frame genuinely requests more than `GPUPagePool` slots (`MeshletStreamingPoolSizeMB`), LRU will cycle the oldest currently visible pages every frame.
- **Specification**:
  1. Track per-frame eviction age in `TryAllocateOrEvictSlot` (detect when evicted slots had `lastUsedFrame` within a recent active window, e.g., `<= 4` frames).
  2. Under sustained oversubscription pressure, automatically throttle fine refinement (deprioritize or skip `lodLevel == 0` requests first, and/or apply a bounded positive bias to `lodErrorThreshold` per frame) until active eviction pressure drops below threshold, allowing distant geometry to gracefully hold at LOD 1/2 instead of ping-ponging.
- **Target Files**: [MeshletStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshletStreamingManager.cs), [GhostRenderPipeline.Culling.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Culling.cs).

### 3. In-Page `Meshlet` Descriptors, Streamable Hierarchy & Pinned Root Pages

- **Problem**:
  - `MeshAssetEntry` currently uploads `Meshlet[]` (`96 B` each), `MeshletGroup[]` (`64 B`), and `MeshletHierarchyNode[]` (`32 B`) into permanently resident per-mesh GPU buffers. At 3B unique triangles (~24M+ LOD 0 meshlets before LOD chain), static `Meshlet` + group/hierarchy metadata consumes **~3–5+ GB of permanently pinned VRAM** even when most of the world is occluded or distant.
  - **Pinned Root Page 0 exhaustion & duplication**: `MeshletStreamingManager.RegisterMesh` permanently pins a full `128 KB` slot in `GPUPagePool` for every registered mesh's Root Page 0, while `MeshAssetEntry` *also* keeps Root Page 0 inside `Mesh_Buffer`. For `8,000+` unique meshes, pinned roots alone consume **≥ 1 GB** of `GPUPagePool` (exceeding the `512 MB` default).
  - `MeshletPageTranscode.gcomp` currently reads both child and parent `Meshlet` descriptors directly from the permanently resident `rawMeshBuf` (`job.meshRawBufferSrv`, `job.meshletBufferOffset`).
- **Specification**:
  1. Pack `Meshlet` cluster descriptors **inside** each `128 KB` streaming page (e.g., `PageHeader` → `Meshlet[]` → quantized positions → attributes → packed triangles) so inactive cluster descriptors consume zero VRAM.
  2. Split the cluster hierarchy into a pinned coarse top tree (Root Page 0 + top `K` hierarchy levels) plus streamable fine hierarchy/group pages so fine hierarchy nodes also stream on demand.
  3. Stop pinning dedicated `128 KB` `GPUPagePool` slots for every mesh's Root Page 0 and eliminate the `Mesh_Buffer` / `GPUPagePool` duplication — either sub-allocate small root payloads into shared packed root pages or keep them solely in a compact resident root buffer.
  4. Update `DiskPageCodec`, `PagePacker.cs`, `MeshletPageTranscode.gcomp` (resolving parent `Meshlet` headers from the parent's physical slot in `pagePool` instead of `rawMeshBuf`), `Mesh.hlsl`, `MeshletCullGraph.ggraph`, and visibility shaders to resolve `Meshlet` headers directly from `GPUPagePool` via `(physicalSlot * MESHLET_PAGE_SIZE + localOffset)`.
- **Target Files**: [PagePacker.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/PagePacker.cs), [DiskPageCodec.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/DiskPageCodec.cs), [MeshAssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshAssetEntry.cs), [MeshletPageTranscode.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletPageTranscode.gcomp), [Mesh.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Mesh.hlsl), [MeshletCullGraph.ggraph](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph).

### 4. Explicit Async Disk I/O (DirectStorage) & CPU Metadata Footprint

- **Problem**:
  - Although `PackFileMapping` already memory-maps uncompressed `.gmsh` and VT bulk payloads (so they are not eagerly copied into heap RAM), OS-mapped views over `60–150+ GB` of assets leave working-set eviction to the OS page cache and still require CPU-side Zstd decompression into the upload ring.
  - Per-asset CPU metadata is still allocated eagerly in managed/native memory: `_pageDirectory` and `_pageParentIndices` in `MeshAssetEntry`, `_mipInfos` and `_tileEntries` in `VirtualTextureAssetEntry`, and `residentSlots`, `tileStates`, and `minMipCpuData` in `VirtualTextureStreamingManager`.
- **Specification**:
  1. Stream bulk `128 KB` meshlet pages and `64 KB` VT tiles via explicit async file I/O or **DirectStorage** (`CPU`/`GPU` GDeflate/Zstd decompression) directly into the persistent upload ring / GPU pools to bypass CPU decompression overhead and keep System RAM usage bounded.
  2. Enforce a configurable CPU page/tile cache RAM budget with async prefetching and cancellation for out-of-view requests.
  3. Keep only compact headers, root data, and active/paged directories resident in CPU RAM (evicting or compacting metadata for idle/far assets).
- **Target Files**: [MeshAssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshAssetEntry.cs), [VirtualTextureAssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureAssetEntry.cs), [VirtualTextureStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.cs), [RuntimeContentProvider.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/RuntimeContentProvider.cs).

### 5. Two-Level Instance Culling for Mega-Instance Counts

- **Problem**:
  - `InstanceCullNode` runs one thread per scene instance linearly over `GPUScene`. While ~100K–500K instances execute comfortably, millions of instanced foliage/stone/prop elements (18B instanced triangles) saturate linear per-instance frustum/HZB checks.
  - `MeshletCullGraph.ggraph` currently declares `[NodeMaxDispatchGrid(65535, 1, 1)]` with `[NumThreads(64, 1, 1)]`, hard-capping `InstanceCullNode` at **4,194,240 instances**.
- **Specification**:
  1. Group static instances into spatial instance-clusters / chunks (e.g., 64–256 instances per chunk AABB).
  2. Add a coarse GPU chunk-cull pass (frustum + HZB occlusion) ahead of `InstanceCullNode` in `MeshletCullGraph.ggraph` to emit only visible chunks into Work Graph instance culling (also removing the single-axis 4.19M instance dispatch cap).
- **Target Files**: [GPUScene.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUScene.cs), [MeshletCullGraph.ggraph](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph), [GhostRenderPipeline.Culling.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Culling.cs).

### 6. Virtual Texturing Scale-Up (4,000 × 4K Textures)

- **Problems**:
  1. **Packed mip tail exhaustion**: `TryMapPackedMipTail` pins at least one `64 KB` tile per registered texture/slice (`4,000 × 64 KB = 256 MB`), consuming ~100% of the default `256 MB` (`4,096` slots) `VirtualTextureTilePool` before any visible mip streams in.
  2. **Blind round-robin feedback resolves**: `RecordReadbackResolves` resolves up to `_maxResolvesPerFrame = 64` anchor textures round-robin per frame. Across ~1,000+ materials (`4,000` textures), a cycle takes `16+` frames and wastes barriers/resolves on off-screen materials whose feedback is empty.
  3. **Per-texture `minMipTexture` overhead**: Creating `4,000` individual `R8_UInt` D3D12 textures wastes **~256 MB** in `64 KB` D3D12 resource alignment and triggers per-texture upload barriers in `FlushDirtyMinMipTextures`.
  4. **Unprioritized & O(N log N) tile queue**: `ScheduleTileUploadBatch` calls `_tileRequests.AsSpan().Sort()` over the entire queue plus a left-shift copy every frame, with no `lastRequestedFrame` recency field (only `mip desc, vtId asc, flatTileIndex asc`).
  5. **Array VT feedback gap & startup scaling**: `RecordReadbackResolves` currently skips `reg.arraySize != 1u`, so `Texture2DArray` VTs never resolve feedback. `ResolvePendingMaterialGroupsForSrvLocked` linearly scans all `_materialGroupSpans` on every registration (`O(textures × groups)`).
- **Specification**:
  1. **GPU `VT_TouchedBitmask`**: Maintain a `1 bit` per VT/anchor `RWByteAddressBuffer` (~512 B for 4,096 textures). Shading shaders test-and-set the sampled texture's bit; `RecordReadbackResolves` resolves **only touched textures** (skipping off-screen textures completely), with fallback periodic sweep only if idle.
  2. **Unified `minMip` Buffer / Atlas**: Replace `4,000` individual `minMipTexture` resources with a single `ByteAddressBuffer` / `StructuredBuffer` (`4,000 × 1 KB = 4 MB` total, zero `64 KB` alignment waste) updated via dirty-range copy, sampled by `vtId` in `SampleVirtualTexture2D*`.
  3. **Lazy / Shared Packed Mip Tails**: Stop pinning dedicated `64 KB` tiles in `_tilePool` for unregistered/off-screen textures; either map packed tails lazily on first GPU touch or sub-allocate small mip tails into shared `64 KB` tail tiles / a compact non-tiled fallback atlas, and raise default/demo `VirtualTexturePoolSizeMB` (`1024–2048 MB`).
  4. **Prioritized `_tileRequests` & Adaptive Burst Budget**: Track `lastRequestedFrame`, order pending tile requests by `(lastRequestedFrame desc, mip desc, uvRegionImportance)` using a bounded zero-alloc min-heap (matching `MeshletStreamingManager`, eliminating full sorts and left-shifts), and allow adaptive burst `MaxVirtualTextureTilesPerFrame` (`64–128`) + fast SIMD empty-feedback skip before enqueuing.
  5. **Array VT Resolve & Indexed Material Groups**: Support `Texture2DArray` feedback resolves (or explicit per-slice staging budget) and index pending material groups by `srvIndex` (`O(1)` lookup on registration).
- **Target Files**: [VirtualTextureStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.cs), [VirtualTextureTilePool.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureTilePool.cs), [GhostRenderPipelineSettings.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipelineSettings.cs), [Common.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Common.hlsl).

### 7. Streaming Scheduler & CPU/GPU Metadata Update Efficiency

- **Problems**:
  1. **O(poolSize) linear eviction scans**: `MeshletStreamingManager.TryAllocateOrEvictSlot` and `VirtualTextureTilePool.TrySelectEvictionCandidate` / `TrySelectPressureEvictionCandidate` linearly scan all slots on every eviction. At `2 GB` pools (`16,384` meshlet slots / `32,768` VT slots) with `64–128` evictions per frame, this causes millions of slot reads per frame on the CPU.
  2. **Full-span dirty flushes & global SRV indexing**:
     - `GPUPageTable.FlushUpdates` copies the entire contiguous range `[_dirtyMin.._dirtyMax]` — two dirty pages at opposite ends of a `1M`-entry table trigger a `4 MB` upload.
     - `VirtualTextureStreamingManager.FlushVtMetadataTable` indexes `_vtTableCpu` by global bindless `srvIndex` (including non-VT descriptors) and re-uploads `[0.._vtTableCount]` on every dirty change.
  3. **Batch skipping & transcode dispatch inefficiency**:
     - In `MeshletStreamingManager.SchedulePageUploadBatch`, non-deduplicated pages in a batch containing any deduplicated page are skipped *after* CPU Zstd decompression already ran, and hitting slot exhaustion calls `break` (dropping remaining already-decoded tasks for that frame).
     - `MeshletPageTranscode.gcomp` dispatches `uint3(maxMeshletsInBatch, jobCount, 1)` on the graphics queue (wasting threadgroups when page meshlet counts vary), creates two transient upload buffers per batch for job/parent descriptors, and issues full-pool `AllShading ↔ ComputeShading UAV` barriers on the graphics queue.
- **Specification**:
  1. Replace linear eviction scans with an **O(1) / amortized** intrusive doubly-linked LRU list or clock-sweep cursor in both `MeshletStreamingManager` and `VirtualTextureTilePool`.
  2. Replace full-span dirty flushes with coalesced dirty sub-ranges (or GPU scatter update) in `GPUPageTable.FlushUpdates`, and decouple `VT_MetadataTable` indexing from global bindless `srvIndex` (or index tightly by `vtId` / scatter-update dirty entries).
  3. Partition dedup vs. raw meshlet page batches *before* CPU decompression (avoiding wasted decode + skipped tasks), flatten `MeshletPageTranscode` to one threadgroup per meshlet using a small persistent descriptor ring, and evaluate running transcode on Async Compute.
- **Target Files**: [MeshletStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshletStreamingManager.cs), [VirtualTextureTilePool.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureTilePool.cs), [VirtualTextureStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.cs), [GPUPageTable.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/GPUPageTable.cs), [MeshletPageTranscode.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletPageTranscode.gcomp).

---

## Verification Benchmarks

When testing these milestones against the target tech-demo scene:

1. **Streaming Latency**: Fast 180° camera turns and instant camera cuts converge visible geometry and 4K textures within target budget (`< 1–2s`) with coarse-to-fine progressive refinement.
2. **Steady-State Stability**: Stationary camera reaches `0` page/tile uploads per frame (zero FIFO thrashing) and `0` managed allocations per frame in both `MeshletStreamingManager` and `VirtualTextureStreamingManager`.
3. **Full-Pool CPU Cost**: Eviction/scheduling time remains sub-millisecond per frame with `1–2 GB` `GPUPagePool` / `VirtualTextureTilePool` at 100% occupancy (no linear full-pool scans or full-span metadata copies).
4. **D3D12 Validation & Memory Budgets**: Clean execution under the D3D12 Debug Layer with bounded pool, pinned-root/tail, and metadata VRAM footprints within configured limits (`MeshletStreamingPoolSizeMB` / `VirtualTexturePoolSizeMB`).
