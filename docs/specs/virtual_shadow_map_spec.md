# GhostEngine — Virtual Shadow Map (VSM) Specification

## 1. Goals & Non-Goals

This specification defines the architecture, GPU data layouts, RenderGraph passes, invalidation optimizations, and incremental milestone plan for adding **Virtual Shadow Maps (VSM)** to GhostEngine under the pipeline keyword `_SHADOW_VIRTUALSHADOWMAP`.

### Goals
- Add `ShadowMode.VirtualShadowMap` alongside `ShadowMode.ShadowMap` and `ShadowMode.RayTraced` (no backward-compatibility shims required for WIP paths).
- Provide high-resolution, stable, world-snapped shadows for the primary directional light via **clipmap VSMs**, and on-demand **mipmapped VSMs** for punctual/area lights (Spot, Point, Rect).
- Keep marking, invalidation, page allocation, HZB building, culling, and rasterization **100% GPU-driven** (zero CPU readbacks in the steady-state frame loop).
- Reuse GhostEngine's existing mesh-shader, work-graph, software-rasterizer, HZB, and streaming infrastructure.
- Make **cache invalidation** fast and resilient under dynamic objects, WPO/foliage, and meshlet streaming—avoiding the worst-case "single moving prop nukes a whole forest page" stall seen in naive VSM implementations.

### Non-Goals
- **Multi-directional shadow-casting lights** (out of scope; GhostEngine uses a single primary directional light for VSM—same as nearly all production games/engines, avoiding 2× clipmap pool, marking, and invalidation cost).
- **Virtualizing colored transparent shadows** (VSM handles opaque shadows; colored transparent shadows continue using 1–2 stabilized near-range cascades via the existing `AddTransparentDirectionalShadowPasses` path—see Section 7).
- Replacing `ShadowMode.RayTraced` or `DirectLightingMode.Stochastic` (RIS).

---

## 2. Existing GhostEngine Baseline (Reused Foundations)

GhostEngine already enforces hardware capabilities and provides subsystems that map directly onto VSM:

| Existing Subsystem | Location | VSM Role |
|---|---|---|
| Required GPU features (`MeshShaders`, `BindlessResources`, `Int64Atomics`, `Int64AtomicsOnTypedResources`, `WorkGraphs`) | [GhostRenderPipeline.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.cs) | Directly supports work-graph culling, atomic page marking, and `InterlockedMax` shadow writes |
| Two-pass visibility culling + HZB + `HzbContext` | [GhostRenderPipeline.Culling.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Culling.cs) | Pattern & utilities reused for VSM page HZB building and occlusion culling |
| GPU scene + sparse/dense delta uploads (`UpdateInstanceData`, `RemoveRequest`) | [GPUScene.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUScene.cs), [GhostRenderPipeline.UpdateGPUScene.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.UpdateGPUScene.cs) | Direct source of truth for GPU-driven dirty instance invalidation |
| Spatial instance chunking (`InstanceChunkManager`) | [InstanceChunkManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/InstanceChunkManager.cs) | Coarse chunk bounds culling inside VSM work graph |
| Shadow work graph & dual HW/SW rasterizers | [ShadowCullGraph.ggraph](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/ShadowCullGraph.ggraph), [ShadowRaster.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowRaster.hlsl), [RasterizeShadowSw.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/RasterizeShadowSw.gcomp) | Reused/extended for physical-page remapped depth rasterization (`InterlockedMax` reversed-Z) |
| Per-view persistent resource lifecycle | [GPUViewManager.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUViewManager.cs) | Hosts persistent `VsmViewResource` (page tables, clipmap state, history buffers) |
| Meshlet streaming hooks | [GhostRenderPipeline.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.cs), [PunctualShadowCache.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/PunctualShadowCache.cs) | Signals newly uploaded meshes for targeted page invalidation |
| Keyword plumbing | [GhostRenderPipeline.Prepare.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Prepare.cs), [LitTemplate.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.DSL/ShaderCompiler/Templates/LitTemplate.cs), [ScreenSpaceDirectionalShadow.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ScreenSpaceDirectionalShadow.gcomp) | Existing `SHADOW_MODE` keyword group extended with `_SHADOW_VIRTUALSHADOWMAP` |

