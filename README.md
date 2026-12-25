# GhostEngine

> **Work in Progress:** GhostEngine is an experimental, actively developed game engine targeting **.NET 11 / Windows x64** with a **DirectX 12** rendering backend. APIs, asset formats, and architecture change frequently with no backward-compatibility guarantees.

GhostEngine is a data-oriented, NativeAOT-friendly C# game engine featuring a custom ECS runtime, a DirectX 12 render graph and GPU-driven rendering pipeline, a custom shader DSL, an asset baking pipeline, and an Avalonia-based editor.

## Highlights

- **ECS & Core Runtime (`Ghost.Entities`, `Ghost.Core`, `Ghost.Generator`)** — Archetype/chunk-based ECS designed for NativeAOT and trimming, backed by Roslyn source generators (`ComponentRegistrationGenerator`, `EntryPointGenerator`, `SoaGenerator`, `ShaderPropertiesGenerator`), T4-generated query iterators, unmanaged collections, and mimalloc-backed allocations (`Misaki.HighPerformance.*`).
- **Graphics & Render Graph (`Ghost.Graphics`, `Ghost.Graphics.RHI`, `Ghost.Graphics.D3D12`)** — Explicit D3D12 RHI with bindless resource indexing, `D3D12MA` memory management, and a render graph managing transient resources and barriers.
- **Modern GPU-Driven Rendering (`Ghost.Engine/RenderPipeline`)** —
  - GPU-driven visibility buffer with dual-path Work Graph pipeline
  - Meshlet rendering, DAG continuous LOD, and virtual meshlet streaming with GPU page tables
  - Hybrid software/hardware meshlet rasterizer with depth bucketing
  - Streaming Virtual Texturing (SVT) with hardware sampler feedback
  - Virtual Shadow Maps (VSM) with directional clipmap caching
  - Fine-Pruned Tiled Light Culling (FPTL) and stochastic direct lighting (RIS) with DXR inline ray-traced shadows and spatiotemporal denoising
  - Visibility bitmask GTAO, hierarchical HZB screen-space reflections, volumetric fog, and Adaptive Volumetric Blended OIT (AVBOIT)
- **Physics, Audio & Platform** — Jolt Physics integration via `joltc`, FMOD Core & Studio bindings, and SDL3 windowing/input (`ppy.SDL3-CS`).
- **Shader DSL & Asset Pipeline (`Ghost.DSL`, `Ghost.AssetForge.Core`, `Ghost.AssetForge.CLI`)** — ANTLR4-based shader DSL (`*.gshdr`, `*.gcomp`, `*.ggraph`), DXC shader compilation, `ufbx` mesh import, `meshoptimizer` processing, `stb_image` loading, and `NVTT 3` texture compression with LZ4-compressed outputs.
- **Editor & Tooling (`Ghost.Studio`, `Ghost.Profiler`)** — Avalonia-based studio editor shell and profiler, plus `Ghost.ShaderTool` and `Ghost.NativeWrapperGen`.

## Requirements

