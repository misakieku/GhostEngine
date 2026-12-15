# GhostEngine — Agent Guidelines

> [!IMPORTANT]
> This is a WIP engine with 0 user base, backward capability make no senses.
> **NEVER WRITE PARAMETERS OF A METHOD IN MULTIPLE LINES IF THERE ARE SHORTER THAN 200**

## Repository Overview

GhostEngine is a C# game engine targeting .NET 11 / Windows, built around:

- **ECS runtime** (`Ghost.Entities`, `Ghost.Core`) — high-performance, AOT-compatible
- **Graphics** (`Ghost.Graphics`, `Ghost.Graphics.RHI`, `Ghost.Graphics.D3D12`) — D3D12 RHI
- **Editor** (`Ghost.AssetForge.Core`, `Ghost.DSL`, `Ghost.Studio`)
- **Third-party bindings** (`Ghost.FMOD`, `Ghost.MeshOptimizer`, `Ghost.Nvtt`, `Ghost.Ufbx`, `Ghost.DXC`, `Ghost.StbI`)
- **Tools** (`Ghost.NativeWrapperGen`, `Ghost.ShaderMetadataTool`, `Ghost.AssetForge.CLI`)

Solution file: `GhostEngine.slnx`

---

## Build &amp; Config

> [!IMPORTANT]
> When running `dotnet build`, always use `-v q --nologo /clp:WarningsOnly` instead of `/clp:ErrorsOnly`. `/clp:WarningsOnly` prints **both warnings and errors** without noisy build logs, ensuring built-in and custom analyzer diagnostics (performance, memory safety such as `CA2014`, etc.) are not hidden. Add `--no-incremental` if you need to re-surface analyzer warnings on already-built targets.

```shell
# Build entire solution showing warnings and errors (x64, Debug). Use GHOST_BYPASS_EDITOR to bypass the build errors when compiling editor project without Debug_Editor configuration
dotnet build GhostEngine.slnx -c Debug -p:DefineConstants=GHOST_BYPASS_EDITOR -p:Platform=x64 -v q --nologo

# Build entire solution (Release)
dotnet build GhostEngine.slnx -c Release -p:DefineConstants=GHOST_BYPASS_EDITOR -p:Platform=x64 -v q --nologo

#Build entire solution with Editor
dotnet build GhostEngine.slnx -c Debug_Editor -p:Platform=x64 -v q --nologo /clp:WarningsOnly

# Build a single project (use --no-incremental to re-check analyzer warnings on cached outputs)
dotnet build src/Runtime/Ghost.Entities/Ghost.Entities.csproj -c Release -v q --nologo /clp:WarningsOnly --no-incremental

# Clean
dotnet clean GhostEngine.slnx
```

**4 build configs** (defined in `src/Directory.Build.props`):

| Configuration | Defines                           | Use         |
| ------------- | --------------------------------- | ----------- |
| `Debug` | DEBUG, TRACE, GHOST_SAFETY_CHECKS | Default dev |
| `Debug_Editor` | DEBUG;TRACE;GHOST_EDITOR;GHOST_SAFETY_CHECKS | Editor dev |
| `Release` | | Optimized   |
| `Release_Editor` | TRACE;GHOST_EDITOR | Optimized Editor |

**Ghost.Core** also defines `MHP_ENABLE_MIMALLOC;MHP_FASTMATH` (all configs) and `MHP_ENABLE_SAFETY_CHECKS` (Debug only).

### Global Constants


| Define                | Scope              | Meaning                                      |
| --------------------- | ------------------ | -------------------------------------------- |
| `GHOST_EDITOR`        | `*_Editor` configs | Editor build (extra validation, reflection)  |
| `GHOST_SAFETY_CHECKS` | All configs        | Runtime safety validation in Result<T>, etc. |
| `MHP_ENABLE_MIMALLOC` | Ghost.Core only    | Use mimalloc allocator                       |
| `MHP_FASTMATH`        | Ghost.Core only    | Fast math intrinsics                         |


### Build System Quirks

`GhostEngine.targets` (imported by `Ghost.Engine` and `TestGame`) defines MSBuild targets:

