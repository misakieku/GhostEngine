# GhostStudio — Avalonia UI Migration Plan

> [!NOTE]
> **Status: Completed (Phases 0–6).** `src/Editor/Ghost.Studio` now runs on Avalonia 12.2.1 + `Dock.Avalonia` 12.2.0 + `D3D11KeyedMutexBridge` (`CompositionDrawingSurface`) + RenderGraph `#if GHOST_EDITOR` gizmos + out-of-process Play Mode (`--editor-pipe`). Legacy ImGui/SDL3/Hexa code has been removed.

## 1. Architectural Decisions & Constraints

This plan migrates `src/Editor/Ghost.Studio` (currently `Hexa.NET.ImGui` + `SDL3` + `ImGuizmo`) to **Avalonia 12.2.1** (matching `src/Tools/Ghost.Profiler/Ghost.Profiler.csproj`) while preserving 100% of `Ghost.Editor.Core` and `Ghost.AssetForge.Core`.

### Locked Decisions

| Area | Decision | Rationale (Grounded in Codebase) |
|---|---|---|
| **UI Framework** | **Avalonia 12.2.1** (`Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, compiled bindings enabled) + docking (`Dock.Avalonia`). | Already validated on `.NET 11` in `Ghost.Profiler.csproj`; shares `JetBrainsMonoNerdFontMono-Regular.ttf` / `Inter` fonts. |
| **Engine Threading** | **UI-thread non-blocking tick** via `TopLevel.RequestAnimationFrame` → `EngineCore.TryTick()`. `RenderEngine` stays on its dedicated `Graphics Render Thread`; `SystemGroup` stays parallel on `JobScheduler`. | `SystemGroup.Update()` joins all worker jobs (`WaitAll`) before returning, so Avalonia UI events never race with worker jobs. Keeps `EditorSyncBridge`, `ComponentReflectionAccessor`, `CommandHistory`, and `SceneSerializer` lock-free and unmodified. |
| **Viewport Presentation** | **Shared D3D12 texture handle → Avalonia `CompositionDrawingSurface`** (zero HWND hole / zero airspace issues). | Allows native Avalonia overlays (ViewCube, gizmo toolbar, stats HUD, dropdowns, context menus) directly over the 3D scene. |
| **Editor Gizmos** | **RenderGraph pass under `#if GHOST_EDITOR` + `if (EnableGizmos)`** using Mesh Shader `.gshdr` passes + pure-math CPU `TransformGizmoController`. | Native reversed-Z depth testing (solid + occluded X-ray lines), post-tonemap exact colors, 0-frame hover hit-test latency, reuses `IGizmoCanvas` / `BuiltInGizmoDrawers`. |
| **Play Mode** | **Out-of-process child game process** + local Named Pipe bridge (`--scene`, `--editor-pipe`). | Clean OS teardown of unmanaged `mimalloc`/ECS/GPU memory, crash & TDR isolation, zero `AssemblyLoadContext` leaks, true `SDL3`/`DXGISwapChain` runtime parity. Removes the need for an in-editor simulation thread. |
| **Migration Strategy** | **Side-by-side** (`Ghost.Studio.Avalonia` alongside `Ghost.Studio`), promoting shared UI-agnostic services into `Ghost.Editor.Core`, cutting over once parity is verified. | Keeps `Ghost.Editor.Test` green at every milestone and provides an instant visual/behavioral reference. |

---

## 2. Threading & GPU Synchronization Architecture

```mermaid
sequenceDiagram
    participant UI as Avalonia UI Thread
    participant ECS as JobScheduler Workers
    participant RT as RenderEngine Thread
    participant GPU as D3D12 Graphics Queue
    participant AVA as Avalonia Compositor (ANGLE/DComp)

    UI->>UI: RequestAnimationFrame()
    UI->>UI: EditorSyncBridge.DrainMainThreadActions() + PumpPendingPropertyResolutions()
    UI->>UI: Acquire free SharedViewportSlot (D3D12 fence done AND Avalonia UpdateTask done)
    UI->>RT: RenderEngine.WaitForGPUReady(frameIndex, timeOut: 0)
    alt Slot not ready
        UI-->>UI: Skip engine tick this VSync (never block UI thread)
    else Slot ready
        UI->>ECS: SystemManager.UpdateAll(time) -> SystemGroup schedules DAG
        ECS-->>UI: scheduler.WaitAll(leafHandles) (all workers joined)
        UI->>RT: RenderEngine.SignalCPUReady(frameIndex++)
        UI->>UI: PlaybackEntityCommandBuffers() + ResetTempAllocators()
        RT->>GPU: Prelude -> RenderGraph (Scene + Picking + #if GHOST_EDITOR Gizmos -> SharedTex) -> BarrierLayout.Common
        RT->>GPU: FrameScheduler.Flush() + Signal SharedFence(val)
        RT-->>UI: Post to Dispatcher / complete slot ready signal
        UI->>AVA: CompositionDrawingSurface.UpdateWithTimelineSemaphoresAsync(img, fence, val, ...)
        AVA->>GPU: Wait fence(val), composite into window, signal release
    end
```

### Critical Invariants
1. **Never block the UI thread on GPU or RenderThread**: `RenderEngine.WaitForGPUReady(frameIndex, timeOut: 0)` already supports non-blocking polling (`ManualResetEventSlim.Wait(0)`). `EngineCore.TryTick()` returns `false` if the slot is still busy.
2. **Never deadlock RenderThread ↔ Avalonia Compositor**: Do not synchronously wait on Avalonia's `Update*Async()` `Task` on the Render Thread. Track a 3-slot shared texture ring; a slot is recyclable only when *both* its D3D12 fence value has completed *and* its previous `Update*Async()` `Task` has completed.
3. **Adapter LUID parity**: `D3D12RenderDevice` must initialize on `ICompositionGpuInterop.DeviceLuid` (not arbitrary `DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE`), or cross-adapter shared handle import will fail on hybrid-GPU laptops.
4. **Idle & Play-Mode GPU yield**: When minimized, or while an out-of-process Play Mode window has focus, throttle or pause `RequestAnimationFrame` engine ticks (redrawing only on dirty/resize/input) so the game gets full GPU bandwidth.
5. **Exact shutdown order**: Preserve `StudioLaunchProfile.OnEngineShutdown` teardown order: stop ticking → `SceneSerializer.UnloadCurrentScene` → `EditorSyncBridge.ReleaseAllTrackedResources` → clear `EditorSelection`/`CommandHistory` → dispose shared viewport targets (awaiting pending compositor tasks) → dispose `World` → `EngineCore.Stop()` + `Dispose()` → `AllocationManager.Dispose()`.

---

## 3. Multi-Phase Migration Plan

### Phase 0 — Runtime, RHI & `Ghost.Editor.Core` Prerequisites
**Goal:** Land minimal, surgical runtime/RHI capabilities and promote UI-agnostic Studio code into `Ghost.Editor.Core`. No Avalonia UI yet.

#### 0.1 RHI & D3D12 Shared Handle / Adapter Support
- **`src/ThirdParty/Ghost.D3D12/`**: Verified already present—`ID3D12Device::CreateSharedHandle`, `D3D12_HEAP_FLAG_SHARED`, `D3D12_FENCE_FLAG_SHARED`, and `D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS` are already generated.
- **`src/Runtime/Ghost.Graphics.RHI/IGraphicsEngine.cs`**:
  - Add `public ulong? PreferredAdapterLuid { get; init; }` to `GraphicsEngineDesc`.
  - Add `IFence CreateSharedFence(ulong initialValue, out nint sharedNtHandle)` (or `FenceFlags.Shared` + `nint ExportSharedHandle()` on `IFence`).
- **`src/Runtime/Ghost.Graphics.RHI/IResourceAllocator.cs` & `ResourceDesc`**:
  - Add `Shared` creation flag (or dedicated `CreateSharedTexture(in TextureDesc desc, out nint sharedNtHandle, string? name = null)`).
  - Shared textures must use `D3D12MA_ALLOCATION_FLAG_COMMITTED`, `ExtraHeapFlags = D3D12_HEAP_FLAG_SHARED`, `D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET | D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS`, initial layout `D3D12_BARRIER_LAYOUT_COMMON`, and export an NT handle via `ID3D12Device::CreateSharedHandle(..., GENERIC_ALL, null, &handle)`.
  - Ensure caller/owner closes exported Win32 `HANDLE` via `CloseHandle` on disposal (after GPU + Avalonia compositor release).
- **`src/Runtime/Ghost.Graphics.D3D12/D3D12RenderDevice.cs`**:
  - When `GraphicsEngineDesc.PreferredAdapterLuid` is specified, match `((ulong)(uint)desc.AdapterLuid.HighPart << 32) | desc.AdapterLuid.LowPart` (or `LUID` byte equality) during `EnumAdapters1`; fall back to high-performance preference with a warning if not found.
- **`src/Runtime/Ghost.Graphics.D3D12/D3D12Fence.cs` & `D3D12CommandQueue.cs`**:
  - Support `D3D12_FENCE_FLAG_SHARED` and `ExportSharedHandle()`.
  - Ensure `FrameScheduler` (or a post-render loop hook right after `_frameScheduler.Flush()` in `RenderEngine.cs`) can signal an external shared `IFence` on `GraphicsQueue` and notify a lightweight frame-completion callback with `(slotIndex, fenceValue)` for zero-latency Avalonia presentation.

#### 0.2 Non-Blocking `EngineCore.TryTick()` & Headless Lifecycle
- **`src/Runtime/Ghost.Engine/EngineCore.cs`**:
  - Add `public bool TryTick()` using `RenderEngine.WaitForGPUReady(_frameIndex, timeOut: 0)`; return `false` immediately when the slot is still busy without advancing `_frameIndex` or resetting temp allocators.
  - Keep `Tick()` calling the shared internal tick body after blocking `WaitForGPUReady(_frameIndex)` so `TestGame` and `Ghost.Studio` are unaffected.
  - Confirm `EngineCore` runs cleanly with 0 swapchains (`SwapChainManager.WaitForAllFrameLatency()` and `PresentAll()` are already no-ops when no swapchains exist).
- **`src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.cs`**:
  - Update blit dither check (line 518): enable `1.0f / 255.0f` dither whenever the color target is 8-bit UNorm (e.g. `B8G8R8A8_UNorm` / `R8G8B8A8_UNorm`), not only when `request.swapChainIndex >= 0`.

#### 0.3 Promote UI-Agnostic Studio Code to `Ghost.Editor.Core`
Move (or refactor without breaking `Ghost.Studio` / `Ghost.Editor.Test`):
- `Services/`: `EditorAssetCatalog`, `EditorSceneSession`, `AssetImportService`
- `Assets/`: `EditorContentProvider`, `BuiltInHierarchyVisuals`, plus `EditorIcons` glyph constants
- `Menus/`: `EngineEntityMenuActions`
- `Rendering/`: `EditorCamera`, `EditorPickingCoordinator`
- `Rendering/EditorViewportInputState`: replace `ImGuizmoOperation` / `ImGuizmoMode` with UI-agnostic `GizmoOperation` (`Translate`, `Rotate`, `Scale`) and `GizmoSpace` (`World`, `Local`), and add UI-agnostic pointer/key/wheel snapshot fields (`PointerDelta`, `MouseWheel`, `LeftDown`, `RightDown`, `MiddleDown`, `AltDown`, `ShiftDown`, `CtrlDown`, `MoveKeysBitmask`, `WantTextInput`)
- `Systems/`: `EditorTransformSystem`, `EditorUpdateGPUInstanceSystem`, `EditorCameraRenderSystem`, `EditorRenderSystemGroup`, and decoupled `EditorCameraControllerSystem` (reading `EditorViewportInputState` instead of `ImGui.GetIO()`)
- `Gizmos/`: `BuiltInGizmoDrawers` (already only uses `IGizmoCanvas` + `EditorIcons`)

**Verification Gate (Phase 0):**
- `dotnet build GhostEngine.slnx -c Debug_Editor -p:Platform=x64 -v q --nologo /clp:WarningsOnly` — 0 errors, 0 new warnings.
- `dotnet run --project src/Test/Ghost.Editor.Test/Ghost.Editor.Test.csproj -c Debug_Editor -p:Platform=x64` — all existing tests pass.
- Legacy ImGui `Ghost.Studio` still builds and runs cleanly.

---

### Phase 1 — Avalonia Shell & Shared-Texture Viewport Vertical Slice
**Goal:** Boot `Ghost.Studio.Avalonia` showing the live 3D scene in a zero-HWND-hole `CompositionDrawingSurface`, with camera navigation, resize, DPI scaling, and GPU object picking working end-to-end.

#### 1.1 Project Scaffold
- Add `src/Editor/Ghost.Studio.Avalonia/Ghost.Studio.Avalonia.csproj` to `GhostEngine.slnx` (under `/Editor/`):
  - Mirrors `Ghost.Profiler.csproj`: `Avalonia` / `Avalonia.Desktop` / `Avalonia.Fonts.Inter` / `Avalonia.Themes.Fluent` (`12.2.1`), `BuiltInComInteropSupport=true`, `AvaloniaUseCompiledBindingsByDefault=true`, `IsGameProject=true`, `<GhostAssetBuildDir>$(TargetDir)BuiltInAssets</GhostAssetBuildDir>`, imports `GhostEngine.targets`.
  - References `Ghost.Editor.Core`, `Ghost.AssetForge.Core`, `Ghost.Core`, `Ghost.Entities`, `Ghost.Engine`, `Ghost.Graphics`, `Ghost.Graphics.RHI`, `Ghost.Graphics.D3D12`, analyzer `Ghost.Generator`.
  - Bundles `Inter-Regular.ttf`, `Inter-SemiBold.ttf`, `JetBrainsMonoNerdFontMono-Regular.ttf` as `AvaloniaResource`.

#### 1.2 Interop Capability Probe & `SharedSceneViewportTarget`
- On `SceneViewportControl` attachment (`ElementComposition.GetElementVisual(this).Compositor.TryGetCompositionGpuInterop()`):
  1. Log `DeviceLuid`, `SupportedImageHandleTypes`, `SupportedSemaphoreTypes`, and `GetSynchronizationCapabilities(...)`.
  2. Pass `DeviceLuid` into `EditorEngineHost` → `GraphicsEngineDesc.PreferredAdapterLuid` before creating `EngineCore`.
- Implement `SharedSceneViewportTarget : IDisposable` (3-slot ring, `TextureFormat.B8G8R8A8_UNorm`, `min 64x64`, `max 8192x8192`):
  - **Path A (Timeline Fence — primary):** `D3D11TextureNtHandle` + `Direct3D12FenceNtHandle` → `CompositionDrawingSurface.UpdateWithTimelineSemaphoresAsync(importedImage, importedFence, signaledVal, importedFence, releaseVal)` (or signal/wait fence pair if Avalonia expects distinct semaphores).
  - **Path B (KeyedMutex fallback, auto-selected if ANGLE lacks `Direct3D12FenceNtHandle`):** allocate 3 `B8G8R8A8_UNorm` textures on a minimal same-LUID D3D11 device with `SHARED_NTHANDLE | SHARED_KEYEDMUTEX`, open their NT handles into D3D12 (or blit/copy after D3D12 fence completion), and present via `UpdateWithKeyedMutexAsync`.
  - Slot recycling checks both D3D12 fence completion and `slot.LastPresentTask.IsCompleted`; deferred disposal awaits `LastPresentTask` + D3D12 fence before releasing the `GPUTexture` and closing the Win32 `HANDLE`.

#### 1.3 `EditorEngineHost` & `SceneViewportControl`
- `EditorEngineHost : IDisposable`:
  - Initializes `AllocationManager`, creates `EngineCore` directly (zero SDL3), creates `_editorWorld`, attaches `EditorSyncBridge`, `EditorAssetCatalog`, `EditorSceneSession`, `AssetImportService`, `EditorCameraControllerSystem`, `EditorRenderSystemGroup`.
  - Runs on `TopLevel.RequestAnimationFrame`: drains `EditorSyncBridge.DrainMainThreadActions` + `PumpPendingPropertyResolutions`, updates viewport input snapshot, calls `engineCore.TryTick()`, polls `EditorPickingCoordinator.PollCompletedResults`, and triggers `CompositionDrawingSurface` update when a rendered slot finishes.
- `SceneViewportControl : Control`:
  - Hosts `CompositionSurfaceVisual` bound to `CompositionDrawingSurface`.
  - Computes physical `PixelSize = Bounds * TopLevel.RenderScaling` for resize and picking pixel coordinates.
  - Translates Avalonia pointer/wheel/keyboard events into `EditorViewportInputState` (`RMB+WASD+QE+Shift+Wheel` fly, `Alt+LMB` orbit, `MMB` pan, `Wheel` dolly, `F` frame selected, LMB click `< 4px` drag → GPU pick, `Ctrl`/`Shift` additive selection).
  - Overlay layer (standard Avalonia `Panel` above the surface): basic FPS/resolution/entity count HUD to immediately verify zero-airspace compositing over the D3D12 viewport.

**Verification Gate (Phase 1):**
- Launch `Ghost.Studio.Avalonia --project <sample>` → 3D scene renders cleanly with Avalonia overlay HUD on top, smooth resize with no D3D12 validation errors (`Debug_Editor` debug layer clean), working camera navigation, working GPU picking, clean exit with 0 resource leaks (`GPUResourceLeakException` clean).

---

### Phase 2 — RenderGraph Gizmos & Transform Manipulator
**Goal:** Replace ImGui 2D gizmos and `ImGuizmo` with a native `#if GHOST_EDITOR` RenderGraph gizmo pass + analytic CPU `TransformGizmoController` + Avalonia viewport overlays.

#### 2.1 Engine RenderPipeline Extension (`#if GHOST_EDITOR`)
Following `GhostRenderPipeline.Picking.cs` and `GhostRenderPayload.Picking.cs`:
- **`src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPayload.Gizmos.cs`** (`#if GHOST_EDITOR`):
  - `public bool EnableGizmos { get; set; }`
  - Per-frame transient primitive arrays (reused across frames, cleared on `Reset()`):
    - `GizmoLineVertex` / `GizmoLineSegment` (posA, posB, colorRGBA, flags: `DepthTested` vs `Overlay` vs `OccludedDimmed`)
    - `GizmoSolidVertex` (pos, colorRGBA, flags: `DepthTested` vs `Overlay`) — for arrow cones, plane quads, rotation rings, manipulator caps
    - `GizmoIconInstance` (worldPos, sizePx, uvRect, colorRGBA, bgColorRGBA, borderColorRGBA) — camera-facing billboards
- **Shaders in `src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Editor/`** (baked automatically via `GhostEngine.targets`):
  - `EditorGizmoLines.gshdr`: Mesh shader (`ms` + `ps`, `[outputtopology("triangle")]` screen-space AA-expanded quads from line segments so line thickness works cleanly on D3D12 without `D3D12` 1px line limitations). Three passes:
    - Pass 0: Depth-tested (`ztest = greater_equal` for reversed-Z, `zwrite = off`, `blend = alpha`)
    - Pass 1: Occluded X-ray (`ztest = less`, `zwrite = off`, `blend = alpha`, 25% alpha multiplier)
    - Pass 2: Always-on-top overlay (`ztest = disabled`, `zwrite = off`, `blend = alpha`)
  - `EditorGizmoSolid.gshdr`: Mesh shader for solid triangles (manipulator cones, planar handles, rings) — depth-tested & overlay passes.
  - `EditorGizmoIcons.gshdr`: Mesh shader expanding `GizmoIconInstance` into screen-aligned rounded badge + atlas glyph quads (replaces ImGui icon circles).
- **`src/Runtime/Ghost.Engine/RenderPipeline/GhostRenderPipeline.Gizmos.cs`** (`#if GHOST_EDITOR`):
  - Called in `GhostRenderPipeline.ExecuteGraph` right **after** `AddPostProcessPass` (or after `AddBlitPass` onto `colorTarget`) when `ghostPayload.EnableGizmos` is `true` and primitive count > 0.
  - Uses `renderGraph.AddRasterRenderPass<GizmoPassData>("Editor Gizmos")`, binding `colorTarget` (Write) and `depthTexture` (Read, reversed-Z `D32_Float`), uploading primitive buffers to transient upload buffers, and invoking `DispatchMesh`.
  - Completely compiled out in non-`GHOST_EDITOR` (`Debug` / `Release` / `TestGame` AOT) builds.

#### 2.2 `RenderGraphGizmoCanvas` & Existing Gizmo Drawers
- Implement `RenderGraphGizmoCanvas : IGizmoCanvas` in `Ghost.Editor.Core` (or `Ghost.Studio.Avalonia`):
  - Reuses pure-3D `DrawArrow`, `DrawWireCircle`, `DrawWireSphere`, `DrawWireBox` math.
  - Appends directly into `GhostRenderPayload`'s gizmo buffers (eliminates CPU clip-plane math and projection bugs).
  - Keeps lightweight `PickableIconHit` list (projected via camera VP) for `TryHitTestIcon` before falling back to GPU picking.
  - Feeds all 4 existing `BuiltInGizmoDrawers` (`DirectionalLight`, `PunctualLight`, `Camera`, `RenderVolume`) plus an infinite/faded editor ground grid in `EditorGizmoPass`.

#### 2.3 `TransformGizmoController` & Avalonia Viewport Overlays
- **`TransformGizmoController`** (stateless/pure math, left-handed `+Z` forward—no more ImGuizmo Z-flip hacks):
  - **Translate**: 3 axis arrows + 3 planar quads (`XY`, `XZ`, `YZ`) + center screen-plane handle; ray-vs-capsule & ray-vs-quad hit-test, closest-point-on-axis projection, optional `TranslateSnap`.
  - **Rotate**: 3 orthogonal rings + screen-space outer ring; ray-vs-torus/plane-ring intersection, angle delta accumulation, optional `RotateSnap`.
  - **Scale**: 3 axis box handles + center uniform cube; axis projection, optional `ScaleSnap`.
  - Supports `GizmoSpace.World` / `GizmoSpace.Local`, hover highlight, active-axis lock, live ECS transform write during drag, and atomic `CompoundCommand` / `ModifyPropertyCommand` commit on pointer release (preserving Undo/Redo parity).
- **Avalonia Overlays on `SceneViewportControl`**:
  - Top-left floating gizmo toolbar: Move (`W`), Rotate (`E`), Scale (`R`), World/Local (`X`), Snap toggle + snap step popover, Gizmos toggle + category filter dropdown (`Lights`, `Cameras`, `Volumes`, `Grid`), Translucent Picking toggle.
  - Top-right interactive **ViewCube** (Avalonia custom-drawn control or mini-gizmo clicking into `EditorCamera` yaw/pitch snap animations).
  - Bottom-left status HUD (resolution, entity count, camera speed, key hints).
  - Viewport drag-and-drop target: drop `.gprefab` (raycast to `Y=0` / 6m forward + snap → `InstantiatePrefabCommand`), drop `.gscene` (open additive).

**Verification Gate (Phase 2):**
- Gizmo lines depth-test accurately against scene meshes (with subtle X-ray occlusion); transform gizmo translates/rotates/scales in both World and Local space with snapping and clean single-step Undo/Redo; non-editor `TestGame` build (`Release`) compiles with 0 gizmo symbols/overhead.

---

### Phase 3 — Avalonia Docking Shell, Theme & Core Panels
**Goal:** Build the full Studio workspace layout and port all primary scene-authoring panels.

#### 3.1 Docking Shell, Theme & Menus
- **Theme**: Port `EditorColorTokens` (Dark & Light variants) into Avalonia `ResourceDictionary` (`Themes/StudioDark.axaml`, `Themes/StudioLight.axaml`) and register `NerdIconFont` (`JetBrainsMonoNerdFontMono-Regular.ttf`) + `Inter`.
- **Docking Layout**: Integrate `Dock.Avalonia` with default 5-pane layout matching `StudioDockspace`:
  - Left 19%: `Hierarchy`
  - Center: `Scene` (and multi-tab `AssetEditor` documents)
  - Right 27%: `Inspector`
  - Bottom 29%: `Project` + `Console` (tabbed)
  - Persist/restore layout JSON under `%LOCALAPPDATA%/GhostStudio/layout.json` (or app data dir), plus `Window -> Reset Layout`.
- **Main Menu Bar & Global Shortcuts**:
  - Dynamically bind `EditorMenuRegistry.Default` (`File`, `Edit`, `GameObject`, `Component`, `Window`, `Help`) into Avalonia `Menu` / `MenuItem`s.
  - Fix legacy `Ctrl+S` focus precedence: route `Ctrl+S` through focused document first (saves focused `.gmat` / asset editor if active; otherwise saves active scene).
  - `Ctrl+Shift+S` Save Project, `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` Undo/Redo, `Ctrl+D` Duplicate, `Delete` Delete, `F2` Rename.
- **Native Dialogs**: Replace `NativeProjectDialogs.cs` Win32 P/Invoke with Avalonia `TopLevel.StorageProvider` (open/save `.ghostproj`, `.gscene`) + clean Avalonia modal dialogs (Startup Project Picker, Unsaved Changes Save/Discard/Cancel prompt).

#### 3.2 Primary Panels (Parallelizable Subagent Slices)
Each panel binds directly to `Ghost.Editor.Core` singletons/services and refreshes cleanly on `EditorSyncBridge.Revision`, `EditorSelection.SelectionChanged`, and `CommandHistory.HistoryChanged`:

| Slice | Panel | Core Feature Parity Requirements |
|---|---|---|
| **3A** | **Hierarchy Panel** | `+` create popup (`EditorMenuRegistry("Hierarchy")`), live search filter, virtualized `TreeView` (`SceneNode` roots with `*`/`(Active)` + `EntityNode` tree with `HierarchyVisualRegistry` icons/colors), click / `Ctrl+Click` multi-select, double-click frame (`FocusRequested`), inline `F2` rename (`RenameEntityCommand`), drag-drop reparent/unparent/prefab-drop/scene-drop, context menus (Entity, Prefab `Select`/`Unpack`, Scene `Set Active`/`Save`/`Save As`/`Unload`). |
| **3B** | **Inspector Panel** | Dual mode: **Scene Inspector** (path, ping, entity count, Save/Save As/Set Active/Unload/Set Default Scene) and **Entity Inspector** (multi-select banner, name edit, ECS ID badge, Prefab link + ping, collapsible component cards with remove, `Add Component` searchable flyout). `IDataTemplate` property editors: `bool`, `int`, `uint`, `float`, `float2`/`3`/`4` (auto ColorPicker for `color`/`tint`/`albedo`), `quaternion` (Euler degrees), `Enum`, `string`, `AssetPropertyNode` picker, `EntityRefPropertyNode` picker, `MaterialPalettePropertyNode` (+Slot / Edit `.gmat` / Remove), read-only `float4x4`. Live drag preview + commit `ModifyPropertyCommand` on drag end. |
| **3C** | **Inspector — Volume Overrides** | Port `InspectorPanel.Volume.cs`: warning banner when `RenderVolume` missing, collapsible override cards with `(active/total)` count, gear menu (`All`/`None`/`Reset`/`Remove`), nullable override checkbox + tooltip + typed editor per field, `Add Override` searchable popup (`VolumeTypeRegistry`). |
| **3D** | **Project / Content Browser** | Toolbar (`..`, Refresh, `.meta` toggle, search, List/Grid toggle), split folder tree + virtualized asset list/grid (`EditorAssetCatalog`), double-click open `.gscene` / registered asset editor, drag-drop source (asset path) + OS external file drop (`DragDrop.DropEvent` → `AssetImportService.EnqueueImport` + bottom progress bar), context menus (`Create -> Scene`, `Import Settings...`, `Reimport`, `Show in Explorer`). |
| **3E** | **Console Panel** | Thread-safe subscription to `Logger.Impl.OnLogAdded` / `OnLogsCleared` (marshaled via `Dispatcher.UIThread.Post` in batches), Clear, Collapse (`(Nx)`), Auto-Scroll, text search, severity filter toggles with live counts (`Info`/`Warn`/`Err`), virtualized monospace `ItemsControl` + resizable bottom stack-trace detail pane. |

#### 3.3 Shared Picker Controls & Drag-Drop Contract
- Implement reusable Avalonia `AssetPickerControl` and `EntityPickerControl` (replacing `EditorObjectPickers.cs`): pill button (click pings asset/entity), `Pick` searchable virtualized flyout (preserving `MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID` special case), `X` clear button, and Avalonia `IDataObject` drag-drop targets (`Ghost.ProjectAssetPath`, `Ghost.HierarchyEntityId`).

**Verification Gate (Phase 3):**
- Full scene authoring workflow works exclusively in `Ghost.Studio.Avalonia`: create/open project, create/reparent/rename/delete entities, edit transform/light/camera/volume components, undo/redo every action, drag-drop prefabs & assets from Project & OS Explorer, save & reload `.gscene` with byte-equivalent serialization.

---

### Phase 4 — Secondary Asset Editors & Import Settings
**Goal:** Reach 100% feature parity with all remaining `Ghost.Studio` windows.

- **Multi-Tab Document Manager**: Port `EditorWindowManager` asset-editor registration (`.gmat` → `MaterialEditorViewModel`, deduplicated by canonical path, dirty tab `*` indicator, unsaved-changes check on close/project-switch).
- **Material Editor (`.gmat`)**: Port `MaterialEditorWindow.cs` — Shader picker, `MaterialPropertyPacker.GetShaderSemantics` / `CollectAllProperties`, Properties / Textures / Samplers sections, `Reset Defaults`, `Revert`, `Save` (`Ctrl+S`), `Save & Reimport`.
- **Asset Import Settings (`.meta`)**: Port `AssetImportSettingsWindow.cs` — reflection-driven inspector honoring `[HideInInspector]`, `[ReadOnlyInInspector]`, `[InspectorName]`, `[InspectorGroup]`, `[Slider]`, `[ShowWhen]`; `MeshBakeSettings` `Extract Materials` / `Extract Embedded Textures` actions; `[Flags]` enum multi-select, `string[]`, `IDictionary<string, Guid>` material slot remap, nested settings objects, `Reset Defaults` / `Revert` / `Apply` / `Apply & Reimport`.

**Verification Gate (Phase 4):**
- Editing `.gmat` and clicking `Save & Reimport` live-reloads the material in the 3D viewport; editing `.meta` import settings (including `MeshBakeSettings` extraction) re-bakes and updates the viewport cleanly.

---

### Phase 5 — Out-of-Process Play Mode & Editor IPC Bridge
**Goal:** Implement the Play / Stop workflow by launching the game in a separate child process with live log & command bridging.

#### 5.1 Play Session Orchestrator (`PlayModeService` in `Ghost.Editor.Core` / Studio)
- Toolbar controls in the main window header: **`Play`**, **`Stop`**, build/launch status indicator.
- When **`Play`** is clicked:
  1. **Scene snapshot**: if any open scene is dirty, write a temporary `.gscene` under `<ProjectDir>/.ghost/PlayTemp/` (never overwriting unsaved user scenes); otherwise pass the active scene path.
  2. **Incremental build & bake**: run incremental `dotnet build -c Debug -p:Platform=x64` (JIT Debug—never `PublishAot`) on the project's game `.csproj` (streaming compiler errors to Console).
  3. **Start Named Pipe server**: `GhostStudio.Play.<pid>.<guid>`.
  4. **Launch child process**: `<GameExe> --scene "<scenePath>" --editor-pipe "<pipeName>"`.
  5. **Yield editor GPU**: pause/throttle `EditorEngineHost` viewport ticks while the child game window is active; resume automatically when editor regains focus or Play stops.
- When **`Stop`** is clicked (or child exits): send `Stop` message over pipe with short graceful timeout (2s), then terminate child process cleanly and clean up `.ghost/PlayTemp/`.

#### 5.2 Lightweight Runtime Bridge (`#if DEBUG || GHOST_EDITOR` in `Ghost.Engine`)
- Parse `--editor-pipe <name>` and `--scene <path>` in `EngineRunner` / game launch profile.
- Length-prefixed JSON (or binary) messages over `NamedPipeClientStream`:
  - **Game → Editor**: `LogEvent` (level, message, stackTrace, timestamp → appended to Avalonia Console with `[Game]` tag), `Ready`, `Exiting`.
  - **Editor → Game**: `Stop`, `AssetReimported(Guid)` (optional live asset reload during Play).

**Verification Gate (Phase 5):**
- Clicking Play launches the game in a standalone window with the current (even unsaved) scene; game logs stream live into Avalonia Console; crashing or closing the game leaves Studio completely intact; clicking Stop terminates cleanly and resumes Studio viewport rendering.

---

### Phase 6 — Cutover, Test Migration & Cleanup
**Goal:** Make Avalonia the single official `Ghost.Studio` and delete all ImGui/SDL editor deadweight.

1. Switch `Ghost.Editor.Test` references and update/add tests covering `RenderGraphGizmoCanvas`, `TransformGizmoController`, `EditorViewportInputState`, and `SharedSceneViewportTarget` lifecycle.
2. Delete legacy ImGui/SDL files:
   - `Backend/ImGuiContextManager.cs`, `ImGuiSdlInputBridge.cs`, `ImGuiDrawSnapshot.cs`, `ImGuiPostRenderCommand.cs`
   - `Assets/Shaders/ImGui.gshdr` (+ `.meta`)
   - `Systems/EditorImGuiSystem.cs`
   - `Platform/NativeProjectDialogs.cs`
   - All 17 ImGui `UI/*.cs` files
   - Remove `Hexa.NET.ImGui`, `Hexa.NET.ImGuizmo`, `Hexa.NET.ImPlot`, `Hexa.NET.ImNodes` package references.
3. Replace `src/Editor/Ghost.Studio` with the Avalonia implementation (clean project rename/move in `GhostEngine.slnx`—no duplicate editor projects left behind).
4. Update `docs/specs/editor_architecture_and_roadmap.md` to reflect Avalonia 12 + `CompositionDrawingSurface` + RenderGraph gizmos + out-of-process Play Mode (replacing the outdated WinUI 3 / Reactor / `SwapChainPanel` notes).

**Verification Gate (Phase 6):**
- Full solution builds cleanly in both `Debug_Editor` and `Release` (`TestGame` AOT unaffected):
  - `dotnet build GhostEngine.slnx -c Debug_Editor -p:Platform=x64 -v q --nologo /clp:WarningsOnly`
  - `dotnet build GhostEngine.slnx -c Release -p:Platform=x64 -v q --nologo /clp:WarningsOnly`
- All test projects pass (`Ghost.Editor.Test`, `Ghost.UnitTest`).

---

## 4. Subagent Parallelization Map (Execution Guide)

When executing phases, independent file-owned slices can run concurrently via subagents:

- **Phase 0**:
  - Slice A: `Ghost.Graphics.RHI` + `Ghost.Graphics.D3D12` (LUID selection, shared texture/fence export)
  - Slice B: `Ghost.Engine` (`EngineCore.TryTick`, blit dither fix) + `Ghost.Editor.Core` service promotion
- **Phase 2**:
  - Slice A: `GhostRenderPipeline.Gizmos.cs` + `GhostRenderPayload.Gizmos.cs` + `.gshdr` shaders
  - Slice B: `RenderGraphGizmoCanvas` + `TransformGizmoController` (pure math + unit tests)
- **Phase 3**:
  - After 3.1 Docking Shell + Theme + Pickers land, fan out **3A (Hierarchy)**, **3B+3C (Inspector + Volume)**, **3D (Project Browser)**, and **3E (Console)** in parallel—each owns separate `Views/` + `ViewModels/` files.
- **Phase 4**:
  - Slice A: `MaterialEditorView` / `ViewModel`
  - Slice B: `AssetImportSettingsView` / `ViewModel`

---

## 5. Risk Register

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Avalonia 12.2.1 Windows ANGLE backend does not expose `Direct3D12FenceNtHandle` | Medium | High | Probe `ICompositionGpuInterop` on day 1 of Phase 1; design `SharedSceneViewportTarget` behind a small `IViewportPresentationBridge` with Path A (D3D12 timeline fence) and Path B (D3D11 same-LUID keyed-mutex fallback). |
| Hybrid-GPU laptop adapter mismatch between Avalonia (iGPU) and GhostEngine (dGPU) | High | High | Read `ICompositionGpuInterop.DeviceLuid` first and pass it into `GraphicsEngineDesc.PreferredAdapterLuid` before creating `EngineCore`. |
| UI ↔ RenderThread deadlock during viewport resize or window close | Medium | High | `EngineCore.TryTick()` uses non-blocking `WaitForGPUReady(frame, 0)`; never wait synchronously on `Update*Async` from the Render Thread; retire old textures asynchronously when both D3D12 fence and `LastPresentTask` complete. |
| `B8G8R8A8_UNorm` banding vs legacy `R10G10B10A2_UNorm` viewport target | Low | Low | Enable existing `1.0f / 255.0f` dither in `GhostRenderPipeline.AddBlitPass` for 8-bit offscreen targets. |
| `Ctrl+S` saves scene instead of focused `.gmat` Material Editor | Medium | Medium | Route `Ctrl+S` through Avalonia focused-document `KeyBinding` first; fall back to MainWindow scene save only when no dirty asset document handles it. |
| Left-handed coordinate mismatch in custom gizmos / ViewCube | Low | Medium | Keep `TransformGizmoController` and `RenderGraphGizmoCanvas` strictly in GhostEngine's native LH `+Z` forward, reversed-Z `[1..0]` convention; unit-test ray/axis/ring math in `Ghost.Editor.Test`. |
