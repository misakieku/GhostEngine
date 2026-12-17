# Visibility Bitmask GTAO & Hierarchical HZB Screen-Space Reflections

This document details the architecture, mathematical formulation, RenderGraph scheduling, material BSDF integration, dual opaque/transparent reflection flow, and key debugging/optimization lessons behind GhostEngine's **Visibility Bitmask GTAO** and **Hierarchical HZB Screen-Space Reflections (SSR)** passes.

---

# Architectural Overview & Pipeline Placement

Both GTAO and SSR run inside `GhostRenderPipeline` ([GhostRenderPipeline.ScreenSpaceLighting.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.ScreenSpaceLighting.cs)), configured exclusively through per-view `[VolumeComponent]` settings (`ScreenSpaceAmbientOcclusionSettings` and `ScreenSpaceReflectionSettings`) and resolution-independent `RGTextureDesc.Relative` targets.

```mermaid
flowchart TD
    GB["GBufferPass + SceneDepth + Opaque HZB"] --> PRE_Z["GTAO_PrefilterDepth (5-Mip R16F Linear-Z Pyramid)"]
    PRE_Z --> GTAO["VisibilityBitmaskGTAO (Half/Full Res, 32-bit Horizon Bitmask)"]
    GTAO --> AO_TEMP["GTAO_TemporalAndUpsample (2x2 Bilateral + Motion Reprojection)"]
    AO_HIST[("SsaoHistory + SsaoDepthHistory")] <-->|"QueueTextureExtraction"| AO_TEMP
    AO_TEMP --> AO_SPAT["GTAO_SpatialFilter (5x5 Edge-Aware Bilateral)"]

    PREV_HDR[("PrevHdrColor (5-Mip Post-OIT Pyramid)")] --> SSR_TRACE["SSR_Trace (Half/Full Res HZB DDA + VNDF / Mirror)"]
    PREV_Z[("PrevSsrDepth + PrevSsrHZB (Optional OIT Depth)")] -.->|"usePrevFrameTrace"| SSR_TRACE
    GB --> SSR_TRACE
    SSR_TRACE --> SSR_SPAT["SSR_SpatialReuse (2x2 Crisp < 0.10 / 9-Tap Poisson >= 0.10)"]
    SSR_SPAT --> SSR_TEMP["SSR_TemporalResolve (Surface/Parallax Reprojection)"]
    SSR_HIST[("SsrHistory")] <-->|"QueueTextureExtraction"| SSR_TEMP

    AO_SPAT -->|"ScreenSpaceAoData"| DEF["DeferredLighting (StandardLit: EvaluateIndirectLighting + PostEvaluateBSDF)"]
    SSR_TEMP -->|"SsrPassData"| DEF

    DEF --> SKY["Sky + VolumetricFogComposite"]
    SKY --> LIT_PYR["BuildLitColorPyramid (Pre-OIT 5-Mip Pyramid)"]
    LIT_PYR -->|"LitColorPyramidData"| OIT["OitTransparentForward (Inline HZB SSR on Transparents)"]
    OIT --> EX_HDR["ExtractPrevHdrColorPyramid (In-Place Import Write to PrevHdrColor)"]
    OIT --> EX_Z["ExtractPrevSsrDepth + BuildHZB (In-Place Import Write to PrevSsrDepth/HZB)"]
```

---

# Volume Settings

## `ScreenSpaceAmbientOcclusionSettings`

| Field | Default | Range | Purpose |
| :--- | :--- | :--- | :--- |
| `enabled` | `true` | `bool` | Master toggle for GTAO passes |
| `halfResolution` | `true` | `bool` | Traces bitmask visibility at $0.5 \times$ resolution before bilateral upsampling |
| `intensity` | `1.0f` | `[0.0, 2.0]` | Power curve exponent applied to final scalar AO (`pow(rawAO, intensity)`) |
| `radius` | `1.5f` | `[0.1, 10.0]` | World-space sampling radius in meters (clamped to $25\%$ of viewport max dimension) |
| `thickness` | `0.35f` | `[0.05, 2.0]` | World-space back-face thickness offset in meters to prevent thin geometry over-occluding |
| `sliceCount` | `3` | `[1, 6]` | Azimuthal horizon slices per pixel |
| `stepsPerSide` | `6` | `[2, 8]` | March steps evaluated in positive and negative directions along each slice |
| `multiBounce` | `true` | `bool` | Enables Jimenez diffuse multi-bounce colored AO approximation |
| `specularOcclusionStrength` | `1.0f` | `[0.0, 1.0]` | Blends bent-normal specular occlusion against indirect specular IBL |
| `temporalBlend` | `0.85f` | `[0.0, 0.95]` | Exponential history blend factor |

