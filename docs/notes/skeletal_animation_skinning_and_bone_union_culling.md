# Skeletal Animation: Offline Baking, On-Demand GPU Skinning, Bone-Union AABB Culling & In-Place RT BVH Refit

This note explains the end-to-end data formats, mathematical foundations, and GPU rendering architecture behind GhostEngine's skeletal animation pipeline—focusing on how skinned assets are baked offline (`Ghost.AssetForge.Core`) and how they flow through GPU-driven meshlet culling, visibility-buffer shading, virtual/punctual shadows, and hybrid software/hardware ray tracing.

For ECS components, `AnimationService`, code-first controllers, IK, post-processors, and editor authoring workflows, see [Animation System Architecture](../developer-docs/animation_system_architecture.md).

---

## 1. Core Architectural Choice: On-Demand Skinning vs. Skinned Vertex Cache

Classical game engines evaluate skeletal skinning in a pre-pass compute shader that writes deformed `(Position, Normal, Tangent)` into a per-instance GPU vertex buffer before rasterization. That approach breaks down in a **virtualized meshlet + Continuous LOD (CLOD) + Visibility Buffer** engine:

1. **Memory Explosion**: A mesh with CLOD pages holds multiple levels of detail packed inside 128 KB virtual pages. Pre-skinning every vertex of every animated instance duplicates geometry memory across instances and destroys virtual page sharing.
2. **Wasted ALU on Culled Geometry**: Pre-skinning transforms vertices of meshlets that will immediately be frustum- or HZB-culled.
3. **Bandwidth Bottleneck**: Writing and re-reading full deformed vertex streams costs far more memory bandwidth than fetching 1–4 compact `float3x4` bone matrices cached in L1/L2.

GhostEngine therefore splits rasterization and ray tracing into two purpose-built strategies:

```
                      CPU (AnimationEvaluateSystem)
                 ┌─────────────────────────────────────┐
                 │ Pose Eval + IK -> float3x4[] palette│
                 │ Dynamic local AABB from bone bounds │
                 └──────────────────┬──────────────────┘
                                    │ 1 staging upload/frame (GPUSkinManager)
                                    ▼
              ┌───────────────────────────────────────────┐
              │ Global BonePaletteBuffer (double-buffered)│
              │ Global SkinInstanceBuffer (48 B / inst)   │
              └──────────┬──────────────────────┬─────────┘
                         │                      │
      ┌──────────────────▼──────────┐   ┌───────▼───────────────────────────┐
      │ Rasterization & Shading     │   │ Ray Tracing (only when view uses  │
      │ (ON-DEMAND SKINNING)        │   │  RT shadows / Stochastic RIS)     │
      │                             │   │                                   │
      │ • WorkGraph Bone-Union AABB │   │ • SkinRayTracingProxy.gcomp       │
      │   (BVH Nodes + Leaf Clusters│   │   (skipped when pose unchanged)   │
      │    + Rigid 1-Bone OBB Path) │   │ • SW HLBVH Lock-Free In-Place     │
      │ • HW Mesh / SW Compute Rast │   │   Refit (<0.2 ms) or HW DXR       │
      │ • VSM & Punctual Shadows    │   │   PerformUpdate + Periodic Rebuild│
      │ • VisBuffer Resolve + MVs   │   └───────────────────────────────────┘
      │   (Cofactor Normal + PrevM) │
      └─────────────────────────────┘
```

- **All rasterization & shading paths skin on demand** directly from shared immutable 128 KB meshlet pages plus the global `BonePaletteBuffer`.
- **Ray tracing** skins only the compact **Ray Tracing Proxy** mesh into a per-instance position buffer once per frame when the pose changed (and only when at least one view enables ray tracing), then updates its BLAS in place via BVH refit.

---

## 2. Offline Baking Pipeline (`Ghost.AssetForge.Core`)

All skeletal extraction, clip quantization, CLOD skin-weight preservation, animation-free bone-influence analysis, deduplicated disk-page packing, and `.gblend` binary compilation happen offline in `Ghost.AssetForge.Core` (`MeshBaker.cs`, `MeshBaker.Import.cs`, `MeshBaker.Animation.cs`, `MeshBaker.Meshlet.cs`, `MeshBaker.SkinnedBounds.cs`, `PagePacker.cs`, `BlendSpaceBaker.cs`, and `AnimationRetargeter.cs`).

