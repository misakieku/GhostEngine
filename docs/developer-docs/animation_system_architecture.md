# GhostEngine Animation System Architecture

This document describes GhostEngine's skeletal animation framework for developers and AI agents. It covers the layered architecture, ECS components, `AnimationService` lifecycle and command-buffer concurrency model, system execution order, code-first controllers (`IAnimController`) & post-processors (`IAnimPostProcessor`), blending/inertialization/IK/retargeting APIs, `Ghost.Studio` authoring tools, and common pitfalls.

For deep dives into binary asset baking (`.gskel`/`.ganim`/`.gblend`/deduplicated 128 KB pages), animation-free UE5-style Bone-Union AABB meshlet culling, on-demand GPU skinning, and in-place RT BVH refitting, see [Skeletal Animation: Baking, On-Demand Skinning & Bone-Union AABB Culling](../notes/skeletal_animation_skinning_and_pbs_meshlet_culling.md).

---

## 1. Overview & Design Goals

GhostEngine's animation framework is designed around **code-first clarity with plain-JSON, editor-optional authoring** (no editor lock-in, no sprawling FSM spaghetti graphs):

- **Code-First + Data-Driven Friendly**: Gameplay logic drives transitions directly via typed `AnimParam<T>` parameters, `IAnimController`, `IAnimPostProcessor`, and dynamic `ActionSlot` layers, while all authoring files (`.fbx.meta`, `.gblend`, `.gretarget`) are plain human-readable JSON editable in any text editor, script, or visually in `Ghost.Studio`.
- **Binary Runtime, Zero-GC Steady State**: All `.gskel`, `.ganim`, `.gblend`, and skinned `.gmesh` files bake to compact unmanaged binary payloads. Runtime slots, single-slab `InertializationBuffer`, dynamic `ActionSlotState[]`, spring-bone states, and thread-local 64-byte notify buckets live in unmanaged memory (`Misaki.HighPerformance.LowLevel.Collections`).
- **Inertialization by Default**: Pose cuts snap immediately to the new pose and decay the pose/velocity delta via $C^2$-continuous quintic Hermite curves—eliminating double-graph crossfade costs.
- **Race-Free Parallel Evaluation**: `AnimationService` defers concurrent gameplay mutations through a lock-guarded command buffer during parallel evaluation (`BeginEvaluation` / `EndEvaluation` / `FlushPendingCommands`), keeping all runtime pools structurally immutable while worker jobs run.
- **Single Engine-Wide Service**: `AnimationService` is owned and disposed by `EngineCore` (multi-world safe; `World` is passed into API calls rather than stored inside the service).

---

## 2. Architecture & Frame Pipeline

```mermaid
flowchart TD
    subgraph Authoring ["Offline Baking & Plain-JSON Authoring (Ghost.Studio Optional)"]
        FBX[".fbx + .fbx.meta (Sockets, Notifies, ClipSettings)"]
        BLD[".gblend (1D/2D BlendSpace JSON)"]
        RTG[".gretarget (Cross-Rig RetargetProfile JSON)"]
        BAKER["MeshBaker + BlendSpaceBaker + AnimationRetargeter"]
        STUDIO["Ghost.Studio Editors (Optional Visual View)"]
        FBX --> BAKER
        RTG --> BAKER
        BLD --> BAKER
        STUDIO <--> FBX
        STUDIO <--> BLD
        STUDIO <--> RTG
        BAKER --> ASSETS[".gskel + .ganim + .gblend (GBLD) + Skinned .gmesh (DPAG + Bone-Union)"]
    end

    subgraph Runtime ["ECS Frame Pipeline (EngineCore)"]
        PHYS["PhysicsSystemGroup"]
        SIM["SimulationSystemGroup (Gameplay sets AnimParam / triggers ActionSlot)"]
        subgraph AnimGroup ["AnimationSystemGroup (parallelize: false, before TransformSystemGroup)"]
            CLEAN["AnimationCleanupSystem"]
            BUILD["AnimationBuildSystem"]
            EVAL["AnimationEvaluateSystem (Main-Thread Prep -> Parallel Chunk Job)"]
            POST["AnimationPostSystem (Notifies + RootMotionDelta + BoneAttachment)"]
            CLEAN --> BUILD --> EVAL --> POST
        end
        TRANS["TransformSystemGroup (LocalTransform -> LocalToWorld)"]
        RENDER["RenderSystemGroup (GPUSkinManager -> Bone-Union Cull/Raster/VSM/RT Refit)"]

        PHYS --> SIM --> AnimGroup --> TRANS --> RENDER
    end

    SVC["AnimationService (EngineCore-owned, multi-world, command-buffered)"]
    ASSETS --> STORE["AnimationAssetStore"]
    STORE --> EVAL
    SVC <--> CLEAN
    SVC <--> BUILD
    SVC <--> EVAL
    SVC <--> POST
    PHYS -. "Foot IK raycasts + gravity" .-> EVAL
```