## `ScreenSpaceReflectionSettings`

| Field | Default | Range | Purpose |
| :--- | :--- | :--- | :--- |
| `enabled` | `true` | `bool` | Master toggle for opaque and transparent SSR |
| `halfResolution` | `true` | `bool` | Traces opaque SSR at $0.5 \times$ resolution before full-res spatial/temporal reconstruction |
| `maxRoughness` | `0.65f` | `[0.05, 1.0]` | Perceptual roughness cutoff above which SSR skips tracing and fades out to environment IBL |
| `roughnessFadeStart` | `0.45f` | `[0.05, 0.95]` | Smoothstep fade start toward specular cubemap IBL |
| `maxSteps` | `48` | `[16, 128]` | Base step budget (`maxIterations = max(maxSteps * 3, 96)`) for HZB DDA traversal |
| `maxDistance` | `60.0f` | `[5.0, 200.0]` | Maximum world-space ray travel distance in meters |
| `depthThickness` | `0.05f` | `[0.01, 0.5]` | Proportional linear-depth thickness tolerance (HDRP convention) |
| `temporalBlend` | `0.90f` | `[0.0, 0.95]` | Maximum temporal accumulation weight (attenuated by motion vector speed) |
| `brdfBias` | `0.85f` | `[0.0, 1.0]` | GGX VNDF importance-sampling bias (`stbn.x *= (1 - brdfBias)`) to trim noisy tail rays |
| `edgeFade` | `0.08f` | `[0.01, 0.3]` | Smooth UV margin fade near screen edges |
| `enableTransparentSSR` | `true` | `bool` | Enables inline HZB SSR inside `PassSemantic.TransparentForward` |

---

# Visibility Bitmask GTAO

## Single-Pass Linear-Z Prefilter (`ScreenSpaceAOPrefilterDepth.gcomp`)
Tracing directly against the full-resolution Reversed-Z depth buffer or a conservative min/max HZB introduces two issues: high-mip min-depth HZB creates blocky over-occlusion halos along foreground silhouettes, while high-radius taps on mip 0 thrash the L1 texture cache.

`GTAO_PrefilterDepth` builds a 5-mip `R16_Float` linear view-space depth pyramid (`GTAO_LinearDepthPyramid`) in **one compute dispatch** (`[numthreads(64, 1, 1)]` covering $16 \times 16$ full-res pixels via Morton tile indexing `CoordInTileByIndex`):
- **Mip 0 -> Mip 1:** Converts Reversed-Z device depth (`depth <= 0` mapped to `GTAO_SKY_LINEAR_Z = HALF_MAX`) and runs a bilateral range filter `DepthMipFilter` around `minD` with `depthRange = max(effectRadius * 0.6f, minD * 0.05f)` so distant background depths do not pull foreground edges backward.
- **Mip 2 -> Mip 4:** Downsamples via `QuadReadAcrossX` / `QuadReadAcrossY` wave intrinsics (Mip 2) and two `groupshared` reductions (`s_mip2Depths`, `s_mip3Depths`) for Mip 3 and Mip 4.

## Horizon Bitmask Integration (`VisibilityBitmaskGTAO.gcomp`)
Unlike classic GTAO which tracks only the maximum horizon angle per side (requiring heuristics for thin objects and losing cavities behind foreground leaves/bars), **Visibility Bitmask GTAO** ([ScreenSpaceAOCommon.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ScreenSpaceAOCommon.hlsl)) discretizes the projected slice hemisphere $[\theta_N - \frac{\pi}{2},\, \theta_N + \frac{\pi}{2}]$ into a **32-bit bitmask**:

1. **STBN Rotation & Non-Linear Step Distribution:** Each slice $\phi_s = (s + u_{\text{stbn},x}) \cdot \frac{\pi}{S}$ batches **2 steps (4 `R16_Float` `POINT_CLAMP_SAMPLER` fetches) per loop iteration** with $t_i = \left(\frac{i + u_{\text{stbn},y}}{N}\right)^{1.35}$ and mip level $\text{mip}_i = \text{clamp}(\lfloor\log_2(t_i \cdot R_{\text{px}})\rfloor - 2,\, 0,\, 4)$ to overlap memory latency.
2. **Finite-Thickness Bitmask Projection (`UpdateVisibilityBitmask`):** Each valid sample computes both front vector $\Delta_{\text{front}}$ and thickness-shifted back vector $\Delta_{\text{back}} = \Delta_{\text{front}} - \mathbf{V}\cdot \text{thickness}$, smoothly shrinks the angular interval $[\theta_{\min}, \theta_{\max}]$ toward the horizon limit $\theta_N \pm \frac{\pi}{2}$ by quadratic distance falloff $1 - d^2 / R^2$, and ORs the covered bits $[b_0, b_1) \subset [0..31]$ into `occluderMask`.
3. **Symmetric Bitmask Cosine & Bent Normal Integration (`IntegrateVisibilityBitmask`):** Over `unoccluded = ~occluderMask`, compile-time symmetric weights `kGtaoSectorWeights[16]` accumulate cosine-weighted visibility ($\cos\theta$) and slice-plane bent normal ($\cos^2\theta$ along `projNormalN`, $\cos\theta\sin\theta$ along `sliceTangentN`) across bit pairs $(b, 31-b)$:
   - Packs `float4(finalBentWS, finalAO)` into `GTAO_Raw` (`R16G16B16A16_Float`).

