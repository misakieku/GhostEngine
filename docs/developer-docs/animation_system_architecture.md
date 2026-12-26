# GhostEngine Animation System Architecture

This document describes GhostEngine's skeletal animation framework for developers and AI agents. It covers the layered architecture, ECS components, `AnimationService` lifecycle and ownership, system execution order and threading model, code-first controllers (`IAnimController`), blending/inertialization/IK/retargeting APIs, `Ghost.Studio` authoring tools, and common pitfalls.

For deep dives into binary asset baking (`.gskel`/`.ganim`/128 KB pages), Unterguggenberger PBS conservative meshlet culling, on-demand GPU skinning, and in-place RT BVH refitting, see [Skeletal Animation: Baking, On-Demand Skinning & PBS Meshlet Culling](../notes/skeletal_animation_skinning_and_pbs_meshlet_culling.md).

---

## 1. Overview & Design Goals

GhostEngine's animation framework is designed around **code-first clarity with first-class editor authoring**, avoiding sprawling visual state-machine ("FSM spaghetti") graphs while supporting production game features:

- **Code-First + Composable**: Gameplay logic drives transitions directly through typed `AnimParam<T>` parameters and C# `IAnimController` implementations (or simple clip playback via `Animator`), while artists author skeletons, sockets, notifies, 1D/2D BlendSpaces (`.gblend`), and retarget profiles (`.gretarget`) in `Ghost.Studio`.
- **Inertialization by Default**: Pose transitions snap immediately to the new state and decay the pose/velocity delta via quintic Hermite curves—eliminating expensive double-graph crossfade evaluation and state-explosion transitions.
- **Zero-GC Unmanaged Steady State**: Runtime slots, pose buffers, inertialization deltas, action slots, spring-bone states, and thread-local notify buckets live in unmanaged memory (`Misaki.HighPerformance.LowLevel.Collections`).
- **AOT & Trimmable**: All ECS components are `unmanaged` value types, and JSON authoring/retarget types use source-generated `JsonSerializerContext`.
- **Single Engine-Wide Service**: `AnimationService` is owned and disposed by `EngineCore` (multi-world safe; `World` is passed into API calls rather than stored inside the service).

---

## 2. Architecture & Frame Pipeline

```mermaid
flowchart TD
    subgraph Authoring ["Offline Baking & Ghost.Studio Authoring"]
        FBX[".fbx + .fbx.meta (Sockets & Notifies)"]
        BLD[".gblend (1D/2D BlendSpace)"]
        RTG[".gretarget (Cross-Rig RetargetProfile)"]
        BAKER["MeshBaker + AnimationRetargeter (Ghost.AssetForge.Core)"]
        STUDIO["Ghost.Studio Editors (Animation / BlendSpace / Retarget)"]
        FBX --> BAKER
        RTG --> BAKER
        STUDIO <--> FBX
        STUDIO <--> BLD
        STUDIO <--> RTG
        BAKER --> ASSETS[".gskel + .ganim + Skinned .gmesh (128 KB pages + PBS bounds)"]
    end

    subgraph Runtime ["ECS Frame Pipeline (EngineCore)"]
        PHYS["PhysicsSystemGroup"]
        SIM["SimulationSystemGroup (Gameplay sets AnimParam / triggers ActionSlot)"]
        subgraph AnimGroup ["AnimationSystemGroup (parallelize: false, before TransformSystemGroup)"]
            CLEAN["AnimationCleanupSystem"]
            BUILD["AnimationBuildSystem"]
            EVAL["AnimationEvaluateSystem (Parallel Chunk Job)"]
            POST["AnimationPostSystem (Notifies + RootMotionDelta + BoneAttachment)"]
            CLEAN --> BUILD --> EVAL --> POST
        end
        TRANS["TransformSystemGroup (LocalTransform -> LocalToWorld)"]
        RENDER["RenderSystemGroup (GPUSkinManager -> Cull/Raster/VSM/RT Refit)"]

        PHYS --> SIM --> AnimGroup --> TRANS --> RENDER
    end

    SVC["AnimationService (EngineCore-owned, multi-world)"]
    ASSETS --> STORE["AnimationAssetStore"]
    STORE --> EVAL
    SVC <--> CLEAN
    SVC <--> BUILD
    SVC <--> EVAL
    SVC <--> POST
    PHYS -. "Foot IK raycasts" .-> EVAL
```

