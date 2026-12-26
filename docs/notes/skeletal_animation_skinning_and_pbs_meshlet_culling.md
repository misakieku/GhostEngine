# Skeletal Animation: Offline Baking, On-Demand GPU Skinning, PBS Meshlet Culling & In-Place RT BVH Refit

This note explains the end-to-end data formats, mathematical foundations, and GPU rendering architecture behind GhostEngine's skeletal animation pipeline—focusing on how skinned assets are baked offline (`Ghost.AssetForge.Core`) and how they flow through GPU-driven meshlet culling, visibility-buffer shading, virtual/punctual shadows, and hybrid software/hardware ray tracing.

For ECS components, `AnimationService`, code-first controllers, IK, and editor authoring workflows, see [Animation System Architecture](../developer-docs/animation_system_architecture.md).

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
      │ • WorkGraph PBS Sphere Cull │   │ • SkinRayTracingProxy.gcomp       │
      │ • HW Mesh / SW Compute Rast │   │   (skins compact RT proxy once)   │
      │ • VSM & Punctual Shadows    │   │ • SW HLBVH Lock-Free In-Place     │
      │ • VisBuffer Resolve + MVs   │   │   Refit (<0.2 ms) or HW DXR       │
      │   (curr + prev bone slots)  │   │   PerformUpdate                   │
      └─────────────────────────────┘   └───────────────────────────────────┘
```

- **All rasterization & shading paths skin on demand** directly from shared immutable 128 KB meshlet pages plus the global `BonePaletteBuffer`.
- **Ray tracing** skins only the compact **Ray Tracing Proxy** mesh into a per-instance position buffer once per frame (and only when at least one view enables ray tracing), then updates its BLAS in place via BVH refit.

---

## 2. Offline Baking Pipeline (`Ghost.AssetForge.Core`)

All skeletal extraction, clip quantization, CLOD skin-weight preservation, PBS bound computation, and page packing happen offline during FBX baking (`MeshBaker.cs`, `MeshBaker.Import.cs`, `MeshBaker.Animation.cs`, `MeshBaker.Meshlet.cs`, `MeshBaker.SkinnedBounds.cs`, and `PagePacker.cs`).

### 2.1 Unified Scene-Root Bind Space & Topological Skeleton Extraction

FBX files exported from Blender, Maya, or Mixamo often contain multiple sub-meshes with distinct node transforms or intermediate empty parent nodes. In [`MeshBaker.Animation.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Animation.cs):

1. **Bone Discovery**: Collects all `ufbx_skin_cluster.bone_node` pointers across every mesh in the scene. If the FBX is animation-only (no skinned meshes, e.g. Mixamo clip-only FBX like `Sword And Shield Run.fbx`), falls back to all scene nodes where `node->bone != null`.
2. **Hierarchy Completion**: Walks `node->parent` up to `scene->root_node` so no bone has a broken parent chain.
3. **Topological BFS Ordering**: Orders bones breadth-first from roots so that **`parentIndices[i] < i`** is strictly guaranteed for every bone `i`. At runtime, computing model-space matrices from local TRS is a single forward linear pass with zero recursion:
   $$M_{\text{model}}[i] = M_{\text{model}}[\text{parent}[i]] \cdot M_{\text{local}}[i]$$