## Upsample, Temporal Reprojection & Spatial Filter (`ScreenSpaceAODenoise.gcomp`)
- **`CSTemporalAndUpsample`:** When `halfResolution` is active, `SampleRawAO` executes a $2 \times 2$ cross-bilateral upsample weighted by relative linear-depth difference ($\exp(-20\,\Delta z / z)$) and G-Buffer normal similarity ($\text{pow}(\mathbf{N}_c \cdot \mathbf{N}_t, 8)$). Temporal reprojection maps jittered UV back through unjittered `MotionVectors` (`(currentUV - jitter.xy) - mv + jitter.zw`, falling back to `preVPMatrix`) and validates history taps using a $6\%$ relative linear-depth threshold and normal alignment check (`dot(h.xyz, centerNormalWS) >= -0.1f`).
- **`CSSpatialFilter`:** A $5 \times 5$ edge-aware filter over the temporal buffer weighted by depth ($\exp(-28\,\Delta z / z)$), normal ($\text{pow}(\mathbf{N}_c \cdot \mathbf{N}_t, 8)$), and Gaussian spatial distance ($\exp(-0.28\,r^2)$).

## Material Integration (`Lit.hlsl` & `StandardLit.hlsl`)
AO is deliberately **not** applied inside [LightLoop.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Material/Lit/LightLoop.hlsl) directly; instead, [Lit.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Material/Lit/Lit.hlsl) provides shared helpers so individual shading models (such as [StandardLit.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Material/Lit/StandardLit.hlsl)) control how AO modulates diffuse and specular terms:
- `GetPreLightData`: samples `(bentNormalWS, ssao)` via `SampleScreenSpaceAO` under `GHOST_PASS_DEFERREDLIGHTING`.
- `EvaluateIndirectLighting`: bends diffuse SH9 evaluation toward `bentNormalWS` (`lerp(normalWS, bentNormalWS, saturate(1 - ssao))`).
- `PostEvaluateBSDF`: computes `diffuseAO = min(bsdf.ambientOcclusion, preLightData.ssao)`, optionally applies Jimenez multi-bounce (`ComputeGTAOMultiBounce`), computes bent-normal specular occlusion (`GetSpecularOcclusionFromBentAO`), and modulates `lighting.indirect` via `ApplyAmbientOcclusionToIndirectLighting`.

---

# Hierarchical HZB Screen-Space Reflections (SSR)

## HDRP-Style Pixel-Space HZB DDA Traversal (`ScreenSpaceTracing.hlsl`)
`TraceScreenSpaceReflectionHZB` implements Unity HDRP's exact pixel-space HZB DDA traversal adapted for GhostEngine's Reversed-Z projection and half-res HZB layout:
- **Camera-Distance Origin Bias & Safe Stepping:** Steps out of the origin texel (`positionRWS * (1 - 0.001 / max(NdotV, 1e-4))`) and clamps the ray endpoint step (`maxSafeStep`) so rays pointing back toward the near plane never invert clip-space $W$.
- **Dual-Level Mip Indexing:** GhostEngine's HZB mip `0` is half-resolution ($2 \times 2$ full-res texels storing min/max depth in `.rg`, where `.y` is closest Reversed-Z depth). Accordingly:
  - `mipLevel == 0`: fetches full-res depth from `depthTex[pixCoord]`.
  - `mipLevel >= 1`: fetches closest-Z from `hzbTex.Load(int3(clampedCoord, mipLevel - 1)).y`.
- **Proportional Depth Thickness:** Uses HDRP's linear-depth proportional bounds:
  $$\text{thicknessScale} = \frac{1}{1 + \text{thickness}}, \quad \text{thicknessBias} = -\frac{n}{f - n} \cdot (\text{thickness} \cdot \text{thicknessScale}), \quad \text{bounds.w} = \text{bounds.z} \cdot \text{thicknessScale} + \text{thicknessBias}$$
