# GhostEngine Distribution Architecture (v0.1.0+)

> [!IMPORTANT]
> This document is the **single source of truth** for how GhostEngine is packaged, located on disk, referenced by user projects, and distributed — for both **Code-First** and **Editor-First** setups. Treat these decisions as locked unless a deliberate architectural RFC replaces this document.

---

## 1. Core Principles (Locked Invariants)

1. **Zero proprietary DLLs in git or default release zips.**
   - `nvtt*.dll`, `fmod.dll`, and `fmodstudio.dll` are never committed to git or bundled in the default `GhostEngine` / `Ghost.Studio` release archive.
   - Default out-of-the-box stack is 100% permissive: **`BCnEncoder.Net`** (MIT) for texture compression and **`miniaudio`** (MIT-0) for audio.
2. **One SDK entry point (`Ghost.Sdk.props` / `Ghost.Sdk.targets`) for every workflow.**
   - User `.csproj` files never hardcode local engine paths or repeat engine `<ProjectReference>` lists.
   - A project declares only its `<GhostProjectRole>`: `Runtime`, `Editor`, or `Game`.
3. **Two distribution channels, zero project churn.**
   - **Binary Release Zip** (primary for game developers — no repo clone, no multi-minute engine build).
   - **Source Checkout** (primary for engine developers & custom `#if` macros — Unreal-from-GitHub model).
   - Both channels work with the **exact same user `.csproj` files**.
4. **Fixed preset matrix (no N × M macro builds).**
   - Binary releases ship **3 sets total**: `Studio/Editor` (`Release_Editor`), `Runtime/Debug`, and `Runtime/Release`.
   - Any custom combination of `#if` flags (`GHOST_ENABLE_PROFILING`, `MHP_ENABLE_MIMALLOC`, `MHP_FASTMATH`, etc.) uses Source mode.
5. **One project per Studio process; relaunch-on-reload for v1.**
   - Shadow-copied assembly loading (`obj/StudioShadow/`), never locking `bin/`.

---

## 2. Engine Location Resolution

Applies identically to **Code-First** and **Editor-First**, in both **Binary** and **Source** modes:

```mermaid
flowchart TD
    A["Project build starts"] --> B{"-p:GhostEngineRoot passed?"}
    B -- Yes --> R["Use CLI GhostEngineRoot"]
    B -- No --> C{"GHOST_ENGINE_ROOT env var set?"}
    C -- Yes --> R
    C -- No --> D{".ghostengine.local.props exists?"}
    D -- Yes --> R
    D -- No --> E{"engines.json matches Project.EngineVersion?"}
    E -- Yes --> R
    E -- No --> F["Fail with clear setup error"]
    R --> G{"src/Runtime/Ghost.Engine/Ghost.Engine.csproj exists?"}
    G -- Yes --> M1["GhostEngineMode = Source"]
    G -- No --> M2["GhostEngineMode = Binary"]
```

- **`.ghostengine.local.props`** lives in the project root, is **gitignored**, and is written/refreshed automatically by `Ghost.Studio` on Create/Open.
- **`%LOCALAPPDATA%\GhostEngine\engines.json`** maps engine version/id (e.g. `"0.1.0"`, `"dev"`) to a local install folder or source checkout root. Every `Ghost.Studio.exe` registers itself on launch.
- **`Directory.Build.props` & `Directory.Build.targets`** at the project root are committed to git and contain **zero machine-specific paths**.

---

## 3. Binary Release Zip Layout (`GhostEngine-0.1.0-win-x64.zip`)

One self-contained archive serves **both** Editor-First and Code-First users:

```text
GhostEngine-0.1.0-win-x64/
├── engine.json                          # { "version": "0.1.0", "mode": "binary", "rid": "win-x64" }
├── Studio/
│   ├── Ghost.Studio.exe                 # Editor app (Release_Editor)
│   ├── Ghost.Studio.SDK.dll             # + XML docs
│   ├── Ghost.Editor.Core.dll
│   ├── Ghost.AssetForge.Core.dll
│   ├── Ghost.Engine.dll                 # (GHOST_EDITOR build — ABI-matched to running Studio)
│   └── BuiltInAssets/
├── Tools/
│   ├── Ghost.AssetForge.CLI.exe         # Asset baker CLI (uses BCnEncoder.Net by default)
│   └── Ghost.ShaderTool.exe             # HLSL struct/metadata tool
├── SDK/
│   ├── Ghost.Sdk.props
│   ├── Ghost.Sdk.targets
│   ├── GhostEngine.targets
│   ├── Analyzers/
│   │   ├── Ghost.Generator.dll          # Roslyn source generator
│   │   └── Misaki.HighPerformance.Analyzer.dll
│   ├── Assets/                          # Engine built-in source assets (shaders, cube, etc.)
│   ├── Runtime/
│   │   ├── Debug/                       # Non-editor Debug DLLs + bundled deps + XML + PDB + native/
│   │   └── Release/                     # Non-editor Release DLLs + bundled deps + XML + PDB + native/
│   └── Optional/                        # Permissive managed wrappers ONLY (no proprietary DLLs)
│       ├── Ghost.AssetForge.Nvtt.dll    # Loaded when project selects NVTT3 and user configures NVTT3 SDK path
│       └── Ghost.Engine.Audio.Fmod.dll  # Referenced when project selects FMOD and user configures FMOD SDK path
└── Templates/
    ├── EditorProject/
    └── CodeFirstProject/
```

Third-party managed dependencies (`Avalonia`, `TKCode.Arc`, `ppy.SDL3-CS`, `K4os.Compression.LZ4.Streams`, `BCnEncoder.Net`, `Misaki.HighPerformance.*`, etc.) are **bundled directly** inside `Studio/` and `SDK/Runtime/<cfg>/` so user projects never hit version mismatches and work fully offline.

---

## 4. Workflow A: Editor-First Setup

### User Project Structure
```text
MyGame/
├── MyGame.ghostproj                     # EngineVersion, DefaultScene, RuntimeCsprojPath, EditorCsprojPath, EnableFmod, LaunchProfileType
├── Directory.Build.props                # Committed, zero absolute paths
├── Directory.Build.targets              # Committed, zero absolute paths
├── .ghostengine.local.props             # Gitignored, written by Ghost.Studio
├── .gitignore
├── Assets/                              # Source assets, .gscene, shaders
├── Runtime/
│   └── MyGame.Runtime.csproj            # <GhostProjectRole>Runtime</GhostProjectRole>
└── Editor/
    └── MyGame.Editor.csproj             # <GhostProjectRole>Editor</GhostProjectRole> + ref Runtime
```

### Execution Matrix
| Action | Source Mode | Binary Mode |
|---|---|---|
| **Open in Studio** | Builds `Editor` against source `Ghost.Studio.SDK.csproj`, shadow-copies to `obj/StudioShadow/`, loads into non-collectible ALC sharing host assemblies with `Default`. | Builds `Editor` against `Studio/*.dll` (exact ABI match with running Studio), shadow-copies, loads identically. |
| **Bake assets** | Runs local `Ghost.AssetForge.CLI` (or in-process `AssetImportService`). | Runs `Tools/Ghost.AssetForge.CLI.exe` (or in-process `AssetImportService`). |
| **Play Mode** | Generates `obj/GhostPlayer/<Name>.Player.csproj` (`<GhostProjectRole>Game</GhostProjectRole>`), builds with `-c Debug -p:PublishAot=false`, shares `obj/AssetCache`. | Identical — references `SDK/Runtime/Debug/*.dll` + `SDK/Analyzers/`. |
| **Ship Game** | Generates `obj/GhostPlayer/<Name>.Player.csproj`, runs `dotnet publish -c Release -p:PublishAot=true`. | Identical — NativeAOT compiles `SDK/Runtime/Release/*.dll` directly to a standalone native exe. |

---

## 5. Workflow B: Code-First Setup

For developers who do not want `.ghostproj` or `Ghost.Studio` (or want full control like `TestGame`):

### User Project Structure
```text
MyCodeFirstGame/
├── MyCodeFirstGame.csproj               # OutputType=WinExe, PublishAot=true, <GhostProjectRole>Game</GhostProjectRole>
├── Directory.Build.props                # Committed, zero absolute paths
├── Directory.Build.targets              # Committed, zero absolute paths
├── .ghostengine.local.props             # Gitignored (or set GHOST_ENGINE_ROOT env var)
├── Program.cs                           # EngineRunner.Run<LaunchProfile>()
├── LaunchProfile.cs                     # Full control of EngineDesc, GraphicsDesc, AudioConfig, ContentProvider
└── Assets/
```