4. **Unified Inverse Bind Matrices**: Uses `inverse(cluster->bind_to_world)` rather than mesh-local cluster transforms so all sub-meshes share one consistent scene-root bind space.
5. **Pelvis Detection & Retargeting Modes**: Automatically detects the pelvis/hips bone (storing `pelvisBoneIndex` and `pelvisRestHeight`) and assigns UE5-style `TranslationRetargetMode` per bone:
   - `Animation` for root/hips root motion.
   - `AnimationScaled` for pelvis (scales translation by $\frac{h_{\text{target}}}{h_{\text{source}}}$ so clips transfer cleanly between characters of different heights without sinking into the floor).
   - `Skeleton` for limbs/spine (locks bone lengths to the target skeleton's bind-pose offsets).
6. **Per-Bone Bind-Pose Local Bounds (`BoneLocalBounds`, 32 B)**: Every vertex weighted to bone $b$ is transformed by $M_{\text{invBind}}[b]$ and encapsulated into bone $b$'s local AABB. At runtime, transforming these per-bone boxes by the live skinning matrices yields a tight dynamic instance AABB in $O(B)$ time with zero vertex touches.
7. **Authored Metadata Merging (`MeshBakeSettings` v5)**: Sockets (`SocketAuthoringEntry`) and clip notifies (`ClipNotifyAuthoringEntry`) authored in `.fbx.meta` via `Ghost.Studio` are merged directly into the baked `.gskel` and `.ganim` binary payloads.

### 2.2 Binary Asset Formats: `.gskel` and `.ganim`

Defined in [`AnimationFormats.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/AnimationFormats.cs):

- **`.gskel` (`SkeletonContentHeader`, 128 bytes, Magic `'GSKL'`)**:
  Stores `boneCount`, `socketCount`, `pelvisBoneIndex`, `pelvisRestHeight`, and byte offsets to contiguous SoA arrays:
  - `short[boneCount]` parent indices
  - `ulong[boneCount]` 64-bit FNV-1a bone name hashes (`AnimationNameHash`)
  - `float3[]` ref translations, `quaternion[]` ref rotations, `float3[]` ref scales
  - `float3x4[]` inverse bind matrices (48 bytes each)
  - `TranslationRetargetMode[]` retarget modes
  - `BoneLocalBounds[]` per-bone bind AABBs (32 bytes each)
  - `SkeletonSocketDef[]` sockets (48 bytes each)
  - UTF-8 bone name table (for editor inspection, debugging, and cross-rig retargeting)

- **`.ganim` (`AnimationClipContentHeader`, 128 bytes, Magic `'GANM'`)**:
  Stores `skeletonGuid`, `duration`, `sampleRate`, `frameCount`, `trackCount`, `notifyCount`, `AnimationClipFlags` (`Looping`, `Additive`, `HasRootMotion`), `rootBoneIndex`, and `pelvisRestHeight`.
  - **Constant-Track Elimination**: During baking, each bone's translation, rotation, and scale curves are tested for variance against frame 0. Static tracks store a single value in `constantData` (`*Constant` flag) instead of repeating across all frames (`*Sampled` flag).
  - **Smallest-Three 48-Bit Quaternion Quantization (`PackedQuaternion48`, 6 bytes)**:
    Because a unit quaternion satisfies $x^2 + y^2 + z^2 + w^2 = 1$, its largest-magnitude component has magnitude $\ge \frac{1}{2}$ and the remaining three components lie strictly inside $[-1/\sqrt{2}, +1/\sqrt{2}]$.
    1. Find `largestIndex` $\in \{0, 1, 2, 3\}$ and negate the quaternion if that component is negative (exploiting $q \equiv -q$).
    2. Quantize the other 3 components to 15-bit unsigned integers (`0..32767`) over $[-1/\sqrt{2}, +1/\sqrt{2}]$.
    3. Pack `2 bits (largestIndex) | 15 bits (q0) | 15 bits (q1) | 15 bits (q2)` = **47 bits** into 3 × `ushort` (**6 bytes**, a 62.5% reduction vs 16-byte `float4` with sub-milliradian accuracy).
    4. Unpack reconstructs the omitted component as $\sqrt{\max(0, 1 - c_0^2 - c_1^2 - c_2^2)}$.

### 2.3 Skin Weights in CLOD Meshlets & 128 KB Virtual Page Layout

When importing a skinned FBX (`MeshBaker.Import.cs`), every vertex keeps up to 4 bone influences sorted by descending weight and normalized into `UNORM8` bytes whose sum is forced to exactly `255` (`SkinVertexWeights`: `ushort bone0..3`, `byte weight0..3`). If `skeleton.BoneCount > 256`, the baker sets `MeshFlags.HasSkin16BitBones` (`MESH_FLAG_SKIN_16BIT_BONES`); otherwise bone indices pack into 8 bits each.

During CLOD meshlet DAG construction (`MeshBaker.Meshlet.cs`), every emitted cluster copies the exact `SkinVertexWeights` corresponding to each `cluster.uniqueVertices[j]` alongside its `PackedVertex`, preserving vertex skinning across all LOD levels without breaking boundary stitching.

[`PagePacker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/PagePacker.cs) packs meshlets into fixed **128 KB (`131,072` B)** virtual streaming pages with the following exact layout:

```
Byte Offset                               Content
─────────────────────────────────────────────────────────────────────────────
[0 .. 32)                                 PageHeader (32 B)
                                            └─ offset +28 (reserved) = skinnedBoundsOffset
[32 .. posOffset)                         Meshlet[pageMeshletCount] (96 B each)
[posOffset .. attrOffset)                 Quantized Position Bitstreams (variable bits/axis)
[attrOffset .. triOffset)                 Interleaved Vertex Attributes per meshlet:
                                            • Octahedral Normal (4 B) + Half2 UV (4 B)
                                            • Optional RGBA8 Color (4 B if bit 15 of packedFormat)
                                            • Optional Skin Weights (if MESH_FLAG_SKINNED):
                                                - 8-bit bones:  uint2 (4×u8 bones + 4×u8 weights) = 8 B
                                                - 16-bit bones: uint3 (4×u16 bones + 4×u8 weights) = 12 B
[triOffset .. skinnedBoundsOffset)        18-bit (6+6+6) Local Triangle Index Bitstreams
[skinnedBoundsOffset .. totalBytes)       Optional SkinnedMeshletBounds[pageMeshletCount] (20 B each)
─────────────────────────────────────────────────────────────────────────────
```

Because `SkinWeights` live directly inside the interleaved attribute stream of each 128 KB page, vertex attributes and skin weights share the same cache lines during rasterization and visibility-buffer shading. Meanwhile, the baker also writes a flat **Ray Tracing Proxy** skin-weight buffer (`RayTracingProxySkinWeightsBufferOffset`) aligned with the compact RT proxy positions/indices for compute skinning.

---

## 3. Principal Bone Space (PBS) Conservative Skinned Meshlet Bounds

### 3.1 The Skinned Culling Problem

For static meshes, each meshlet carries a tight bind-pose `boundingSphere`. Once a character animates, an arm meshlet's bind-pose sphere stays frozen at T-pose while the actual arm swings overhead—causing **false culling** (limbs vanishing at extreme camera angles) if you cull against the bind sphere, or **zero meshlet culling** if you disable culling for skinned meshes altogether.

### 3.2 Unterguggenberger PBS Bounding Spheres (Pacific Graphics 2021)

GhostEngine implements **Principal Bone Space (PBS)** conservative meshlet bounds from Unterguggenberger et al. (*"Meshlets for Animated Meshes"*, PG 2021) in [`MeshBaker.SkinnedBounds.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.SkinnedBounds.cs).

The key insight: **most vertices in a single 64-vertex meshlet move largely together with one dominant bone $p$** (the *principal bone*). If we express the meshlet's deformed vertices in the coordinate frame of bone $p$, the rigid motion of the entire character and limb cancels out completely—only the *relative deformation* between secondary influencing bones and bone $p$ remains!

#### Offline Construction (`ComputeSingleMeshletSkinnedBounds`)

1. **Principal Bone Selection**: Sum each bone's vertex weights across all vertices in the meshlet; pick the bone $p$ with the maximum total weight.
2. **Rigid Single-Bone Fast Path**:
   If every vertex in the meshlet has `bone0 == p && weight0 == 255` (100% rigidly bound to one bone—very common on armor plates, heads, boots, weapons, and mid-limb meshlets):
   - The meshlet **never deforms** in bone $p$'s space under *any* clip, blend, or IK solver!
   - Its exact bind-pose bounding sphere is stored directly with `SKINNED_BOUNDS_FLAG_RIGID_SINGLE_BONE` and `cullClass = Vfc`. At runtime, `boundsInflation` is ignored (`0.0f`).
3. **Multi-Bone Interval Arithmetic (Joint Meshlets)**:
   For meshlets straddling joints (elbows, knees, shoulders, waist), the baker evaluates conservative bounds across every keyframe interval $[t_0, t_1]$ of every linked animation clip:
   - For each influencing bone $b \neq p$, precompute the unique skeleton tree path via their **Lowest Common Ancestor (LCA)**:
     - `UpBones`: walk child $\to$ parent from $b$ up to LCA (applying interval **Scale $\to$ Rotation $\to$ Translation**).
     - `DownBones`: walk parent $\to$ child from LCA down to $p$ (applying interval **$T^{-1} \to R^{-1} \to S^{-1}$**).
   - Transform vertex $v$ from bind space into bone $b$'s local space via $M_{\text{invBind}}[b]$, propagate the conservative AABB along `UpBones` and `DownBones` into bone $p$'s local space, and weight-accumulate the 4 bone influence boxes for every vertex in the meshlet.
   - Take the union across all intervals and all clips. Because linear blend skinning and clip blending are convex combinations, the union box is conservative across both in-between frame interpolation and multi-clip blending.
   - Transform the 8 corners of the PBS AABB back to bind space via $M_{\text{bindToWorld}}[p]$ (`pbsCenter`, `pbsExtendedRadius`). Why store the sphere in **principal bone bind space** rather than raw bone-local space? Because at runtime the GPU already stores **skinning matrices** $S_p = M_{\text{anim}}[p] \cdot M_{\text{invBind}}[p]$ in `BonePaletteBuffer`! Applying $S_p$ directly to a bind-space point yields:
     $$S_p \cdot \left(M_{\text{bindToWorld}}[p] \cdot c_{\text{local}}\right) = M_{\text{anim}}[p] \cdot c_{\text{local}}$$
     requiring **zero extra matrices** in GPU memory!
4. **Adaptive Tightening & Distortion Fallback**:
   - If `TightenSkinnedBounds` is enabled and `pbsExtendedRadius / bindRadius > 3.0` (with floor `0.05`), the baker re-evaluates with `subdivisions = 4` per keyframe interval to tighten interval over-estimation.
   - If the ratio still exceeds `3.0`, the meshlet is classified as `SkinnedMeshletCullClass.None` (disables per-meshlet VFC/HZB for that extreme-stretch cluster while still culling at the instance level).

#### Packed GPU Representation (`SkinnedMeshletBounds`, 20 Bytes)

```hlsl
struct SkinnedMeshletBounds
{
    float3 pbsCenter;          // 12 B: center in bind space (pre-multiplied by bindToWorld[p])
    float  pbsExtendedRadius;  //  4 B: conservative radius across all clips/intervals
    uint   packedBoneAndFlags; //  4 B: bits [0..15]  = principalBoneIndex
                               //       bits [16..17] = cullClass (0=None, 1=Vfc)
                               //       bit  [18]     = SKINNED_BOUNDS_FLAG_RIGID_SINGLE_BONE
};
```

#### Runtime Reconstruction (`Mesh.hlsl: ComputeSkinnedMeshletWorldSphere`)

Evaluating a meshlet's live world-space bounding sphere takes **one matrix fetch and one `mul`**:

```hlsl
uint principalBone = sb.packedBoneAndFlags & 0xFFFFu;
bool isRigid = (sb.packedBoneAndFlags & SKINNED_BOUNDS_FLAG_RIGID_SINGLE_BONE) != 0u;
float3x4 boneMat = bonePalette[bonePaletteOffset + principalBone];

float3 animatedCenter = mul(boneMat, float4(sb.pbsCenter, 1.0f));
worldCenter = mul(localToRWS, float4(animatedCenter, 1.0f)).xyz;

float boneMaxScale = max(length(c0), max(length(c1), length(c2)));
float inflation = isRigid ? 0.0f : boundsInflation;
worldRadius = (sb.pbsExtendedRadius + inflation) * boneMaxScale * maxScale;
```

### 3.3 Why Normal-Cone Backface Culling Is Stripped

Early meshlet pipelines often pack an extra normal cone per meshlet for cluster-level backface culling. GhostEngine intentionally **removed normal-cone backface culling** (matching Unreal Engine 5 Nanite):
1. **Double-sided materials** (cloth, capes, foliage, armor skirts) cannot be cone-culled anyway.
2. **Skinned deformation** requires costly animated cone opening-angle expansion per bone, which quickly widens cones past 90° and disables culling near joints.
3. **2-pass HZB occlusion culling** + hardware/software per-triangle backface culling already discard back-facing geometry with zero extra page memory load or ALU overhead.

---

## 4. GPU Bone Palette & Instance Buffer Architecture (`GPUSkinManager`)

[`GPUSkinManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUSkinManager.cs) manages two persistent structured buffers bound globally via `g_FrameData`:

1. **`SkinInstanceBuffer` (`SkinInstanceData`, 48 bytes/instance)**:
   ```csharp
   public struct SkinInstanceData
   {
       public const uint FLAG_BYPASS_MESHLET_VFC = 1u;
       public uint   currBonePaletteOffset; // Start index of current-frame float3x4[] in BonePaletteBuffer
       public uint   prevBonePaletteOffset; // Start index of previous-frame float3x4[] in BonePaletteBuffer
       public float3 dynamicBoundsMin;      // Live model-space AABB min (from BoneLocalBounds)
       public float  boundsInflation;       // Extra radius margin for IK / spring bones / unbaked clips
       public float3 dynamicBoundsMax;      // Live model-space AABB max
       public uint   flags;                 // FLAG_BYPASS_MESHLET_VFC when playing clips not in baked PBS union
       public uint   _pad0, _pad1;
   }
   ```
2. **`BonePaletteBuffer` (`float3x4[]`, 48 bytes/bone)**:
   - Uses `float3x4` (4 column vectors, 48 bytes, exact match with DXC column-major `mul(float3x4, float4)`) instead of `float4x4` (64 bytes), cutting bone palette VRAM and PCIe upload traffic by **25%**.
   - **Zero-Copy Double Buffering**: `AllocateSkinInstance(boneCount)` reserves a contiguous block of **`2 * boneCount`** matrices (`[base .. base + boneCount)` and `[base + boneCount .. base + 2 * boneCount)`). Each frame, the CPU writes only the *current* half and swaps `currBonePaletteOffset` / `prevBonePaletteOffset` in `SkinInstanceData`—so previous-frame bone matrices remain resident on the GPU with **zero GPU-to-GPU copies**.
   - **First-Fit Recycling & Seamless Growth**: Freed skin slots and bone ranges go to free lists; when high-water marks exceed capacity, buffers double in size via GPU `CopyBuffer` with proper barriers.
   - **Single Batched Frame Upload (`UploadSkinUpdates`)**: Packs all dirty `SkinInstanceData` descriptors and all active `float3x4` palettes into one transient `Upload` staging buffer per frame, executes a single `AllShading → Copy` barrier pair, issues all `CopyBuffer` commands, and finishes with a single `Copy → AllShading` barrier pair.

---

## 5. On-Demand Skinning Across Rasterization, Culling & Shading

### 5.1 Work Graph Culling & 2-Pass HZB

All three culling work graphs—[`MeshletCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph), [`ShadowCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/ShadowCullGraph.ggraph), and [`VsmCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/VsmCullGraph.ggraph) (plus [`OccludedMeshletCull.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/OccludedMeshletCull.gcomp))—follow the same skinned culling flow:

1. **Coarse Instance / Chunk Culling**: Uses the CPU-computed dynamic AABB (`dynamicBoundsMin/Max` written into `GPUScene` instance bounds every frame), so animated characters are never falsely instance-culled even when moving far from bind pose.
2. **Wave-Invariant Skin Fetch**: In `MeshletCullNode`, lane 0 (`WaveIsFirstLane`) reads `InstanceData`, `MeshData.meshFlags`, and `SkinInstanceData`, then broadcasts `currBonePaletteOffset`, `prevBonePaletteOffset`, `boundsInflation`, and `skinFlags` across the wave via `WaveReadLaneFirst`.
3. **Dual-Error CLOD Cut**: Evaluates parent/cluster screen-space errors as usual (respecting virtual page residency).
4. **Per-Meshlet PBS Sphere Culling**:
   - Loads `SkinnedMeshletBounds` from the resident page (`PageHeader.reserved`).
   - If `skinnedCullClass != SKINNED_CULL_NONE` and `(skinFlags & FLAG_BYPASS_MESHLET_VFC) == 0`:
     - **Frustum test**: uses `ComputeSkinnedMeshletWorldSphere` with `currBonePaletteOffset`.
     - **2-Pass HZB Pass 0 (Previous-Frame HZB)**: projects the sphere using **`prevBonePaletteOffset`** and previous-frame view-projection (`preVPMatrix`) against previous-frame HZB; occluded meshlets are appended to the occluded candidate buffer.
     - **2-Pass HZB Pass 1 (`OccludedMeshletCull.gcomp`)**: re-tests occluded candidates using **`currBonePaletteOffset`** against the freshly built current-frame HZB, guaranteeing zero disocclusion holes even during fast limb motion.
   - If `SKINNED_CULL_NONE` or `FLAG_BYPASS_MESHLET_VFC` is set (e.g., playing an external retargeted clip not present when the mesh was baked), the meshlet safely bypasses meshlet-level VFC/HZB and proceeds directly to rasterization.