### Directory Layout

| Layer | Path | Purpose |
| --- | --- | --- |
| Binary formats & retargeting | `src/Runtime/Ghost.Core/Animation/` | `AnimationFormats.cs` (`.gskel`/`.ganim`, `PackedQuaternion48`, `AffineMatrix3x4`, `AnimationNameHash`), `RetargetProfile.cs` |
| Runtime service & pose math | `src/Runtime/Ghost.Engine/Animation/` | `AnimationService`, `AnimationAssetStore`, `Skeleton`, `AnimationClip`, `AnimationPoseMath`, `IAnimController`, `AnimParam`, `BlendSpace`, `Inertialization`, `ActionSlot`, `BoneMask`, `AnimationNotify`, `AnimationIK`, `AnimationConfig` |
| ECS components | `src/Runtime/Ghost.Engine/Components/` | `Animator`, `AnimatorRef`, `SkinnedMesh`, `BoneAttachment`, `RootMotionDelta`, `AnimFootIK`, `AnimLookAt`, `AnimSignificance` |
| ECS systems | `src/Runtime/Ghost.Engine/Systems/` | `AnimationSystemGroup`, `AnimationCleanupSystem`, `AnimationBuildSystem`, `AnimationEvaluateSystem`, `AnimationPostSystem` |
| GPU rendering & RT | `src/Runtime/Ghost.Engine/RenderPipeline/` | `GPUSkinManager`, `GhostRenderPayload.Skinning.cs`, `RayTracingManager`, `SoftwareRayTracingBackend`, `HardwareRayTracingBackend` |
| Offline baking & retargeting | `src/Editor/Ghost.AssetForge.Core/` | `MeshBaker.Animation.cs`, `MeshBaker.SkinnedBounds.cs`, `AnimationRetargeter.cs`, `BlendSpaceDocument.cs`, `MeshBakerSettings.cs` |
| Studio editors & inspector | `src/Editor/Ghost.Studio/`, `src/Editor/Ghost.Editor.Core/` | `AnimationAssetEditorControl`, `AnimationTimelineCanvas`, `BlendSpaceEditorControl`, `BlendSpaceCanvas`, `RetargetProfileEditorControl`, `AssetPropertyNode` |

---

## 3. Enabling Animation & Service Ownership

### Ownership Rule
Following GhostEngine's **"who calls `new`, calls `Dispose`"** rule, `EngineCore` owns the single engine-wide `AnimationService` (just like `PhysicsService`) and registers it on each configured `World`. `EngineCore.Dispose()` disposes `AnimationService`, freeing all unmanaged slot maps, inertialization buffers, spring-bone arrays, and thread-local notify buckets with zero memory leaks.

### Configuration (`EngineCore.SetupDefaultSystemGroups`)

Pass a non-null `AnimationConfig` in [EngineCore.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/EngineCore.cs):

```csharp
engine.SetupDefaultSystemGroups(
    world,
    physicsConfig: PhysicsConfig.Default,
    animationConfig: AnimationConfig.Default);
```

`AnimationConfig` defaults ([AnimationConfig.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Animation/AnimationConfig.cs)):

| Field | Default | Notes |
| --- | --- | --- |
| `initialInstanceCapacity` | `64` | Initial slot capacity in `AnimationService` (grows automatically) |
| `maxNotifyEvents` | `4096` | Initial capacity for merged double-buffered notify events |
| `maxSlotsPerAnimator` | `4` | Concurrent `ActionSlot` override slots per animator |

---

## 4. ECS Components

All animation ECS components live in `src/Runtime/Ghost.Engine/Components/`:

| Component | Kind | Purpose |
| --- | --- | --- |
| `Animator` | Authoring | Primary playback component: `Handle<Skeleton> skeleton`, `Handle<AnimationClip> clip`, `float time`, `float speed`, `AnimatorFlags flags` (`Loop`, `Paused`, `ApplyRootMotion`, `UseController`), `uint controllerId`, `float boundsInflation` |
| `AnimatorRef` | `[TransientComponent]`, `ICleanupComponent` | Runtime handles allocated by `AnimationBuildSystem`: `runtimeSlotId`, `runtimeSlotGeneration`, `skinInstanceIndex`, `boneBaseOffset`, `boneCount`, `activeHalf`, `initialized` |
| `SkinnedMesh` | Authoring | Links a renderable mesh entity (`MeshRenderer`) to an `Entity animatorEntity` (supports multi-part characters where multiple sub-meshes share one `Animator`) |
| `BoneAttachment` | Authoring | Attaches an entity (weapon, prop, VFX) to a target `Animator` entity by `boneOrSocketHash` (`AnimationNameHash.Hash("RightHand")` or socket name) with optional local TRS offset |
| `RootMotionDelta` | Runtime output | Published each frame by `AnimationPostSystem`: `float3 deltaPosition`, `quaternion deltaRotation`, `byte valid` |
| `AnimFootIK` | Authoring | 2-bone analytical Foot IK settings for left/right legs (`leftHip/Knee/Foot`, `rightHip/Knee/Foot`, `pelvisBone`, `raycastUp/Down`, `footHeightOffset`, `maxPelvisDrop`, `blendSpeed`, `layerMask`, `weight`) |
| `AnimLookAt` | Authoring | Procedural aim/LookAt chain (`headBone`, `neckBone`, `chestBone`, `targetWorldPosition`, `maxYawDeg`, `maxPitchDeg`, `weight`, `blendSpeed`) |
| `AnimSignificance` | Authoring | Distance and frustum-based Update Rate Optimization (URO): `fullRateDistance`, `halfRateDistance`, `quarterRateDistance`, `maxDistance`, `skipSecondaryWhenThrottled`, `pauseBeyondMaxDistance`, runtime `currentTickStride` |

### Minimal Spawning Example

```csharp
var animService = world.GetService<AnimationService>();

var character = em.CreateEntity();
em.AddComponent(character, LocalTransform.FromPosition(new float3(0, 0, 0)));
em.AddComponent(character, new Animator
{
    skeleton = skeletonHandle,
    clip = idleClipHandle,
    speed = 1.0f,
    flags = AnimatorFlags.Loop | AnimatorFlags.UseController,
    controllerId = locomotionControllerId,
    boundsInflation = 0.25f,
});
em.AddComponent(character, AnimFootIK.Create(leftHip, leftKnee, leftFoot, rightHip, rightKnee, rightFoot, pelvisBone));
em.AddComponent(character, AnimSignificance.Default);

// Sub-mesh child entity referencing the Animator
var bodyMesh = em.CreateEntity();
em.AddComponent(bodyMesh, new MeshRenderer { mesh = meshHandle, materialPalette = matPalette });
em.AddComponent(bodyMesh, new SkinnedMesh { animatorEntity = character });

// Weapon entity snapped to a socket or bone
var sword = em.CreateEntity();
em.AddComponent(sword, LocalTransform.Identity);
em.AddComponent(sword, BoneAttachment.Create(character, "RightHandWeaponSocket"));
```

---

## 5. System Execution Order & Threading Model

### `AnimationSystemGroup`

Defined in [AnimationSystemGroup.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Systems/AnimationSystemGroup.cs), ordered **after** `SimulationSystemGroup` and **before** `TransformSystemGroup`:

1. **`AnimationCleanupSystem`**: Destroys `AnimatorRuntimeSlot` entries and releases GPU bone-palette slots (`GPUSkinManager.ReleaseSkinInstance`) for entities whose `Animator` was removed or destroyed (via `ICleanupComponent` `AnimatorRef`).
2. **`AnimationBuildSystem`**: Detects newly added `Animator` entities without `AnimatorRef`, resolves the `Skeleton`, allocates a runtime slot in `AnimationService` and a double-buffered bone range in `GPUSkinManager`, and attaches `AnimatorRef`.
3. **`AnimationEvaluateSystem`**: Dispatches `EvaluateChunkJob` (`IJobChunk`) across worker threads via `ScheduleChunkParallel` to evaluate every animator in parallel.
4. **`AnimationPostSystem`**: Runs on the main thread after `AnimationEvaluateSystem` completes:
   - Calls `AnimationService.MergeAndSwapNotifies(world)` to consolidate lock-free per-thread notify buckets into the double-buffered read queue.
   - Publishes `RootMotionDelta` components on animated entities.
   - Updates `LocalTransform` on all `BoneAttachment` entities using the freshly evaluated model-space bone/socket transforms (so `TransformSystemGroup` computes accurate `LocalToWorld` the very same frame).