- **Steep / `rayTowardsEye` Mip Stepping:** Advances to `hitFloor ? distFloor : (((mipLevel != 0) && belowFloor) ? t : distWall)` and updates `mipLevel += (hitFloor || belowFloor) ? -1 : 1`. Because `!belowFloor && !hitFloor` already guarantees the ray stays in front of the tile's closest depth, incrementing `mipLevel` remains safe even for camera-facing rays (`viewRayDir.z < 0`).
- **Sky Misses & Confidence:** Rejects off-screen exits, `lastTileZ <= 0.0f` (sky), hits beyond `maxDistance`, and strongly backward-facing rays (`backwardFade = smoothstep(-0.995, -0.88, viewRayDir.z)`), combining them with smooth UV screen-edge and distance fades.

## Opaque SSR Passes (`SsrTrace.gcomp` & `SsrTemporalSpatial.gcomp`)
1. **`SSR_Trace` (`SsrTrace.gcomp`):**
   - **Mirror vs. Rough Ray Generation:** Pixels with `perceptualRoughness < 0.10f` trace a deterministic mirror ray `reflect(-V, N)` (`sampleWeight = 1.0f`); rougher surfaces below `maxRoughness` sample an STBN-jittered GGX visible normal (`SampleGGXVisibleNormalWS`) weighted by HDRP's energy-conserving $G_2 / G_1$ (`GetSsrVndfSampleWeight`).
   - **Previous-Frame Color Sampling:** If OIT ran last frame (`usePrevFrameTrace != 0`), traces directly against `PrevSsrDepth` + `PrevSsrHZB` so `hitScreenUV` already aligns with `PrevHdrColor`; otherwise traces current opaque depth/HZB and reprojects `hitCenterUV` via `MotionVectors` (or `preVPMatrix`) into `PrevHdrColor`. Roughnesses `< 0.10f` snap to texel center with `POINT_CLAMP_SAMPLER` at mip `0` to prevent checkerboard blur; rougher surfaces use `TRILINEAR_CLAMP_SAMPLER` with cone-spread mip `clamp((perceptualRoughness - 0.10f) * 4.5f * saturate(0.35f + rayLength * 0.15f), 0, 4)`. Radiance is un-pre-exposed via `GetViewPrevPreExposure`.
2. **`SSR_SpatialReuse` (`SsrTemporalSpatial.gcomp:CSSpatialReuse`):**
   - **Adaptive Bilateral Filter:** Roughnesses `< 0.10f` perform a crisp $2 \times 2$ depth/normal/roughness-weighted bilinear upsample (eliminating fuzzy mirror halos); rougher surfaces gather a 9-tap STBN-rotated Poisson neighborhood scaled by roughness.
   - **Premultiplied Output & Hit-Only Weighting:** Radiance is averaged in Karis-tonemapped luminance space strictly over **valid hit taps (`rawVal.a > 1e-4f`)** while confidence (`resolvedConf`) averages across all valid geometric taps, then stored **premultiplied** (`float4(resolvedColor * resolvedConf, resolvedConf)`).
3. **`SSR_TemporalResolve` (`SsrTemporalSpatial.gcomp:CSTemporalResolve`):**
   - Blends surface motion-vector reprojection (`surfacePrevUV`) with virtual hit-parallax reprojection (`positionRWS - V * rayLength`) using `parallaxWeight = saturate(1 - roughness * 2.5f)`.
   - Clamps premultiplied history (strict neighborhood min/max AABB for `< 0.10f`; Karis-space mean $\pm \gamma\sigma$ for `>= 0.10f`) with motion-speed ghosting decay (`saturate(1 - mvSpeed * 24.0f)`).
4. **Compositing (`Lit.hlsl` & `StandardLit.hlsl`):** `SampleScreenSpaceReflection` applies roughness smoothstep fade on premultiplied RGBA, and `EvaluateIndirectLighting` blends cleanly via `prefilteredSpec = prefilteredSpec * (1.0f - ssrSample.a) + ssrSample.rgb`.

