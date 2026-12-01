# Adaptive Volumetric Blended OIT (AVBOIT) & Clustered Transparent Lighting

This document details the architectural design, depth-warp math, dual scalar/chromatic buffer layouts, GPU-driven culling integration, clustered light culling, RHI infrastructure fixes, and optimization lessons behind GhostEngine's **Adaptive Volumetric Blended Order-Independent Transparency (AVBOIT)** pipeline.

---

# Architectural Overview & Motivation

## Why Standard OIT Fails on Dense Foliage, Particles, and Colored Glass
Conventional transparency techniques force an undesirable trade-off between quality, memory, and sorting overhead:
1. **CPU Back-to-Front Sorting**: Breaks GPU-driven meshlet instancing, still fails on intersecting triangles and large concave meshes, and cannot self-sort complex overlapping shapes cleanly.
2. **Weighted Blended OIT (McGuire & Bavoil)**: Cheap and single-pass, but depth weights are hand-tuned heuristics—distant foreground occluders bleed background light incorrectly, and dense multi-layer alpha stacks never cleanly reach opacity.
3. **Per-Pixel Linked Lists (PPLL) / K-Buffer**: Unbounded memory traffic and atomic contention in dense overlapping geometry cause frame-time spikes and fragment drops when hitting per-pixel node caps.

## GhostEngine's Two-Pass Volumetric Transmittance Pipeline
GhostEngine implements an **Adaptive Volumetric Blended OIT (AVBOIT)** architecture running over a 1/8-resolution adaptive depth volume (`oitSize = ceil(renderSize / 8)`), paired with **2D-Column Wave-Parallel Clustered Light Culling** and a unified **`TransparentPrepass` / `TransparentForward`** shader template pipeline:

```mermaid
flowchart TD
    CULL["TransparentMeshletCull (historyHzb, PassSemantic.TransparentForward)"] --> IND["PrepareTransparentIndirectArgs + ScatterTransparentMeshlets"]
    CULL --> PRE_OCC["OitPrepareOccupancyArgs"]
    PRE_OCC --> OCC["OitOccupancyPrepass (Meshlet AABBs -> 8x8 OIT Tile Bitmasks + Min/Max Slice Bounds)"]

    SCENE_Z["Opaque SceneDepth"] --> COPY_Z["OitCopySceneDepth (FullRes D32 Copy + 1/8 Min Downsample)"]
    OCC --> WARP["OitBuildDepthWarpLut (Merge Bitmasks <= 8192 -> <= 128 Physical Slices + Indirect Args)"]

    WARP --> CLR["OitClearExtinction (Sparse Per-Tile [startPhys..endPhys] Clear)"]
    IND --> PRE["OitTransparentPrepass (1/8 Res, Splat Scalar 8-bit & RGB 10:10:10 Extinction + Overflow Min)"]
    COPY_Z --> PRE
    CLR --> PRE

    PRE --> INT["OitIntegrateExtinction (Prefix Transmittance exp(-E) -> IntegralLUT & ZeroTransDepth)"]
    INT --> QUADS["OitSpawnZeroTransQuads (16x16 Opaque-Equivalent Transparent Tiles)"]
    QUADS --> PRIME["OitEarlyDepthPrime (Reverse-Z GreaterEqual Write into FullRes OitD32Depth)"]

    CLC["ClusterLightCulling (16x16x24 Wave-Parallel Grid)"] --> FWD["OitTransparentForward (FullRes, Blend.PureAdditive, 3 MRTs)"]
    INT --> FWD
    PRIME --> FWD
    IND --> FWD

    FWD --> RES["OitResolve (Tile-Skipped Composite into LitColor UAV)"]
```

---

# Material Encoding & DSL Template Integration

## Packed Surface Classification (`MaterialEncoding`)
Transparent draw routing and chromatic extinction path selection require zero extra descriptor fetches in the meshlet shader (`MSMain`) by encoding surface metadata directly into each 32-bit entry of the GPU material index buffer (`MaterialEncoding.cs` / `MaterialEncoding.hlsl`):