---

## 3. Pipeline Keyword & Integration Contract

- **Enum**: Add `VirtualShadowMap` to `ShadowMode` in [LightingVolumeSettings.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Volumes/LightingVolumeSettings.cs).
- **Keyword**: Register `_SHADOW_VIRTUALSHADOWMAP` (`s_kwShadowVirtualShadowMap`) in [GhostRenderPipeline.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.cs) and emit it from `BuildViewKeywords` in [GhostRenderPipeline.Prepare.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Prepare.cs).
- **Shader keyword groups** (add `_SHADOW_VIRTUALSHADOWMAP` alongside `_SHADOW_SHADOWMAP_LOW`, `_SHADOW_SHADOWMAP_HIGH`, `_SHADOW_RAYTRACED`):
  - [LitTemplate.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.DSL/ShaderCompiler/Templates/LitTemplate.cs) — `DeferredLighting` and `TransparentForward` passes.
  - [ScreenSpaceDirectionalShadow.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ScreenSpaceDirectionalShadow.gcomp).
- **Blackboard contract**: Add `VsmPassData` (or extend `ShadowMapPassData` — prefer a dedicated `VsmPassData` struct in [GhostRenderPipeline.PassData.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.PassData.cs) so `ShadowMap` and `VirtualShadowMap` fields do not bloat each other, while downstream consumers guard with `Blackboard.TryGet`).
- **Downstream consumers to update**:
  - [ShadowSampling.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowSampling.hlsl)
  - [GhostRenderPipeline.Lighting.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Lighting.cs)
  - [GhostRenderPipeline.OIT.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.OIT.cs)
  - [VolumetricFogLightInjection.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VolumetricFogLightInjection.gcomp) (and [GhostRenderPipeline.VolumetricFog.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.VolumetricFog.cs))
- **Pipeline settings** ([GhostRenderPipelineSettings.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipelineSettings.cs)):
  - `VsmMaxPhysicalPages` (default `4096` → `8192×8192` equivalent per 128×128 page layer = `256 MB` for `R32_Typeless`; range `1024..8192`).
  - `VsmClipmapLevelCount` (default `16`, or configurable `8..22` covering near-cm to km scale).
  - `VsmClipmapFirstLevelExtent` / `VsmResolutionLodBias`.
  - `VsmEnableSeparateStaticDynamic` (default `true` from Milestone 3 onward).
  - `VsmEnableReceiverMask` (default `true` from Milestone 3 onward).
  - Reuse `RenderPipelineDebugMode` (`VsmPageStateHeatmap`, `VsmClipmapLevels`, `VsmStaticDynamicLayer`, `VsmReceiverMask`, `VsmInvalidation`).

---

## 4. Virtual & Physical Memory Architecture

### 4.1 Core Constants (Reference: UE5 VSM Layout)

| Constant | Value | Notes |
|---|---|---|
| `VSM_PAGE_SIZE` | `128` | 128×128 texels per physical page (`64 KB` per `R32` page) |
| `VSM_LOG2_PAGE_SIZE` | `7` | Bit shift for page addressing |
| `VSM_LEVEL0_DIM_PAGES_XY` | `128` | 128×128 virtual pages at mip 0 |
| `VSM_VIRTUAL_MAX_RESOLUTION_XY` | `16384` | `128 * 128` virtual texels per side |
| `VSM_MAX_MIP_LEVELS` | `8` | `128 -> 64 -> 32 -> 16 -> 8 -> 4 -> 2 -> 1` pages |
| `VSM_PAGE_TABLE_SIZE_PER_VSM` | `21,845` | Sum of mip pyramid pages (`(4^8 - 1) / 3`) |
| `VSM_PHYSICAL_POOL_WIDTH_PAGES` | `64` | Physical pages per atlas row (`64 * 128 = 8192` texels) |
| `VSM_DEFAULT_MAX_PHYSICAL_PAGES` | `4096` | `64×64` pages = `256 MB` per `R32` slice |