- **GenerateShaderMetadata** — runs before `CoreCompile`, extracts shader metadata into `shader_properties.json` using `Ghost.ShaderMetadataTool`
- **BakeAndPackAssets** — runs after `Build`, triggered by `<IsGameProject>true</IsGameProject>` (set in `TestGame.csproj`). Bakes assets using the external `Ghost.AssetForge.CLI` tool
- **CleanGhostAssets** — runs after `Clean`, deletes `$(GhostAssetCacheDir)` and `$(GhostAssetBuildDir)`

#### Modifying Bakers & Re-baking Workflow (IMPORTANT)

The MSBuild asset target invokes `Ghost.AssetForge.CLI` from the system PATH (which executes `src/Tools/Ghost.AssetForge.CLI/bin/Release/Publish/Ghost.AssetForge.CLI.exe`).

When editing baker logic (`Ghost.AssetForge.Core`, `MeshBaker.*`, `TextureBaker`, etc.) or DSL shaders, changes will **NOT** automatically reflect in the baked game assets unless you publish the CLI tool and clean the cache.

A helper script is provided in `src/Test/TestGame/` to automate this entire pipeline:

```powershell
src/Test/TestGame/run-this-when-assets-forge-changed.ps1 -c Debug -p:Platform=x64

# Or with any other dotnet configuration / arguments:
src/Test/TestGame/run-this-when-assets-forge-changed.ps1 -c Release -p:Platform=x64
```

**You don't need to run this script when just changing the asset but not baker related**

### Communication & Troubleshooting Guidelines

- **Ask early on weird issues**: GhostEngine is a 140,000+ line engine with custom memory managers, unmanaged collections, ECS, GPU pipelines, and bespoke asset baking. If you encounter puzzling, strange, or unexpected behavior (e.g., unexpected data corruption, mystery buffer values, obscure pipeline artifacts), **ask the user / creator directly and early**. Do not spend prolonged time guessing or spinning in circles—the creator understands the entire architecture and can clarify expected behavior immediately.
- **Root causes over symptom patches**: Never flip normals (`-normal`, `!isFrontFacing`), hide bad values with clamps, or hack shader returns to mask invalid data upstream. The data must be correct at the point of origin.
- **Check common pitfalls**: Consult `docs/developer-docs/common_mistakes.md` for known low-level collection and memory pitfalls (e.g. `UnsafeList<T>.Resize` capacity vs. count semantics, struct alignment).

---

## Test Commands

Two test frameworks, no shared infrastructure:

### MSTest — `Ghost.UnitTest` + `Ghost.AssetForge.Test`

Runs via `dotnet test`. Uses `Microsoft.Testing.Platform` (configured in `global.json`).

```shell
# Run all MTP tests
dotnet rub --project src/Test/Ghost.UnitTest/Ghost.UnitTest.csproj -c Debug -p:Platform=x64

# Single test method
dotnet run --project src/Test/Ghost.UnitTest/Ghost.UnitTest.csproj --filter "FullyQualifiedName~TestAutoMetaGeneration_WhenFileCreated"

# Single test class
dotnet run --project src/Test/Ghost.UnitTest/Ghost.UnitTest.csproj --filter "ClassName~AssetDatabaseIntegrationTest"

# AssetForge tests (uses MSTest.Sdk meta-package)
dotnet run --project src/Test/Ghost.AssetBaker.Test/Ghost.AssetForge.Test.csproj -c Debug -p:Platform=x64
```

**You don't need to run the test if your changes are all high level consumer (passes in render graph, shader code, etc) that does not effect core infrastructure**

### Custom TestRunner — `Ghost.MicroTest`

Console executable with internal `ITest`/`TestRunner` (no shared `Ghost.Test.Core` library). Run directly:

```shell
dotnet run --project Test/Ghost.MicroTest/Ghost.MicroTest.csproj
```

To run a specific test class, edit `Program.cs` to call `TestRunner.Run<YourTest>()`. The project has `PublishAot=true` and references BenchmarkDotNet.

This will be your c# playground.

### TestGame — AOT Entry Point

