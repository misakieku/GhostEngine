# Streaming Virtual Texturing (SVT) & Hardware Sampler Feedback

This document details the architecture, on-disk format, GPU bindless tables, wave-batched Sampler Feedback resolve pipeline, physical tile pool management, and D3D12 Enhanced Barrier pitfalls behind GhostEngine's **Hardware Streaming Virtual Texturing (SVT)** system.

---

## 1. Architectural Overview & Motivation

### Why Hardware Tiled Resources + Sampler Feedback?
Traditional Software Virtual Texturing (SW VT) packs tiles into a single virtual atlas, performs manual page-table indirection and border-gutter filtering in shaders, and writes custom feedback UAV buffers from fragment shaders.

GhostEngine instead targets **D3D12 Hardware SVT** (**Tiled / Reserved Resources** + **Sampler Feedback**):
- **Hardware virtual-to-physical translation**: Reserved `Texture2D` resources map 64 KB virtual tiles onto 64 MB physical heaps via `CopyQueue.UpdateTileMappings`. Shaders sample standard `Texture2D` SRVs with full hardware trilinear and anisotropic filtering—zero page-table math, zero tile border gutters, and zero atlas seams.
- **Hardware MinMip feedback**: Shaders invoke `FeedbackTexture2D<SAMPLER_FEEDBACK_MIN_MIP>.WriteSamplerFeedbackGrad(...)` alongside `SampleGrad(..., minMip)`. Hardware aggregates the finest requested mip per tile region in an opaque feedback map with minimal bandwidth.
- **Always-resident mip tail**: Coarser mips smaller than one 64 KB tile are mapped and uploaded before a VT becomes active, guaranteeing every surface always has valid texture data even under heavy streaming pressure.

### End-to-End Frame Pipeline

```mermaid
flowchart TD
    PRE["VirtualTexturePreCommand (Update on Graphics Prelude)"] --> DEFER["FlushDeferredNullMappings + AdvanceFrame Quarantine"]
    PRE --> FINAL["FinalizeInFlightBatch (when CopyQueue fence completes)"]
    PRE --> RB["Read Back Frame N - RingDepth (TouchedBitmask + Resolved MinMip)"]
    RB --> SIMD["ProcessResolvedFeedbackRegion (SIMD skip -> Queue coarse-to-fine tiles)"]
    SIMD --> SCHED["ScheduleTileUploadBatch (SelectTopTileRequests + Parallel TileDecodeJob)"]
    SCHED --> COPY["CopyQueue: UpdateTileMappings + CopyTiles (64 KB tiles)"]
    PRE --> FLUSH["Flush Dirty MinMip / VtTable / VtIndirection + ClearPendingFeedback + ClearTouchedBitmask"]

    FLUSH --> SHADE["Deferred Shading / Visibility Texturing (Common.hlsl)"]
    SHADE --> MARK["Mark VT_TouchedBitmask + SampleGrad(minMip) + WriteSamplerFeedbackGrad"]

    MARK --> POST["VirtualTexturePostCommand (RecordReadbackResolves)"]
    POST --> SNAP["Copy VT_TouchedBitmask -> TouchedReadback[slot]"]
    POST --> WAVE["Wave-Batched Resolve (W = 16 R8_UInt 128x128 Scratch Pool)"]
    WAVE --> DEC["Batch ResolveSamplerFeedback (0,0) -> Batch ClearSamplerFeedback + CopyTextureToBuffer"]
    DEC --> RING["ReadbackRing[slot] (Read asynchronously RingDepth frames later)"]
```

---

## 2. Asset Baking & On-Disk Format

