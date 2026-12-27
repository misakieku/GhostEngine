# Virtual Shadow Maps (VSM) & Directional Clipmap Caching

This document details the architecture, GPU pipeline, toroidal clipmap caching, static/dynamic invalidation defenses, cross-page PCSS filtering, and Nsight profiling lessons behind GhostEngine's **Virtual Shadow Map (`_SHADOW_VIRTUALSHADOWMAP`)** system.

---

## 1. Architectural Overview & Scope

GhostEngine's VSM implementation focuses on the **primary directional light** (selectable via `ShadowMode.VirtualShadowMap`), keeping the pipeline lean and aligned with how many UE5 projects ship in production:

- **Primary directional light (opaque):** Persistent 16-level toroidal clipmaps (`16384 × 16384` virtual resolution per level, `128 × 128` pages of `128 × 128` texels).
- **Colored transparent directional shadows (Option A):** Reuses 1–2 stabilized near-range cascades via `AddTransparentDirectionalShadowPasses` (`skipOpaqueRaster: true`), depth-gated against `transmittanceDepthAtlas` in `ScreenSpaceDirectionalShadow.gcomp`.
- **Spot / Point / Rect lights:** Continues using `PunctualShadowCache` (EVSM / hardware comparison sampling, zero page-pool competition).
- **Multiple directional lights:** Explicitly out of scope.

### End-to-End Frame Pipeline

```mermaid
flowchart TD
    BEGIN["BeginVsmFrame (once/frame): Demotions + Streaming Drain + EnsureDynamicOnly"] --> SETUP["ComputeVsmClipmapViewsAndScroll (Z-anchored ortho + toroidal cornerOffset)"]
    SETUP --> SCROLL["VsmScrollInvalidate (free scrolled-out wrapped strips)"]
    SETUP --> MARK["VsmMarkPages (wave-coalesced VSM_REQ_ALLOCATE_STATIC + 4x4 receiver mask)"]
    MARK --> INV["VsmInvalidateInstances (dirty AABBs + receiver mask + 5-mip page HZB + ensureDynamicOnly)"]
    INV --> CACHE["VsmProcessCache (cache hits, static inv, dynamic refresh/copy, slot reclaim)"]
    CACHE --> FREE["VsmCollectFreeSlots (reset pageMeta on frame 1; 8-bucket oldest-first LRU count/prefix/scatter)"]
    FREE --> ALLOC["VsmAllocatePages (claim slots from free/evict, push clear/copy/hzb lists; async stats readback)"]
    ALLOC --> MIPS["VsmBuildPageFlagMips (dual groupshared mip pyramid 1..7)"]
    MIPS --> ARGS["VsmPrepareClearArgs (indirect args for Clear / Copy / HZB)"]
    ARGS --> CLR["VsmClearPages (clear dirty/new physical pages to 0)"]

    CLR --> SCULL["VsmStatic Cull (VsmCullGraph SM 6.8) -> PrepareIndirectArgs -> Scatter"]
    SCULL --> SHW["VsmStatic RasterHw (MS/PS InterlockedMax) + RasterSw (fixed-point Rasterizer.hlsl)"]
    SHW --> COPY["VsmCopyStaticToDynamic (copy clean static depth into dirty dynamic pages)"]
    COPY --> DCULL["VsmDynamic Cull -> PrepareIndirectArgs -> Scatter -> RasterHw + RasterSw"]
    DCULL --> HZB["VsmBuildPageHzb (5-mip 16x16 min-depth HZB for rendered static pages only)"]

    HZB --> SSDS["ScreenSpaceDirectionalShadow (2x2 quad page cache + GatherRed PCSS)"]
    HZB --> FOG["VolumetricFogLightInjection (single-tap composite VSM lookup)"]
    HZB --> DBG["VsmDebugVisualize (S2H HUD + 5 RenderPipelineDebugMode overlays)"]
```

---