`TestGame` is a `WinExe` with `PublishAot=true`, `<IsGameProject>true</IsGameProject>`, and `InvariantGlobalization=true`. It serves as a buildable entry point that exercises the full engine pipeline (ECS → graphics → asset baking).

**Building this project will automatically incremental build modified assets and generate meta file for newly created assets.**

---

## Code Style

### EditorConfig (enforced — `src/.editorconfig`)

- Max line length: **200** (**NEVER WRITE PARAMETERS OF A METHOD IN MULTIPLE LINES IF THERE ARE SHORTER THAN 200**)
- Opening braces always on a **new line** for all C# constructs
- Single-line statements/blocks **preserved**
- **No** primary constructors (`csharp_style_prefer_primary_constructors = false`)
- `System.*` using directives are **not** sorted first
- Import directive groups are **not** separated by blank lines
- Collection expressions and collection initializer **disabled**

### Language

- C# `latest` (runtime projects); C# 14 for source generators (`Ghost.Generator`) and tools
- Nullable reference types: **enabled** everywhere
- Implicit usings: **enabled**
- Unsafe blocks: **enabled** where needed (ECS, graphics, native bindings)

### Namespaces &amp; File Layout

- One type per file; file name matches type name exactly
- Namespace matches folder structure: `Ghost.<Module>[.<SubFolder>]`
- `partial` classes split across files named `TypeName.Purpose.cs`
- `AssemblyInfo.cs` holds `[assembly: InternalsVisibleTo(...)]` and assembly attributes only; do not scatter these

### Naming Conventions


| Symbol                                   | Convention                    | Example                                  |
| ---------------------------------------- | ----------------------------- | ---------------------------------------- |
| Private fields                           | `_camelCase`                  | `_jobScheduler`                          |
| Private static fields                    | `s_camelCase`                 | `s_worlds`, `s_logger`                   |
| Constants (public/private)               | `UPPER_SNAKE_CASE`            | `ASSET_EXTENSION`, `ASSETS_FOLDER_NAME`  |
| Properties                               | `PascalCase`                  | `EntityManager`, `IsSuccess`             |
| Local variables / params / public fields | `camelCase`                   | `entityCapacity`, `signatureHash`        |
| Interfaces                               | `I` prefix                    | `IComponent`, `ISystem`, `ITest`         |
| Generic type parameters                  | `T`, `TKey`, `TValue`, `E`    |                                          |
| Type-tagged structs (handles)            | Generic param encodes context | `Handle<T>`, `Identifier<T>`, `Key64<T>` |


Use public fields only for data-container structs. Prefer private field + public property for classes.

### Design &amp; Architecture

- DOD (data-oriented-design) in mind. This is not a hard restrictions, OOP is allowed when it's better or raw performance is not the primary objective.
- Multi-threaded programming as second nature.
- Unsafe and pointer as second nature.
- Native memory over managed memory when it's necessary and possible.
- Prefer stateless over stateful in classes like compiler, utility, processor, etc.
- Never hardcoded.
- Single source of truth.

### Types &amp; Structs

- Prefer `readonly struct` for immutable value types
- Prefer `ref struct` / `readonly ref struct` for stack-only types (`RefResult<T,E>`, `SystemAPI`)
- Use `partial class` to split large classes by concern
- Use the `field` keyword for auto-property backing fields when a dedicated private field is unnecessary
- Prefer private over internal over public for access modifier

### Imports

- `using` at the top of each file, before `namespace`
- No blank line between `using` groups
- `System.*` namespaces in any order alongside project namespaces
- Prefer specific imports over global usings in performance-critical files

### Error Handling

- **Return `Result` / `Result<T>` / `Result<T,E>` / `RefResult<T,E>` instead of throwing** for expected failures
- Use `Result.Success()` / `Result.Failure(message)` / `Result.Failure(Error.XXX)`
- Use `result.ThrowIfFailed()` / `result.GetValueOrThrow()` for throw-on-failure at call sites
- **Throw exceptions** only for programming errors / invariant violations
- In performance-critical paths, guard validation behind `#if GHOST_SAFETY_CHECKS`
- `Logger.Error()` / `Logger.Warning()` for non-fatal issues; no `Console.WriteLine` in library code

### Performance Patterns