### Directory Layout

| Layer | Path | Purpose |
| --- | --- | --- |
| Binary formats, codecs & math | `src/Runtime/Ghost.Core/Animation/` | `AnimationFormats.cs` (`.gskel`/`.ganim`/`.gblend`, `PackedQuaternion48`, `AffineMatrix3x4`, `AnimationNameHash`), `AnimationTrackCodec.cs`, `BlendSpaceMath.cs` (shared `double`-precision Delaunay), `RetargetProfile.cs` (`IRigClassificationRule`) |
| Runtime service & pose math | `src/Runtime/Ghost.Engine/Animation/` | `AnimationService`, `AnimationAssetStore`, `Skeleton`, `AnimationClip`, `AnimationPoseMath`, `IAnimController` (`IAnimPostProcessor`, `ScratchPose`), `AnimParam`, `BlendSpace` (`BlendSpaceAsset`), `Inertialization`, `ActionSlot`, `BoneMask`, `AnimationNotify`, `AnimationIK`, `AnimationConfig` |
| Streaming asset entries | `src/Runtime/Ghost.Engine/Streaming/` | `SkeletonAssetEntry`, `AnimationClipAssetEntry`, `BlendSpaceAssetEntry` |
| ECS components | `src/Runtime/Ghost.Engine/Components/` | `Animator`, `AnimatorRef`, `SkinnedMesh`, `BoneAttachment`, `RootMotionDelta`, `AnimFootIK`, `AnimLookAt`, `AnimSignificance` |
| ECS systems | `src/Runtime/Ghost.Engine/Systems/` | `AnimationSystemGroup`, `AnimationCleanupSystem`, `AnimationBuildSystem`, `AnimationEvaluateSystem`, `AnimationPostSystem` |
| GPU rendering & RT | `src/Runtime/Ghost.Engine/RenderPipeline/` | `GPUSkinManager`, `GhostRenderPayload.Skinning.cs`, `RayTracingManager`, `SoftwareRayTracingBackend`, `HardwareRayTracingBackend` |
| Offline baking & retargeting | `src/Editor/Ghost.AssetForge.Core/` | `MeshBaker.Animation.cs`, `MeshBaker.SkinnedBounds.cs`, `BlendSpaceBaker.cs`, `AnimationRetargeter.cs`, `BlendSpaceDocument.cs`, `MeshBakerSettings.cs` (v6) |
| Studio editors & inspector | `src/Editor/Ghost.Studio/`, `src/Editor/Ghost.Editor.Core/` | `AssetDocumentEditorBase`, `AnimationAssetEditorControl`, `AnimationTimelineCanvas`, `BlendSpaceEditorControl`, `BlendSpaceCanvas`, `RetargetProfileEditorControl`, `AssetPropertyNode` |

---

## 3. Enabling Animation & Service Ownership

