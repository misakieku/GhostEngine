# GhostEngine — Mega-Geometry & Massive Virtual Texturing Scaling Spec

## Target Workload

This specification defines the remaining architectural requirements to run a tech-demo-scale scene in GhostEngine:

- **Geometry**: **18 billion instanced triangles**, **3 billion unique triangles**
- **Textures**: **4,000 × 4K virtual textures**

The goal is bounded, predictable **VRAM** and **System RAM** usage, zero steady-state frame jitter/thrashing, and fast convergence under rapid camera movement.

---

## Current Baseline (Completed)

The following streaming foundations are already implemented in the engine:

- **Virtual Texturing (`VirtualTextureStreamingManager`)**: D3D12 Sampler Feedback + 64 KB Reserved Textures + `VirtualTextureTilePool` LRU/quarantine + parallel decode to persistent upload ring on `CopyQueue` + material group feedback sharing (`groupAnchorVtId`).
- **Meshlet Streaming (`MeshletStreamingManager` & `PagePacker`)**:
  - `PagePacker` coarse-to-fine + 3D Morton bulk page sorting and material-matched `childPageCount` bounds.
  - Zero-copy persistent `HeapType.Upload` ring + async `CopyQueue` batching + frame-quarantined slot eviction + contiguous dirty-range `GPUPageTable` flush.
  - Zero-allocation priority request queue (`lastRequestedFrame` desc, `lodLevel` desc, `globalPageID` asc) + `64 pages/frame` (8 MB/frame) default budget.
  - GPU residency touch bitmask (`residencyTouchBitmaskUav` -> `ApplyResidencyTouches`) tracking active resident pool slots for true LRU eviction.

---

## Remaining Requirements Specification

Each item below is an independent module/milestone to design, implement, test, and profile incrementally.

### 1. Virtual Address Space & Reserved-Buffer `GPUPagePool`

- **Problem**:
  - `GPUPageTable` defaults to `DEFAULT_PAGE_TABLE_CAPACITY = 65_536` (`8 GB` max virtual meshlet pages across the entire scene) and hits `DebugAssert(_allocatedPages <= _capacity)` if exceeded.
  - `MeshletGroup.childPageIndex` and `MeshletGroup.childPageCount` are `ushort` (max `65,535` pages per single mesh asset).
  - `GPUPagePool` allocates one monolithic contiguous `GPUBuffer` (`512 MB` default, `2,048 MB` max), requiring a single large GPU heap allocation.
- **Specification**:
  1. Make `GPUPageTable` dynamically growable (or configurable up to `524_288`–`1_048_576` entries = `64–128 GB` virtual pages, 2–4 MB GPU buffer) with safe `CopyBuffer` growth when meshes register.
  2. Widen `MeshletGroup` child page references (or support 32-bit `uint` page indices for assets exceeding 65,535 pages) if single monolithic mesh assets exceed 8 GB.
  3. Migrate `GPUPagePool` from a single committed buffer to a **D3D12 Reserved Buffer** (`CreateReservedBuffer` + 64 KB tile heaps, 2 D3D12 tiles per 128 KB page) so multi-GB physical pools can grow and commit/decommit in heap chunks without requiring one giant contiguous allocation.
- **Target Files**: [GPUPageTable.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/GPUPageTable.cs), [GPUPagePool.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/GPUPagePool.cs), [Meshlet.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/Meshlet.cs), [MeshletStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshletStreamingManager.cs).

### 2. Pool Oversubscription & Thrash-Pressure Guard

