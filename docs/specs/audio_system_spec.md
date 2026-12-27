# GhostEngine Audio System Specification (FMOD)

> **Status**: Draft / Design Spec
> **Scope**: Runtime audio engine (`Ghost.Engine`), AssetForge baking pipeline (`Ghost.AssetForge.Core`), Editor & Play Mode integration (`Ghost.Editor.Core`, `Ghost.Studio`)
> **Backend**: [Ghost.FMOD](file:///f:/csharp/GhostEngine/src/ThirdParty/Ghost.FMOD) (FMOD Core API in Phase 1; optional FMOD Studio `.bank` support in Phase 4)

---

## 1. Goals & Design Principles

1. **Zero Main-Thread Hitching**: Opening, decoding, streaming, and releasing audio files—including multi-minute music tracks—must never stall the frame loop. No synchronous disk read or full-file decode happens on the main thread during `Load`, `Play`, `Stop`, or `Unload`.
2. **Engine-Owned Public API**: `using Ghost.FMOD;` is strictly confined to `internal` types under `src/Runtime/Ghost.Engine/Audio/Backend/`. Public engine code, game projects, and editor UI never depend on FMOD types or handles directly.
3. **Matches GhostEngine Patterns**: Follows the same service + ECS + AssetManager + Baker architecture used by `PhysicsService`, `AnimationService`, `PhysicsSystemGroup`, `AssetEntry`, and `BakerRegistry`.
4. **NativeAOT & Zero-GC Steady State**: All ECS components are `unmanaged` sequential value types. All native callbacks (`setFileSystem`, channel end callbacks) use `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` or static pinned delegates. Per-frame `AudioUpdateSystem` performs zero heap allocations in steady state.
5. **First-Class Editor Workflow**: One-click audio clip preview in Project Browser, inspector import settings (Load Mode / Bus / Compression), viewport 3D gizmos for `AudioSource` and `AudioListener`, live hot-reload in Editor and out-of-process Play Mode, and automatic muting of editor preview audio when Play Mode runs.

### Non-Goals (Phase 1)

- FMOD Studio `.bank` authoring / event parameters (reserved as an additive Phase 4 extension).
- Custom DSP graph editor inside `Ghost.Studio`.
- Acoustic ray-traced occlusion/diffraction (a hook point is included on `AudioSource` for later raycast-based low-pass/volume attenuation using `PhysicsService`).

---

## 2. Architecture Overview

```mermaid
flowchart TD
    subgraph Game ["Game / Gameplay Layer"]
        ECS["ECS Entities (LocalToWorld, AudioSource, AudioListener)"]
        AS["AudioService (Engine & World Service)"]
        VH["Handle<AudioVoice>"]
        ECS --> AS
        AS --> VH
    end

    subgraph Systems ["AudioSystemGroup (registered after TransformSystemGroup)"]
        CLEAN["AudioCleanupSystem"]
        SRC["AudioSourceSystem"]
        LST["AudioListenerSystem"]
        UPD["AudioUpdateSystem (FMOD Update + Async Queue)"]
        CLEAN --> SRC --> LST --> UPD
    end

    subgraph Streaming ["Asset Streaming Layer"]
        AM["AssetManager / AudioAssetEntry"]
        CP["IContentProvider / IAsyncPageReader"]
        AM --> CP
    end

    subgraph Backend ["Internal Backend (sole location of using Ghost.FMOD)"]
        FMODB["FmodAudioBackend"]
        VFS["FmodPackFileSystem (static callbacks)"]
        POOL["VoiceSlotPool (Generation-Checked)"]
        FMODB --- VFS
        FMODB --- POOL
    end

    subgraph Native ["Native Layer"]
        DLL["Ghost.FMOD / fmod.dll (Mixer Thread + Stream Thread + Async Thread)"]
    end

    AS --> FMODB
    UPD --> AS
    SRC --> AS
    LST --> AS
    CLEAN --> AS
    AM --> FMODB
    VFS <-->|"Byte-range reads"| CP
    FMODB --> DLL
```

### Planned Directory Layout

| Layer | Path | Visibility |
| --- | --- | --- |
| Existing native bindings | `src/ThirdParty/Ghost.FMOD/` | `Ghost.FMOD` |
| Public service, config, handles, enums | `src/Runtime/Ghost.Engine/Audio/` | `public` (zero `Ghost.FMOD` refs) |
| Internal FMOD backend & VFS callbacks | `src/Runtime/Ghost.Engine/Audio/Backend/` | `internal` (sole `using Ghost.FMOD;`) |
| Audio asset entry | `src/Runtime/Ghost.Engine/Streaming/AudioAssetEntry.cs` | `internal` |
| ECS components | `src/Runtime/Ghost.Engine/Components/Audio*.cs` | `public` |
| ECS systems & group | `src/Runtime/Ghost.Engine/Systems/Audio*.cs` | `public` |
| Asset baker & settings | `src/Editor/Ghost.AssetForge.Core/Bakers/AudioBaker.cs` | `public` |
| Editor preview & gizmos | `src/Editor/Ghost.Editor.Core/Audio/`, `Gizmos/AudioGizmoDrawers.cs` | `public` |
| Studio UI panels | `src/Editor/Ghost.Studio/Panels/` (Project Browser preview, Inspector, toolbar mute) | `internal` / `public` |

---

## 3. Enabling Audio & Configuration

Follow the exact same opt-in pattern as `PhysicsConfig` in [EngineCore.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/EngineCore.cs):

```csharp
public void SetupDefaultSystemGroups(World world, bool includeStaticTransforms = false, PhysicsConfig? physicsConfig = null, AudioConfig? audioConfig = null)
```

When `audioConfig` is provided (or `AudioConfig.Default` is enabled by default in `EngineCore` while individual worlds register with it):
1. `EngineCore` owns a single `AudioService` (wrapping the single FMOD `System`) and disposes it after worlds stop/unregister.
2. `SetupDefaultSystemGroups` registers `AudioService` as a world service and inserts `AudioSystemGroup` **after** `TransformSystemGroup` so `LocalToWorld` is already finalized before listener and source 3D positions are pushed to FMOD.

### `AudioConfig`

```csharp
public struct AudioConfig
{
    public int maxChannels;            // Virtual voices managed by FMOD (default: 512)
    public int maxRealChannels;        // Simultaneous hardware-mixed voices (default: 32)
    public int streamBufferSizeBytes;  // Default decode buffer per streaming sound (default: 64 * 1024)
    public long sampleCacheBudgetBytes; // LRU budget for lazy AssetRef<AudioClip> samples (default: 64 MB)
    public float sampleIdleTtlSeconds;  // Idle TTL before evicting lazy Sample/CompressedSample (default: 20.0f)
    public float streamIdleTtlSeconds;  // Idle TTL before evicting lazy Stream handles (default: 5.0f)
    public bool rightHanded;           // Passes INITFLAGS._3D_RIGHTHANDED (default: false — GhostEngine is left-handed)
    public float dopplerScale;         // Default: 1.0f
    public float distanceFactor;       // Units per meter (default: 1.0f)
    public float rolloffScale;         // Default: 1.0f
    public bool enableMasterLimiter;   // Attaches DSP_TYPE.LIMITER on Master bus to prevent clipping (default: true)
    public bool enableLiveUpdate;      // Reserved for Phase 4 FMOD Studio profiler/live update (default: false)

    public static AudioConfig Default => new()
    {
        maxChannels = 512,
        maxRealChannels = 32,
        streamBufferSizeBytes = 64 * 1024,
        sampleCacheBudgetBytes = 64L * 1024L * 1024L,
        sampleIdleTtlSeconds = 20.0f,
        streamIdleTtlSeconds = 5.0f,
        rightHanded = false,
        dopplerScale = 1.0f,
        distanceFactor = 1.0f,
        rolloffScale = 1.0f,
        enableMasterLimiter = true,
        enableLiveUpdate = false,
    };
}
```

> **Coordinate Handedness**: FMOD defaults to **left-handed** coordinates (`+X` right, `+Y` up, `+Z` forward), which matches GhostEngine's `CreateLookAtMatrix` and `CreatePerspectiveReversedZ` basis directly (`rightHanded = false`). Set `rightHanded = true` only if a custom app uses right-handed coordinates (`INITFLAGS._3D_RIGHTHANDED`).

---

## 4. Public Runtime API

### 4.1 Core Types & Enums

```csharp
public enum AudioBus : byte
{
    Master = 0,
    Music = 1,
    SFX = 2,
    UI = 3,
    Ambience = 4,
    Voice = 5,
}

public enum AudioLoadMode : byte
{
    /// <summary>Short, frequent SFX decoded into RAM on a background thread. Zero trigger latency.</summary>
    Sample = 0,
    /// <summary>Medium SFX kept compressed in RAM and decoded on demand while playing.</summary>
    CompressedSample = 1,
    /// <summary>Long music, ambience, or VO streamed from disk/pack in small ring buffers.</summary>
    Stream = 2,
}

public enum AudioSpatialMode : byte
{
    /// <summary>2D / non-spatialized (UI, music, stereo narrator).</summary>
    NonSpatial = 0,
    /// <summary>3D positional audio attenuated between minDistance and maxDistance.</summary>
    Spatial3D = 1,
}

public enum AudioRolloffMode : byte
{
    Inverse = 0,
    Linear = 1,
    LinearSquare = 2,
}

public enum AudioVoiceState : byte
{
    Invalid = 0,
    PendingLoad = 1,  // Asset or FMOD non-blocking open is still running
    Playing = 2,
    Paused = 3,
    Stopped = 4,
}
```

### 4.2 `Handle<AudioVoice>`, `Handle<AudioClip>` & `AssetRef<AudioClip>`

GhostEngine already defines both reusable handle/reference types in [Handle.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/Handle.cs):

- **`Handle<AudioVoice>`**: Reuses `public readonly struct Handle<T>` (`ID`, `Generation`, `Invalid`, `IsValid`, `IsInvalid`, equality) with a lightweight tag struct `public readonly struct AudioVoice { }`. No custom `AudioVoiceHandle` type is needed.
- **`Handle<AudioClip>`** vs **`AssetRef<AudioClip>`**:

| Type | Use When | Lifetime & First-Play Behavior |
| --- | --- | --- |
| **`Handle<AudioClip>`** | Sound must play with **zero first-play latency** and belongs to the scene/prefab (UI clicks, player footsteps, weapon SFX, `AudioSource` components) | Matches `MeshInstance.mesh` and `Animator.clip`. Loaded eagerly via `AssetManager.ResolveAsset(...)` and kept resident until the owner releases it. Works with existing [ComponentNodeFactory.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Editor.Core/Sync/ComponentNodeFactory.cs#L195-L199) and [AssetPropertyNode.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Editor.Core/Sync/AssetPropertyNode.cs#L57-L68) as-is (only `typeof(AudioClip) => AssetType.Audio` is added to `ResolveAssetType`). |
| **`AssetRef<AudioClip>`** | You **do not** want the asset graph to hard-load it upfront (long music tracks, rare ambience, large VO/dialogue banks) | Pure GUID wrapper created via `AssetManager.ResolveAssetID(...)` (no entry, no ref-count bump, no dependency load). On `Play` / `Preload`, `AudioService` resolves it into its internal **`AudioClipCache`** (ref-count + idle TTL + LRU byte budget — see Section 5.1) so repeated plays never thrash. |

### 4.3 `AudioPlayDesc`

```csharp
public struct AudioPlayDesc
{
    public AudioBus bus;
    public AudioSpatialMode spatialMode;
    public AudioRolloffMode rolloffMode;
    public float volume;
    public float pitch;
    public float minDistance;
    public float maxDistance;
    public float fadeInSeconds;
    public float startTimeSeconds;
    public bool loop;
    public bool startPaused;
    public int priority; // 0 = highest, 256 = lowest
    public float3 position;
    public float3 velocity;

    public static AudioPlayDesc Default => new()
    {
        bus = AudioBus.SFX,
        spatialMode = AudioSpatialMode.NonSpatial,
        rolloffMode = AudioRolloffMode.Inverse,
        volume = 1.0f,
        pitch = 1.0f,
        minDistance = 1.0f,
        maxDistance = 50.0f,
        fadeInSeconds = 0.0f,
        startTimeSeconds = 0.0f,
        loop = false,
        startPaused = false,
        priority = 128,
        position = float3.zero,
        velocity = float3.zero,
    };

    public static AudioPlayDesc Default3D(float3 position, float minDistance = 1.0f, float maxDistance = 50.0f) => new()
    {
        bus = AudioBus.SFX,
        spatialMode = AudioSpatialMode.Spatial3D,
        rolloffMode = AudioRolloffMode.Inverse,
        volume = 1.0f,
        pitch = 1.0f,
        minDistance = minDistance,
        maxDistance = maxDistance,
        priority = 128,
        position = position,
    };
}
```

### 4.4 `AudioService`

```csharp
public sealed class AudioService : IDisposable
{
    // Fire-and-forget convenience — eager resident clips (zero first-play delay)
    public Handle<AudioVoice> PlayOneShot(Handle<AudioClip> clip, float volume = 1.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f);
    public Handle<AudioVoice> PlayOneShotAt(Handle<AudioClip> clip, float3 position, float volume = 1.0f, float minDistance = 1.0f, float maxDistance = 50.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f);

    // Fire-and-forget convenience — lazy clips (resolved into AudioClipCache, never blocks)
    public Handle<AudioVoice> PlayOneShot(AssetRef<AudioClip> clip, float volume = 1.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f);
    public Handle<AudioVoice> PlayOneShotAt(AssetRef<AudioClip> clip, float3 position, float volume = 1.0f, float minDistance = 1.0f, float maxDistance = 50.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f);

    // Controlled playback
    public Handle<AudioVoice> Play(Handle<AudioClip> clip, in AudioPlayDesc desc);
    public Handle<AudioVoice> Play(AssetRef<AudioClip> clip, in AudioPlayDesc desc);
    public void Stop(Handle<AudioVoice> handle, float fadeOutSeconds = 0.0f);
    public void StopAll(float fadeOutSeconds = 0.0f);
    public void StopBus(AudioBus bus, float fadeOutSeconds = 0.0f);

    // Voice control (safe no-op if handle is stale or stopped)
    public AudioVoiceState GetVoiceState(Handle<AudioVoice> handle);
    public bool IsPlaying(Handle<AudioVoice> handle);
    public void SetPaused(Handle<AudioVoice> handle, bool paused);
    public void SetVolume(Handle<AudioVoice> handle, float volume);
    public void SetPitch(Handle<AudioVoice> handle, float pitch);
    public void SetTransform(Handle<AudioVoice> handle, float3 position, float3 velocity = default);
    public void SetLooping(Handle<AudioVoice> handle, bool loop);
    public void SetPlaybackTime(Handle<AudioVoice> handle, float seconds);
    public float GetPlaybackTime(Handle<AudioVoice> handle);
    public bool TryGetClipLength(Handle<AudioClip> clip, out float seconds);
    public bool TryGetClipLength(AssetRef<AudioClip> clip, out float seconds);

    // Bus control
    public void SetBusVolume(AudioBus bus, float volume);
    public float GetBusVolume(AudioBus bus);
    public void SetBusMuted(AudioBus bus, bool muted);
    public bool IsBusMuted(AudioBus bus);
    public void SetBusPaused(AudioBus bus, bool paused);

    // Lightweight FMOD Core bus/voice DSP adjustments (bypassed when flat/cleared)
    public void SetBusEq(AudioBus bus, in AudioBusEq eq);
    public void ClearBusEq(AudioBus bus);
    public void SetBusLowPass(AudioBus bus, float cutoffHz, float resonance = 1.0f);
    public void ClearBusLowPass(AudioBus bus);
    public void SetVoiceLowPass(Handle<AudioVoice> handle, float cutoffHz, float resonance = 1.0f);
    public void ClearVoiceLowPass(Handle<AudioVoice> handle);

    // World/Editor focus & lazy clip cache lifecycle
    public void SetMasterMuted(bool muted);
    public bool IsMasterMuted { get; }
    public void Preload(AssetRef<AudioClip> clip);
    public void EvictUnusedClips();
    public void SetListenerTransform(float3 position, float3 forward, float3 up, float3 velocity = default);

    // Called once per frame by AudioUpdateSystem (or by Editor loop when no play session is active)
    public void Update(float deltaTime);
}
```

### 4.5 ECS Components

All components live in `src/Runtime/Ghost.Engine/Components/` and are `unmanaged` structs so they serialize cleanly and work with NativeAOT and the Inspector:

```csharp
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioListener : IComponentData
{
    public bool isActive;
    public int priority; // Higher wins if multiple active listeners exist

    public static AudioListener Default => new() { isActive = true, priority = 0 };
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioSource : IComponentData
{
    public Handle<AudioClip> clip;
    public AudioBus bus;
    public AudioSpatialMode spatialMode;
    public AudioRolloffMode rolloffMode;
    public byte flags; // PlayOnAwake = 1, Loop = 2, Mute = 4, StopOnDestroy = 8

    public float volume;
    public float pitch;
    public float minDistance;
    public float maxDistance;
    public int priority;

    public bool PlayOnAwake { readonly get => (flags & 1) != 0; set => flags = value ? (byte)(flags | 1) : (byte)(flags & ~1); }
    public bool Loop { readonly get => (flags & 2) != 0; set => flags = value ? (byte)(flags | 2) : (byte)(flags & ~2); }
    public bool Mute { readonly get => (flags & 4) != 0; set => flags = value ? (byte)(flags | 4) : (byte)(flags & ~4); }
    public bool StopOnDestroy { readonly get => (flags & 8) != 0; set => flags = value ? (byte)(flags | 8) : (byte)(flags & ~8); }

    public static AudioSource Default => new()
    {
        clip = Handle<AudioClip>.Invalid,
        bus = AudioBus.SFX,
        spatialMode = AudioSpatialMode.Spatial3D,
        rolloffMode = AudioRolloffMode.Inverse,
        flags = 1 | 8, // PlayOnAwake | StopOnDestroy
        volume = 1.0f,
        pitch = 1.0f,
        minDistance = 1.0f,
        maxDistance = 50.0f,
        priority = 128,
    };
}

[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioSourceRef : IComponentData
{
    public Handle<AudioVoice> voice;
    public Handle<AudioClip> activeClip;
    public float3 lastPosition;
    public byte hasPlayedOnAwake;
}
```

> **Note**: `AudioSource.clip` uses `Handle<AudioClip>` to match `Animator.clip` and `MeshInstance.mesh`, so the existing `ComponentNodeFactory` and `AssetPropertyNode` render a drag-and-drop asset picker automatically (just add `typeof(AudioClip) => AssetType.Audio` to `AssetPropertyNode.ResolveAssetType`). For rare/huge clips that shouldn't load with the scene or prefab, hold `AssetRef<AudioClip>` and play them on demand through `AudioService` (backed by `AudioClipCache` below).

### 4.6 ECS Systems (`AudioSystemGroup`)

Added via `world.SystemManager.AddSystem(new AudioSystemGroup())` **after** `TransformSystemGroup` in `EngineCore.SetupDefaultSystemGroups` (`parallelize: false`). Group execution order is strictly determined by insertion order in `SystemManager`; `[UpdateAfter<T>]` / `[UpdateBefore<T>]` are only used to sort systems *inside* `AudioSystemGroup`:

1. **`AudioCleanupSystem`**: Stops and releases voices for entities whose `AudioSource` was removed or destroyed (when `StopOnDestroy` is set).
2. **`AudioSourceSystem`**:
   - Attaches `AudioSourceRef` to new `AudioSource` entities.
   - Starts playback automatically if `PlayOnAwake` is set and `!hasPlayedOnAwake`.
   - Detects `clip` changes (hot-swap/editor edits) and transitions cleanly.
   - Pushes `LocalToWorld` position and derived velocity (`(pos - lastPos) / dt`) plus updated volume/pitch/mute/distance only when changed (`HasChanged<AudioSource>` / `HasChanged<LocalToWorld>`).
3. **`AudioListenerSystem`**: Selects the highest-priority active `AudioListener` (falling back to the primary `Camera` if present or explicit editor camera in Edit Mode) and updates FMOD's 3D listener transform and velocity.
4. **`AudioUpdateSystem`**:
   - Polls pending `NONBLOCKING` sound opens (`getOpenState`) and starts queued voices once `OPENSTATE.READY`.
   - Advances active fade-in/fade-out ramps and releases completed one-shot slots.
   - Calls `fmodSystem.update()` once per frame.
   - Processes deferred `sound.release()` queue for sounds that have finished opening and reached zero active voices.

### 4.7 Lightweight DSP Adjustments (Engine vs. FMOD Studio)

FMOD Core ships built-in DSPs in [fmod_dsp.cs](file:///f:/csharp/GhostEngine/src/ThirdParty/Ghost.FMOD/Core/fmod_dsp.cs) (`THREE_EQ`, `LOWPASS`, `LOWPASS_SIMPLE`, `LIMITER`, `COMPRESSOR`, `SFXREVERB`), so common gameplay and accessibility adjustments are supported directly without building a DAW inside `Ghost.Studio`:

```csharp
public struct AudioBusEq
{
    public float lowGainDb;       // -80 to +10 dB (default: 0)
    public float midGainDb;       // -80 to +10 dB (default: 0)
    public float highGainDb;      // -80 to +10 dB (default: 0)
    public float lowCrossoverHz;  // Default: 400 Hz
    public float highCrossoverHz; // Default: 4000 Hz

    public static AudioBusEq Flat => new()
    {
        lowGainDb = 0.0f,
        midGainDb = 0.0f,
        highGainDb = 0.0f,
        lowCrossoverHz = 400.0f,
        highCrossoverHz = 4000.0f,
    };
}
```

- **Default `Master` limiter** (`DSP_TYPE.LIMITER`, controlled by `AudioConfig.enableMasterLimiter`): prevents clipping when multiple loud SFX stack.
- **Per-bus 3-band EQ** (`DSP_TYPE.THREE_EQ`): supports user audio/accessibility presets (e.g., bass cut, voice clarity) and simple tonal tweaks.
- **Per-bus / per-voice low-pass filter** (`DSP_TYPE.LOWPASS` / `LOWPASS_SIMPLE`): handles pause-menu muffling, underwater effects, concussions, and future `PhysicsService` occlusion.
- **Zero idle overhead**: DSPs are lazily attached on first non-default call and bypassed when cleared or flat (`ClearBusEq` / `ClearBusLowPass` / `ClearVoiceLowPass`).
- **Scope boundary**: Multi-band parametric EQ automation, sidechain ducking curves, send/return reverb buses, snapshots, and dynamic music transitions are intentionally left to **FMOD Studio** (Phase 4) rather than rebuilt in `Ghost.Studio`.

---

## 5. Non-Blocking Streaming & Zero-Lag Design

Why games hitch in Unity when "Load In Background" is disabled:
- Synchronous disk reads and full-file OGG/MP3 decoding happen on the main thread during `Load` or first `Play`.
- Long clips configured as "Decompress On Load" allocate tens/hundreds of MB of raw PCM before playback can begin.

### How GhostEngine + FMOD Eliminates That Entirely

| Stage | Rule | Implementation |
| --- | --- | --- |
| **Sound creation** | Always pass `MODE.NONBLOCKING` | `createSound` / `createStream` returns immediately while FMOD opens & decodes on its own background thread. |
| **Short SFX** | `AudioLoadMode.Sample` → `MODE.CREATESAMPLE \| MODE.NONBLOCKING` | Decoded once into PCM in RAM on FMOD's async thread (or loaded via `JobScheduler`). Instant zero-latency retriggering afterward. |
| **Medium SFX** | `AudioLoadMode.CompressedSample` → `MODE.CREATECOMPRESSEDSAMPLE \| MODE.NONBLOCKING` | Compressed payload stays in RAM; FMOD decodes on the mixer thread while playing. Low memory footprint for semi-frequent voices. |
| **Long audio (Music, VO, Ambience)** | `AudioLoadMode.Stream` → `MODE.CREATESTREAM \| MODE.NONBLOCKING` | FMOD allocates only a fixed ring buffer (`streamBufferSizeBytes`, default 64 KB) and reads/decodes chunks on its dedicated stream thread. A 1-hour FLAC/OGG costs ~64 KB RAM and 0 ms hitch. |
| **Playing before load finishes** | Never stall waiting for `READY` | If `Play(...)` is called while the `AudioAssetEntry` or FMOD `Sound` is still opening, `AudioService` allocates a `VoiceSlot` in `AudioVoiceState.PendingLoad` and pushes a small pending request struct. As soon as `getOpenState == OPENSTATE.READY`, `AudioUpdateSystem` starts the channel immediately with the latest volume/transform/fade settings (or cancels it cleanly if `Stop()` was called first). |
| **Packed asset (`GSPK`) streaming** | Stream byte ranges via `setFileSystem` | `AudioBaker` sets `CacheFileFlags.SkipPackCompression` (already defined in [AssetHeader.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/AssetHeader.cs#L186-L190)) so compressed audio is stored directly without an outer LZ4 wrapper. `AudioAssetEntry` receives `AssetPayload.BackingFileId` and `BackingFileOffset` (already on [AssetPayload.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/AssetPayload.cs#L11-L18)), registers a small virtual file key with `FmodPackFileSystem`, and FMOD's stream thread calls static `FILE_OPEN/READ/SEEK/CLOSE` callbacks backed by `IAsyncPageReader.Read(...)`. |
| **Unloading / Releasing** | Never call `sound.release()` mid-open | If a sound is still in `OPENSTATE.LOADING`, move it to a `_deferredReleaseQueue`. `AudioUpdateSystem` polls and calls `release()` only once it reaches a terminal open state (`READY` or `ERROR`) and has zero active voices. |
| **Hot-reload** | Seamless replacement | Same `AssetEntry.ReplaceFrom` pattern used by [AnimationClipAssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/AnimationClipAssetEntry.cs): open the staging `Sound` with `NONBLOCKING`, swap once `READY`, defer release of the old `Sound`. Active looping `AudioSource` entities smoothly restart or crossfade onto the new sound. |

### 5.1 `AudioClipCache` (Lifetime & Eviction for Lazy `AssetRef<AudioClip>`)

Because [AssetManager.TryUnloadIfZero](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/AssetManager.cs#L258-L270) removes an `AssetEntry` **immediately** when `RefCount` hits `0` (with no built-in grace period or LRU cache), releasing a lazily loaded `AssetRef<AudioClip>` the instant a voice stops would thrash disk and decoding on repeated SFX.

`AudioService` therefore owns an internal `AudioClipCache` keyed by `Guid` exclusively for clips resolved through `AssetRef<AudioClip>` (clips passed as `Handle<AudioClip>` are already pinned by their owner):

1. **Cache Hit (`O(1)`)**: `Play(AssetRef<AudioClip>)` finds an existing entry, increments `activeVoiceCount`, updates `lastUsedTime`, and starts playback immediately with zero reload or decode.
2. **Cache Miss**: Calls `assetManager.TryResolveAsset(clip.ID, out var entry)` once (non-blocking), retains the `IAssetEntry` reference inside the cache record, sets `activeVoiceCount = 1`, and queues the voice in `AudioVoiceState.PendingLoad` until `OPENSTATE.READY`.
3. **Voice Finish**: Decrements `activeVoiceCount` and refreshes `lastUsedTime` — **does not** call `entry.Release()`.
4. **Bounded Eviction** (ticked cheaply inside `AudioUpdateSystem` or on `EvictUnusedClips()`):
   - Never evicts entries with `activeVoiceCount > 0`.
   - `Sample` / `CompressedSample`: evicted when idle past `AudioConfig.sampleIdleTtlSeconds` (default 20 s) **or** via LRU when resident lazy sample bytes exceed `AudioConfig.sampleCacheBudgetBytes` (default 64 MB).
   - `Stream`: evicted when idle past `AudioConfig.streamIdleTtlSeconds` (default 5 s) so open file handles and decode ring buffers stay bounded.
   - Evicting calls `entry.Release()`, which triggers the deferred `sound.release()` path once FMOD is no longer loading the sound.

### 5.2 Binary Asset Format (`GAUD`)

Store a small 64-byte header (matching `GTEX` / `SHDR` in [AssetHeader.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Core/AssetHeader.cs)):

```csharp
[StructLayout(LayoutKind.Sequential, Size = 64)]
public struct AudioContentHeader()
{
    public const uint MAGIC = 0x44554147; // "GAUD"
    public const uint VERSION = 1;

    public uint magic = MAGIC;
    public uint version = VERSION;
    public AudioLoadMode loadMode;
    public AudioBus defaultBus;
    public byte channels;
    public byte bitDepth;
    public uint sampleRate;
    public float durationSeconds;
    public long dataOffset; // Offset from start of asset payload to audio bytes
    public long dataSize;   // Size of encoded audio bytes
    public uint loopStartSamples;
    public uint loopEndSamples;
}
```

> **Note on `AudioBaker` encoding**: In Phase 1, `AudioBaker` copies `.wav`, `.ogg`, `.flac`, and `.mp3` payloads directly behind `AudioContentHeader` (zero re-encoding quality loss, fast bake) with `CacheFileFlags.SkipPackCompression` for `Stream` assets (and optional `SkipPackCompression` for already-compressed `.ogg`/`.mp3`/`.flac`). In Phase 2+, optionally add FSB/FADPCM or Opus transcoding in `AudioBaker` for smaller builds and lower mobile/console CPU decode cost.

---

## 6. Simple Usage Demo

### 6.1 Scene Setup: Eager `Handle<AudioClip>` on `AudioSource`

Matches `PhysicsTestScene.cs` and `AnimationTestScene.cs` (`assetManager.ResolveAsset("Folder/Name")` + `ReadAssetData(ref handle)` — loaded with the scene, zero first-play delay):

```csharp
// Resolve clips owned by the scene (keep the IAssetEntry references to release on scene unload).
var campfireAsset = assetManager.ResolveAsset("Audio/campfire_loop");
var campfireClip = Handle<AudioClip>.Invalid;
campfireAsset.ReadAssetData(ref campfireClip);

// Camera entity receives the active listener.
em.AddComponent(cameraEntity, AudioListener.Default);

// Campfire entity (3D positional loop driven by its LocalToWorld transform).
var campfire = em.CreateEntity();
em.AddComponent(campfire, new LocalTransform { position = new float3(4.0f, 0.5f, -2.0f), rotation = quaternion.identity, scale = 1.0f });
em.AddComponent(campfire, new AudioSource
{
    clip = campfireClip,
    bus = AudioBus.Ambience,
    spatialMode = AudioSpatialMode.Spatial3D,
    rolloffMode = AudioRolloffMode.Inverse,
    volume = 0.8f,
    pitch = 1.0f,
    minDistance = 1.5f,
    maxDistance = 18.0f,
    PlayOnAwake = true,
    Loop = true,
    StopOnDestroy = true,
});
```

### 6.2 On-Demand Playback: Lazy `AssetRef<AudioClip>` & `Handle<AudioClip>` via `AudioService`

For lazy clips (long music, VO, rare SFX) that should **not** be pulled in upfront by the scene/asset graph, hold `AssetRef<AudioClip>` via `ResolveAssetID` (no load, no ref-count bump). `AudioService` caches them automatically in `AudioClipCache` after first play/preload. Keep clip references and voice handles on **components / entities / event data**, not on `SystemBase` classes:

```csharp
// Lazy GUID-only reference — nothing is loaded until Preload() or Play().
var bgmClip = new AssetRef<AudioClip>(assetManager.ResolveAssetID("Audio/bgm_forest"));

// Optional: warm the cache ahead of a cutscene/zone transition.
audio.Preload(bgmClip);

// Controlled streaming playback (returns Handle<AudioVoice> if caller needs fade/stop).
Handle<AudioVoice> voice = audio.Play(bgmClip, new AudioPlayDesc
{
    bus = AudioBus.Music,
    spatialMode = AudioSpatialMode.NonSpatial,
    volume = 0.5f,
    loop = true,
    fadeInSeconds = 2.0f,
});
audio.SetVolume(voice, 0.2f);
audio.Stop(voice, fadeOutSeconds: 0.5f);

// Spatialized one-shot triggered from a gameplay event (works with Handle<AudioClip> or AssetRef<AudioClip>).
audio.PlayOneShotAt(explosionClip, worldPos, volume: 0.9f, minDistance: 3.0f, maxDistance: 60.0f);

// Global bus control (e.g. pause menu).
audio.SetBusPaused(AudioBus.SFX, paused);
```

---

## 7. How It Works in the Editor (`Ghost.Studio`)

### 7.1 Asset Import & Project Browser

- **`AudioBaker`** registered via `[AssetBaker]` in [BakerRegistry.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Services/BakerRegistry.cs) claims `.wav`, `.ogg`, `.flac`, `.mp3`.
- **Smart auto-presets** in [ImportPresetDetector.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.AssetForge.Core/Services/ImportPresetDetector.cs):
  - Files with suffixes/folders like `music`, `bgm`, `amb`, `ambience`, `vo`, `dialog` — or files longer than a configurable threshold (e.g., 10 seconds) / larger than 1 MB — default to `AudioLoadMode.Stream`.
  - Short files default to `AudioLoadMode.Sample`.
  - Badge display in Project Browser (matching `Normal`, `sRGB`, `Mesh`, `Mat`): `Sample`, `Comp`, `Stream`.
- **`EditorAssetCatalog`** maps audio extensions to `AssetType.Audio`.
- **Quick Audition / Preview Player** (`EditorAudioPreviewService` in `Ghost.Editor.Core`, backed by the editor's `AudioService`):
  - Selecting an audio asset in the Project Browser shows an inline **Audio Preview bar** (Play/Pause, Stop, Loop toggle, scrub bar with `current / total` duration, volume slider, codec/channel/sample-rate/size metadata, and optional waveform thumbnail computed lazily on a background task).
  - Double-clicking or clicking the play button on a tile auditions it immediately in 2D via `MODE.CREATESTREAM | MODE.NONBLOCKING` (zero hitch even when scrubbing through long files).

### 7.2 Inspector UX

1. **Audio Asset Inspector** (when selecting an audio file in Project Browser):
   - `Load Mode` (`Sample` / `CompressedSample` / `Stream`) with a brief tooltip explaining RAM vs latency.
   - `Default Bus` (`SFX`, `Music`, `Ambience`, `UI`, `Voice`).
   - `Loop Region` (optional start/end sample or seconds for seamless music loops).
   - `Apply & Reimport` button (triggers incremental re-bake via `AssetForge`).
   - Embedded preview player + technical info (`48 kHz • Stereo • 2:34 • Stream`).
2. **`AudioSource` Component Inspector** (when selecting an entity):
   - `clip` (`Handle<AudioClip>`) rendered automatically via existing `AssetPropertyNode` drag-and-drop picker filtered to `AssetType.Audio` (just add `typeof(AudioClip) => AssetType.Audio` in `AssetPropertyNode.ResolveAssetType`).
   - `Preview` / `Stop` button right in the component header so designers can audition the exact `volume`, `pitch`, and `loop` settings without entering Play Mode.
   - Collapsible 3D settings (`minDistance`, `maxDistance`, `rolloffMode`) shown only when `spatialMode == Spatial3D`.

### 7.3 Scene Viewport Gizmos

Add `GizmoCategories.AUDIO = "Audio"` in [GizmoCategories.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Editor.Core/Gizmos/GizmoCategories.cs) and built-in drawers in `BuiltInGizmoDrawers.cs` following the exact `EntityGizmoDrawer<T>` pattern:

- **`AudioSourceGizmoDrawer`**:
  - Draws a speaker icon (`EditorIcons.AUDIO_SOURCE`) at `localToWorld.c3.xyz` (always clickable for entity picking via `canvas.DrawIcon`).
  - When selected and `spatialMode == Spatial3D`, draws two concentric wireframe spheres: solid/bright inner sphere for `minDistance` and dimmer dashed/subtle outer sphere for `maxDistance`.
- **`AudioListenerGizmoDrawer`**:
  - Draws a small listener/headphones icon when not already occluded by the `Camera` icon.

### 7.4 Edit Mode vs. Out-of-Process Play Mode

Because [PlayModeService.cs](file:///f:/csharp/GhostEngine/src/Editor/Ghost.Editor.Core/Services/PlayModeService.cs) launches the game in a **separate child process** connected over a Named Pipe (`PlayModePipeCodec`):

| State | Editor `AudioService` | Child Game `AudioService` |
| --- | --- | --- |
| **Edit Mode** | Active for Project Browser clip auditioning, `AudioSource` preview button, and optional spatial preview using the `EditorCamera` as listener. | Not running. |
| **Entering Play Mode** (`PlayModeState.Building` → `Running`) | Automatically calls `StopAll()` on preview voices and suspends Edit Mode auditioning so two processes never overlap. | Initializes its own FMOD `System` and drives `AudioSystemGroup` normally. |
| **Asset Reimported During Play** | Sends existing `PlayModeMessageType.AssetReimported` ([PlayModePipeCodec.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/PlayMode/PlayModePipeCodec.cs#L15)) over the pipe after re-bake. | `AssetManager` triggers `AudioAssetEntry.ReplaceFrom`, opening the new sound with `NONBLOCKING` and hot-swapping cleanly. |
| **Viewport Toolbar Toggle** | A compact **Mute** toggle button lets designers silence editor preview audio independently of OS volume. | Unaffected (controlled by the game's own `Master` bus). |
| **Exiting Play Mode** (`PlayModeState.Stopped`) | Resumes normal Edit Mode auditioning. | Disposes `AudioService` cleanly on shutdown before process exit. |

### 7.5 Editor-Side Spatial Audition (Optional Quality-of-Life)

When auditioning a scene in Edit Mode (e.g., clicking `Preview` on an `AudioSource` with `Spatial3D`):
- If the editor's "Spatial Preview" toggle is enabled, `EditorAudioPreviewService` tracks the `EditorCamera` transform as the temporary FMOD listener so moving around the viewport lets designers check `minDistance` / `maxDistance` falloff live.
- If disabled, the preview plays cleanly in 2D regardless of camera distance.

---

## 8. Phased Implementation Plan

1. **Phase 1 — Runtime Core (No Editor UI changes yet)**
   - Add `AudioConfig`, `AudioBus`, `AudioBusEq`, `AudioLoadMode`, `AudioVoice` (used via `Handle<AudioVoice>`), `AudioClip` (used via `Handle<AudioClip>` / `AssetRef<AudioClip>`), `AudioPlayDesc`, `AudioService`.
   - Implement `internal` `FmodAudioBackend` (including optional `Master` `DSP_TYPE.LIMITER` and lazy/bypassed `THREE_EQ` + `LOWPASS` DSPs), `VoiceSlotPool`, `AudioClipCache` (ref-count + idle TTL + LRU byte budget for lazy `AssetRef<AudioClip>`), `FmodPackFileSystem` (static callbacks over `IAsyncPageReader`).
   - Add `AudioContentHeader` and `AudioAssetEntry` (replacing the `NotImplementedException` in [AssetEntry.cs](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Streaming/AssetEntry.cs#L39)).
   - Add `AudioListener`, `AudioSource`, `AudioSourceRef` components and `AudioSystemGroup`.
   - Wire `AudioService` into `EngineCore` (`SetupDefaultSystemGroups`, `Start`, `Dispose`).
2. **Phase 2 — AssetForge Baking & Streaming**
   - Implement `AudioBaker` and `AudioBakeSettings` (auto-discovered by `BakerRegistry`).
   - Add duration/filename-based `AudioLoadMode` presets in `ImportPresetDetector`.
   - Set `CacheFileFlags.SkipPackCompression` for streamed/pre-compressed audio packs and verify zero-hitch streaming from `GSPK` in `TestGame` (including `PublishAot=true`).
3. **Phase 3 — Editor Integration (`Ghost.Studio`)**
   - Map audio extensions in `EditorAssetCatalog` and add `typeof(AudioClip) => AssetType.Audio` in `AssetPropertyNode.ResolveAssetType`.
   - Add `EditorAudioPreviewService`, Project Browser preview bar, Inspector asset/component preview, and toolbar mute button.
   - Add `GizmoCategories.AUDIO`, `AudioSourceGizmoDrawer`, and `AudioListenerGizmoDrawer`.
   - Hook `PlayModeService.StateChanged` to stop/suspend editor preview audio while Play Mode is running.
4. **Phase 4 — Future Extensions (Optional)**
   - FMOD Studio `.bank` loader, event instances, named parameters, snapshots, and Live Update.
   - Reverb zones (`AudioReverbZone` component) and physics-raycast occlusion hook.
   - `AudioBaker` transcoding to FSB/FADPCM or Opus for reduced build size and decode overhead.