### 2.1 Unified Scene-Root Bind Space & Topological Skeleton Extraction

FBX files exported from Blender, Maya, or Mixamo often contain multiple sub-meshes with distinct node transforms or intermediate empty parent nodes. In [`MeshBaker.Animation.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Animation.cs):

1. **Bone Discovery**: Collects all `ufbx_skin_cluster.bone_node` pointers across every mesh in the scene. If the FBX is animation-only (no skinned meshes, e.g. Mixamo clip-only FBX like `Sword And Shield Run.fbx`), falls back to all scene nodes where `node->bone != null`.
2. **Hierarchy Completion**: Walks `node->parent` up to `scene->root_node` so no bone has a broken parent chain.
3. **Topological BFS Ordering**: Orders bones breadth-first from roots so that **`parentIndices[i] < i`** is strictly guaranteed for every bone `i`. At runtime, computing model-space matrices from local TRS is a single forward linear pass with zero recursion:
   $$M_{\text{model}}[i] = M_{\text{model}}[\text{parent}[i]] \cdot M_{\text{local}}[i]$$
4. **Unified Inverse Bind Matrices**: Uses `inverse(cluster->bind_to_world)` rather than mesh-local cluster transforms so all sub-meshes share one consistent scene-root bind space.
5. **Pelvis Detection & Retargeting Modes**: Automatically detects the pelvis/hips bone via `RetargetProfile.IsPelvisBoneName` (storing `pelvisBoneIndex` and `pelvisRestHeight`) and assigns UE5-style `TranslationRetargetMode` per bone:
   - `Animation` for root/hips root motion.
   - `AnimationScaled` for pelvis (scales translation by $\frac{h_{\text{target}}}{h_{\text{source}}}$ so clips transfer cleanly between characters of different heights without sinking into the floor).
   - `Skeleton` for limbs/spine (locks bone lengths to the target skeleton's bind-pose offsets).
6. **Per-Bone Bind-Pose Local Bounds (`BoneLocalBounds`, 32 B)**: Every vertex weighted to bone $b$ is transformed by $M_{\text{invBind}}[b]$ and encapsulated into bone $b$'s local AABB. At runtime, transforming these per-bone boxes by the live skinning matrices yields a tight dynamic instance AABB in $O(B)$ time with zero vertex touches.
7. **Authored Metadata Merging (`MeshBakeSettings` v6)**: Plain-JSON `.fbx.meta` settings (human-readable without the editor) merge `Sockets`, `ClipNotifies` (both code-driven tags and optional data-driven `Socket`/`AssetGuid`/`Param0`), per-clip `ClipSettings` (`Looping`, `RootBoneName`, `EnableRootMotion`), and automatic cross-rig retargeting (`RetargetProfilePath`/`RetargetProfileGuid` + `ExternalSkeletonGuid`) directly during FBX baking.

### 2.2 Binary Asset Formats: `.gskel`, `.ganim`, and `.gblend`

Defined in [`AnimationFormats.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/AnimationFormats.cs):

- **`.gskel` (`SkeletonContentHeader`, 128 bytes, Magic `'GSKL'`, v1)**:
  Stores `boneCount`, `socketCount`, `pelvisBoneIndex`, `pelvisRestHeight`, and byte offsets to contiguous SoA arrays:
  - `short[boneCount]` parent indices, `ulong[boneCount]` 64-bit FNV-1a bone name hashes (`AnimationNameHash`), `float3[]` ref translations, `quaternion[]` ref rotations, `float3[]` ref scales, `float3x4[]` inverse bind matrices (48 B each), `TranslationRetargetMode[]`, `BoneLocalBounds[]` (32 B each), `SkeletonSocketDef[]` (48 B each), and UTF-8 bone name table.
  - On runtime load, `Skeleton` builds sorted `(ulong hash, int index)` lookup tables for $O(\log B)$ `FindBoneIndex` / `FindSocketIndex`.