### Threading Safety Invariants (Important!)

- **Explicit Job Wait Under `parallelize: false`**: Because `AnimationSystemGroup` runs with `base(parallelize: false)`, `systemAPI.SelfJobHandle` is invalid. `AnimationEvaluateSystem` **explicitly calls `systemAPI.World.JobScheduler.Wait(jobHandle)`** before returning so `AnimationPostSystem` and `AllocationManager.ResetTempAllocator()` never race with active worker threads.
- **Per-Thread Stack Allocator**: Inside `EvaluateChunkJob`, `AnimationIK`, and `BlendSpace`, all transient pose and matrix scratch arrays use **`AllocationManager.CreateStackScope()`** (thread-local, lock-free), **never** the global `AllocationHandle.Temp`.
- **Future Parallel DAG Roadmap**: A `TODO` in [EngineCore.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/EngineCore.cs) tracks collapsing system groups into 4 parallel DAG groups (`PreSimulation`, `Simulation`, `PostSimulation`, `Render`) once `SystemGroup` supports automatic query component Read/Write dependency tracking.

---

## 6. Pose Evaluation Pipeline & Runtime Features

Inside `AnimationEvaluateSystem.EvaluateChunkJob`, each animator proceeds through 8 deterministic stages:

1. **Significance / URO Throttling (`AnimSignificance`)**:
   - Computes distance and camera-forward dot product (`dot < -0.25 * dist` = behind camera).
   - Assigns tick stride `1` (full rate), `2` (half), `4` (quarter/behind camera), `8`, or `0` (paused beyond `maxDistance`).
   - Frame 0 (`animRef.initialized == 0`) **never** skips so bind/initial pose and GPU bounds are always valid.
   - When throttled (`stride != 1`) and `skipSecondaryWhenThrottled != 0`, skips Foot IK, LookAt, and Spring Bones while accumulating `deltaTime` for the next evaluation tick.

2. **Base Pose Evaluation (`IAnimController` or Single Clip)**:
   - **Direct Mode**: Samples `Animator.clip` at `Animator.time` via `AnimationClip.SamplePose`, honoring `TranslationRetargetMode` and collecting crossed notifies into the thread-local notify bucket.
   - **Controller Mode (`AnimatorFlags.UseController`)**: Invokes the registered `IAnimController.Evaluate(ref AnimationGraphContext ctx, PoseView outPose)`.
   - Gameplay code communicates with controllers via zero-boxing typed parameters:
     ```csharp
     public static readonly AnimParam<float> Speed = AnimParam.Float("Speed");
     public static readonly AnimParam<bool> IsGrounded = AnimParam.Bool("IsGrounded");

     animService.SetParam(world, character, Speed, velocity.Length);
     ```

3. **1D & 2D BlendSpaces (`BlendSpace.cs`)**:
   - **1D BlendSpace**: Sorted sample axis with linear interpolation between bracketing clips.
   - **2D BlendSpace**: Automatic **Delaunay triangulation** over `(X, Y)` sample points with barycentric triangle lookup (and nearest-edge fallback outside the convex hull).
   - **Normalized Phase Sync**: Aligns footstep cycles across walk/run/strafe clips of different durations by advancing a shared normalized phase `u ∈ [0, 1)` driven by the weight-averaged cycle rate.

4. **Inertialization (`Inertialization.cs`)**:
   - Calling `ctx.RequestInertialize(duration)` (e.g., on state switches inside `IAnimController`) snapshots the current pose and per-bone linear/angular velocity delta (`InertializationBuffer`) without keeping the previous state alive.
   - Over the next `duration` seconds, the offset decays smoothly to zero using a $C^2$-continuous quintic Hermite polynomial ($x(0)=x_0, x'(0)=v_0, x''(0)=a_0, x(T)=x'(T)=x''(T)=0$).