> **VRAM note**: Static vs. Dynamic separation can either use (a) a **2-slice `Texture2DArray`** (`slice 0 = Static`, `slice 1 = Dynamic`, simplest indexing, `512 MB` at 4096 pages) or (b) a **single shared pool** where each virtual page allocates a static slot and *lazily* allocates a dynamic slot only when a dynamic caster touches that page (better VRAM when >80% of pages are static, requires one extra `uint` or split slot lookup). **Default plan**: Start with a single-layer pool in Milestone 1–2; adopt **lazy dual-slot allocation inside one shared pool** in Milestone 3 (or 2-slice array if profiling shows simplicity/cache wins).

### 4.2 Core GPU Data Structures

```hlsl
// Packed physical page entry stored in PageTable (one uint per virtual page slot)
// Bit layout:
//   [10:0]  pageX (0..2047)
//   [21:11] pageY (0..2047)
//   [29:22] mipOrLayer / reserved
//   [30]    VSM_IS_ANY_ALLOCATED
//   [31]    VSM_IS_MAPPED (valid physical backing this frame)

// Per-virtual-page flags (PageFlags + Hierarchical Mip Pyramid)
#define VSM_FLAG_ALLOCATED              (1u << 0)  // Has a physical page mapping
#define VSM_FLAG_STATIC_UNCACHED        (1u << 1)  // Needs static geometry rasterization this frame
#define VSM_FLAG_DYNAMIC_UNCACHED       (1u << 2)  // Needs dynamic geometry rasterization this frame
#define VSM_FLAG_DETAIL_GEOMETRY        (1u << 3)  // Contains fine/detail casters
#define VSM_FLAG_NEEDS_STATIC_COPY      (1u << 4)  // Copy static depth -> dynamic before dynamic pass
#define VSM_FLAG_DIRTY                  (1u << 5)  // Marked invalidated since last render
#define VSM_FLAG_IS_SINGLE_PAGE         (1u << 6)  // Single-page coarse fallback

// Transient per-frame request flags written via InterlockedOr
#define VSM_REQ_ALLOCATE_STATIC         (1u << 0)
#define VSM_REQ_ALLOCATE_DYNAMIC        (1u << 1)
#define VSM_REQ_INVALIDATE_STATIC       (1u << 2)
#define VSM_REQ_INVALIDATE_DYNAMIC      (1u << 3)
#define VSM_REQ_WPO_FORCE_DYNAMIC       (1u << 4)

struct VSMPhysicalPageMetaData
{
    uint flags;             // Active, static/dynamic, dirty, age state
    uint lastRequestedFrame;
    uint virtualShadowMapId;
    uint mipLevel;
    uint2 virtualPageCoord;
    uint2 pad;
};

struct VSMProjectionData
{
    float4x4 worldToShadowView;
    float4x4 shadowViewToClip;
    float4x4 worldToShadowUV;
    float3 lightDirectionOrPosRWS;
    uint lightType;                     // 0=Directional, 1=Point, 2=Spot, 3=Rect
    int2 clipmapCornerOffset;           // Toroidal page offset for directional clipmaps
    int clipmapIndex;                   // Level index (-1 for local lights)
    uint flags;                         // Uncached, single-page, distant, etc.
    float clipmapWorldExtent;
    float worldTexelSize;
    float lightRadius;
    float wpoDisableDistanceSq;
    uint pageTableOffset;               // Base offset into global PageTable / PageFlags
    uint minMipLevel;
    uint maxMipLevel;
    float normalBiasScale;
};
```

### 4.3 Directional Clipmaps (Toroidal Scrolling)
- Level `L` covers a world-space square of width `W_L = W_0 * 2^L`, snapped to integer multiples of the page world size `P_L = W_L / VSM_LEVEL0_DIM_PAGES_XY`.
- When the camera moves across a page boundary by `(dx, dy)` pages:
  - Update `clipmapCornerOffset` modulo `VSM_LEVEL0_DIM_PAGES_XY`.
  - Address virtual page `vPage` via `wrappedPage = (vPage + clipmapCornerOffset) & (VSM_LEVEL0_DIM_PAGES_XY - 1)`.
  - **Only invalidate the newly scrolled-in border strip** (rows/columns wrapped out), never the entire clipmap level.