- **Problem**: Even with GPU-touch LRU (#3), if a single stationary frame genuinely requests more than `GPUPagePool` slots (`MeshletStreamingPoolSizeMB`), LRU will cycle the oldest currently visible pages every frame.
- **Specification**:
  1. Track per-frame eviction age in `TryAllocateOrEvictSlot` (detect when evicted slots had `lastUsedFrame` within a recent active window, e.g., `<= 4` frames).
  2. Under sustained oversubscription pressure, automatically throttle fine refinement (deprioritize or skip `lodLevel == 0` requests first, and/or apply a bounded positive bias to `lodErrorThreshold` per frame) until active eviction pressure drops below threshold, allowing distant geometry to gracefully hold at LOD 1/2 instead of ping-ponging.
- **Target Files**: [MeshletStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshletStreamingManager.cs), [GhostRenderPipeline.Culling.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Culling.cs).

### 3. In-Page `Meshlet` Descriptors & Streamable Hierarchy

- **Problem**:
  - `MeshAssetEntry` currently uploads `Meshlet[]` (`96 B` each), `MeshletGroup[]` (`64 B`), and `MeshletHierarchyNode[]` (`32 B`) into permanently resident per-mesh GPU buffers.
  - At 3B unique triangles (~24M+ LOD 0 meshlets before LOD chain), static `Meshlet` + group/hierarchy metadata consumes **~3–5+ GB of permanently pinned VRAM** even when most of the world is occluded or distant.
- **Specification**:
  1. Pack `Meshlet` cluster descriptors **inside** each 128 KB streaming page (e.g., `PageHeader` -> `Meshlet[]` -> quantized positions -> attributes -> packed triangles) so inactive cluster descriptors consume zero VRAM.
  2. Split the cluster hierarchy into a pinned coarse top tree (Root Page 0 + top `K` hierarchy levels) plus streamable fine hierarchy/group pages so fine hierarchy nodes also stream on demand.
  3. Update `Mesh.hlsl`, `MeshletCullGraph.ggraph`, `MeshletVisibilityShader`, and `PagePacker.cs` to resolve `Meshlet` headers directly from `GPUPagePool` via `(physicalSlot * MESHLET_PAGE_SIZE + localOffset)`.
- **Target Files**: [PagePacker.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/PagePacker.cs), [MeshAssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshAssetEntry.cs), [Mesh.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Mesh.hlsl), [MeshletCullGraph.ggraph](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph).

### 4. Demand-Paged Disk I/O (Memory-Mapped / DirectStorage)

- **Problem**: Holding whole baked `.gmsh` and `.gtex` payloads in resident process RAM (`AssetPayload`) does not scale when 3B unique triangles + 4,000 × 4K textures total 60–150+ GB on disk.
- **Specification**:
  1. Keep only small headers, page directories, and pinned root data in managed/native RAM (`< a few hundred MB` across the whole scene).
  2. Stream bulk 128 KB meshlet pages and 64 KB VT tiles on demand by `(fileHandle, fileOffset, compressedSize)` via OS memory-mapped file views or async **DirectStorage** (`CPU`/`GPU` Zstd/GDeflate decompression) directly into the persistent upload ring.
  3. Enforce a configurable CPU page/tile cache RAM budget with async prefetching and cancellation for out-of-view requests.
- **Target Files**: [MeshAssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/MeshAssetEntry.cs), [VirtualTextureStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.cs), content/streaming provider layer.

### 5. Two-Level Instance Culling for Mega-Instance Counts

- **Problem**: `InstanceCullNode` runs one thread per scene instance. While ~100K–500K instances execute comfortably, millions of instanced foliage/stone/prop elements (18B instanced triangles) saturate linear per-instance frustum/HZB checks.
- **Specification**:
  1. Group static instances into spatial instance-clusters / chunks (e.g., 64–256 instances per chunk AABB).
  2. Add a coarse GPU chunk-cull pass (frustum + HZB occlusion) ahead of `InstanceCullNode` in `MeshletCullGraph.ggraph` to emit only visible chunks into Work Graph instance culling.
- **Target Files**: `GPUScene`, [MeshletCullGraph.ggraph](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph), [GhostRenderPipeline.Culling.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Culling.cs).

### 6. Virtual Texturing Scale-Up (4,000 × 4K Textures)

- **Problems**:
  1. **Packed mip tail exhaustion**: `TryMapPackedMipTail` pins at least one `64 KB` tile per registered texture (`4,000 × 64 KB = 256 MB`), consuming ~98% of the default `256 MB` (`4,096` slots) `VirtualTextureTilePool` before any visible mip streams in.
  2. **Blind round-robin feedback resolves**: `RecordReadbackResolves` resolves up to `_maxResolvesPerFrame = 64` anchor textures round-robin per frame. Across ~1,000+ materials (4,000 textures), a cycle takes `16+` frames and wastes barriers/resolves on off-screen materials whose feedback is empty.
  3. **Per-texture `minMipTexture` overhead**: Creating 4,000 individual `32×32 R8_UInt` D3D12 textures wastes **~256 MB** in `64 KB` D3D12 resource alignment and triggers thousands of per-texture upload barriers.
  4. **Unprioritized tile queue**: `_tileRequests` drains without prioritizing active-frame visibility or coarsest mip first.
- **Specification**:
  1. **GPU `VT_TouchedBitmask`**: Maintain a `1 bit` per VT/anchor `RWByteAddressBuffer` (~512 B for 4,096 textures). Shading shaders test-and-set the sampled texture's bit; `RecordReadbackResolves` resolves **only touched textures** (skipping off-screen textures completely), with fallback periodic sweep only if idle.
  2. **Unified `minMip` Buffer / Atlas**: Replace 4,000 individual `minMipTexture` resources with a single `ByteAddressBuffer` / `StructuredBuffer` (4,000 × 1 KB = **4 MB total**, zero 64 KB alignment waste) updated via dirty-range copy, sampled by `vtId` in `SampleTexture2D*`.
  3. **Lazy / Shared Packed Mip Tails**: Stop pinning dedicated 64 KB tiles in `_tilePool` for unregistered/off-screen textures; either map packed tails lazily on first GPU touch, sub-allocate small mip tails into shared 64 KB tail tiles / a compact non-tiled fallback atlas, and raise default/demo `VirtualTexturePoolSizeMB` (`1024–2048 MB`).
  4. **Prioritized `_tileRequests` & Adaptive Burst Budget**: Order pending tile requests by `(lastRequestedFrame desc, mip desc, uvRegionImportance)` using a zero-alloc min-heap (matching `MeshletStreamingManager`), and allow adaptive burst `MaxVirtualTextureTilesPerFrame` (`64–128`) + fast SIMD empty-feedback skip before enqueuing.
- **Target Files**: [VirtualTextureStreamingManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.cs), [VirtualTextureTilePool.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureTilePool.cs), [GhostRenderPipelineSettings.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipelineSettings.cs), VT sampling `.hlsl` utilities & material/deferred texturing shaders.

---

## Verification Benchmarks

When testing these milestones against the target tech-demo scene:

1. **Streaming Latency**: Fast 180° camera turns and instant camera cuts converge visible geometry and 4K textures within target budget (`< 1–2s`) with coarse-to-fine progressive refinement.
2. **Steady-State Stability**: Stationary camera reaches `0` page/tile uploads per frame (zero FIFO thrashing) and `0` managed allocations per frame in both `MeshletStreamingManager` and `VirtualTextureStreamingManager`.
3. **D3D12 Validation**: Clean execution under the D3D12 Debug Layer with bounded pool/metadata VRAM footprint within configured limits (`MeshletStreamingPoolSizeMB` / `VirtualTexturePoolSizeMB`).