Implemented in [`TextureBaker.VirtualTexture.cs`](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Bakers/TextureBaker.VirtualTexture.cs) and [`VirtualTexturePage.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Graphics/VirtualTexturePage.cs).

### 2.1 Standard 64 KB Tile Shapes & Eligibility
D3D12 standard 64 KB tiles (`TILE_SIZE_BYTES = 65,536`) map to fixed texel footprints for 4×4 block-compressed (BC) formats:

| Formats | Bytes / 4×4 Block | Standard 64 KB Tile Shape |
| :--- | :---: | :---: |
| `BC1`, `BC4` | 8 B | `512 × 256` texels |
| `BC2`, `BC3`, `BC5`, `BC6H`, `BC7` | 16 B | `256 × 256` texels |

A texture is baked as a Virtual Texture (`TextureContentHeader.TILED_VERSION`) when:
1. Streaming mode is `Virtual`, or `Auto` with `max(width, height) >= MinVirtualSize`.
2. Dimension is `Texture2D` (or `Texture2DArray`) and the DXGI format is a supported BC format.
3. Both axes satisfy `width >= tileWidth * 2` and `height >= tileHeight * 2` (required by D3D12 Sampler Feedback: `MipRegion <= 0.5 * Mip0Dimension`).

### 2.2 Standard Mips vs. Packed Mip Tail
- **Standard mips** (`0 .. standardMipCount - 1`): Mips where `mipW >= tileWidth && mipH >= tileHeight`. Divided into 64 KB tiles, indexed by `VirtualTextureMipInfo` and `VirtualTextureTileEntry`.
- **Packed mip tail** (`standardMipCount .. mipLevels - 1`): Remaining small mips packed into a single contiguous tail blob (optionally Zstd-compressed). Mapped with pinned pool slots and uploaded at asset load time in [`VirtualTextureAssetEntry.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureAssetEntry.cs).

### 2.3 Disk Locality & Tile Deduplication
- **Morton (Z-order) disk layout**: Tiles within each mip are sorted by 2D Morton code (`EncodeMorton2D(tx, ty)`) before writing to disk so spatially adjacent 2D tiles sit contiguously for NVMe reads.
- **Per-tile compression (`VirtualTextureCompressionMethod`)**:
  - `None (0)`: Raw 64 KB tile.
  - `Zstd (1)`: Zstd-compressed (level 3) when compression saves space.
  - `UniformBlock (2)`: When every 4×4 BC block in a 64 KB tile is identical (common in roughness, metallic, masks, and flat normal regions), **0 bytes** of tile data are stored on disk—the single 8 B or 16 B BC block is embedded directly in `VirtualTextureTileEntry.uniformBlock`.

---

## 3. Bindless GPU Tables & Shader Sampling