## 2. Core Data Structures & Memory Layout

Implemented across [`VsmViewResource.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/VsmViewResource.cs), [`GhostRenderPipeline.Vsm.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Vsm.cs), and [`VsmCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmCommon.hlsl).

### 2.1 Virtual / Physical Pool Geometry
- **Virtual page grid:** `128 × 128` pages per clipmap (`16,384` virtual pages/level), `128 × 128` texels per page → `16,384 × 16,384` virtual texels per level.
- **Physical page pool:** Single `R32_Typeless` `Texture2D` (SRV `R32_Float`, UAV `R32_UInt`), `64` pages wide (`8192 px` wide). Default `VsmMaxPhysicalPages = 4096` (`8192 × 8192`, `256 MB`). Lazily allocated only when `ShadowMode.VirtualShadowMap` is active.
- **Reversed-Z depth:** `0` = cleared/empty, `1` = near, occluders written via `InterlockedMax` after early-depth rejection.
- **Page-table entry encoding (`uint`):**
  - Bit `31`: `VSM_PAGE_MAPPED_BIT` (`0x80000000`)
  - Bit `30`: `VSM_PAGE_DIRTY_BIT` (`0x40000000`) — write-protects clean cached pages in `VsmTryResolveWritablePhysicalPixel`
  - Bits `11..21`: physical page `Y` (`VSM_PAGE_COORD_MASK = 0x7FF`)
  - Bits `0..10`: physical page `X`
- **Optional buffers (lazily allocated only when enabled):**
  - `DynamicPageTableBuffer`, `DynamicCopyPairsBuffer`, `DynamicCopyArgsBuffer` (`VsmEnableSeparateStaticDynamic`)
  - `ReceiverMaskBuffer` (`VsmEnableReceiverMask`)

### 2.2 Single Source of Truth & Constants
Core geometry and flag bits are defined once in `GhostRenderPipeline.VsmConstants` (`[GenerateHLSL]`) and emitted to [`VsmConstants.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Generated/VsmConstants.hlsl), alongside `VSMProjectionData` and `VsmDirtyBounds`. `VsmViewResource` references `VsmConstants` directly, and `VsmCommon.hlsl` derives `VSM_FLAG_MIP1_OFFSET`..`VSM_FLAG_MIP7_OFFSET` and `VSM_FLAG_MIPS_PER_CLIPMAP` arithmetically from `VSM_LEVEL0_DIM_PAGES_XY`.