### Ownership Rule
Following GhostEngine's **"who calls `new`, calls `Dispose`"** rule, `EngineCore` owns the single engine-wide `AnimationService` (just like `PhysicsService`) and registers it on each configured `World`. `EngineCore.Dispose()` disposes `AnimationService`, freeing all unmanaged slot maps, single-slab inertialization buffers, dynamic action-slot arrays, spring-bone arrays, pending command queues, and thread-local notify buckets with zero memory leaks.

### Configuration (`EngineCore.SetupDefaultSystemGroups`)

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
| `maxNotifyEvents` | `4096` | Max merged double-buffered notify events per frame |
| `maxSlotsPerAnimator` | `4` | Dynamic `ActionSlotState` count per animator (minimum 4 for `AnimSlotLayer`, configurable to any count up to 255) |

---

## 4. ECS Components

All animation ECS components live in `src/Runtime/Ghost.Engine/Components/`:

| Component | Kind | Purpose |
| --- | --- | --- |
| `Animator` | Authoring | Primary playback component: `Handle<Skeleton> skeleton`, `Handle<AnimationClip> clip`, `float time`, `float speed`, `AnimatorFlags flags` (`Loop`, `Paused`, `ApplyRootMotion`) |
| `AnimatorRef` | `[TransientComponent]`, `ICleanupComponent` | Runtime handles allocated by `AnimationBuildSystem`: `runtimeSlotId`, `runtimeSlotGeneration`, `skinInstanceIndex`, `boneBaseOffset`, `boneCount`, `activeBufferParity`, `initialized`, `dynamicBoundsMin/Max` |
| `SkinnedMesh` | Authoring | Links a renderable mesh entity (`MeshInstance`) to an `Entity animatorEntity` (supports multi-part characters sharing one `Animator`) |
| `BoneAttachment` | Authoring | Attaches an entity (weapon, prop, VFX) to a target `Animator` entity by `boneOrSocketHash` (`AnimationNameHash.Hash("RightHand")` or socket name) with optional local TRS offset |
| `RootMotionDelta` | Runtime output | Published each frame by `AnimationPostSystem`: `float3 deltaPosition`, `quaternion deltaRotation`, `byte valid` |
| `AnimFootIK` | Authoring | 2-bone analytical Foot IK (`AnimFootIK.Create` for auto-parent resolution or `AnimFootIK.CreateExplicit` with explicit `(thigh, knee, foot)` names for twist-bone rigs; configurable `rayUpOffset`, `rayDownDistance`, `footHeightOffset`, `maxPelvisDrop`, `maxStepUp`, `smoothSpeed`, `layerMask`, `alignFootRotation`) |
| `AnimLookAt` | Authoring | Procedural aim/LookAt chain (`AnimLookAt.Create` with normalized weights summing $\le 1$, smooth Hermite `fadeOutYawRad`, `targetEntity` or `worldTarget`, `maxYawRad`, `maxPitchRad`, `smoothSpeed`) |
| `AnimSignificance` | Authoring | Distance and frustum-based Update Rate Optimization (URO) selecting the primary swapchain/highest-priority `Camera` |

---

## 5. System Execution Order & Concurrency Invariants

### `AnimationSystemGroup`

Ordered **after** `SimulationSystemGroup` and **before** `TransformSystemGroup`:

1. **`AnimationCleanupSystem`**: Destroys `AnimatorRuntimeSlot` entries and releases GPU bone-palette slots (`GPUSkinManager.ReleaseSkinInstance`) when `Animator` is removed/destroyed.
2. **`AnimationBuildSystem`**: Detects new `Animator` entities without `AnimatorRef`, validates `boneCount <= ushort.MaxValue`, allocates a runtime slot and double-buffered bone palette range, and attaches `AnimatorRef`.
3. **`AnimationEvaluateSystem`**:
   - **Main-Thread Prep**: Selects the primary active camera for URO, pre-resolves all `AnimLookAt.targetEntity` world positions into a read-only map (so worker threads never touch `EntityManager`), flushes deferred `AnimationService` commands, and ensures runtime slot bone capacities.
   - **Parallel Evaluation**: Calls `AnimationService.BeginEvaluation()`, dispatches `EvaluateChunkJob` via `ScheduleChunkParallel`, explicitly waits on the job handle when `SelfJobHandle` is invalid, and calls `AnimationService.EndEvaluation()` (which flushes any commands enqueued concurrently).