- **`.ganim` (`AnimationClipContentHeader`, 128 bytes, Magic `'GANM'`, v2)**:
  Stores `skeletonGuid`, `duration`, `sampleRate`, `frameCount`, `trackCount`, `notifyCount`, `AnimationClipFlags` (`Looping`, `Additive`, `HasRootMotion`), `rootBoneIndex`, and `pelvisRestHeight`.
  - **Constant-Track Elimination & Shared Codec**: Unified tolerance constants (`AnimationCompressionSettings`) and bounds-checked sampling (`AnimationTrackCodec.SampleTrack`) are shared across `MeshBaker.Animation.cs`, `AnimationRetargeter.cs`, and runtime `AnimationClip.cs`.
  - **Smallest-Three 48-Bit Quaternion Quantization (`PackedQuaternion48`, 6 bytes)**:
    1. Find `largestIndex` $\in \{0, 1, 2, 3\}$ and negate if negative ($q \equiv -q$).
    2. Quantize the other 3 components to 15-bit unsigned integers (`0..32767`) over $[-1/\sqrt{2}, +1/\sqrt{2}]$.
    3. Pack `2 bits (largestIndex) | 15 bits (q0) | 15 bits (q1) | 15 bits (q2)` into 3 × `ushort` (62.5% smaller than `float4`).
  - **Expanded Unmanaged Notifies (`AnimationNotifyDef`, 48 bytes)**: Stores `time`, `duration`, `eventId`, `socketHash`, `assetGuid`, `param0`, and `payload` (`uint`), supporting both code-driven and data-driven gameplay consumers with zero runtime string tables.

- **`.gblend` (`BlendSpaceContentHeader`, 64 bytes, Magic `'GBLD'`, v1)**:
  Authored as plain human-readable JSON (`BlendSpaceDocument` with AOT `BlendSpaceDocumentJsonContext`) and baked by [`BlendSpaceBaker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/BlendSpaceBaker.cs) into binary `GBLD` + `BlendSpaceSampleRecord[]` (32 B/sample: `clipGuid`, `x`, `y`, `rateScale`, `syncPhaseOffset`), with automatic clip dependency registration and zero-GC streaming via `BlendSpaceAssetEntry`.

### 2.3 Skin Weights in CLOD Meshlets, 128 KB Virtual Pages & Skinned Disk-Page Deduplication

When importing a skinned FBX (`MeshBaker.Import.cs`), every vertex keeps up to 4 bone influences sorted by descending weight and normalized into `UNORM8` bytes summing to `255` (`SkinVertexWeights`). If `skeleton.BoneCount > 256`, the baker sets `MeshFlags.Skin16BitBones` (`MESH_FLAG_SKIN_16BIT_BONES`); otherwise bone indices pack into 8 bits each.

[`PagePacker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/PagePacker.cs) packs meshlets into fixed **128 KB (`131,072` B)** runtime memory pages:

```
Byte Offset                               Content
─────────────────────────────────────────────────────────────────────────────
[0 .. 32)                                 PageHeader (32 B)
                                            └─ offset +28 = skinnedBonesOffset (0 when static)
[32 .. posOffset)                         Meshlet[pageMeshletCount] (96 B each)
[posOffset .. attrOffset)                 Quantized Position Bitstreams (variable bits/axis)
[attrOffset .. triOffset)                 Interleaved Vertex Attributes per meshlet:
                                            • Octahedral Normal (4 B) + Half2 UV (4 B)
                                            • Optional RGBA8 Color (4 B if bit 15 of packedFormat)
                                            • Optional Skin Weights (if MESH_FLAG_SKINNED):
                                                - 8-bit bones:  uint2 (4×u8 bones + 4×u8 weights) = 8 B
                                                - 16-bit bones: uint3 (4×u16 bones + 4×u8 weights) = 12 B
[triOffset .. skinnedBonesOffset)         18-bit (6+6+6) Local Triangle Index Bitstreams
[skinnedBonesOffset .. totalBytes)        Optional SkinnedMeshletBones[pageMeshletCount] (16 B each)
─────────────────────────────────────────────────────────────────────────────
```