| Bits | Field | Purpose |
| :--- | :--- | :--- |
| `[20:0]` | `blockIndex` (`byteOffset >> 4`) | 16-byte-aligned offset into `g_FrameData.materialBuffer` |
| `[22:21]` | `MaterialSurfaceType` | `0 = Opaque`, `1 = AlphaClip`, `2 = Transparent` |
| `[23]` | `ChromaticTransmittance` | `0 = Scalar extinction` (packed 4 slices/DWORD), `1 = Chromatic RGB extinction` |
| `[31:24]` | `variantIndex` | Dense shader variant index (`0..255`) |

During transparent culling (`TransparentMeshletCull`), meshlets belonging to `PassSemantic.TransparentForward` variants are binned identically to opaque meshlets into `BinnedTransparentMeshlets`, reusing `MeshletCullGraph.ggraph` (`cullPassIndex = 2`, single pass against `historyHzb`).

## Unified Templates (`TransparentPrepass` & `TransparentForward`)
Both `LitTemplate.cs` and `UnlitTemplate.cs` automatically synthesize two passes driven by user material strategies:
1. **`PassSemantic.TransparentPrepass`** (`Common/TransparentPrepass.template.hlsl`):
   - Runs at $1/8 \times 1/8$ resolution with `oitDepth` bound read-only (`ZTest = GreaterEqual`, `ZWrite = Off`, `ColorWriteMask = None`).
   - Evaluates `TRANSPARENCY_STRATEGY::GetTransparencyData(ctx, matProps)` returning `{ float opacity; float3 transmittanceColor; }`.
   - Routes fragments with `chromatic == 0` to `OitSplatScalarExtinction` and `chromatic == 1` to `OitSplatRGBExtinction` using `alphaRGB = saturate(opacity * (1 - saturate(transmittanceColor)))`.
2. **`PassSemantic.TransparentForward`** (`Lit_TransparentForward.template.hlsl` / `Unlit_TransparentForward.template.hlsl`):
   - Runs at full render resolution with `OitD32Depth` bound read-only (`ZTest = GreaterEqual`, `ZWrite = Off`) and hardware blending set to **`Blend.PureAdditive`** (`D3D12_BLEND_ONE`, `D3D12_BLEND_ONE`) across three `R11G11B10_Float` MRTs.
   - `Lit_TransparentForward` invokes the same `ExecuteLightLoop<DEFERREDLIGHTING_STRATEGY, ClusteredLightGridPolicy>` helper used by opaque lighting, receiving shadowed directional CSM lights, punctual shadows, contact shadows, and clustered punctual lighting without maintaining separate BSDF implementations.

---

# Adaptive Depth-Warp Volume & Dual Extinction Encoding

## Virtual-to-Physical Depth Compaction (`OitBuildDepthWarpLut`)
Uniform depth slices waste almost all resolution on empty space. Instead, AVBOIT distributes virtual slices along a logarithmic curve controlled by `OitLinearizationFactor` ($a = 4.0\,\text{m}$ default) and `OitFarPlane` ($b = 500.0\,\text{m}$ default):
$$v(z) = V \cdot \text{clamp}\left(\frac{\log_2\left(\frac{z}{a} + 1\right)}{\log_2\left(\frac{b}{a} + 1\right)},\, 0,\, 1\right), \quad z(v) = a \left(2^{\frac{v}{V}\log_2(\frac{b}{a}+1)} - 1\right)$$

1. **`OitOccupancyPrepass`**: One 64-thread group per visible transparent meshlet projects the meshlet's 8 AABB corners into view depth $[z_{\min}, z_{\max}]$ and $8 \times 8$ OIT tiles (`OIT_OCC_TILE_SIZE = 8`, expanded by 1 OIT texel for conservative rasterization). Threads set occupancy bits in `scalarOccupancy` / `rgbOccupancy` across up to $V \le 8192$ virtual slices (`256` UINT32 words per tile) and record tile slice bounds in `tileFlagsBuffer`.
2. **Iterative Bit-Pair Coarsening**: `OitBuildDepthWarpLut` (256 threads) bitwise-ORs occupancy across all active tiles into `s_Occupancy[256]`. If total set bits exceed `OitPhysicalSliceCount` ($P \le 128$), adjacent pairs of virtual slices are merged (`MergeBitPairs16`), halving $V$ and incrementing `halvingShift` up to 8 iterations until $\text{popcount} \le P$.
3. **Contiguous Slab Prefix Scan**: Active coarse virtual slices are compacted via parallel inclusive scan into physical indices `[0, physCount - 1]`. Each virtual LUT entry packs:
   $$\text{entry} = (\text{phys}_0 \ \& \ \text{0xFFFF}) \mid (\text{flags} \ll 16) \mid (\text{slabStartPhys} \ll 24)$$
   with flag bits `OIT_WARP_FLAG_OCCUPIED` (`1`), `RANGE_START` (`2`), and `RANGE_END` (`4`). An inverse `phys -> virt` table (`4 + maxVirt + phys`) is also written for zero-transmittance depth conversion.