4. **`AnimationPostSystem`**: Merges/swaps per-thread notify buckets, publishes `RootMotionDelta`, and updates `LocalTransform` on `BoneAttachment` entities.

### Concurrency Rules
- **Command Buffer Protection**: Calling `SetParam`, `PlayAction`, `StopAction`, `RequestInertialization`, `SetController`, `SetPostProcessor`, `ClearSpringBones`, or resource `Release*` while evaluation is active safely defers the mutation until `EndEvaluation()`.
- **Per-Thread Stack Allocator**: Inside `EvaluateChunkJob`, `IAnimController`, `AnimationIK`, and `BlendSpace`, all transient pose/matrix buffers use `AllocationManager.CreateStackScope()` (or `ctx.AllocScratchPose()`), never `AllocationHandle.Temp`.
- **Ownership Move on `RegisterBoneMask(ref BoneMask mask)`**: Transfers ownership into `AnimationService` and resets `mask = default` so callers cannot double-dispose.

---

## 6. Pose Evaluation Pipeline & Runtime APIs

Inside `AnimationEvaluateSystem.EvaluateChunkJob`, each entity runs through clean stage helpers:

1. **Significance / URO (`EvaluateSignificance`)**: Distance/frustum tick stride (`1 / 2 / 4 / 8 / 0`) with accumulated `deltaTime` catch-up and Frame-0 guarantee.
2. **Base Pose (`EvaluateBasePose` / `EvaluateDirectClip`)**:
   - **Direct Clip Mode**: Samples `Animator.clip` (forward or reverse playback), emits notifies (and emits guaranteed `End` notifies if switching away from a clip with an open duration notify), and extracts root motion using the clip's cached `rootTrackIndex`.
   - **Controller Mode (`IAnimController`)**: Receives `AnimEvalContext` with:
     - `ctx.GetParam(param)` (zero-boxing `unmanaged`, asserted `sizeof(T) <= 16`)
     - `using var scratch = ctx.AllocScratchPose();` (zero-GC stack-scoped temporary pose)
     - `ctx.EvaluateClip(...)`, `ctx.EvaluateBlendSpace(Handle<BlendSpaceAsset>, ...)` (baked `.gblend` 1D/2D), `ctx.EvaluateBlendSpace1D(...)`, `ctx.EvaluateBlendSpace2D(...)` (all honoring per-sample `syncPhaseOffset`)
     - `ctx.BlendLayer(...)` (local or mesh-space via `AllocationManager.CreateStackScope`), `ctx.BlendAdditive(...)`, `ctx.RequestInertialization(duration)`, `ctx.SetRootMotion(...)`, `ctx.EmitNotify(...)`.
3. **Dynamic Action Slots (`CompositeActionSlots`)**:
   - Iterates `0 .. slot->actionSlotCount - 1` (backed by `UnsafeArray<ActionSlotState>` sized by `AnimationConfig.maxSlotsPerAnimator`).
   - Use `AnimSlotLayer` (`FullBody`, `UpperBody`, `LowerBody`, `Additive`) or arbitrary `byte layerIndex` overloads on `PlayAction` / `StopAction`.
   - **Guaranteed `End` on Interrupt**: If a slot is preempted by a higher-priority action, stopped immediately, or finishes blending out while inside a duration notify window, `EmitActiveNotifyEnds` automatically fires `AnimNotifyPhase.End`.
   - `BoneMask` supports `FromBranch`, `FromWeights`, `SetBoneWeight`, `SetBranchWeight`, and `BlendFeather(skeleton, startBone, endBone, w0, w1)`.