**Skinned Disk-Page Vertex Deduplication (`DPAG`)**:
Both static *and* skinned pages now run through `PagePacker.TryBuildDeduplicatedDiskPage`:
- `DedupeVertexKey` includes packed skin words (`skin0..skin2`) so boundary vertices sharing position/normal/UV/skin weights across meshlets or parent LOD pages deduplicate losslessly without corrupting weights.
- `DiskPageHeader` (80 B unchanged) encodes skinned flags in `packedPosFormat` bits `25..27` (`isSkinned`, `use16BitBones`, `hasSkinnedBones`) and stores `uniqueSkinOffset`, `diskSkinnedBonesOffset`, and `memorySkinnedBonesOffset`.
- Root Page 0 decodes on CPU via [`DiskPageCodec.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/DiskPageCodec.cs), while bulk streaming pages 1..N transcode in parallel on GPU via [`MeshletPageTranscode.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletPageTranscode.gcomp), producing bit-identical runtime `PAGE` layouts including skin weights and `SkinnedMeshletBones`.

---

## 3. Animation-Free Bone-Union AABB Culling (UE5 Nanite Approach)

### 3.1 Why Animation-Free Bone-Union Replaced Clip-Coupled PBS

An earlier prototype baked Unterguggenberger Principal Bone Space (PBS) spheres by scanning linked animation clips offline. While compact, clip-coupled baking has three fundamental issues in a real game engine:
1. **Asset Coupling**: Re-baking or adding new animation clips, Timeline/Sequencer tracks, or external retargeted libraries forces re-baking the `.gmesh` or disabling culling (`FLAG_BYPASS_MESHLET_VFC`).
2. **Under-Culling Across Diverse Clips**: A mesh baked with both an Idle clip and an extreme jump-attack clip expands its baked PBS sphere to cover the worst-case stretch even while standing idle.
3. **Zero Internal BVH Culling**: Without per-hierarchy-node bounds, the BVH traversal had to descend all nodes of a character even when only an arm or head was visible.

GhostEngine therefore adopts **animation-free UE5-style Bone-Union AABB culling** (matching UE5 Nanite Skeletal Mesh bounds), completely decoupling `.gmesh` baking from `.ganim` clips while guaranteeing **100% mathematical conservativeness for any pose** (clips, blends, Timeline, Foot IK, LookAt, spring bones, or ragdolls).

### 3.2 Mathematical Foundation

Every skinned vertex $v_j$ deformed by Linear Blend Skinning (LBS) with non-negative weights $\sum_k w_{jk} = 1$ satisfies:
$$v_j' = \sum_k w_{jk} \left( S_{b_{jk}} \cdot v_j \right)$$
Because $v_j$ lies inside the meshlet's bind-pose AABB $B_{\text{bind}}$, each individual transformed point $S_b \cdot v_j$ lies inside the transformed oriented box $S_b(B_{\text{bind}})$. Since $v_j'$ is a **convex combination** of $\{S_b \cdot v_j\}_{b \in U}$ (where $U$ is the set of unique bones influencing the cluster), the deformed vertex is guaranteed to lie inside the **union of the transformed bind boxes**:
$$v_j' \in \text{AABB}\!\left(\bigcup_{b \in U} S_b(B_{\text{bind}})\right)$$
No clips, keyframes, or rest-pose assumptions are required.

### 3.3 Offline Packing (`SkinnedMeshletBones`, 16 Bytes) & Hierarchy Sidecar (`MeshContentHeader` v10)