### 5.2 Hardware Mesh Shaders & Software Compute Rasterizers

Both the hardware mesh shader path and the compute software rasterizer paths ([`RasterizeSw.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/RasterizeSw.gcomp), [`VsmRasterizeSw.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmRasterizeSw.gcomp), [`RasterizeShadowSw.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/RasterizeShadowSw.gcomp), [`ShadowRaster.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/ShadowRaster.hlsl), and [`VsmRaster.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Lighting/VsmRaster.hlsl)) call the shared helper in [`Mesh.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Mesh.hlsl):

```hlsl
float3 pos = UnpackMeshletPosition(...);
pos = SkinMeshletPosition(pageBuffer, pageBase, meshlet.packedFormat, meshFlags, currBonePaletteOffset, localVertexIndex, pos);
```

Because `SkinMeshletPosition` early-outs immediately when `bonePaletteOffset == INVALID_SKIN_INSTANCE`, static meshes pay zero extra memory reads.

### 5.3 Visibility Buffer Resolve & Exact Skeletal Motion Vectors

In [`Barycentrics.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MaterialPipeline/Barycentrics.hlsl), each shaded screen pixel decodes `(instanceIndex, meshletIndex, primitiveID)` from the visibility buffer and fetches only the **3 vertices** of that winning triangle:

1. Loads `(bi0..2, bw0..2)` from the page attribute stream.
2. Evaluates **two blended `float3x4` skin matrices per vertex**:
   - `currM` from `skinInst.currBonePaletteOffset` $\to$ deforms `v0..2.position` and rotates `v0..2.normal` via `(float3x3)currM`.
   - `prevM` from `skinInst.prevBonePaletteOffset` $\to$ produces `prevPos0..2`.
3. Computes exact perspective-correct clip-space barycentrics and analytical UV screen derivatives (`ddx_uv`, `ddy_uv`) on the **deformed** triangle, interpolates `positionRWS` and `normalWS`, and derives the deformed tangent frame via Christian Schüler's implicit tangent formula.
4. Interpolates `prevPositionRWS` with the exact same barycentrics, projects through `g_ViewData.preVPMatrix`, subtracts TAA jitter (`g_ViewData.jitterParams.xy`), and outputs **per-pixel exact skeletal motion vectors**—eliminating TAA ghosting and temporal denoiser smearing on fast-moving limbs.

---

## 6. Dynamic Shadow Invalidation (VSM & Punctual Shadow Cache)

Virtual Shadow Maps (VSM) and cached punctual shadow maps rely on caching static pages across frames. Whenever a skinned instance updates its pose:

1. **VSM Dynamic Invalidation ([`GhostRenderPipeline.Vsm.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Vsm.cs))**:
   - Skinned instances are marked as dynamic (`instanceFlags |= 1u`) and enqueue both their **previous-frame** and **current-frame** world-space AABBs into the dirty-bounds buffer.
   - `VsmInvalidateInstances` projects those tight AABBs into each VSM clipmap/projection and invalidates only the overlapped physical shadow pages, keeping the rest of the static world cached.