- **OS:** Windows x64
- **SDK:** .NET 11 SDK
- **GPU:** DirectX 12-capable GPU (Shader Model 6.x; Work Graphs / DXR / Sampler Feedback for advanced pipeline features)
- **External proprietary SDKs (not included in this repository):**
  - [FMOD Engine API for Windows](https://www.fmod.com/) (`fmod.dll`, `fmodstudio.dll` — required at runtime for audio)
  - [NVIDIA Texture Tools 3](https://developer.nvidia.com/texture-tools-exporter) (`nvtt.dll` — required when baking textures with `Ghost.AssetForge.CLI`)
- **Optional (only if regenerating native bindings/DLLs in `src/ThirdParty/`):**
  - CMake and MSVC Build Tools
  - Windows 10/11 SDK
  - `ClangSharpPInvokeGenerator`

## Repository Structure

```text
GhostEngine.slnx
src/
  Directory.Build.props         # Shared net11.0 settings & 4 build configurations
  GhostEngine.targets           # MSBuild hooks for Ghost.ShaderTool & Ghost.AssetForge.CLI
  global.json                   # Configured for Microsoft.Testing.Platform
  Runtime/
    Ghost.Core/                 # Core utilities, Result<T>, logging, math, attributes
    Ghost.Entities/             # ECS runtime (World, Entity, Component, System, T4 templates)
    Ghost.Engine/               # Engine loop, rendering pipeline, physics, streaming, input
    Ghost.Generator/            # Roslyn source generators (netstandard2.0)
    Ghost.Graphics/             # High-level graphics API & RenderGraph
    Ghost.Graphics.RHI/         # Backend-agnostic RHI abstraction
    Ghost.Graphics.D3D12/       # DirectX 12 backend
  Editor/
    Ghost.AssetForge.Core/      # Asset import & baking pipeline
    Ghost.DSL/                  # ANTLR4 shader DSL compiler
    Ghost.Editor.Core/          # Shared editor services
    Ghost.Studio.SDK/           # Studio plugin/editor SDK
    Ghost.Studio/               # Avalonia-based editor application
  ThirdParty/                   # Native C/C++ bindings & scripts (D3D12, D3D12MA, DXC, DXGI,
                                #   FMOD, Jolt, MeshOptimizer, NVTT, StbI, Ufbx, Win32)
  Tools/
    Ghost.AssetForge.CLI/       # Headless asset baker CLI
    Ghost.NativeWrapperGen/     # Config-driven C# wrapper generator over ClangSharp output
    Ghost.Profiler/             # Avalonia profiler UI
    Ghost.Profiler.Core/        # Profiler data layer
    Ghost.ShaderTool/           # Shader HLSL metadata extraction tool
  Test/
    TestGame/                   # NativeAOT sample/test game entry point (IsGameProject=true)
    Ghost.UnitTest/             # MSTest unit & integration tests
    Ghost.Editor.Test/          # MSTest editor/asset tests
    Ghost.MicroTest/            # Console smoke tests & BenchmarkDotNet playground
docs/
  developer-docs/               # Architecture guides & common pitfalls
  notes/                        # Rendering technique deep-dives
  documents/                    # DocFX site sources & API docs
  specs/                        # Design specs & roadmaps
```

## Setup: External SDK Binaries

Proprietary runtime binaries for **FMOD** and **NVIDIA Texture Tools 3** are not checked into git. After installing those SDKs locally, copy their DLLs into `src/ThirdParty/` with:

```powershell
# Uses default install locations or FMOD_SDK_DIR / NVTT_SDK_DIR env vars
src/ThirdParty/sync-external-sdks.ps1

# Or pass custom paths explicitly
src/ThirdParty/sync-external-sdks.ps1 -FmodSdkDir "C:\Path\To\FMOD Studio API Windows" -NvttSdkDir "C:\Path\To\NVIDIA Texture Tools"
```

The solution still compiles without these DLLs; they are only required at runtime (FMOD) and during texture baking (NVTT).

## Building

GhostEngine defines four build configurations in `src/Directory.Build.props`:

| Configuration | Defines | Purpose |
| --- | --- | --- |
| `Debug` | `DEBUG`, `TRACE`, `GHOST_SAFETY_CHECKS` | Standard runtime development |
| `Release` | — | Optimized runtime build |
| `Debug_Editor` | `DEBUG`, `TRACE`, `GHOST_EDITOR`, `GHOST_SAFETY_CHECKS` (+ profiling) | Editor development |
| `Release_Editor` | `TRACE`, `GHOST_EDITOR` (+ profiling) | Optimized editor build |

```powershell
# Build solution without editor features
dotnet build GhostEngine.slnx -c Debug -p:DefineConstants=GHOST_BYPASS_EDITOR -p:Platform=x64 -v q --nologo

# Build solution (Release, without editor)
dotnet build GhostEngine.slnx -c Release -p:DefineConstants=GHOST_BYPASS_EDITOR -p:Platform=x64 -v q --nologo

# Build solution with Editor
dotnet build GhostEngine.slnx -c Debug_Editor -p:Platform=x64 -v q --nologo
```

### Asset Pipeline & `TestGame`

`src/GhostEngine.targets` runs `Ghost.ShaderTool` before compilation and invokes `Ghost.AssetForge.CLI` after building projects with `<IsGameProject>true</IsGameProject>` (such as `TestGame`). Both tools are expected on `PATH`, or `Ghost.AssetForge.CLI` is picked up from `src/Tools/Ghost.AssetForge.CLI/bin/Release/Publish/Ghost.AssetForge.CLI.exe` if present.

When modifying asset bakers (`Ghost.AssetForge.Core`) or the shader DSL (`Ghost.DSL`), republish the CLI and rebuild `TestGame` using the helper script:

```powershell
src/Test/TestGame/run-this-when-assets-forge-changed.ps1 -c Debug -p:Platform=x64
```

### Running Tests

Tests use `Microsoft.Testing.Platform` (configured in `src/global.json`):

```powershell
dotnet run --project src/Test/Ghost.UnitTest/Ghost.UnitTest.csproj -c Debug -p:Platform=x64
dotnet run --project src/Test/Ghost.Editor.Test/Ghost.Editor.Test.csproj -c Debug -p:Platform=x64
dotnet run --project src/Test/Ghost.MicroTest/Ghost.MicroTest.csproj
```

## Documentation

- **Developer Guides (`docs/developer-docs/`):**
  - [Barrier Management & GPU Synchronization](docs/developer-docs/barrier_management_architecture.md)
  - [Render Graph Architecture](docs/developer-docs/render_graph_architecture.md)
  - [Shader System Architecture](docs/developer-docs/shader_system_architecture.md)
  - [Shader DSL Authoring Guide](docs/developer-docs/shader_dsl_guide.md)
  - [Physics System Architecture](docs/developer-docs/physics_system_architecture.md)
  - [Input System](docs/developer-docs/input-system.md)
  - [Common Mistakes](docs/developer-docs/common_mistakes.md)
- **Rendering Notes (`docs/notes/`):**
  - [GPU-Driven Visibility Buffer & Dual-Path Work Graph Pipeline](docs/notes/gpu_driven_visibility_buffer_pipeline.md)
  - [Meshlet Rendering, Continuous LOD & Work Graph Dual-Error Culling](docs/notes/meshlet_rendering_and_dag_continuous_lod.md)
  - [Virtual Meshlet Streaming & Page Refinement](docs/notes/virtual_meshlet_streaming_and_page_refinement.md)
  - [Hybrid Software Rasterizer & Depth Bucketing](docs/notes/hybrid_software_rasterizer_and_depth_bucketing.md)
  - [Streaming Virtual Texturing & Sampler Feedback](docs/notes/streaming_virtual_texturing_and_sampler_feedback.md)
  - [Virtual Shadow Maps & Clipmap Caching](docs/notes/virtual_shadow_maps_and_clipmap_caching.md)
  - [FPTL Tiled Light Culling](docs/notes/fptl_tiled_light_culling_and_fine_pruning.md)
  - [Stochastic Direct Lighting (RIS) & Ray-Traced Shadows](docs/notes/stochastic_direct_lighting_ris_and_raytraced_shadows.md)
  - [Visibility Bitmask GTAO & Hierarchical SSR](docs/notes/visibility_bitmask_gtao_and_hierarchical_ssr.md)
  - [Adaptive Volumetric Blended OIT (AVBOIT)](docs/notes/adaptive_volumetric_oit_and_clustered_transparency.md)
- **Tooling Docs:**
  - [Ghost.NativeWrapperGen](src/Tools/Ghost.NativeWrapperGen/README.md)

## License

GhostEngine's original source code is licensed under the [MIT License](LICENSE).

Third-party libraries, bindings, and packages used or referenced in this repository remain under their own licenses — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for details. **FMOD** and **NVIDIA Texture Tools (NVTT 3)** binaries are **proprietary**, are **not** bundled in this repository, and are **not** covered by the MIT license.