- Annotate hot paths with `[MethodImpl(MethodImplOptions.AggressiveInlining)]`
- Annotate log/assert helpers with `[StackTraceHidden]`
- Prefer `stackalloc` + `Span<T>` over heap allocation for small temporary arrays
- Use `Misaki.HighPerformance.*` allocation APIs (`AllocationManager`, `UnsafeList<T>`, `UnsafeHashMap<T,V>`, etc.) for long-lived unmanaged buffers. Note: `UnsafeList<T>.Resize` only adjusts capacity, not element count; use `list.UnsafeSetCount(newCount)` when populating memory directly via pointers/`MemCpy`, or `Add`/`AddRange`.
- All runtime/ECS types must be AOT-compatible and trimmable (`<IsAotCompatible>True</IsAotCompatible>`, `<IsTrimmable>True</IsTrimmable>` in Release)
- Avoid LINQ in hot paths; use `for` loops or `foreach` over `Span<T>`
- Prefer unsafe collection types over managed collection types if T is unmanaged.

### RenderGraph &amp; RenderPipeline Conventions

- **Never wrap `builder.UseTexture(...)`, `builder.UseBuffer(...)`, `ctx.GetActualBindlessIndex(...)`, or `ResourceDatabase.GetBindlessIndex(...)` in `.IsValid` checks** — they already handle invalid handles (`UseTexture`/`UseBuffer` no-op and return `Identifier<T>.Invalid`; `GetActualBindlessIndex`/`GetBindlessIndex` return `RHIUtility.INVALID_BINDLESS_INDEX`). Note: `renderGraph.ImportTexture` / `ImportBuffer` log an error on invalid handles, so keep `.IsValid` guards before importing optional external handles.
- **Never call `ctx.ResourceDatabase.GetBindlessIndex(ctx.GetActualTexture(...).AsResource(), ...)` or `ctx.ResourceDatabase.GetBindlessIndex(ctx.GetActualBuffer(...).AsResource(), ...)`** — always use `ctx.GetActualBindlessIndex(...)` (or `ctx.GetActualBindlessIndices(...)`) directly.
- **`RenderGraph.Blackboard` usage**:
  - Use `Blackboard.Get<T>()` for entries that are always registered (e.g. `ClusterLightData`, `GeometryVisibilityData`, `TransparentVisibilityData`) instead of `TryGet` + `hasXxx`.
  - Keep `Blackboard.TryGet<T>(out var hasXxx)` guards when the entry may be absent (e.g. `ShadowMapPassData` in RT Stochastic mode, `RisPassData` in FPTL mode, `VolumetricFogPassData` when disabled), because `TryGet` returns `Unsafe.NullRef<T>()` when missing. When an entry is present, optional resource handles inside it are already `Identifier<T>.Invalid`, so pass them directly to `UseTexture`/`UseBuffer`/`GetActualBindlessIndex`.
- **Pass `HzbContext`** in `GhostRenderPipeline` instead of separate `hzbTexture`, `hzbSize`, and `hzbMipCount` parameters or pass-data fields.

### Source Generators &amp; Attributes

- `Ghost.Generator` targets `netstandard2.0` (Roslyn source generator). Included as analyzer in `Ghost.Engine` and `TestGame` projects.
- Active generators: `ComponentRegistrationGenerator`, `EntryPointGenerator`, `SoaGenerator`, `ShaderPropertiesGenerator`
- `[SoaGenerate(bool unmanaged)]` — tag structs/classes for SOA layout generation
- `[RuntimeInitializeAttribute]` — tag static void methods taking `EngineCore` for auto-registration (consumed by `EntryPointGenerator`)
- `[UpdateAfter<T>()]` / `[UpdateBefore<T>()]` — declare `ISystem` ordering; `SystemGroup` topologically sorts them at startup
- `[SystemGroup(typeof(X))]` — assign system to a group
- `Ghost.Entities` uses **T4 text templates** (`.tt` files) for code generation (ForEach, QueryBuilder, EntityQuery). Re-run T4 when editing templates.

### XML Documentation

- All public API surface should have `<summary>` doc-comments
- Use `<remarks>` for non-obvious behavior or threading constraints
- Document thread-safety expectations explicitly