2. **Punctual Shadow Cache ([`PunctualShadowCache.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/PunctualShadowCache.cs))**:
   - Dirty animated bounds test against cached spot/point light frusta so only lights whose frustum intersects a moving character re-render their dynamic shadow slice.

---

## 7. Hybrid Skinned Ray Tracing & Lock-Free In-Place BVH Refit

Ray tracing (for Stochastic Direct Lighting RIS / RT shadows) traverses a BVH over world triangles, so triangle positions must exist in deformed space before BLAS traversal. GhostEngine handles this cleanly across **both** Software HLBVH and Hardware DXR backends inside [`RayTracingManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracingManager.cs).

### 7.1 Compute Proxy Skinning (`SkinRayTracingProxy.gcomp`)

- For each active skinned RT instance, `RayTracingManager` allocates a compact per-instance `RWByteAddressBuffer` sized strictly to `mesh.RayTracingProxyVertexCount * 12` bytes (`float3` positions only).
- [`SkinRayTracingProxy.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SkinRayTracingProxy.gcomp) dispatches `ceil(vertexCount / 64)` threads per skinned instance to deform bind-pose RT proxy vertices via `BonePaletteBuffer[currBonePaletteOffset]`.
- **Batched Barriers**: Rather than inserting 2 barriers per sub-mesh, `RayTracingManager` accumulates all pre-barriers (`ShaderResource → UnorderedAccess`), dispatches all skinned instances back-to-back, and emits one batched post-barrier (`UnorderedAccess → ShaderResource / NonPixelShaderResource`).

### 7.2 Software HLBVH: Lock-Free In-Place Bottom-Up Refit

Rebuilding a full HLBVH from scratch every frame (AABB reduction + 30-bit Morton codes + GPU radix sort + Karras binary radix tree construction) for an animated character with 88 sub-meshes originally took **22.42 ms** on GPU—more than 10× the cost of the entire rest of the frame.

[`SoftwareRayTracingBackend.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracing/Software/SoftwareRayTracingBackend.cs) and [`SwBvhBuildHlbvhBlas.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SwBvh/SwBvhBuildHlbvhBlas.gcomp) eliminate almost all of that work via **in-place BVH topology reuse**:

1. **One-Time Initial Build**:
   - The first frame a skinned instance enters the RT scene, it runs the full HLBVH build once (entry points `Init → CalculateAabb → CalculateMortonCodes → RadixSort → BuildTreeBottomUp`).
   - During `BuildTreeBottomUp`, each leaf writes its assigned internal parent node index into a persistent per-instance `_skinnedLeafParentsPool` buffer.
   - **Critical Race Prevention**: `bvh[bvhOffset].parent = SW_INVALID_NODE` is initialized in `Init` (before `BuildTreeBottomUp`), preventing a concurrent race where `gidx == 0` overwrote the root sentinel while another thread's `ChooseParent` wrote `parent = rootIndex`.
   - Every internal node resets `bvh[nodeBase + index].update = 0u` immediately after both children finish merging, leaving the BVH clean for future refits.
2. **Steady-State Single-Dispatch Refit (Entry Point 4: `RefitTreeBottomUp`)**:
   - Every subsequent frame skips Morton codes, radix sort, and topology construction entirely.
   - One dispatch walks upward from `leafParentsSrv[leafIndex]` to root using a lock-free atomic visit counter:
     ```hlsl
     DeviceMemoryBarrier();
     uint prevUpdate = 0u;
     InterlockedExchange(bvh[nodeBase + index].update, 1u, prevUpdate);
     if (prevUpdate == 1u)
     {
         uint dummy;
         InterlockedExchange(bvh[nodeBase + index].update, 0u, dummy);
         // Both children are done: recompute child0/child1 AABBs from live skinned vertices & merge upward
         ...
     }
     else
     {
         break; // First arriving child yields; second arriving child ascends
     }
     ```
   - **Barrier Batching**: All steady-state skinned instances run in parallel across the GPU between **1 pre-barrier** (`_bottomBvhsPool` `SRV → UAV`) and **1 post-barrier** (`UAV → SRV`), with **zero inter-instance barriers**—cutting SW BVH animation cost from **22.42 ms to <0.2 ms**.

### 7.3 Hardware DXR `PerformUpdate` Refit

[`HardwareRayTracingBackend.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracing/HardwareRayTracingBackend.cs) follows the same split:
- Initial build creates the per-instance BLAS with `AllowUpdate | PreferFastBuild`.
- Steady-state frames allocate **disjoint slices** of a shared update scratch buffer so all skinned `BuildRaytracingAccelerationStructure(..., PerformUpdate)` calls execute concurrently between a single batched pre-barrier and post-barrier.

### 7.4 Strict On-Demand RT Gating & Frame Build Budgets

To ensure zero wasted GPU work when RT is disabled *and* zero multi-second freezes when RT is toggled on mid-game:

1. **Zero Work When Off (`GhostRenderPipeline.AnyViewUsesRT`)**:
   - In `RecordPrelude`, if no active view uses `DirectLightingMode.Stochastic` or `ShadowMode.RayTraced`, the pipeline skips **100%** of RT metadata updates, `SkinRayTracingProxy`, BLAS builds/refits, and TLAS construction—even on Frame 0.
   - Pending static meshes remain queued in `_pendingBlasBuilds` so enabling RT later immediately begins building them without dropping geometry.
2. **Per-Frame Build Budgets (`RayTracingManager.cs`)**:
   - `MAX_STATIC_BLAS_BUILDS_PER_FRAME = 16`, `MAX_STATIC_BLAS_TRIANGLES_PER_FRAME = 65,536`
   - `MAX_SKINNED_INITIAL_BLAS_BUILDS_PER_FRAME = 16`, `MAX_SKINNED_INITIAL_BLAS_TRIANGLES_PER_FRAME = 32,768`
   - Time-slicing initial builds ensures toggling RT on in a dense scene streams BLASes smoothly across frames while steady-state skinned refits stay virtually free.

---

## 8. End-to-End File Map (Baking & Rendering)

| Stage | Primary Files |
| --- | --- |
| Binary formats & math | [`AnimationFormats.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/AnimationFormats.cs), [`Meshlet.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/Meshlet.cs) |
| FBX import & skeleton/clip baking | [`MeshBaker.Import.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Import.cs), [`MeshBaker.Animation.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Animation.cs), [`MeshBakerSettings.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBakerSettings.cs) |
| CLOD meshlets, PBS bounds & 128 KB pages | [`MeshBaker.Meshlet.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.Meshlet.cs), [`MeshBaker.SkinnedBounds.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/MeshBaker.SkinnedBounds.cs), [`PagePacker.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/PagePacker.cs) |
| GPU bone palette & skin uploads | [`GPUSkinManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GPUSkinManager.cs), [`GhostRenderPayload.Skinning.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPayload.Skinning.cs) |
| GPU skinning & PBS culling shaders | [`Mesh.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Mesh.hlsl), [`MeshletCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/MeshletCullGraph.ggraph), [`OccludedMeshletCull.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/OccludedMeshletCull.gcomp) |
| Rasterization & VisBuffer resolve | [`RasterizeSw.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/RasterizeSw.gcomp), [`Barycentrics.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MaterialPipeline/Barycentrics.hlsl) |
| Dynamic shadows (VSM & Punctual) | [`GhostRenderPipeline.Vsm.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Vsm.cs), [`VsmCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/VsmCullGraph.ggraph), [`ShadowCullGraph.ggraph`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/MeshPipeline/ShadowCullGraph.ggraph), [`PunctualShadowCache.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/PunctualShadowCache.cs) |
| Hybrid skinned ray tracing & refit | [`RayTracingManager.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracingManager.cs), [`SkinRayTracingProxy.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SkinRayTracingProxy.gcomp), [`SoftwareRayTracingBackend.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracing/Software/SoftwareRayTracingBackend.cs), [`SwBvhBuildHlbvhBlas.gcomp`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SwBvh/SwBvhBuildHlbvhBlas.gcomp), [`HardwareRayTracingBackend.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/RenderPipeline/RayTracing/HardwareRayTracingBackend.cs) |