4. **Inertialization (`InertializationBuffer`)**:
   - Single contiguous unmanaged byte slab per animator (12 arrays packed into 1 allocation) decaying pose/velocity offsets via $C^2$ quintic Hermite curves.
5. **Procedural & Post-Processor Stage (`EvaluateProceduralStage`)**:
   - Computes model-space `modelMats`/`modelRots` **once** and incrementally refreshes only touched subtrees via `AnimationPoseMath.RecomputeSubtreeModelPose`:
     - **Foot IK (`AnimFootIK`)**: Pelvis drop converted into pelvis-parent local space (safe on rotated FBX roots), analytical two-bone IK (auto-parent or explicit twist-bone-safe chains), optional ground-normal alignment.
     - **LookAt (`AnimLookAt`)**: Multi-bone yaw/pitch with normalized weights and smooth Hermite fade-out band beyond `maxYawRad`.
     - **Spring Bones**: World-space spring chains driven by `PhysicsService.GetGravity(world)`.
     - **Custom Post-Processor (`IAnimPostProcessor`)**: Runs any standalone processor registered via `RegisterPostProcessor` / `SetPostProcessor` (or any `IAnimController` that also implements `IAnimPostProcessor`) with `AnimPostContext` (precomputed `ModelMatrices`, `ModelRotations`, `EntityWorldMatrix`, `AllocScratchPose()`, `SolveTwoBoneIK`, `RecomputeSubtreeModelPose`, `EmitNotify`).
6. **Skin Matrix & Dynamic Bounds Submission (`SubmitGpuSkinData`)**:
   - Computes final `float3x4` skinning matrices and conservative `dynamicBoundsMin/Max`, swaps double-buffer parity, and submits to `GhostRenderPayload`.

### Reading Animation Notifies (Code-Driven & Data-Driven)

`AnimationNotifyEvent` is an exact **64-byte (1 CPU cache line) unmanaged struct** supporting both code-driven and data-driven gameplay patterns from the same plain-JSON `.meta` source:

```csharp
var notifies = animService.GetNotifyEvents(world);
for (var i = 0; i < notifies.Length; i++)
{
    ref readonly var ev = ref notifies[i];

    // Code-driven style: dispatch by hashed event name + userData
    if (ev.nameHash == HitboxHash)
    {
        SetHitboxActive(ev.entity, ev.phase != AnimNotifyPhase.End, ev.userData);
    }

    // Data-driven style: spawn VFX/SFX directly from authored AssetGuid + Socket + Param0
    if (ev.nameHash == PlayVfxHash && ev.assetGuid != Guid.Empty)
    {
        short cached = -1;
        animService.TryGetSocketWorldTransform(world, ev.entity, ev.socketHash, ref cached, out var socketWorld);
        SpawnVfx(ev.assetGuid, socketWorld, scale: ev.param0);
    }
}
```

---

## 7. Offline Cross-Rig Retargeting

- [`RetargetProfile`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Animation/RetargetProfile.cs) uses token-delimited bone classification (`HasWordToken` so names like `"Bend"`, `"Tendon"`, `"Spike"` are never falsely excluded) and supports pluggable **`IRigClassificationRule`** implementations via `RetargetProfile.AutoMatch(srcBones, tgtBones, customRule)` (with `HumanoidRigClassificationRule` built in).
- [`AnimationRetargeter.RetargetClip`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/AnimationRetargeter.cs) is public, preserves non-identity bone scale tracks, and runs automatically during FBX baking whenever `MeshBakeSettings` specifies `ExternalSkeletonGuid` + `RetargetProfilePath` (or `RetargetProfileGuid`), registering incremental cache dependencies on both the `.gretarget` file and target skeleton `.fbx`.

---