- **`<GhostProjectRole>Game</GhostProjectRole>`** provides `Ghost.Engine`, `Ghost.Graphics.D3D12`, `Ghost.Generator`, and `GhostEngine.targets` (`IsGameProject=true`, `GenerateShaderMetadata`, `BakeAndPackAssets`) — shared identically by standalone Code-First projects and generated `obj/GhostPlayer/` hosts.
- **Binary mode:** links against `SDK/Runtime/<cfg>/*.dll` and invokes `Tools/Ghost.ShaderTool.exe` and `Tools/Ghost.AssetForge.CLI.exe`.
- **Source mode:** uses `<ProjectReference>` to `src/Runtime/...`, allowing custom `#if` flags and step-into debugging.
- **Monorepo `TestGame`** stays unchanged (references sibling `..\..\Runtime\...` directly).
- Code-first projects can still be opened in `Ghost.Studio` for asset browsing/scene editing and Play Mode (builds `CsprojPath` directly, skips `PlayerHostProjectGenerator` and `ProjectAssemblyLoader`).

---

## 6. Optional Proprietary Backends (`NVTT3` & `FMOD`)

No manual DLL copy-pasting. Backend choice is **per-project** (stored in `.ghostproj` / `.csproj`), while proprietary SDK install paths are stored **once per machine** in `%LOCALAPPDATA%\GhostEngine\settings.json` (or `FMOD_SDK_DIR` / `NVTT_SDK_DIR` env vars):

```json
// %LOCALAPPDATA%\GhostEngine\settings.json (user-local)
{
  "FmodSdkPath": "C:\\Program Files (x86)\\FMOD SoundSystem\\FMOD Studio API Windows",
  "NvttSdkPath": "C:\\Program Files\\NVIDIA Corporation\\NVIDIA Texture Tools"
}
```

```json
// MyGame.ghostproj (per-project, committed to git — no machine paths!)
{
  "AudioBackend": "Miniaudio",
  "TextureCompressor": "BCnEncoder"
}
```

| Backend | Scope | Default (Zero Setup) | Editor-First UX | Code-First UX |
|---|---|---|---|---|
| **Audio** (`Miniaudio` \| `Fmod`) | Per-project runtime audio | `Miniaudio` (MIT-0, WAV/OGG/FLAC/MP3) | **Project Settings → Audio Backend** dropdown. Selecting `Fmod` checks `FmodSdkPath` (inline **Locate SDK...** button if missing). `PlayerHostProjectGenerator` + `Ghost.Sdk.targets` reference `Ghost.Engine.Audio.Fmod`, copy `fmod.dll`/`fmodstudio.dll` into `bin/` automatically at build time, and set `audioConfig.backendFactory = FmodAudio.CreateBackend`. Projects left on `Miniaudio` never touch `Ghost.FMOD`. | Set `<GhostAudioBackend>Fmod</GhostAudioBackend>` in `.csproj` + `FMOD_SDK_DIR` env var (or post-0.1.0 `PackageReference` to `Ghost.Engine.Audio.Fmod`), and assign `audioConfig.backendFactory = FmodAudio.CreateBackend` in `LaunchProfile.cs`. |
| **Texture Compressor** (`BCnEncoder` \| `Nvtt`) | Per-project offline baking (never in shipped games) | `BCnEncoder` (`BCnEncoder.Net`, MIT) | **Project Settings → Texture Compressor** dropdown. Selecting `Nvtt` checks `NvttSdkPath` (inline **Locate SDK...** button if missing). `Ghost.Studio` and `Ghost.AssetForge.CLI` load `SDK/Optional/Ghost.AssetForge.Nvtt.dll` and probe `nvtt.dll` directly from `NvttSdkPath` via `NativeLibrary.TryLoad` (no copying into engine folders). | Pass `--compressor nvtt` / `--nvtt-sdk <path>` to `Ghost.AssetForge.CLI` (or set `NVTT_SDK_DIR` / `<GhostTextureCompressor>Nvtt</GhostTextureCompressor>` in `.csproj`). |

Users who opt into FMOD are responsible for complying with FMOD's license (registration/attribution/tier) when shipping their game. Users never ship `nvtt.dll`.