### 2.3 Camera-Invariant Toroidal Clipmaps & Z-Origin Anchoring
In `ComputeVsmClipmapViewsAndScroll`:
- Each clipmap level snaps its XY center to `pageWorldSize = extent / VSM_LEVEL0_DIM_PAGES_XY`.
- Because virtual UV `+V` points along `-lightUp`, the toroidal wrap offset is `newCorner = (snappedPageX & mask, (-snappedPageY) & mask)`, and wrapped coordinates are `(int2(virtualPageXY) + cornerOffset) & mask`.
- Scrolling only frees the newly exposed horizontal/vertical strips via [`VsmScrollInvalidate.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmScrollInvalidate.gcomp) (full reset if delta `>= 128` pages).
- **Z-Origin Anchoring (critical for caching):** Moving the camera along `lightDir` would shift orthographic depth values and cause page-aligned light/dark blocks between old and new cached pages. Anchoring the projection center at world-space `Z = 0` along `lightDir` (`anchoredCenterRWS = snappedCenterRWS - lightDir * camZ`, `halfDepthRange = max(2000, extent * 2)`) keeps stored depths strictly camera-invariant.

---

## 3. Caching & Invalidation Optimizations

To avoid collateral invalidation (one moving object forcing static forests/buildings to re-render), five defenses work together:

1. **Separate Static & Dynamic Layers + 8-Bucket Oldest-First GPU LRU:**
   - Static and dynamic page tables share the single `PhysicalPagePool` (differentiated by `VSM_META_FLAG_DYNAMIC` in `PhysicalPageMeta`).
   - [`VsmCollectFreeSlots.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmCollectFreeSlots.gcomp) partitions unused slots (`lastUsedFrame < frameNumber`) into 8 log2 age buckets (`bucket 0` = oldest `age >= 128`, `bucket 7` = youngest `age == 1`) via a 3-pass count → 1-thread prefix sum → scatter into `EvictSlotsBuffer`, so `VsmAllocatePages` always evicts oldest unused pages first.
   - `VsmCullGraph.ggraph` splits casters via a compact `1 bit / sparseInstanceId` dynamic bitmask (`DYNAMIC_BITMASK_MAX_INSTANCES = 131,072`, bounds-checked via `dynamicBitmaskWordCount`), packing the layer bit into `UnbinnedMeshletEntry.variantIndex` bit `15`.
   - `VsmCopyStaticToDynamic.gcomp` initializes dirty dynamic pages directly from the cached/fresh static page (no separate clear) after static rasterization and before dynamic rasterization.
   - **Overflow Defenses (`OVF > 0`):**
     - **Coarser-clipmap fallback:** when a pixel's preferred clipmap center page is unmapped, `SampleVsmDirectionalPCSS` (and `VolumetricFogLightInjection.gcomp`) probes up to `4` coarser clipmap levels before returning `1.0f` (lit).
     - **Pool-pressure adaptive `lodBias`:** a 4-slot async readback ring copies `StatsBuffer` (48 B) + `SlotCounters[0..3]` (16 B) after `VsmAllocatePages` with zero GPU stall. When `OVF > 0` or pool usage exceeds `92%`, `DynamicLodBias` ramps up (max `+4.0`); below `75%` it decays back toward `0`. Changing `lodBias` does not reset the cache because clipmap world grids remain unchanged.
2. **Auto Static ↔ Dynamic Promotion / Demotion:**
   - Instances that update for `>= VSM_PROMOTE_MOVING_STREAK (2)` consecutive frames promote to the dynamic layer; settled dynamic instances demote back after `VSM_DEMOTE_STILL_FRAMES (32)` still frames.
   - Both transitions invalidate both layers once and reclaim unused dynamic slots (`VSM_REQ_FREE_DYNAMIC`) when no other dynamic caster touches the page.
   - An `ensureDynamicOnly` flag (`bit 2` of `VsmDirtyBounds`) guarantees temporarily still dynamic casters still allocate dynamic overlay pages on newly visible, scrolled-in, or reset pages without disturbing already-cached dynamic pages.
3. **4×4 Page Receiver Masks:**
   - [`VsmMarkPages.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmMarkPages.gcomp) stamps a 16-bit mask of `32 × 32` texel sub-page cells per virtual page.
   - [`VsmInvalidateInstances.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmInvalidateInstances.gcomp) skips invalidating pages with zero overlapping receiver bits.
4. **Per-Page 5-Mip Reversed-Z HZB Occlusion Culling:**
   - [`VsmBuildPageHzb.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmBuildPageHzb.gcomp) updates a `16 × 16` → `1 × 1` min-depth HZB **only for rendered static pages**.
   - During invalidation, casters with `objMaxZ + 1e-6f < minDepth` are skipped (epsilon avoids light-parallel planes self-occluding).
   - Small casters below the detail-geometry cutoff (`radius / worldTexelSize < 1.5f`) skip coarse clipmap levels.
5. **Hierarchical Page-Flag Mip Pyramid & Streaming Throttle:**
   - [`VsmBuildPageFlagMips.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmBuildPageFlagMips.gcomp) reduces `pageFlags` into mips `1..7` in one threadgroup using ping-pong `groupshared` buffers (`s_MipA` / `s_MipB`).
   - `VsmOverlapsAnyFlagBit` performs O(1) wrapped-rect overlap culling across `InstanceChunkCullNode`, `InstanceCullNode`, and `MeshletCullNode`.
   - `OnVsmMeshesStreamed` queues invalidated bounds into a FIFO drained at `VSM_MAX_STREAMING_INVALIDATIONS_PER_FRAME = 16`.