## 8. `Ghost.Studio` Authoring Tools & Plain-JSON Workflow

All three Studio animation editors inherit [`AssetDocumentEditorBase`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/AssetDocumentEditorBase.cs) (explicit `MarkDirty()` tracking with zero reflection JSON serialization on edits) and render theme-aware canvases bound to `ArcDesignTokenKind`:

| Tool | Source File (Plain JSON) | Capabilities |
| --- | --- | --- |
| **Animation Asset Editor** ([`AnimationAssetEditorControl.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/AnimationAssetEditorControl.cs)) | `.fbx.meta` (`MeshBakeSettings` v6) | **Skeleton & Sockets** tab (bone `TreeView`, `ExternalSkeletonGuid` + `RetargetProfilePath`, socket CRUD) + **Clips & Notify Timeline** tab (per-clip `Looping` / `RootBoneName` / `EnableRootMotion`, [`AnimationTimelineCanvas`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Controls/AnimationTimelineCanvas.cs) with greedy interval lane packing + cached geometry/text, full notify payload editor for `UserData`, `Param0`, `Socket`, `AssetGuid`) |
| **BlendSpace Editor** ([`BlendSpaceEditorControl.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/BlendSpaceEditorControl.cs)) | `.gblend` (`BlendSpaceDocument`, baked by `BlendSpaceBaker`) | 1D/2D editor with [`BlendSpaceCanvas`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Controls/BlendSpaceCanvas.cs) sharing `BlendSpaceMath` Delaunay triangulation, cached geometries/labels, and zero-rebuild in-place `ScrubInput` updates during drag |
| **Retarget Profile Editor** ([`RetargetProfileEditorControl.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Studio/Documents/RetargetProfileEditorControl.cs)) | `.gretarget` (`RetargetProfile`) | Inspect source/target `.fbx` rigs, one-click `AutoMatchHumanoid`, `ScalePelvisTranslation`, and manual bone-pair table |
| **ECS Inspector** ([`AssetPropertyNode.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Editor.Core/Sync/AssetPropertyNode.cs)) | Scene/Prefab properties | Native `AssetPickerControl` pills for `Skeleton` (`[SKL]`), `AnimationClip` (`[ANM]`), and `BlendSpaceAsset` (`[BLD]`) |

### Baker Re-Publish Workflow
Whenever baker code in `Ghost.AssetForge.Core` changes, republish `Ghost.AssetForge.CLI` and clean/rebuild game asset caches using:

```powershell
src/Test/TestGame/run-this-when-assets-forge-changed.ps1 -c Debug -p:Platform=x64
```

---

## 9. Common Pitfalls & Troubleshooting

1. **`PhysicsLayer` Index vs. Bitmask in `AnimFootIK`**: Always use `PhysicsLayer.MaskOf(PhysicsLayer.Static)` (`1u << 1`), not raw layer index `1u` (default in `AnimFootIK.Create` / `CreateExplicit`).
2. **Twist Bones in Leg Rigs**: If a character's leg has thigh/calf twist bones between hip and foot, use `AnimFootIK.CreateExplicit("LThigh", "LKnee", "LFoot", ...)` instead of auto-parent resolution.
3. **Never Use `AllocationHandle.Temp` Inside Parallel Animation Jobs**: Always use `ctx.AllocScratchPose()` or `AllocationManager.CreateStackScope()`.
4. **Always Wait on `ScheduleChunkParallel` When `SelfJobHandle` Is Invalid**: `AnimationEvaluateSystem` explicitly calls `JobScheduler.Wait(jobHandle)` under `AnimationSystemGroup(parallelize: false)`.
5. **Tests**:
   ```powershell
   dotnet run --project src/Test/Ghost.Editor.Test/Ghost.Editor.Test.csproj -c Debug_Editor -p:Platform=x64 -- --filter "ClassName~AnimationRuntimeTests|ClassName~AnimationPipelineTests|ClassName~MeshBakerTests"
   ```