### Comment

- Write comment per section where it's hard to understand not per line. A good code should be a comment by itself.
- Write comment directly without step or number prefix (`// This is a comment` instead of `// Step 1 (or 1.): This is a comment`).
- Use `TODO: `, `FIX: `, `NOTE: `, `UNDONE: `, `HACK: ` for important comments.

---

## Project Structure

```
GhostEngine.slnx              # Solution (MSBuild 2024+ .slnx format)
src/
  .editorconfig                 # Formatting rules
  global.json                   # Test runner: Microsoft.Testing.Platform
  Directory.Build.props         # Shared build config (4 configs)
  GhostEngine.targets           # Shader metadata + asset baking build targets
  Runtime/
    Ghost.Core/                 # Result, Handle, Logger, math, Attributes (EngineAssembly, Inspector, SoaGenerate)
    Ghost.Engine/               # Engine entry point & loop, Components, Systems, RenderPipeline, Streaming
    Ghost.Entities/             # ECS: World, Entity, Component, System (has T4 templates)
    Ghost.Generator/            # Roslyn source generators (netstandard2.0)
    Ghost.Graphics/             # High-level graphics API
    Ghost.Graphics.RHI/         # Render hardware interface abstraction
    Ghost.Graphics.D3D12/       # D3D12 backend
  Editor/
    Ghost.AssetForge.Core/      # Editor services, asset baking pipeline
    Ghost.DSL/                  # Shader DSL compiler (ANTLR4 grammar in Grammar/*.g4)
    Ghost.Studio/               # Avalonia-based Editor shell
  ThirdParty/                   # Native binding wrappers
    Ghost.DXC/                  # DirectXCompiler binding (dxcompiler.dll, dxil.dll)
    Ghost.FMOD/                 # FMOD audio binding (fmod.dll, fmodstudio.dll)
    Ghost.MeshOptimizer/        # meshoptimizer binding
    Ghost.Nvtt/                 # NVIDIA Texture Tools binding
    Ghost.StbI/                 # stb_image binding
    Ghost.Ufbx/                 # ufbx FBX loader binding
  Test/
    Ghost.UnitTest/             # MSTest integration tests (dotnet test)
    Ghost.AssetBaker.Test/      # MSTest (uses MSTest.Sdk 4.0.2) for asset baking tests
    Ghost.MicroTest/            # Native binding smoke tests (console, internal ITest/TestRunner) and c# playground
    TestGame/                   # AOT game entry point (WinExe, PublishAot, IsGameProject)
  Tools/
    Ghost.NativeWrapperGen/     # Code-gen tool for native C bindings (Exe)
    Ghost.ShaderMetadataTool/   # Shader metadata extraction (Exe, consumed by GhostEngine.targets)
    Ghost.AssetForge.CLI/       # Asset baking CLI (Exe, consumed by GhostEngine.targets)
```

### Key Dependency Flow

```
TestGame ──> Ghost.Engine ──> Ghost.Generator (analyzer)
                              ├─> Ghost.Entities ──> Ghost.Core
                              ├─> Ghost.Graphics ──> Ghost.Core
                              │                    └─> Ghost.Graphics.RHI ──> Ghost.Core
                              │                    └─> Ghost.Graphics.D3D12 ──> Ghost.Core, Ghost.Graphics.RHI
                              └─> Ghost.FMOD
 Ghost.MicroTest ──> Ghost.DSL, Ghost.Core, Ghost.DXC, Ghost.Nvtt, Ghost.StbI, Ghost.Ufbx
 Ghost.AssetForge.CLI ──> Ghost.AssetForge.Core ──> Ghost.Core, Ghost.DSL, Ghost.DXC, Ghost.MeshOptimizer, Ghost.Nvtt, Ghost.StbI, Ghost.Ufbx
```

## Documents

To find how to use a specific system, you can find documents in `docs\documents`.
Currently only `ECS` and `RenderGraph` have a completed document.

Developer guidelines, architectural references, and known pitfalls can be found in `docs\developer-docs\` (e.g., `common_mistakes.md`).
Read them (at least list the file names to see what they cover) before you start to write code.