---

## 7. Native Library Licensing Matrix

| Library | License | Shipped in Repo & Release Zip? |
|---|---|---|
| `miniaudio.dll` (+ `stb_vorbis.c`) | MIT-0 / Public Domain | **Yes** |
| `BCnEncoder.Net` | MIT | **Yes** (bundled) |
| `joltc.dll` | MIT | **Yes** |
| `ufbx.dll` | MIT | **Yes** |
| `meshoptimizer.dll` | MIT | **Yes** |
| `stbi.dll` | MIT / Public Domain | **Yes** |
| `dxcompiler.dll` / `dxil.dll` | LLVM / Microsoft redist | **Yes** (verify redist note in `THIRD_PARTY_NOTICES.md`) |
| `nvtt.dll` | Proprietary (NVIDIA) | **No** — BYO SDK |
| `fmod.dll` / `fmodstudio.dll` | Proprietary (Firelight) | **No** — BYO SDK |

---

## 8. Explicit Non-Goals for v0.1.0

- No NuGet package publishing (local or nuget.org).
- No custom desktop launcher app (`engines.json` + zip extraction is enough).
- No in-process hot-reload (relaunch Studio on C# rebuild).
- No multi-OS binary zips yet (`win-x64` only for v0.1.0; source stays cross-platform-ready).
- No N × M `#if` macro matrix (3 fixed binary sets + source mode for custom macros).

---

## 9. Implementation Roadmap

1. Add the `Binary` mode branch and optional `<GhostAudioBackend>` / `<GhostTextureCompressor>` switches (auto-copying `fmod*.dll` from `$(FmodSdkDir)` only when `Fmod` is selected) to `src/Ghost.Sdk.props` / `src/Ghost.Sdk.targets`.
2. Update `src/GhostEngine.targets` to resolve `Ghost.ShaderTool` and `Ghost.AssetForge.CLI` from `$(GhostEngineRoot)\Tools\` in Binary mode (falling back to local publish / PATH in Source mode).
3. Add user-local `%LOCALAPPDATA%\GhostEngine\settings.json` (`engines.json`, `FmodSdkPath`, `NvttSdkPath`) and **Project Settings** dropdowns (`Audio Backend`, `Texture Compressor`) with inline **Locate SDK...** pickers in `Ghost.Studio`.
4. Add per-project `AudioBackend` / `TextureCompressor` fields to `Project.cs`, direct `NvttSdkPath` loading in `Ghost.Studio` / `Ghost.AssetForge.CLI` (via `SDK/Optional/Ghost.AssetForge.Nvtt.dll`), and `FmodAudio.CreateBackend` wiring in `PlayerHostProjectGenerator.cs`.
5. Add `scripts/publish-release.ps1` producing `GhostEngine-<ver>-win-x64.zip` matching Section 3 (asserting no `nvtt*.dll` or `fmod*.dll` is present in the archive).

---

## 10. Locked Decisions (v0.1.0)

1. **Bundled third-party managed DLLs in Binary mode:** Ship all engine/editor managed dependencies directly inside `Studio/` and `SDK/Runtime/<cfg>/` (Roslyn analyzers in `SDK/Analyzers/`) to prevent version mismatches and support offline builds.
2. **External proprietary SDKs (no manual DLL copying):** `fmod*.dll` and `nvtt*.dll` stay excluded from git and release zips. Users pick backends **per project** via dropdowns in Studio Project Settings (stored in `.ghostproj` as `AudioBackend` / `TextureCompressor`, zero machine paths) and locate proprietary SDK folders **once per machine** in `%LOCALAPPDATA%\GhostEngine\settings.json` (or `FMOD_SDK_DIR` / `NVTT_SDK_DIR`). Source contributors can continue using `src/ThirdParty/sync-external-sdks.ps1`.
3. **`Release_Editor` only for shipped `Ghost.Studio.exe`:** User game code (`MyGame.Runtime.dll`, `MyGame.Editor.dll`, and Play Mode `Debug` builds against `SDK/Runtime/Debug/`) still compiles unoptimized with full portable PDBs, so breakpoints, locals, and stepping work normally in Visual Studio / Rider. Building Studio from source in `Debug_Editor` is only needed to step into Studio's own engine internals.