### 3.1 Reserved Low Bindless SRV Range
To keep indirection tiny, [`VirtualTextureAssetEntry`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureAssetEntry.cs) allocates empty placeholder SRVs with `useReservedRange: true`, pinning all VT SRVs to the reserved low bindless descriptor range (`1 .. 16,384`) while resident textures and buffers allocate above `16,384` (verified in [`D3D12TiledResourceTests.cs`](file:///f:/csharp/GhostEngine/src/Test/Ghost.UnitTest/Graphics/D3D12TiledResourceTests.cs)). When a VT finishes uploading its packed mip tail, `ResourceDatabase.Replace` swaps the reserved texture into the same persistent SRV index with zero material patching.

### 3.2 Three Unified Streaming Buffers
Instead of per-texture MinMip resources and descriptors, [`VirtualTextureStreamingManager`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.cs) maintains three unified GPU buffers bound in `g_FrameData`:

1. **`vtIndirectionBuffer`** (`uint[]`, indexed by `srvIndex`): Maps bindless texture SRV index → dense `vtId` (`0xFFFFFFFF` if non-VT).
2. **`vtTableBuffer`** (`VirtualTextureGpuRecord[]`, 16 bytes/entry, indexed by `vtId`):
   | Field | Meaning |
   | :--- | :--- |
   | `minMipOffset` | Byte offset into `vtMinMipBuffer` (`0xFFFFFFFF` = invalid) |
   | `feedbackUav` | Bindless UAV index of the `FeedbackTexture2D` (`INVALID` for material-group companions) |
   | `packedRegionCount` | `(regionHeight << 16) \| regionWidth` (mip-0 tile grid dimensions) |
   | `flags` | `standardMipCount` |
3. **`vtMinMipBuffer`** (`ByteAddressBuffer`, 256 KB initial, auto-growing): Sub-allocated byte slices (`regionWidth * regionHeight * arraySize`, 4-byte aligned) storing the finest **contiguously resident** mip level for each tile region.

### 3.3 Shader Lookup & Feedback Write (`Common.hlsl`)
In [`Common.hlsl`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/Common.hlsl#L113-L197) (`TryLoadVirtualTextureInfo` + `SampleVirtualTexture2DGrad`):
1. Look up `vtId = vtIndirectionBuffer[texId]` and load `vtData = vtTableBuffer[vtId]`.
2. If `writeFeedback && IS_VALID_TEXTURE(vtData.y)`: set bit `vtId` in `vtTouchedBitmaskUav` using a read-before-atomic guard (`if ((Load & mask) == 0) InterlockedOr(...)`) to avoid atomic contention on hot textures.
3. Compute `regionCoord = min((uint2)(frac(uv) * regionCount), regionCount - 1)` and unpack the single residency byte from `vtMinMipBuffer` as `minMip`.
4. Call `feedbackTex.WriteSamplerFeedbackGrad(tex, samp, uv, ddx, ddy)` (when `writeFeedback` is enabled—e.g. 1/16 rotating 4×4 pixel grid in deferred texturing).
5. Sample with `tex.SampleGrad(samp, uv, ddx, ddy, int2(0, 0), minMip)`.

### 3.4 Material Feedback Grouping
Materials typically sample 3–4 same-resolution textures with identical UVs (BaseColor, Normal, ORM, Emissive). Calling `RegisterFeedbackGroupBySrv` links compatible VTs (matching dimensions, tile shape, and array size) to a single **anchor** VT:
- Companion VTs have `vtTable[comp].feedbackUav` set to `INVALID_BINDLESS_INDEX` so shaders skip redundant UAV feedback writes and GPU resolves.
- Companions retain their **own** independent `minMipOffset` in `vtMinMipBuffer`, so a companion never samples an unmapped tile if it streams slightly behind its anchor.
- When CPU feedback arrives for an anchor region `(rx, ry, desiredMip)`, `RequestRegionAndCompanions` fans the request out to all active companions automatically.

---

## 4. Wave-Batched Sampler Feedback Resolve & Readback

Implemented in [`VirtualTextureStreamingManager.Feedback.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.Feedback.cs).

### 4.1 Selective Resolve via `VT_TouchedBitmask`
Rather than resolving every loaded VT every frame, the GPU sets a bit per shaded anchor in `VT_TouchedBitmask`:
- At frame end (`RecordReadbackResolves`), the bitmask is copied to `_touchedReadbackRingBuffers[slot]`.
- `RingDepth` frames later (`Update`), `ApplyTouchedBitmask` enqueues only actually shaded anchors into `_touchedAnchorQueue`.
- `RecordReadbackResolves` drains `_touchedAnchorQueue` first (up to `_maxResolvesPerFrame = 64`), then runs a low-rate idle sweep (`IDLE_SWEEP_PER_FRAME = 4`) so first-frame or newly loaded textures never starve, deduplicating `vtId` within the frame.

### 4.2 Wave-Batched `R8_UInt` Scratch Pool (`RESOLVE_WAVE_SIZE = 16`)
Two D3D12 hardware/validation rules govern decoding `SAMPLER_FEEDBACK_MIN_MIP_OPAQUE`:
1. **`DstX > 0` / non-zero buffer offset is ignored for MinMip decode**: D3D12 locks decoded MinMip output to the origin `(0, 0)` (sub-rect offsets are only supported for `MIP_REGION_USED`). Passing a non-zero `dstByteOffset` silently leaves the destination untouched.
2. **Enhanced Barriers `#1332: INCOMPATIBLE_BARRIER_ACCESS` on buffer targets**: `ResolveSubresourceRegion` (`D3D12_RESOLVE_MODE_DECODE_SAMPLER_FEEDBACK`) triggers `#1332` when targeting a `GPUBuffer` under Enhanced Barriers, whereas resolving into a `Texture2D (DXGI_FORMAT_R8_UINT)` in `BarrierLayout.ResolveDest` is fully spec-compliant with zero errors.

Because `HeapType.Readback` in D3D12 only allows `BUFFER` resources (never `Texture2D`), decoded texels must be copied from `R8_UInt` `Texture2D` scratch into the readback ring buffer via `ICommandBuffer.CopyTextureToBuffer` (`CopyTextureRegion` with `D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT`, 256-byte row pitch, 512-byte offset alignment).

To avoid serializing `Resolve → Barrier → Copy → Barrier → Clear` one texture at a time (`~3N` pipeline drains), GhostEngine allocates a **wave pool of 16 `128×128 R8_UInt` scratch textures** (`_resolveScratchTextures`, ~1 MB fixed VRAM total) and flushes resolves in waves of up to 16 anchors (`FlushResolveWave`):

1. **Pre-Resolve batch barrier**: All `W` feedback maps (`AllShading/UnorderedAccess → Resolve/ResolveSource`) + all `W` scratch textures (`Common` on first wave or `CopySource` on subsequent waves `→ Resolve/ResolveDest`).
2. **Parallel Resolve pass**: `W` back-to-back `ResolveSamplerFeedback(scratch[i], 0, 0, 0, feedback[i], 0)` calls—no dependencies between them.
3. **Post-Resolve batch barrier**: All `W` scratch textures (`ResolveDest → CopySource`), all `W` feedback maps (`ResolveSource → ClearUnorderedAccessView`), plus `readbackBuf` (`None/NoAccess → Copy/CopyDest` on the first wave).
4. **Clear & Copy pass**: `W` back-to-back `ClearSamplerFeedback(feedback[i])` calls + `W` back-to-back `CopyTextureToBuffer(readbackBuf, offset[i], rowPitch[i], scratch[i], rect[i])` calls into disjoint 512-byte-aligned ranges of `readbackBuf`.
5. **Post-Clear batch barrier**: All `W` feedback maps (`ClearUnorderedAccessView → AllShading`).
6. **End-of-frame closing barrier**: All scratch textures touched across any wave (`CopySource → None/NoAccess/Common`) + `readbackBuf` (`CopyDest → None/NoAccess`).

> [!IMPORTANT]
> **Multi-Wave Enhanced Barrier Rule**: Scratch textures are kept in `CopySource` between waves and only transitioned to `SyncAfter = None / AccessAfter = NoAccess / Common` once at the very end of `RecordReadbackResolves`. Enhanced Barriers forbid any further barrier or access on a resource within the same `ExecuteCommandLists` after a `SyncAfter = None` transition.

### 4.3 Mandatory Feedback Clearing & Non-Shader-Visible CPU UAV Heap
`ResolveSubresourceRegion` **does not clear** a sampler feedback map, and newly created placed feedback maps contain undefined memory. Without clearing, stale `0` values persist forever and lock tiles at mip 0 indefinitely.
- Newly registered feedback maps are queued in `_pendingFeedbackClearVtIds` and cleared in `ClearPendingFeedbackTextures` during `Update` before their first resolve.
- Every resolved feedback map is cleared immediately after resolve via `ClearUnorderedAccessViewUint` (`ClearSamplerFeedback`), resetting all mip regions to `0xFF` ("no mip requested").
- Because `ClearUnorderedAccessViewUint` requires a **non-shader-visible CPU descriptor handle** (`UnorderedAccessViewCPUHandle`), [`D3D12DescriptorAllocator`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Graphics.D3D12/D3D12DescriptorAllocator.cs) maintains an auto-growing non-shader-visible `_cpuCbvSrvUavHeap` (4,096 initial slots), populated in [`D3D12ResourceAllocator.CreateSamplerFeedbackTexture`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Graphics.D3D12/D3D12ResourceAllocator.cs#L486-L540) alongside the shader-visible bindless UAV (`ResourceViewGroup.cpuUav`).

### 4.4 SIMD Row-Strided Readback Decoding
`RingDepth` frames later, `ProcessResolvedFeedbackRegion` maps `_readbackRingBuffers[readbackSlot]` once and scans each texture's rows directly using `rowPitch` (zero intermediate copy). Each row runs a `Vector128<byte>` SIMD fast-path (`ContainsByteLessThan`) to skip untouched `0xFF` rows in bulk.

---

## 5. Physical Tile Pool, Scheduling & Residency

Implemented in [`VirtualTextureTilePool.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureTilePool.cs) and [`VirtualTextureStreamingManager.Scheduling.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureStreamingManager.Scheduling.cs).

### 5.1 Lazy-Growing 64 MB Heaps & Uniform-Block Sharing
- **Lazy heap growth**: The pool starts with **1 heap** (`SLOTS_PER_HEAP = 1024` tiles = 64 MB, `HeapFlags.AllowOnlyTextures`) and grows lazily one 64 MB heap at a time up to `SlotCount` (e.g. `16,384` slots = 1 GB) via `TryAllocateFreeSlot(..., minFreeSlotsToKeep: _reservedTailSlots)` before falling back to eviction.
- **O(1) Uniform-block deduplication**: `UniformBlock` tiles hash their `(UInt128 data, uint bytesPerBlock)` into `_uniformSlotMap`. If an identical uniform 64 KB tile is already resident, `TryAcquireExistingUniformSlot` maps the new virtual tile to that existing physical slot with **zero disk I/O and zero GPU upload**, incrementing `refCount`.
- **Per-mip intrusive LRU**: Unpinned, non-uniform resident tiles live in 16 doubly linked intrusive LRU lists (`_mipLruHead[mip]`, `_mipLruTail[mip]`) ordered oldest-at-head for $O(1)$ touch and $O(\text{mip buckets})$ eviction.

### 5.2 Priority Scheduling & Async `CopyQueue` Uploads
- **Request priority (`HasHigherTilePriority`)**:
  1. Most recently requested frame (`lastRequestedFrame` descending — fresh camera view beats stale backlog).
  2. Coarser mip first (`mip` descending — guarantees parent tiles arrive before fine children).
  3. Deterministic tie-breakers (`vtId`, `flatTileIndex`, `arrivalSeq`).
- **Adaptive burst budget**: Uses `_maxTilesPerFrame` (default 32 = 2 MB/frame) normally, automatically bursting up to `2×` (`_burstMaxTilesPerFrame`, capped at 128) when `_tileRequests.Count >= max(16, _maxTilesPerFrame * 4)` so fast camera turns converge quickly.
- **Zero-allocation parallel decode (`TileDecodeJob`)**: Selected tiles decode in parallel via `JobScheduler.ScheduleParallelFor` directly into the persistent multi-frame upload ring buffer (`VT_UploadRing`), supporting async file reads (`IAsyncPageReader`), memory-mapped payloads, Zstd decompression, and uniform-block fill.
- **CopyQueue submission**: `FlushTileMappings()` sorts pending mappings (NULL unmaps before new mappings, grouped per texture) and calls `_copyQueue.UpdateTileMappings(...)`, followed by `copyCmd.CopyTiles(...)`. Only one VT copy batch is in flight at a time; when `FrameScheduler.IsComplete(_pendingCopySubmission)` returns true, `FinalizeInFlightBatch()` marks tiles resident and updates `minMip`.

### 5.3 Reserved Texture Layout (`BarrierLayout.Common`)
Reserved VT textures are kept in **`BarrierLayout.Common`** (set in [`VirtualTextureAssetEntry.cs`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/VirtualTextureAssetEntry.cs#L272)), never `BarrierLayout.ShaderResource`. Under D3D12 Enhanced Barriers, `CopyQueue` (`CopyTiles`) requires `COMMON` layout, while `GraphicsQueue` can legally sample textures in `COMMON` layout simultaneously without layout transitions.

### 5.4 Two-Tier Eviction & Deferred NULL Unmapping
1. **Normal LRU eviction (`TryEvictUnusedTile`)**: Evicts the oldest unpinned slot whose `lastUsedFrame + FrameQuarantineDepth < currentFrame` (safe for immediate reuse since no in-flight GPU frame is sampling it).
2. **Pressure eviction (`TryQuarantineEvictFinestTile`)**: If the pool is full and blocked for `>= FrameQuarantineDepth` frames, evicts the finest-mip (oldest tie-break) tile strictly finer than the requested mip (or oldest mip-0 tile when blocked on mip 0) and places the physical slot into **quarantine** (`ReleaseSlot(..., immediateFree: false)`) for `FrameQuarantineDepth + 1` frames.
   - **Deferred NULL unmap (`_deferredNullMappings`)**: Because in-flight GPU frames may still sample that tile using the previous frame's `vtMinMipBuffer`, the `UpdateTileMappings(..., IsNullMapping: true)` call is **deferred** until `readyFrame = currentFrame + FrameQuarantineDepth + 1`, while `vtMinMipBuffer` is clamped coarser immediately. If the tile is re-streamed before `readyFrame`, `FlushDeferredNullMappings` skips the stale unmap.

### 5.5 Contiguous `minMip` Guarantee (`UpdateMinMipRegionForTile`)
Whenever a tile becomes resident or is evicted, `UpdateMinMipRegionForTile` walks from `standardMipCount - 1` down to `0` for every affected region `(rx, ry)` and stops at the first non-resident mip. `minMipCpuData` therefore always records the **finest contiguous mip chain** down to the resident tail—preventing hardware trilinear or anisotropic filtering from ever stepping into an unmapped hole.

---

## 6. Key D3D12 Hardware & Debug-Layer Lessons

| Issue / Error Code | Root Cause | Fix |
| :--- | :--- | :--- |
| **`#646: INVALID_DESCRIPTOR_HANDLE`** on `ClearUnorderedAccessViewUint` | Passed CPU handle from the shader-visible (CPU write-only) bindless heap. | Added non-shader-visible `_cpuCbvSrvUavHeap` in `D3D12DescriptorAllocator` and stored `cpuUav` in `ResourceViewGroup`. |
| **`#1425: NON_COMMON_RESOURCE_IN_COPY_QUEUE`** on `CopyTiles` | Reserved VT textures were transitioned to `BarrierLayout.ShaderResource`, which is illegal on `D3D12_COMMAND_LIST_TYPE_COPY`. | Keep reserved VT textures in `BarrierLayout.Common` in `VirtualTextureAssetEntry`. |
| **`#1332: INCOMPATIBLE_BARRIER_ACCESS`** on `ResolveSubresourceRegion` | Enhanced Barriers reject `GPUBuffer` (`Default` or `Readback`) as `ResolveSubresourceRegion` destination. | Decode into `Texture2D (R8_UInt)` (`BarrierLayout.ResolveDest`), then copy via `CopyTextureToBuffer`. |
| **All regions reading `fbMip = 0` (`req > 20,000`)** | D3D12 ignores non-zero `dstX` / `dstByteOffset` for MinMip decode, leaving all `offset > 0` slots zero-filled (`0x00` = mip 0). | Always decode to `(0, 0)` of independent scratch textures (`_resolveScratchTextures[0..15]`), then scatter to aligned offsets via `CopyTextureToBuffer`. |
| **Tile pool frozen at `3072 / 16384` slots** | `TryAllocateOrEvictTileSlot` gated `TryAllocateFreeSlot` behind `FreeCount > _reservedTailSlots`, which was `0 > 0` (`false`), never calling `TryGrowOneHeap()`. | Moved `minFreeSlotsToKeep` inside `TryAllocateFreeSlot` so it grows lazily up to `SlotCount` before evicting. |
| **Stale/flickering mips on newly loaded or close-up VTs** | Uncleared feedback maps retain undefined data or old mip-0 hits indefinitely; immediate NULL unmap on pressure eviction broke in-flight frames. | Clear feedback maps on registration and after every resolve; defer pressure-eviction NULL unmaps across the quarantine window. |

---

## 7. Future Scaling Opportunities

- **2D Mip-Tail Fallback Atlas**: Currently each VT pins `>= 1` 64 KB tile in `VirtualTextureTilePool` for its ~16–20 KB packed mip tail. At thousands of VTs (or sub-512 MB pools), packing mip tails into per-format 2D fallback atlases sampled when `minMip >= standardMipCount` reclaims that per-texture 64 KB alignment overhead without requiring `Texture2DArray` conversion.
- **Tight Alignment (`D3D12_RESOURCE_FLAG_USE_TIGHT_ALIGNMENT`)**: Enabling tight alignment for small feedback maps and scratch textures when supported by hardware/Agility SDK reduces small-resource alignment waste below 64 KB.
- **DirectStorage Integration**: `TileDecodeJob` already isolates tile I/O behind `IAsyncPageReader`, allowing a DirectStorage backend to stream Zstd-compressed 64 KB tiles directly into GPU staging memory.