## Dual Opaque/Transparent Reflection Support & Persistence
To support reflections both **of** transparent objects and **on** transparent objects cleanly within one frame:
- **Transparents reflecting opaque & sky:** Before `AddOitPasses`, `AddBuildLitColorPyramidPass` downsamples opaque + sky + volumetric fog (`litColor`) into a transient 5-mip `LitColorPyramid` (`BuildColorPyramid.gcomp`, sanitizing non-finite values and clamping to `[0, 65000]`). Inside `Lit_TransparentForward`, `EvaluateIndirectLighting` calls `EvaluateTransparentScreenSpaceReflection`, tracing inline against current-frame opaque `depthTexture` + `hzbContext` and sampling `LitColorPyramid` (mip-0 point `< 0.10f`, trilinear cone-spread mip `>= 0.10f`).
- **Opaque surfaces reflecting transparents:** After `AddOitPasses`, `AddExtractPrevHdrColorPass` writes the post-OIT `litColor` into `PrevHdrColor`, and `AddExtractPrevSsrDepthAndHzbPasses` copies `postProcessDepth` (`ScreenSpaceCopyColor.gcomp` kernel 1 `CSMainDepth`) into `PrevSsrDepth` and builds `PrevSsrHZB` (`BuildHZB.gcomp` kernel 1 `CSMainDepth`, reading full-res `R32_Float` SRV into the half-res `R32G32_Float` min/max pyramid).
- **View Resource Ownership ([ScreenSpaceLightingViewResource.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/ScreenSpaceLightingViewResource.cs)):**
  - `SsaoHistory`, `SsaoDepthHistory`, and `SsrHistory` are read and written in the same temporal pass, so they allocate a transient write target via `rg.CreateTexture` and swap handles at frame end via `QueueTextureExtraction`.
  - `PrevHdrColor`, `PrevSsrDepth`, and `PrevSsrHZB` are only read early (`SSR_Trace`) and overwritten late (post-OIT), so `GetOrImportHistoryTexture` + `SsrImportedHistoryData` on `rg.Blackboard` imports each handle **once per frame** with `(ResourceBarrierData.Common, ResourceBarrierData.Common)` and writes directly in-place without `CreateTexture` or `QueueTextureExtraction` churn.

---

# Key Debugging & Performance Lessons

1. **Prefiltered Linear-Z Pyramid + Batched Fetches (`GTAO`):**
   Switching from full-res/HZB depth reads to a single-dispatch 5-mip `R16_Float` bilateral prefiltered linear-Z pyramid and batching 4 `R16_Float` fetches back-to-back per 2 steps reduced GTAO cost by ~0.2 ms (from ~0.7 ms to ~0.5 ms) while removing silhouette haloing and high-mip depth noise.
2. **Proportional Thickness & `rayTowardsEye` HZB Mip Traversal (`SSR`):**
   Naive fixed world thickness + locking `mipLevel` whenever `rayTowardsEye` (`rayDir.z > 0`) caused horizontal floor reflections to hard-clip mid-screen or smear into elongated offscreen tails. Adopting HDRP's exact pixel-space DDA (`bounds.w = bounds.z * thicknessScale + thicknessBias`, allowing `mipLevel += 1` whenever the ray clears the tile's closest depth) fixed both clipping and vertical stepping.
3. **Eliminating Mirror Halos & Sky Bleed (`SSR`):**
   Averaging hit radiance with black sky misses during spatial/temporal filtering created dark halos around reflected silhouettes. Switching to **hit-only color averaging** (`rawVal.a > 1e-4f`), **premultiplied RGBA** (`rgb * conf, conf`), deterministic `reflect(-V, N)` + 2×2 bilateral upsample + snapped mip-0 point sampling below `perceptualRoughness < 0.10f` eliminated silhouettes halos and surface shimmer.
4. **RenderGraph Extracted Resource Barrier Closure ([RenderGraphCompiler.Barrier.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Graphics/RenderGraphModule/RenderGraphCompiler.Barrier.cs#L1127-L1157)):**
   `EmitClosingBarriers` originally transitioned an extracted resource only when its `extractionTarget` was also imported in the same frame, leaving Frame 1 unimported extracted pyramids stranded in `D3D12_BARRIER_LAYOUT_UNORDERED_ACCESS` on Frame 2. Defaulting unimported extraction targets to `ResourceBarrierData.Common` resolved the barrier mismatch cleanly, and converting `PrevHdrColor`/`PrevSsrDepth`/`PrevSsrHZB` to single-import in-place writes removed extra allocation swaps altogether.
5. **GGX Specular Peak Truncation ([BSDF.hlsl](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Material/Lit/BSDF.hlsl#L40-L52)):**
   Unrelated to SSR itself, verifying glossy reflections alongside a `0.025m` point light exposed `max(D.y * G.y, 1e-7f)` clipping smooth GGX highlights (`roughness = 0.08`, where $a^4 \approx 1.68\times 10^{-9} \ll 10^{-7}$) into flat grey discs; switching to `FLT_MIN` (plus squaring `sourceRadius` in `LightGatherSystem.cs`) restored smooth HDRP-matching GGX cores.