> [!IMPORTANT]
> **Gap Isolation Rules (`OitCommon.hlsl`)**:
> 1. At the trailing edge of a contiguous occupied depth slab (`OIT_WARP_FLAG_RANGE_END`), `OitMapVirtualSliceToPhysical` snaps `effectiveFrac = 0.0f` so linear splatting/sampling never bleeds extinction across empty depth gaps into a distant slab.
> 2. Negative `OitSampleBias` offsets in `OitSampleTransmittanceWeight` are clamped by `max(physicalSliceF + sampleBias, float(slabStartPhys) - 1.0f)` so front-biasing never skips past the start of the fragment's own depth slab or accidentally reads a prior slab's transmittance.

## Beer-Lambert Extinction & Overflow Tracking
Instead of sorting fragments, Beer-Lambert optical depth $E(z) = -\ln(T(z))$ is additive across layers:
$$T_{\text{accum}}(z) = \exp\left(-\sum_i E_i\right), \quad E_{\text{norm}} = \text{clamp}\left(\frac{-\ln(\max(T,\, 1/255))}{E_{\max}},\, 0,\, 1\right), \quad E_{\max} = -\ln\left(\frac{1}{255}\right) \approx 5.5412635$$

Each texel in `oitSize` splats linearly between physical slices $s_0 = \lfloor p \rfloor$ and $s_1 = s_0 + 1$:
- **Scalar Extinction Volume (`scalarExtinction`)**: `R32_UInt` Texture3D packing **4 slices per DWORD** (`8` bits per slice, `physicalSliceCount / 4` Z-slices). When $s_0$ and $s_1$ fall in the same DWORD (`dword0 == dword1`), `OitSplatScalarExtinction` merges both 8-bit increments into a **single `InterlockedAdd`**. If any slice saturates ($prev + u > 255$), `InterlockedMin(scalarOverflowMin[oitCoord], sliceIdx)` records the first saturated slice index (`0xFFFFFFFF` if unsaturated).
- **Chromatic RGB Extinction Volume (`rgbExtinction`)**: `R32_UInt` Texture3D with `physicalSliceCount` Z-slices packing 3 channels in **`10:10:10`** bit fields (`0..255` nominal range with 2 bits/channel headroom up to `1023` before wrap). Per-channel overflow is recorded via `InterlockedMin` into a 3-slice `R32_UInt` `rgbOverflowMin` texture.
- **Prefix Integration (`OitIntegrateExtinction`)**: Sums scalar and chromatic normalized extinction along physical slices `[0..physCount - 1]`. Whenever a slice index meets or exceeds its scalar/RGB overflow index, that channel is clamped to saturated optical depth (`>= 1.0`) cleanly without wrap-around corruption, and `integralLut` (`R8G8B8A8_UNorm`) receives $T(s) = \exp(-(E_{\text{scalar}} + \mathbf{E}_{\text{rgb}}) \cdot E_{\max})$.

## Forward MRT Equations & Resolve (`OitResolve`)
In `TransparentForward`, each fragment samples weight $\mathbf{w}(z) = \text{OitSampleTransmittanceWeight}(uv, z)$ from `integralLut` and outputs via `Blend.PureAdditive`:
$$\text{MRT}_0 = \sum_i \mathbf{C}_i \, \alpha_i \, \mathbf{w}(z_i), \quad \text{MRT}_1 = \sum_i \boldsymbol{\alpha}_{\text{rgb},i} \, \mathbf{w}(z_i), \quad \text{MRT}_2 = \sum_i -\ln\big(\max(1 - \boldsymbol{\alpha}_{\text{rgb},i},\, 10^{-4})\big)$$