5. **Action Slots, Bone Masks & Additive Layers (`ActionSlot.cs`, `BoneMask.cs`)**:
   - Trigger one-shot actions (attacks, reloads, hit reactions) from gameplay via `animService.PlayActionSlot(world, entity, slotIndex, clip, fadeIn, fadeOut, mask, additive)`.
   - `BoneMask` masks per-bone blend weights (e.g., upper body from `Spine` upward) using hierarchical branch helpers (`BoneMask.FromBranch(skeleton, spineBoneIndex)`).
   - Additive layers apply `targetPos + refDelta * weight` and `q_delta^w * targetRot`.

6. **Root Motion Extraction**:
   - When `AnimatorFlags.ApplyRootMotion` is set, extracts frame-to-frame root translation/rotation delta (correctly handling loop wrap-around), zeros root horizontal drift on the local skeleton pose so the mesh doesn't double-move, and stores the delta on `AnimatorRuntimeSlot` for `AnimationPostSystem` to publish as `RootMotionDelta`.

7. **Procedural & IK Stage (`AnimationIK.cs`)**:
   - **Two-Bone Analytical Foot IK (`AnimFootIK`)**: Raycasts downward from each foot through `PhysicsService` using `ik.layerMask`, drops the pelvis smoothly by `min(leftDelta, rightDelta)` clamped to `maxPelvisDrop`, and solves analytical law-of-cosines hip/knee/ankle rotations with pole-vector alignment and `float.IsFinite` / `minDist < maxDist` stability guards.
   - **Aim / LookAt (`AnimLookAt`)**: Distributes yaw/pitch toward `targetWorldPosition` across `chest → neck → head` with angular clamps and exponential smoothing.
   - **Spring Bones**: Per-slot damped spring chains (`AddSpringBone`) simulating capes, hair, or dangling armor pouches in world space.

8. **Skinning Matrices, Dynamic Bounds & GPU Submission**:
   - Converts final local TRS pose $\to$ model-space `float3x4[]` (cached on `AnimatorRuntimeSlot` for `BoneAttachment` sockets) $\to$ multiplies by `skeleton.inverseBindMatrices` to produce final skinning matrices.
   - Transforms each bone's `BoneLocalBounds` to compute a tight dynamic local AABB (`dynamicBoundsMin/Max`).
   - Swaps `activeHalf` (`0 ↔ 1`) and appends the matrix slice + `SkinInstanceData` to `GhostRenderPayload` for `GPUSkinManager.UploadSkinUpdates`.

### Reading Animation Notifies

`AnimationNotifyCollector` writes events into lock-free per-thread buckets during `EvaluateChunkJob` and merges/swaps them in `AnimationPostSystem`. Any gameplay system can read the previous/current frame's notifies with zero allocations:

```csharp
var notifies = animService.GetNotifies(world);
for (var i = 0; i < notifies.Length; i++)
{
    ref readonly var ev = ref notifies[i];
    if (ev.eventId == FootstepEventHash)
    {
        PlayFootstepAudio(ev.entity, ev.payload);
    }
}
```

---

## 7. Offline Cross-Rig Retargeting

To reuse animations across different rigs (e.g., Mixamo $\leftrightarrow$ Unreal Mannequin $\leftrightarrow$ Unity Humanoid $\leftrightarrow$ VRM $\leftrightarrow$ Blender Rigify):

- [`RetargetProfile`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/RetargetProfile.cs) maps `SourceBone → TargetBone` with optional `TranslationRetargetMode` overrides and `ScalePelvisTranslation`.
- `RetargetProfile.AutoMatchHumanoid(sourceBones, targetBones)` matches exact bone names first, then classifies remaining bones into canonical `HumanoidBoneSlot`s automatically.
- [`AnimationRetargeter.RetargetClip`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/AnimationRetargeter.cs) performs bind-pose delta retargeting offline:
  $$R_{\text{target,model}} = R_{\text{source,model}} \cdot R_{\text{source,bind}}^{-1} \cdot R_{\text{target,bind}}$$
  and bakes a native `.ganim` clip targeting the destination skeleton—incurring **zero runtime retargeting cost**.

---

## 8. `Ghost.Studio` Authoring Tools & Asset Workflow

`Ghost.Studio` integrates animation authoring directly into the multi-tab document workspace:

| Tool | Trigger | Capabilities |
| --- | --- | --- |
| **Animation Asset Editor** ([`AnimationAssetEditorControl.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/AnimationAssetEditorControl.cs)) | Double-click `.fbx` or right-click → **Open Animation Editor** | **Skeleton & Sockets** tab (searchable bone `TreeView`, rest TRS/hash/retarget mode, socket CRUD) + **Clips & Notify Timeline** tab (playback transport, [`AnimationTimelineCanvas`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Controls/AnimationTimelineCanvas.cs) with draggable instant diamonds & state-window bars, **Save** & **Save & Reimport** to `.fbx.meta`) |
| **BlendSpace Editor** ([`BlendSpaceEditorControl.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/BlendSpaceEditorControl.cs)) | **Create → BlendSpace (`.gblend`)** or double-click `.gblend` | 1D/2D editor with [`BlendSpaceCanvas`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Controls/BlendSpaceCanvas.cs) live Delaunay wireframe, draggable sample dots, preview crosshair with live barycentric weights, and `AssetPickerControl` clip binding |
| **Retarget Profile Editor** ([`RetargetProfileEditorControl.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/RetargetProfileEditorControl.cs)) | **Create → Retarget Profile (`.gretarget`)** or double-click `.gretarget` | Inspect source/target `.fbx` rigs via `MeshBaker.InspectModelAnimation`, one-click `AutoMatchHumanoid`, `ScalePelvisTranslation` toggle, and editable `BoneMappings` table with humanoid slot badges |
| **ECS Inspector** ([`AssetPropertyNode.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Editor.Core/Sync/AssetPropertyNode.cs)) | Select entity with `Animator` | Native `AssetPickerControl` pills for `Handle<Skeleton>` (`[SKL]`) and `Handle<AnimationClip>` (`[ANM]`) |

### Baker Re-Publish Workflow
Whenever baker code in `Ghost.AssetForge.Core` changes (such as `MeshBakeSettings` version bumps), republish `Ghost.AssetForge.CLI` and clean/rebuild game asset caches using:

```powershell
src/Test/TestGame/run-this-when-assets-forge-changed.ps1 -c Debug -p:Platform=x64
```

---

## 9. Common Pitfalls & Troubleshooting

1. **`PhysicsLayer` Index vs. Bitmask in `AnimFootIK`**:
   `PhysicsLayer.Static` is a layer **index** (`1u`), NOT a bitmask. Always pass `PhysicsLayer.MaskOf(PhysicsLayer.Static)` (`1u << 1 = 2u`) to raycast masks (this is now the default in `AnimFootIK.Create`).
2. **Never Use `AllocationHandle.Temp` Inside Parallel Animation Jobs**:
   Worker threads inside `EvaluateChunkJob` must allocate scratch arrays via `AllocationManager.CreateStackScope()`. Using `AllocationHandle.Temp` risks data corruption if the main thread resets the frame temp allocator concurrently.
3. **Always Wait on `ScheduleChunkParallel` When `SelfJobHandle` Is Invalid**:
   Any `SystemGroup` with `parallelize: false` leaves `systemAPI.SelfJobHandle` invalid. Systems scheduling parallel chunk jobs inside such a group must explicitly call `systemAPI.World.JobScheduler.Wait(jobHandle)`.
4. **Mixamo Root-Motion Clips Sinking Below Ground**:
   Ensure the skeleton's pelvis bone uses `TranslationRetargetMode.AnimationScaled` and that the clip's `pelvisRestHeight` was baked properly (handled automatically by `MeshBaker.Animation.cs`).
5. **External / Unbaked Clips and PBS Culling**:
   PBS `SkinnedMeshletBounds` are baked over the clips linked during mesh baking. If an entity plays an external clip with larger extreme poses (or heavy procedural IK), set `Animator.boundsInflation` appropriately or flag `SkinInstanceData.FLAG_BYPASS_MESHLET_VFC` so limbs are never falsely meshlet-culled.
6. **Tests**:
   Run the full animation runtime, IK, retargeting, significance, and authoring round-trip test suite with:
   ```powershell
   dotnet run --project src/Test/Ghost.Editor.Test/Ghost.Editor.Test.csproj -c Debug_Editor -p:Platform=x64 -- --filter "ClassName~AnimationRuntimeTests"
   ```