- Maintain a **prev → current** clipmap record per level so invalidation and projection stay consistent across camera motion and view cuts (camera teleport > half-extent invalidates the whole level).

### 4.4 Local Light Mipmapped VSMs
- Spot and Rect lights allocate **1 VSM**; Point lights allocate **6 VSMs** (one per cubemap face).
- Each local light uses the 8-level mip pyramid (`16384` virtual max → `128` single-page root).
- Screen-space page marking chooses the mip level based on projected screen-space texel footprint (biased by `VsmResolutionLodBias` and capped by light importance/distance), naturally allocating high resolution only close to the camera and coarse mips far away.
- Single-page mode (`mip = 7`, 128×128) handles very small/distant lights in a single physical page.

---

## 5. Frame RenderGraph Pipeline

Executed when `shadowSettings.shadowMode == ShadowMode.VirtualShadowMap` (replacing `AddShadowPasses` for that mode):

```mermaid
flowchart TD
    A["1. VSM Cache Update & Scroll Prep"] --> B["2. Screen-Space Page Marking + Receiver Masks"]
    C["GPUScene Deltas / Removals / Streaming"] --> D["3. GPU Cache Invalidation (Static/Dynamic + HZB)"]
    B --> E["4. Physical Page Management & Allocation"]
    D --> E
    E --> F["5. Build Hierarchical Page Flags Mip"]
    F --> G["6. Clear Dirty Physical Pages / Copy Static -> Dynamic"]
    G --> H["7. VSM Work-Graph Culling (Chunk -> Hierarchy -> Meshlet)"]
    H --> I["8. HW Mesh Shader + SW Compute Rasterization"]
    I --> J["9. Build/Update Physical Page HZB"]
    J --> K["10. ScreenSpaceDirectionalShadow / DeferredLighting / OIT / Fog"]
```

### Pass-by-Pass Summary
1. **Cache Update & Scroll Prep**: Match active directional clipmap levels and visible punctual lights against persistent `VsmViewResource` entries; compute toroidal page scroll deltas; invalidate removed/moved lights and newly scrolled border pages.
2. **Screen-Space Page Marking** (`VsmMarkPages.gcomp`): Read `depthTexture`, tile/cluster light lists, and `VSMProjectionData`; pick clipmap level or local light mip; `InterlockedOr` request bits into `PageRequestFlags` and stamp receiver bits into `PageReceiverMasks`.
3. **GPU Cache Invalidation** (`VsmInvalidateInstances.gcomp` / work-graph node): Process prev + new world AABBs of updated/removed instances and throttled streaming updates (see Section 6).
4. **Physical Page Management & Allocation** (`VsmPageManagement.gcomp`):
   - Preserve valid mapped pages whose `VSM_FLAG_DIRTY` is clear.
   - Free/evict unreferenced oldest pages via GPU LRU queue (no CPU readback).
   - Assign physical slots to newly requested or invalidated pages.
   - Enforce a **per-frame re-render page budget** (`VsmMaxPagesPerFrame`) for low-priority/far pages.
   - Output compacted lists of: `pagesToClear`, `pagesToCopyStaticToDynamic`, and `pagesToUpdateHZB`.
5. **Build Hierarchical Page Flags Mip** (`VsmBuildPageFlagMips.gcomp`): `OR`-reduce `PageFlags` from mip 0 up to mip 7 so culling and invalidation can test any page rectangle in O(1).
6. **Clear / Static→Dynamic Copy** (`VsmClearAndMergePages.gcomp`): Clear only invalidated/newly allocated physical pages (`0` in reversed-Z). For dirty dynamic pages backed by valid static cache, copy the static physical page into the dynamic page before dynamic-only rasterization.
7. **VSM Culling** (`VsmCullGraph.ggraph`):
   - Reuses `InstanceChunkManager` and meshlet DAG hierarchy.
   - Tests bounds against **Hierarchical Page Flags** (skipping views/regions with zero uncached pages), **PageReceiverMasks** (optional), and **previous-frame Page HZB**.
   - Splits culling into **static-dirty** vs. **dynamic-dirty** passes (or unified pass carrying a `layerMask`).
   - Emits binned entries for **HW mesh shader** (large triangles / alpha-clipped) and **SW compute rasterizer** (small triangles).