`OitResolve` runs `[numthreads(8, 8, 1)]` compute groups at full resolution:
$$\mathbf{T}_{\text{total}} = \exp(-\text{MRT}_2), \quad \mathbf{N} = \begin{cases} \dfrac{1 - \mathbf{T}_{\text{total}}}{\text{MRT}_1}, & \text{MRT}_1 > 10^{-5} \\ \mathbf{0}, & \text{otherwise} \end{cases}$$
$$\mathbf{L}_{\text{resolved}} = \text{MRT}_0 \odot \mathbf{N} + \mathbf{L}_{\text{bg}} \odot \mathbf{T}_{\text{total}}$$

Notice that `GhostRenderPipeline.OIT.cs` sets `clearColor: new Color128(0, 0, 0, 1)` on the `R11G11B10_Float` MRTs because GhostEngine's D3D12 suballocated render-target aliasing expects alpha = `1.0f` for optimized clear alignment (`R11G11B10_Float` stores RGB `0,0,0` physically).

---

# Performance Architecture & Optimizations

1. **Per-Tile Slice Bounds (`tileFlagsBuffer`, `OIT_TILE_DWORD_STRIDE = 5`)**:
   - `OitOccupancyPrepass` writes `s_MaxSlice + 1` and `0xFFFFFFFF - s_MinSlice` (separate DWORD pairs for Scalar and RGB paths) via `InterlockedMax` per touched $8 \times 8$ OIT tile.
   - `OitClearExtinction` and `OitIntegrateExtinction` load these compacted per-tile bounds via `OitTryGetTilePhysicalSliceRange`, clearing and integrating only `[activeStart..activeEnd]` slices instead of walking all 128 physical slices per thread.
2. **Saturation Early-Out (`OitIntegrateExtinction`)**:
   - Once all remaining active channels saturate or `all(transmittance <= zeroTransThreshold)`, integration stops reading extinction textures and fills tail LUT slices directly in registers.
3. **Zero-Transmittance Early-Z Depth Priming (`OitSpawnZeroTransQuads` -> `OitEarlyDepthPrime`)**:
   - When total transmittance drops below `OitZeroTransmittanceThreshold` (`0.005f`), `OitIntegrateExtinction` writes `zeroDevZ` using `zeroPhysicalSlice + ceil(max(-sampleBias, 0)) + 1`.
   - `OitSpawnZeroTransQuads` reduces `zeroTransDepth` across $16 \times 16$ full-res blocks via wave intrinsics (`WaveActiveCountBits`, `WavePrefixCountBits`, `InterlockedAdd`, `InterlockedMax`) into `quadBuffer`, and `OitEarlyDepthPrime` writes those quads to `OitD32Depth` (`ZTest = GreaterEqual`, `ZWrite = On`) so opaque-equivalent layers behind heavy foliage/smoke reject deeper transparent fragments via hardware Early-Z in `TransparentForward`.
4. **Indirect Zero-Work Skipping & Empty-Tile Skip (`OitResolve`)**:
   - When `physCount == 0` (no visible transparent geometry), `OitBuildDepthWarpLut` zeroes the indirect dispatch arguments for `ClearExtinction`, `IntegrateExtinction`, `SpawnZeroTransQuads`, `EarlyDepthPrime`, and `Resolve`.
   - `OitResolve` converts its full-resolution `8x8` group index to `occTile = groupID.xy >> 3u` and returns immediately before reading any MRT or `litColor` texture when `tileFlagsBuf == 0`.

---

# 2D-Column Clustered Light Culling (`ClusterLightCulling`)

Transparent forward shaders cannot rely on opaque screen-space tile light lists (`TileLightList`) because transparent surfaces span depths in front of opaque pixels. `ClusterLightCulling.gcomp` (`CLUSTER_TILE_SIZE = 16`, `CLUSTER_SLICE_COUNT = 24`) builds a clustered light grid covering `[nearClip, farClip]`:

1. **View-Space Cluster Bounds**:
   - Depth slices follow exponential partitioning:
     $$z_{\text{near}}(k) = n \cdot 2^{k \cdot \frac{\log_2(f / n)}{S}}, \quad \text{slice}(z) = \left\lfloor \frac{\log_2(z / n)}{\log_2(f / n)} S \right\rfloor$$