In [`MeshBaker.SkinnedBounds.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.SkinnedBounds.cs) (`BuildSkinnedBoneInfluences`):

- **Leaf Meshlets**: Collects unique `ushort` bone indices with `weight > 0` across the meshlet's vertices into **`SkinnedMeshletBones`** (16 bytes: `ushort bone0..bone7`, padded with `INVALID_BONE = 0xFFFF`, loaded on GPU as a single 128-bit `uint4`).
  - `bone0 == 0xFFFF`: overflow (> 8 unique bones) $\to$ GPU falls back cleanly to the instance's per-frame animated AABB (`skinInst.dynamicBoundsMin..Max`).
  - `bone1 == 0xFFFF`: **rigid single-bone fast path** (1 matrix fetch, zero loop iterations; constructs an exact oriented `WorldBox` OBB directly in RWS!).
  - `2..8` bones: computes tight Bone-Union AABB in local space, then transforms to RWS.
- **BVH Hierarchy Nodes (`MeshContentHeader.VERSION = 10`)**: Bottom-up traversal unions child bone sets into a skinned-only sidecar `hierarchyNodeBones` section (`METADATA_MASK_HIERARCHY_BONES`), uploaded into `MeshData.hierarchyNodeBonesBufferOffset` (**zero memory overhead on static meshes**). Internal BVH nodes covering a limb (arm, leg, head, torso) typically touch $\le 8$ bones, enabling **limb-level frustum culling and accurate animated Dual-Error parent pruning** before ever reaching leaf meshlets.

### 3.4 Single-Source-of-Truth HLSL (`SkinningCommon.hlsl` & `SkinningConstants`)

All GPU constants (`MESH_FLAG_SKINNED`, `MESH_FLAG_SKIN_16BIT_BONES`, `MESH_FLAG_HAS_SKINNED_BONES`, `SKINNED_MESHLET_MAX_BONES`, `SKINNED_MESHLET_INVALID_BONE`, `PAGE_HEADER_SKINNED_BONES_OFFSET_BYTE`, `INVALID_SKIN_INSTANCE`, `SKIN_RT_PROXY_GROUP_SIZE`) are generated from C# (`GPUSkinManager.SkinningConstants` with `[GenerateHLSL]`) into `EngineResources/Shaders/Generated/SkinningConstants.hlsl` and wrapped by [`SkinningCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/SkinningCommon.hlsl) + [`CullCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Utilities/CullCommon.hlsl) (`ComputeSkinnedBoundsAxes` & `ComputeSkinnedWorldBox`).

### 3.5 Why Normal-Cone Backface Culling Is Stripped

Matching UE5 Nanite, GhostEngine intentionally omits cluster-level normal-cone backface culling: double-sided materials (cloth, capes, foliage) cannot be cone-culled, skinned deformation widens cones near joints, and 2-pass HZB + triangle backface culling already discard back-facing geometry with zero extra page memory reads.

---

## 4. GPU Bone Palette & Instance Buffer Architecture (`GPUSkinManager`)

[`GPUSkinManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUSkinManager.cs) manages two persistent structured buffers bound globally via `g_FrameData`:

1. **`SkinInstanceBuffer` (`SkinInstanceData`, 48 bytes/instance)**:
   - `currBonePaletteOffset`, `prevBonePaletteOffset` (zero-copy double-buffered indices into `BonePaletteBuffer`).
   - `dynamicBoundsMin`, `dynamicBoundsMax`, and optional `boundsInflation` (default `0.0f`, reserved for WPO/morph targets).
2. **`BonePaletteBuffer` (`float3x4[]`, 48 bytes/bone)**:
   - 25% smaller than `float4x4` and matches DXC column-major `mul(float3x4, float4)`.
   - **Sorted Free-Range Coalescing & High-Water Reclamation**: Freed bone ranges merge with adjacent free spans and shrink the high-water mark when freed from the tail, preventing fragmentation across long play sessions.
   - **Per-Instance Upload Version Tracking**: Records the latest upload frame per `skinInstanceIndex` so `RayTracingManager` skips `SkinRayTracingProxy` and BLAS refit for paused or URO-throttled characters whose bones did not change.
   - **Single Batched Frame Upload (`UploadSkinUpdates`)**: Packs all dirty `SkinInstanceData` and `float3x4` palettes into one transient `Upload` staging buffer per frame between a single pre-barrier and post-barrier pair.

---

## 5. On-Demand Skinning Across Rasterization, Culling & Shading

### 5.1 Work Graph Culling & 2-Pass HZB

All four culling shaders—[`MeshletCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph), [`OccludedMeshletCull.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/OccludedMeshletCull.gcomp), [`ShadowCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/ShadowCullGraph.ggraph), and [`VsmCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/VsmCullGraph.ggraph)—share the same Bone-Union culling path:

1. **Coarse Instance / Chunk Culling**: Uses the CPU-computed dynamic AABB (`dynamicBoundsMin/Max`).
2. **BVH `HierarchyTraverseNode`**: Loads `SkinnedMeshletBones` from the mesh's `hierarchyNodeBones` sidecar and calls `ComputeSkinnedWorldBox` to frustum-cull off-screen limbs and evaluate accurate animated Dual-Error parent pruning (group-uniform `parentBoundingSphere` via `hierarchyNodeIndex` in `MeshletGroupRecord`).
3. **Leaf `MeshletCullNode`**:
   - Wave-invariant fetch (`WaveReadLaneFirst`) of `SkinInstanceData`.
   - Loads `SkinnedMeshletBones` from the resident page (`PageHeader.skinnedBonesOffset`).
   - **Frustum test**: exact OBB/AABB frustum test (`ComputeSkinnedWorldBox` with `currBonePaletteOffset`).
   - **2-Pass HZB Pass 0 (Previous-Frame HZB)**: evaluates `ComputeSkinnedWorldBox` using **`prevBonePaletteOffset`** against frame $t-1$'s HZB so fast-swinging limbs never suffer false occlusion; occluded candidates append to the Pass 1 buffer.
   - **2-Pass HZB Pass 1 (`OccludedMeshletCull.gcomp`)**: re-tests occluded candidates using **`currBonePaletteOffset`** against current-frame HZB.

### 5.2 Hardware Mesh Shaders & Software Compute Rasterizers

Both hardware mesh shaders and software compute rasterizers (`RasterizeSw.gcomp`, `VsmRasterizeSw.gcomp`, `RasterizeShadowSw.gcomp`, `ShadowRaster.hlsl`, `VsmRaster.hlsl`) call `SkinMeshletPosition(...)` in [`Mesh.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Mesh.hlsl) (backed by `SkinningCommon.hlsl`). Static meshes early-out immediately when `bonePaletteOffset == INVALID_SKIN_INSTANCE`.

### 5.3 Visibility Buffer Resolve, Cofactor Normals & Exact Motion Vectors

In [`Barycentrics.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MaterialPipeline/Barycentrics.hlsl), each shaded pixel decodes only the 3 winning triangle vertices:
1. Evaluates `currM` (current palette) and `prevM` (previous palette) per vertex via `ComputeBlendedSkinMatrix`.
2. Transforms vertex normals using **`TransformSkinnedNormal`** (the sign-preserving 3×3 **cofactor matrix** of `(float3x3)currM` with a zero-length guard) so non-uniform bone scaling never skews lighting normals or produces `NaN`.
3. Computes perspective-correct barycentrics and analytical UV screen derivatives on the deformed triangle, derives the implicit tangent frame, and projects `prevPositionRWS` through `preVPMatrix` minus TAA jitter for **exact per-pixel skeletal motion vectors**.

---

## 6. Dynamic Shadow Invalidation & Far-Clipmap Cutoff (VSM & Punctual Shadow Cache)