---

## 4. Rasterization & Filtering

### 4.1 HW + SW Hybrid Rasterization
- **HW path** ([`VsmRaster.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmRaster.hlsl)): Mesh shader (`PassSemantic.VsmShadow`) with `SV_ClipDistance0`, front-face culling (CW in NDC), alpha-clip support, and writable-page-gated `InterlockedMax`. Dispatched via the shared `DispatchShadowGeometryBins(..., PassSemantic.VsmShadow)` helper.
- **SW path** ([`VsmRasterizeSw.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmRasterizeSw.gcomp)): Reuses `SetupTriangle<16u, ...>` and `RasterizeTri_Adaptive` from [`Rasterizer.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/Rasterizer.hlsl) with a `VsmShadowDepthPixelWriter` (`16×` subpixel precision fits `16384²` cleanly in float32: `16384 × 16 = 2^18`), providing top-left fill rule and scissor clipping.
- **Hot-reload:** `VsmPipelineResource.EnsureWorkGraphProgram` resolves `VsmCullGraph.ggraph` through `AssetManager.ShaderVariants` using `viewKeywords`.

### 4.2 Why Cross-Page Bilinear + Multi-Page PCSS (Over SMRT)
GhostEngine's `ScreenSpaceDirectionalShadow` writes a single `shadowMask` directly into `DeferredLighting` with no temporal shadow denoiser. UE5-style SMRT has comparable raw trace cost (`16–64` lookups) but produces visible low-ray-count noise without TSR/TAA or a dedicated denoiser.

Instead, `SampleVsmDirectionalPCSS` in [`VsmCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmCommon.hlsl):
- Reuses GhostEngine's existing `DirectionalPcssParams`, 64-tap Fibonacci spiral disk ([`ShadowSampling.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowSampling.hlsl)), `InterleavedGradientNoise`, and `sunDiskAngularDiameter` (matching `_SHADOW_SHADOWMAP_HIGH` penumbra softness).
- Caps blocker/filter search radius at `48` virtual texels (`< 64 = VSM_PAGE_SIZE / 2`), guaranteeing **100%** of taps stay inside **one `2 × 2` page quadrant** (`VsmQuadPageCache`).
- Uses a clipmap-scaled reversed-Z bias (`max(8/2^24, 1.5 * worldTexelSize * ndcDepthScale) + slopeBias * clampedSlope`) instead of a large constant `1/65536` offset (~6 cm at `farPlane = 4000m`).

### 4.3 CLOD LOD-Mismatch Self-Shadowing Defenses & Far-Clipmap Dynamic Cutoff

When main-camera CLOD selects a finer meshlet than the VSM shadow view (especially on curved or skinned characters), the coarser shadow-map triangles can protrude in front of the main-camera surface and create blotchy self-shadowing patches. Four mechanisms address this cleanly:

1. **Finer Shadow CLOD Selection (`VsmLodErrorScale`, default `0.5f`):** Multiplies `VSMProjectionData.lodErrorThreshold` in `ComputeVsmClipmapViewsAndScroll` so VSM selects finer CLOD clusters than the main camera, cutting geometric surface divergence at the source.
2. **Camera-Pixel-Scaled Receiver Normal Bias (`VsmNormalBiasScale`, default `1.5f`):** `VsmComputeReceiverNormalBias` in [`VsmCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmCommon.hlsl) offsets receivers along `normalWS` by `max(texelNormalBias, normalBiasScale * mainCamWorldPixel)` (derived from `g_ViewData.projectionMatrix[1][1]` and `screenSize.y`), tracking main-camera CLOD error across clipmap transitions without large constant offsets.
3. **UE5-Style Screen-Space Smart Shadow Bias Ray (`TraceVsmScreenRayOffset` / `VsmScreenRayLength`, default `0.015f`):**
   - Implemented in [`ScreenSpaceTracing.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ScreenSpaceTracing.hlsl) and called from [`ScreenSpaceDirectionalShadow.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ScreenSpaceDirectionalShadow.gcomp) before `SampleVsmDirectionalPCSS`.
   - Traces 8 IGN-dithered steps along `L` over `zView * VsmScreenRayLength` starting from the **already normal-biased** receiver surface (`positionRWS + normalWS * rayNormalBias`).
   - **Never shadows pixels directly:** it only returns a safe world-space `rayStartOffset` along `L` to advance `receiverDepth` clear of ambiguous receiver geometry.
   - **No thickness threshold:** the instant `sampleUVz.z < sampleDepth` (Reversed-Z: behind *any* scene geometry, even thin foreground rims like armor pauldrons), it stops and backs up by `1.5 * step`.
   - **Non-stacking bias:** `SampleVsmDirectionalPCSS` applies `max(rayStartOffset * ndcDepthScale, baseBias + slopeBias)` (matching UE5's `SMRTClipmapRayInitialize`) without shifting clipmap level selection, preventing double-biasing and shadow gaps.
4. **Far-Clipmap Dynamic & Skinning Cutoff (`VsmMaxDynamicClipmapLevel`, default `5u`):**
   - Matching UE5's distant-clipmap WPO/animation disable, `VSMProjectionData.cornerOffset.z` is set to `1` for clipmap levels `> VsmMaxDynamicClipmapLevel`.
   - In those coarse distant clipmaps: `VsmInvalidateInstances.gcomp` skips per-frame dynamic invalidations (except full static+dynamic layer transitions), `GhostRenderPipeline.Vsm.cs` caps `VsmDynamic` cull/raster dispatch to `min(clipmapCount, VsmMaxDynamicClipmapLevel + 1)`, and `VsmCullGraph.ggraph`, `VsmRaster.hlsl`, and `VsmRasterizeSw.gcomp` treat dynamic/skinned casters as static bind-pose geometry with zero GPU skinning.

---

## 5. Debug Visualization & S2H Overlay

Registered via the single-sink debug system in [`GhostRenderPipeline.Debug.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Debug.cs) and rendered by [`VsmDebugVisualize.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmDebugVisualize.gcomp) using EA's **ShaderToHuman** (`S2H`):
- `F3` / `Shift+F3` cycles `ShadowMode` in `TestGame`; `F1` / `Shift+F1` cycles `RenderPipelineDebugMode`.
- Modes: `VsmPageStateHeatmap`, `VsmClipmapLevels`, `VsmStaticDynamicLayer`, `VsmReceiverMask`, `VsmInvalidation`.
- Live HUD counters (`StatsBuffer`, 12 uints): `REQ`, `HIT%`, `S-INV`, `D-INV`, `NEW`, `CPY`, `CLR`, `HZBC`, `RMC`, `EVT`, `OVF`.

---

## 6. Nsight Profiling Results & Optimization Lessons

Profiled on `RenderingTestScene` (`20 × 20` floor, `100` dragons, `1` sun, `maxDistance = 50m`) against the HW+SW hybrid CSM baseline (`0.27 ms`).

### 6.1 `ScreenSpaceDirectionalShadow` (`0.61 ms` → `~0.56 ms`)

| Stage | Baseline (`vsm.csv`, 79,406) | `VsmQuadPageCache` (`vsm3.csv`, 76,540) | Takeaway |
| :--- | :---: | :---: | :--- |
| Page-table loads (`L59` + `L156`) | **27,518 (34.7%)** | **3,033 (3.9%)** | **9.1× reduction** by pre-resolving `2×2` quadrant once |
| Blocker search wait | **27,065 (34.1%)** | **4,060 (5.3%)** | **6.7× reduction** with zero in-loop page-table loads |
| Contact shadows (shared w/ CSM) | 11,066 (13.9%) | 17,369 (22.7%) | Exposed as #1 line once VSM stalls dropped |
| Bilinear filter | 2,092 (2.6%) | 5,864 (7.7%) | Motivated replacing 4× `Load` with 1× `GatherRed` |

Key lessons from the intermediate `vsm2.csv` regression (`88,610` samples):
1. **Branching on "strictly inside center page" (`searchRadius = 49` on `128²`) covers only `5.5%` of a page**, causing `94.5%` of pixels to hit the slow serialized loop and warps to diverge through *both* paths. Replacing it with a **branchless `VsmQuadPageCache`** eliminated divergence entirely.
2. **4-way blocker batching pushed VGPRs from `27 → 53`**, halving occupancy (even slowing shared Contact Shadows!). Packing `VsmQuadPageCache` into `uint + uint4`, switching to **2-way batching**, using **1× `GatherRed`** on interior bilinear taps, and using **unsigned bounds checks** (`any((uint2)px >= 16384u)`) cut both register pressure and texture throttling.
3. **Why CSM is still faster to sample in `RenderingTestScene`:** Hardware `SampleCmpLevelZero` beats software page-table indirection + `GatherRed` per pixel in a tiny scene. VSM wins on **total frame time** in large, dense, mostly-static worlds where stationary shadow rasterization drops near zero and cascade VRAM/shimmer collapse.

### 6.2 `VsmMarkPages` (~10× Faster)
`vsmmark.csv` (`22,088` samples) showed `LoadData<VSMProjectionData>` taking **32.9%** (`Texture Throttle 98%`) and colliding per-pixel `InterlockedOr` atomics taking **6.3%** with a long tail.
- **Wave-scalarized projection load:** `LoadMarkProjection` loads `VSMProjectionData` on lane 0 only when `WaveActiveAllEqual(level)` and broadcasts via `WaveReadLaneFirst` (no brittle hardcoded struct byte offsets — DXC dead-strips unused fields).
- **Wave-level atomic coalescing:** `CoalescedMarkPage` collapses duplicate page writes into 1 `pageFlags` + 1 merged `receiverMask` atomic per unique page per wave (handling all 4 `uint4` lanes of `WaveActiveBallot` for Wave32/64/128 safety).

---

## 7. Notable Bugs Caught & Pitfalls Avoided

- **Missing `PhysicalPageMetaBuffer` reset on `didFullReset`:** Turning on VSM while not looking at the floor left most slots unclaimed on frame 1; stale/zero `ownerPageIndex != VSM_META_FREE_INDEX` caused frame 2+ to route unclaimed slots into `evictSlots` and overwrite valid `pageTable` entries (static page-aligned white strips). Fixed in [`VsmCollectFreeSlots.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmCollectFreeSlots.gcomp) by resetting metadata to `(VSM_META_FREE_INDEX, 0, 0, 0)` on `frameNumber <= 1u`.
- **`VSM_ProjectionData` buffer usage:** `LoadData<T>` reads `ByteAddressBuffer`, requiring `BufferUsage.Raw` rather than `BufferUsage.Structured`.
- **Unparenthesized `#define`s from `Ghost.ShaderMetadataTool`:** Always use literal hex/uint constants in `[GenerateHLSL]` structs.
- **Multi-view state corruption:** Moving `UpdateVsmDynamicDemotions()`, `DrainVsmStreamingInvalidations()`, and `_vsmPendingDirtyBounds.Clear()` into frame-level `BeginVsmFrame()` / `EndVsmFrame()` keeps multiple views from stealing each other's invalidations or ticking demotions N× too fast.
- **Duplicate `_vsmDynamicInstanceIds` entries:** Tracked via `inDynamicList` on `VsmInstanceBoundsRecord` (preserved across `OnVsmInstanceRemoved`).
- **`dynamicBitmaskSrv` OOB past 131,072 sparse instances:** Guarded with `dynamicBitmaskWordCount` in `VsmCullGraph.ggraph`.
- **Avoid magic offsets:** Prefer `LoadData<T>` (relying on DXC dead-field elimination, or splitting large structs into sub-structs indexed by `sizeof(A)`) and derived macros over raw byte/mip literals.
- **Never reuse `TraceScreenContactShadow` for VSM `RayStartOffset`:** Returning `0.0f` directly on contact-ray hits caused hash-dithered black self-shadowing speckle on grazing curved surfaces, while its thickness threshold + `1.5 cm` floor + stacked bias jumped over thin foreground occluders (e.g., shoulder pauldrons) and created bright shadow gaps. Replaced with the dedicated UE5-style `TraceVsmScreenRayOffset` (no direct shadowing, no thickness check, `1.5 * step` backoff, non-stacking `max` bias).