8. **Rasterization** (`VsmShadow.template.hlsl` + `VsmRasterizeSw.gcomp`):
   - Resolves `(virtualPageCoord, mip) -> physicalSlot` through `PageTable`.
   - Handles primitives spanning multiple pages via per-page clipping/iteration (or per-page work item emission in the culling graph).
   - Writes reversed-Z depth using `InterlockedMax` into `PhysicalPagePool`.
9. **Build Page HZB** (`VsmBuildPageHzb.gcomp`): Rebuilds HZB mips **only** for physical pages rendered this frame.
10. **Projection & Consumers**:
    - Screen-space directional shadow mask (`ScreenSpaceDirectionalShadow.gcomp` under `_SHADOW_VIRTUALSHADOWMAP`).
    - Punctual shadow lookup in [ShadowSampling.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowSampling.hlsl).
    - Cross-page safe filtering (PCF 3×3 / 5×5 in Milestone 1–2; SMRT or multi-page PCSS in Milestone 5).
    - Debug overlay pass when `DebugMode` is set to a VSM mode.

---

## 6. Cache Invalidation Optimization Strategy (Key Engineering Focus)

Reference: UE5's `VirtualShadowMapCacheManager.cpp`, `VirtualShadowMapCacheInvalidation.ush`, `VirtualShadowMapCacheGPUInvalidation.usf`, and `VirtualShadowMapPageCacheCommon.ush`.

The fundamental failure mode of VSM is **collateral invalidation**: a single moving or WPO-animated instance invalidating a page forces re-rendering *every static caster* overlapping that page. This spec bakes seven defenses directly into the architecture:

### 6.1 Separate Static & Dynamic Pages + Automatic Promotion
- Static geometry renders into the **static** layer and stays cached across frames even when dynamic objects move through the same page.
- Dynamic geometry renders into the **dynamic** layer (initialized by copying the cached static page, *or* composited via `max(staticDepth, dynamicDepth)` at sample time).
- **GPU Auto Static ↔ Dynamic Promotion** (modeled on UE5's `VSMUpdateViewInstanceStateCS`):
  - Maintain a compact per-instance bitfield (`1` bit dynamic state, `1` bit transitioned, `N`-bit moving-frame counter, packed 32 instances per `uint`).
  - If a static instance triggers invalidation repeatedly (e.g., `>= 2` consecutive frames or `>= K` times in a window), promote it to **dynamic** so it stops invalidating static pages.
  - When a dynamic instance stays stationary for `M` frames (e.g., `16–32`), demote it back to **static**.
  - On any static↔dynamic transition frame, invalidate **both** static and dynamic layers once to prevent ghost shadows or double-occlusion.

### 6.2 Page Receiver Masks
- Maintain a per-page bitmask (`uint` for 4×4 or `uint2` for 8×8 sub-page cells) stamped during screen-space page marking wherever actual visible pixels project.
- During invalidation, skip marking pages where no receiver bit overlaps the caster's projected footprint (especially impactful for grazing sunlight over large terrain and foliage).
- Optionally skip rasterizing unreceived sub-regions in SW/HW page loops when a page is only partially received.

### 6.3 HZB Occlusion Culling During Invalidation
- Before marking an overlapping page dirty (`InterlockedOr(PageRequestFlags, ...)`):
  1. Test the **Hierarchical Page Flags Mip** (`OverlapsAnyValidPage`) to skip unallocated or already-dirty regions in O(1).
  2. Test the projected AABB against the **previous frame's VSM Page HZB**. If the moving caster is fully occluded behind static geometry from the light's perspective, skip invalidation completely.
- Include a tiny depth epsilon (e.g., `1e-8f`, matching UE5) so surfaces parallel to the light plane do not self-occlude and miss legitimate invalidations.

### 6.4 GPU-Driven Delta Invalidation & Filtering
- Never iterate all scene instances on CPU. Feed GhostEngine's existing `UpdateInstanceData` / `RemoveRequest` deltas straight into a GPU invalidation shader.
- Always track and invalidate **both `prevWorldBounds` and `newWorldBounds`** on updates/moves, and `prevWorldBounds` on removal (otherwise ghost shadows remain cached).
- **Sub-texel delta suppression**: Ignore transform updates whose world-space movement is below a configurable fraction of clipmap level `L`'s texel size (tracking residual or requiring dirty threshold) to stop physics micro-jitter from invalidating pages every frame.
- **Detail-geometry mip cutoff**: Compute estimated projected pixel radius per clipmap/mip level (`radius *= 0.5` per mip, matching UE5's `IsDetailGeometry`). Do not invalidate coarse levels for tiny props that are sub-texel at that level.

### 6.5 WPO / Foliage Policies
- Static foliage with wind WPO is the single biggest real-world VSM cache killer.
- Provide per-material/instance flags:
  - `WPODisableDistance` — disable WPO evaluation in distant clipmap levels where `clipmapLevelWPODisableDistSq > instanceWPODisableDistSq`, allowing distant foliage to cache cleanly as static (matches UE5 `VirtualShadowMapIsWPOAllowed`).
  - `AlwaysDynamicShadow` — routes permanently animated WPO props to the dynamic layer so they never nuke static terrain/buildings behind them.
  - `DisableShadowCacheInvalidation` — opt-out for tiny ambient grass/debris where cached shadows are acceptable.

### 6.6 Budgets, Throttling & Bulk Fallbacks
- **Per-frame invalidation/update budget**: Sort/prioritize invalidated pages by screen relevance (camera distance / receiver coverage). When a sudden spike (explosion, large door, mass spawn) exceeds budget, defer distant/low-priority pages to subsequent frames (retaining the previous cached depth until refreshed).
- **Bulk fallback**: If a single frame marks more than e.g. `60%` of a light/clipmap's allocated pages dirty (or a directional light rotates continuously), bypass per-instance invalidation loops and perform a single whole-level invalidation/uncached refresh.
- **Streaming invalidation throttling**: Invalidate only pages overlapping *allocated* regions for instances referencing newly uploaded meshes, and rate-limit large streaming bursts across frames.
- **Overflow defenses (implemented)**: 8-bucket log2 oldest-first GPU LRU eviction in `VsmCollectFreeSlots.gcomp` (count → prefix sum → scatter), up to 4-level coarser-clipmap fallback in `SampleVsmDirectionalPCSS` / `VolumetricFogLightInjection.gcomp` when a preferred center page is unmapped, and a 4-slot async readback ring driving `DynamicLodBias` (steps up on `OVF > 0` or `> 92%` pool usage, decays below `75%`, without resetting the cache).

### 6.7 Fast Static↔Dynamic Work-Graph Execution
- Pass the compacted `PageFlags` & `PageReceiverMasks` directly into `VsmCullGraph.ggraph` nodes so entire chunks of static geometry are wave-culled when only dynamic pages are dirty.
- Keep `pagesToCopyStaticToDynamic` compacted so the copy pass only touches actually dirty dynamic pages.

---

## 7. Filtering, Transparents & Downstream Integration

- **Cross-page sampling**: In [ShadowSampling.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowSampling.hlsl), wrap virtual texel coordinates across neighboring virtual pages via `PageTable` lookup—**never** clamp UV inside a single physical page (causes hard seams at every 128-texel boundary).
- **Filtering progression**:
  - Milestones 1–2: Fast 1-tap / 3×3 or 5×5 PCF across virtual pages.
  - Milestone 5: Optional SMRT (Shadow Map Ray Tracing) or multi-page PCSS matching `_SHADOW_SHADOWMAP_HIGH` visual quality.
- **Biasing**: Scale normal/slope bias proportionally to the sampled clipmap level's `worldTexelSize` (coarse levels need proportionally larger bias; near levels stay razor-tight).
- **Volumetric fog & OIT**:
  - [VolumetricFogLightInjection.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VolumetricFogLightInjection.gcomp) can cheaply sample a coarser clipmap level (single lookup, no PCF) or single-page local VSM.
  - `TransparentForward` samples `_SHADOW_VIRTUALSHADOWMAP` directly using the same lookup helper.
- **Colored transparent shadows (Option A — Cascade Hybrid)**: Keep opaque shadows on VSM and continue rendering colored transparent shadows on 1–2 stabilized near-range cascades via the existing `AddTransparentDirectionalShadowPasses` path (`R11G11B10_Float` transmittance + `R32_Typeless` depth atlas). Because [ShadowSampling.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowSampling.hlsl) already depth-gates colored shadows against `transmittanceDepthAtlas` (not the opaque shadow atlas), this decouples cleanly with fixed tiny VRAM (`~8 MB` at `1024²`), zero cross-page `Gather` seams, zero pool overflow risk, and no additive-blending cache invalidation complexity. Revisit a sparse half-res colored VSM pool only if close-up colored shadow sharpness becomes a real requirement.

---

## 8. Debug Visualization & Telemetry

Implement in Milestone 1 and extend with each milestone:
- **View modes** (`RenderPipelineDebugMode`):
  - `VsmPageStateHeatmap`: Cached valid (green), newly allocated (blue), static invalidated (red), dynamic invalidated (orange), unallocated (dark grey), overflow/budget-throttled (magenta).
  - `VsmClipmapLevels`: Color-code which clipmap level / local mip was sampled per pixel.
  - `VsmStaticDynamicLayer`: Show where dynamic layer differs from static cache.
  - `VsmReceiverMask`: Visualize active receiver mask cells.
  - `VsmInvalidation`: Highlight invalidated pages and sources.
- **GPU stats buffer** (optional readback in Editor/profiling builds only): allocated pages, cache hit %, static invalidations/frame, dynamic invalidations/frame, page pool overflow count, throttled pages, SW vs. HW meshlet counts.

---

## 9. Incremental Implementation Milestones

Each milestone produces a runnable, testable checkpoint. Do **not** start the next milestone until the previous exit criteria pass.

### Milestone 0 — Keyword Plumbing & Resource Skeleton
- **Scope**: Add `ShadowMode.VirtualShadowMap`, `_SHADOW_VIRTUALSHADOWMAP` keyword registration, `VsmPassData`, `GhostRenderPipelineSettings` knobs, empty pass stubs, and `VsmViewResource` allocation skeleton.
- **Target Files**: [LightingVolumeSettings.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Volumes/LightingVolumeSettings.cs), [GhostRenderPipeline.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.cs), [GhostRenderPipeline.Prepare.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Prepare.cs), [GhostRenderPipeline.PassData.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.PassData.cs), [GhostRenderPipelineSettings.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipelineSettings.cs), [LitTemplate.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.DSL/ShaderCompiler/Templates/LitTemplate.cs), [ScreenSpaceDirectionalShadow.gcomp](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ScreenSpaceDirectionalShadow.gcomp).
- **Exit Criteria**: Solution builds cleanly (`Debug` / `Release` / `Debug_Editor`); toggling `ShadowMode.VirtualShadowMap` compiles and selects the `_SHADOW_VIRTUALSHADOWMAP` shader variants with no errors (fallback returns unshadowed `1.0`).

### Milestone 1 — Uncached Directional Clipmap VSM (Vertical Slice)
- **Scope**: Clipmap level setup, `PhysicalPagePool`, `PageTable`, `PageFlags`, screen-space page marking (`VsmMarkPages.gcomp`), simple per-frame allocation, basic `VsmCullGraph.ggraph` (frustum + page-flag cull), HW/SW physical-page rasterization, 1-tap + PCF sampling in `ShadowSampling.hlsl`, and `ClipmapLevels` / `PageStateHeatmap` debug visualization.
- **Exit Criteria**: Primary directional light casts correct, seam-free clipmap shadows across camera movement with no cracks across page boundaries; debug view shows accurate clipmap selection and allocated pages.

### Milestone 2 — Persistent Caching, Toroidal Scrolling & Hierarchical Flags
- **Scope**: Persistent `VsmViewResource` across frames, toroidal wrap-around clipmap scrolling (only border strip invalidation), GPU LRU eviction queue, basic prev+new AABB invalidation on `UpdateInstanceData` / `RemoveRequest`, and `VsmBuildPageFlagMips.gcomp` hierarchical flag pyramid.
- **Exit Criteria**: Stationary scene/camera achieves >95% cache hit rate (green heatmap); slow camera pan only invalidates scrolled edge pages; moving/deleting an object leaves zero ghost shadows.

### Milestone 3 — Invalidation Optimizations (Static/Dynamic, Auto-Promotion, HZB & Receiver Mask)
- **Scope**: Separate Static vs. Dynamic caching + static→dynamic copy/merge, GPU auto static↔dynamic promotion/demotion (`VsmUpdateInstanceState.gcomp`), `PageReceiverMasks`, HZB occlusion culling during invalidation (`VsmBuildPageHzb.gcomp`), sub-texel delta suppression, detail-geometry mip cutoff, WPO disable distance hook, page re-render budget + mass-invalidation fallback.
- **Exit Criteria**: Moving characters/props/WPO foliage inside dense static scenes only invalidate dynamic layers (no static forest re-renders); occluded moving casters behind walls do not trigger page invalidations; invalidation spikes stay bounded under the configured page budget.

### Milestone 4 — Punctual/Area Mipmapped VSMs & Full Pipeline Integration
- **Scope**: Mipmapped VSMs for Spot, Point (6-face), and Rect lights with single-page fallback; `VolumetricFogLightInjection.gcomp`, `TransparentForward`, and OIT integration; targeted throttled `MeshletStreamingManager` invalidations; wire existing 1–2 near colored transparent cascades alongside directional VSM (Option A).
- **Exit Criteria**: Full scene lit by directional + punctual/area lights under `ShadowMode.VirtualShadowMap` with matching/better quality and bounded GPU cost; fog, transparents, and colored transparent shadows work without missing-resource errors.

### Milestone 5 — Filtering & Quality Polish
- **Scope**: Cross-page bilinear comparison with page-interior fast path + multi-page PCSS filtering reusing `DirectionalPcssParams` and Fibonacci spiral disk (SMRT deferred as a future upgrade once a temporal shadow denoiser is added), clipmap-scaled reversed-Z normal/slope bias tuning, expanded neighbor page-border marking, edge-case hardening (huge casters, moving directional light, camera teleport cuts, full-reset `PhysicalPageMetaBuffer` initialization), and optional Nsight GPU Trace profiling pass.
- **Exit Criteria**: Contact quality and penumbra softness match or beat `_SHADOW_SHADOWMAP_HIGH` across near-field and far-field geometry with smooth edges across page boundaries and verified GPU Trace frame budgets.

---

## 10. Locked Decisions & Open Decisions Before Milestone 1

| Decision | Status / Choice | Notes |
|---|---|---|
| Multi-directional VSMs | **Locked: Out of Scope** | Strictly single primary directional light |
| Colored shadows under VSM | **Locked: Option A (Near Cascade Hybrid)** | Opaque = VSM; colored transparents reuse existing 1–2 near cascades (`transmittanceAtlas` + `transmittanceDepthAtlas`) |
| Static/Dynamic pool layout (M3) | **Implemented: Lazy dual-slot in shared `PhysicalPagePool`** | Saves VRAM on mostly-static worlds with unified LRU eviction |
| Multi-page primitive handling in rasterization | **Implemented: Per-page writable lookup in HW/SW raster** | Simple, cache-friendly, avoids culling-graph explosion |
| Local light shadows (M4) | **Deferred: Keep `PunctualShadowCache` for now** | Optional later migration to unified mipmapped local VSMs |
| Directional soft filtering (M5) | **Locked: Cross-page bilinear + multi-page PCSS** | Zero extra denoiser pass or history buffer; reuses `_SHADOW_SHADOWMAP_HIGH` parameters; SMRT optional later if a denoiser is added |
| `VsmMaxPhysicalPages` default | **Locked: `4096` (`256 MB` per `R32` layer)** | Balance between 1440p/4K clipmap coverage and VRAM budget alongside `512 MB` meshlet pool |