- **VSM (`GhostRenderPipeline.Vsm.cs`)**: Marks skinned instances dynamic (`instanceFlags |= 1u`) and enqueues both previous-frame and current-frame world-space AABBs so `VsmInvalidateInstances` invalidates only overlapped physical shadow pages. For coarse distant clipmap levels above `VsmMaxDynamicClipmapLevel` (default `5`, flagged in `VSMProjectionData.cornerOffset.z`), VSM skips per-frame dynamic invalidations and `VsmDynamic` passes, treating skinned casters as static bind-pose meshes with zero GPU skinning in `VsmCullGraph.ggraph`, `VsmRaster.hlsl`, and `VsmRasterizeSw.gcomp` (matching UE5's distant-clipmap animation disable). See [Virtual Shadow Maps & Directional Clipmap Caching](virtual_shadow_maps_and_clipmap_caching.md) for details.
- **Punctual Shadow Cache (`PunctualShadowCache.cs`)**: Tests dirty animated bounds against cached spot/point light frusta so only affected lights re-render.

---

## 7. Hybrid Skinned Ray Tracing, Lock-Free Refit & Periodic Rebuilds

[`RayTracingManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracingManager.cs) coordinates both Software HLBVH and Hardware DXR backends:

1. **Compute Proxy Skinning (`SkinRayTracingProxy.gcomp`)**:
   - Skins only the compact RT proxy mesh into a per-instance `RWByteAddressBuffer` (`vertexCount * 12` B), sharing `SkinningCommon.hlsl` unpacking and batched barriers.
   - **Dirty-Frame Skipping**: Skips proxy skinning and BLAS refit whenever `GPUSkinManager.GetSkinInstanceUploadFrame(skinInstanceIndex)` has not advanced (e.g., paused or URO-skipped characters).
   - **Zero Leak on Transitions**: When an instance switches from skinned to static or changes mesh, `OnInstanceUpdated` immediately frees `_skinnedProxyBuffers[instanceId]` and notifies `_backend.OnInstanceRemoved(instanceId)`.
2. **Software HLBVH In-Place Refit (`SoftwareRayTracingBackend.cs` & `SwBvhBuildHlbvhBlas.gcomp`)**:
   - Initial build computes the full HLBVH once and records persistent `leafParents` (initializing root `parent = SW_INVALID_NODE` in `Init` before `BuildTreeBottomUp` to prevent race conditions).
   - Steady-state frames run a single lock-free `RefitTreeBottomUp` dispatch across all dirty skinned instances between 1 pre-barrier and 1 post-barrier (**22.42 ms → <0.2 ms**).
3. **Hardware DXR `PerformUpdate` Refit (`HardwareRayTracingBackend.cs`)**:
   - Uses `AllowUpdate | PreferFastBuild` with disjoint scratch slices for concurrent batched `PerformUpdate` calls.
4. **Budgeted Periodic Full BLAS Rebuilds & On-Demand RT Gating (`RayTracingBudgetSettings`)**:
   - Tracks per-instance `refitCount` and triggers a budgeted periodic full BLAS rebuild (`forceRebuild`) when `refitCount >= SkinnedBlasRefitRebuildInterval` (default `64`) to prevent BVH SAH quality degradation under large pose changes.
   - When `GhostRenderPipeline.AnyViewUsesRT` is false, **100%** of RT skinning, BLAS builds/refits, and TLAS builds are skipped; when RT is enabled mid-game, `RayTracingBudgetSettings` time-slices initial builds smoothly across frames.

---

## 8. End-to-End File Map (Baking & Rendering)

| Stage | Primary Files |
| --- | --- |
| Binary formats & codecs | [`AnimationFormats.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/AnimationFormats.cs), [`AnimationTrackCodec.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/AnimationTrackCodec.cs), [`Meshlet.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/Meshlet.cs), [`MeshletPage.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/MeshletPage.cs), [`DiskPageCodec.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/DiskPageCodec.cs) |
| FBX import, skeleton/clip/blendspace baking & retargeting | [`MeshBaker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.cs), [`MeshBaker.Import.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Import.cs), [`MeshBaker.Animation.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Animation.cs), [`MeshBakerSettings.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBakerSettings.cs), [`BlendSpaceBaker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/BlendSpaceBaker.cs), [`AnimationRetargeter.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/AnimationRetargeter.cs) |
| CLOD meshlets, bone influences & 128 KB deduped pages | [`MeshBaker.Meshlet.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Meshlet.cs), [`MeshBaker.SkinnedBounds.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.SkinnedBounds.cs), [`PagePacker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/PagePacker.cs), [`MeshletPageTranscode.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletPageTranscode.gcomp) |
| GPU bone palette & skin uploads | [`GPUSkinManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUSkinManager.cs), [`GhostRenderPayload.Skinning.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPayload.Skinning.cs) |
| Shared GPU skinning & Bone-Union culling shaders | [`SkinningCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/SkinningCommon.hlsl), [`CullCommon.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Utilities/CullCommon.hlsl), [`Mesh.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Mesh.hlsl), [`MeshletCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph), [`OccludedMeshletCull.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/OccludedMeshletCull.gcomp) |
| Rasterization & VisBuffer resolve | [`RasterizeSw.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/RasterizeSw.gcomp), [`Barycentrics.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MaterialPipeline/Barycentrics.hlsl) |
| Dynamic shadows (VSM & Punctual) | [`GhostRenderPipeline.Vsm.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Vsm.cs), [`VsmCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/VsmCullGraph.ggraph), [`ShadowCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/ShadowCullGraph.ggraph), [`PunctualShadowCache.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/PunctualShadowCache.cs) |
| Hybrid skinned ray tracing & refit | [`RayTracingManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracingManager.cs), [`SkinRayTracingProxy.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SkinRayTracingProxy.gcomp), [`SoftwareRayTracingBackend.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracing/Software/SoftwareRayTracingBackend.cs), [`SwBvhBuildHlbvhBlas.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SwBvh/SwBvhBuildHlbvhBlas.gcomp), [`HardwareRayTracingBackend.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracing/HardwareRayTracingBackend.cs) |