---

## 8. Known Open-World Limitations & Potential Follow-Ups

- **Meshlet streaming invalidations (`OnVsmMeshesStreamed`):**
  - Currently queues every instance of a newly streamed mesh (shared meshes can amplify a single page upload into hundreds of entries), re-queues without deduplication across progressive `LOD3 → LOD0` uploads, and consumes the `16`/frame instance budget even for off-screen/unmapped instances.
  - Invalidates all clipmaps passing `radius / worldTexelSize >= 1.5f` instead of skipping coarse clipmaps whose `lodErrorThreshold` is already satisfied by the previous LOD.
  - The budget caps **instance count**, not **dirty-page count** — 16 huge buildings arriving together still trigger a spike.
  - Changes to `MeshletStreamingManager.DynamicLodErrorBias` without new page uploads leave cached static pages at their previous LOD until scrolled out, evicted, or invalidated.
  - Fix order for open worlds: deduplicate & distance-prioritize the queue → pass streamed LOD error to skip coarse clipmaps → add a per-frame dirty-page re-render budget (keeping old LOD depth until refreshed).
- **Large-triangle HW overdraw:** Tier 1 (`SV_ClipDistance0` dirty-rect clipping + per-triangle `cullPrim` in `VsmRaster.hlsl`) is implemented; for giant triangles spanning opposite dirty corners, consider Tier 3 (`(meshlet, dirtyPage)` expansion in `VsmCullGraph.ggraph` + constant physical page coord to drop per-pixel `pageTable.Load()`).
- **`ensureDynamicOnly` scaling:** Re-uploading all active dynamic instance bounds every frame from `BeginVsmFrame()` works for dozens of movers; move to a GPU-resident dynamic bounds buffer if dynamic/WPO caster count reaches hundreds or thousands.
- **Border marking width vs. PCSS radius:** `VsmMarkPages.gcomp` marks neighbors within `4–5 px` while PCSS clamps search radius at `48 px`; near mapped→unmapped page boundaries, `VsmQuadPageCache` renormalizes and narrows the penumbra.
- Add a large-scale **`VsmStressTestScene`** (`500m–1km` world, dense static casters, moving dynamic casters, off-screen casters) to benchmark VSM vs. CSM on **total frame time**.
- Optional **per-light `ShadowTechnique`** (`CachedAtlas` vs `VirtualShadowMap`) on `PunctualLight` if a scene ever hits `PunctualShadowCache` resolution or VRAM limits.
- Optional **colored transparent shadows in `VolumetricFogLightInjection.gcomp`** under VSM (reusing Option A transmittance cascades).
- Optional **SMRT** directional mode if/when GhostEngine adds a temporal shadow denoiser.
- WPO disable distance hook (can reuse `VSMProjectionData.cornerOffset.z` from `VsmMaxDynamicClipmapLevel`) and mass-invalidation page-budget throttling once WPO materials land.