2. **2D-Column + Single-Wave Allocation**:
   - Each `16x16` XY tile dispatches `[numthreads(32, 1, 1)]` (a single 32-lane wave).
   - **Coarse XY pass**: All 32 lanes cooperate over `punctualLightCount` in chunks of 32, computing tight spot-light bounding spheres (`cosOuter > 0`) and testing frustum planes + `[n, f]`, compacting surviving spheres (`MAX_TILE_COARSE_LIGHTS = 128`) into `groupshared` memory using `WaveActiveCountBits` / `WavePrefixCountBits`.
   - **Per-Slice Z pass**: Lanes `0..(sliceCount - 1)` each test one depth slice's view-space AABB against the tile's shared spheres in registers (`uint4 matchMask`), compute slice offsets with `WavePrefixSum` / `WaveActiveSum`, perform **one** global `InterlockedAdd` per tile via `WaveIsFirstLane()`, and scatter final light indices using `firstbitlow`!

---

# Core Engine & Compiler Enablers Added Along the Way

## Read-Only Depth & `Texture3D` RHI Support
- **Bind-Read-Only Depth (`D3D12CommandBuffer` / `RenderGraphNativePassBuilder` / `RenderGraphExecutor`)**: Added a dedicated `dsvReadOnly` descriptor (`D3D12_DSV_FLAG_READ_ONLY_DEPTH` / `READ_ONLY_STENCIL`) and `AccessFlags.Write` pass-splitting rules (`StoreOp.Store` for read-only depth attachments). This allows `OitTransparentForward` to depth-test against `OitD32Depth` while reading `sceneDepthTexture` as a bindless SRV concurrently.
- **Native 3D Texture Descriptors (`D3D12Utility`)**: Added `D3D12_SRV_DIMENSION_TEXTURE3D`, mip-level propagation on 3D creation, and full depth slice sizing (`WSize`) for `Texture3D` UAVs.
- **Blend Modes**: Added `Blend.PureAdditive` (`ONE`, `ONE`) for color + extinction/weight accumulation across all 3 MRTs.

## On/Off Toggle Shader Keywords (`IKeywordDef` / `KeywordDef`)
To support single toggle macros (such as the planned `COLORED_SHADOW` variant on transparent shadows) without requiring paired `_ON` / `_OFF` dummy macro names:
- Added `IKeywordDef` (`src/Runtime/Ghost.Core/Graphics/IKeywordDef.cs`) and `KeywordDef : IKeywordDef` (`KeywordDef.cs`), where `Keywords` yields `[string.Empty, Keyword]`.
- Updated `PassDescriptor.keywordGroups`, `ComputeShaderDescriptor.KeywordGroups`, `TemplatePassDef`, `GraphicsShaderSemantics`, and `ShaderBaker.GenerateKeywordPermutations` (`IReadOnlyList<IKeywordDef>?`) to expand combinations while omitting empty strings from DXC `-D` defines and runtime variant metadata (`KeywordMask128.Empty` for disabled toggles).
- Future transparent colored shadows (`COLORED_SHADOW`) are flagged with TODO markers in `LitTemplate.cs`.

---

# Known Engineering Constraints

- **Single-Threadgroup Warp Reduction (`OitBuildDepthWarpLut`)**: Dispatches `1` group of `256` threads that sequentially reduces occupancy words across all `occTilesX * occTilesY` tiles, bounding `OitMaxVirtualSliceCount <= 8192` (`256 * 32` bits) and `OitPhysicalSliceCount <= 128` (plus 8-bit `slabStartPhys` packing). Works well at 1080p/1440p; 4K+ viewports with larger virtual slice budgets can split the tile OR-reduction into a multi-group pre-reduction.
- **Single-Pass Transparent Culling**: `AddTransparentCullingPasses` reuses `MeshletCullGraph` against `historyHzb` with a dummy 16-byte `TransparentOccludedScratch` buffer instead of duplicating a two-pass HZB re-test graph.
- **Implicit Tangents in Transparent Passes**: `Lit_TransparentForward` uses `DeriveImplicitTangent` (`ddx`/`ddy`), and `TransparentPrepass` supplies a constant `(1, 0, 0, 1)` tangent to `GetTransparencyData`.
