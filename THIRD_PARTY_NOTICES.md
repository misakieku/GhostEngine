# Third-Party Notices

GhostEngine's original source code is licensed under the [MIT License](LICENSE).
The third-party native libraries, source files, generated bindings, and NuGet packages listed below remain under their own respective licenses and are **not** relicensed under GhostEngine's MIT license.

> **Proprietary SDK Notice:** **FMOD** (`fmod.dll`, `fmodstudio.dll`) and **NVIDIA Texture Tools 3** (`nvtt.dll`) are proprietary SDKs and their runtime binaries are **not** bundled in this repository. Developers must install those SDKs locally and copy the DLLs with `src/ThirdParty/sync-external-sdks.ps1`. If you fork, redistribute, or ship products based on GhostEngine, review their respective license terms before distributing those binaries.

---

## Bundled Native Libraries & Source Bindings (`src/ThirdParty/`)

| Component | Project | Version / Ref | License | Source / Vendor |
| --- | --- | --- | --- | --- |
| D3D12 Memory Allocator (D3D12MA) | `Ghost.D3D12MA` | `3.3.0` | MIT | [GPUOpen-LibrariesAndSDKs/D3D12MemoryAllocator](https://github.com/GPUOpen-LibrariesAndSDKs/D3D12MemoryAllocator) (see [LICENSE.txt](src/ThirdParty/Ghost.D3D12MA/native/LICENSE.txt)) |
| Jolt Physics | `Ghost.Jolt` | `v5.7.0` | MIT | [jrouwe/JoltPhysics](https://github.com/jrouwe/JoltPhysics) |
| joltc (C API for Jolt Physics) | `Ghost.Jolt` | `add2fadd` | MIT | [amerkoleci/joltc](https://github.com/amerkoleci/joltc) (locally patched — see note below) |
| meshoptimizer | `Ghost.MeshOptimizer` | `v1.3` | MIT | [zeux/meshoptimizer](https://github.com/zeux/meshoptimizer) |
| stb (`stb_image`, `stb_image_write`) | `Ghost.StbI` | `1da9ade1` | Public Domain / MIT (dual) | [nothings/stb](https://github.com/nothings/stb) |
| ufbx | `Ghost.Ufbx` | `v0.23.0` | MIT / Unlicense (dual) | [ufbx/ufbx](https://github.com/ufbx/ufbx) |
| FMOD Core & Studio | `Ghost.FMOD` | `2.3.9` (build 155273) | **Proprietary** (DLLs not bundled) | Firelight Technologies Pty Ltd ([fmod.com](https://www.fmod.com/)) |
| NVIDIA Texture Tools (NVTT 3) | `Ghost.Nvtt` | `3.2.3` (`NVTT_VERSION 30203`) | **Proprietary** (DLL not bundled) | NVIDIA Corporation |
| DirectX 12 Agility SDK | `Ghost.D3D12` | `1.621.0` | Microsoft Software License Terms | `Microsoft.Direct3D.D3D12` NuGet package (`LICENSE.txt`) |
| DirectX Shader Compiler (DXC) | `Ghost.DXC` | `1.10.2611.19` | LLVM Release License (NCSA) / Microsoft License Terms | [microsoft/DirectXShaderCompiler](https://github.com/microsoft/DirectXShaderCompiler) (`LICENSE-LLVM.txt`, `LICENSE-MS.txt` in package) |
| DXGI / Win32 P/Invoke bindings | `Ghost.DXGI`, `Ghost.Win32` | Windows SDK headers | Generated bindings | Generated via `ClangSharpPInvokeGenerator` from local Windows SDK headers |

**Local modification note (`Ghost.Jolt`):** `src/ThirdParty/Ghost.Jolt/generate.ps1` patches `JobSystemCallback::CreateJobs` in `joltc.cpp` to avoid double-queuing jobs when `inNumDependencies == 0`.

## Ported Shader & Algorithm Sources

| Component | Location | License | Source / Vendor |
| --- | --- | --- | --- |
| RadeonRays 4.1 GPU HLBVH & Radix Sort (via Unity `UnifiedRayTracing`) | `src/Runtime/Ghost.Engine/Assets/EngineResources/Shaders/RayTracing/SwBvh/` and `SWRTEngine.hlsl` | MIT (AMD RadeonRays) / zlib (Bullet Continuous Collision Detection, for `build_hlbvh`) | [GPUOpen-LibrariesAndSDKs/RadeonRays_SDK](https://github.com/GPUOpen-LibrariesAndSDKs/RadeonRays_SDK) |

---

## NuGet Package Dependencies

### Runtime & Engine

| Package | Version | License |
| --- | --- | --- |
| `ppy.SDL3-CS` | `2026.1217.0` | MIT |
| `K4os.Compression.LZ4.Streams` | `1.3.10` | MIT |
| `TerraFX.Interop.Mimalloc` | `1.6.7.2` | MIT |
| `System.IO.Hashing` | `11.0.1` | MIT |

*(Author's own first-party packages — `Misaki.HighPerformance*` and `Misaki.CommandLine.Args` — are maintained by Enjie Huang and excluded from third-party attribution.)*

### Editor, Shader DSL & Tooling

| Package | Version | License |
| --- | --- | --- |
| `Avalonia` / `.Desktop` / `.Fonts.Inter` / `.Themes.Fluent` | `12.2.2` | MIT |
| `TKCode.Arc` / `TKCode.Arc.Dock` | `1.3.5` | MIT |
| `Antlr4.Runtime.Standard` | `4.13.1` | BSD-3-Clause |
| `Antlr4BuildTasks` | `13.0.0` | MIT |
| `Microsoft.CodeAnalysis.CSharp` | `5.12.0` / `5.13.0` | MIT |
| `Microsoft.CodeAnalysis.Analyzers` | `5.12.0` | MIT |

### Testing & Benchmarking

| Package | Version | License |
| --- | --- | --- |
| `BenchmarkDotNet` | `0.15.8` / `0.16.0-preview.2` | MIT |
| `BenchmarkDotNet.Diagnostics.Windows` | `0.16.0-preview.2` | MIT |
| `MSTest.TestFramework` / `MSTest.TestAdapter` | `4.5.3` | MIT |

---

## License Texts & Key Terms

### D3D12 Memory Allocator (MIT)

Full copy also included at [`src/ThirdParty/Ghost.D3D12MA/native/LICENSE.txt`](src/ThirdParty/Ghost.D3D12MA/native/LICENSE.txt).

```text
Copyright (c) 2019-2026 Advanced Micro Devices, Inc. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.  IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

### Jolt Physics (MIT)

```text
Copyright (c) Jorrit Rouwe

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### joltc (MIT)

```text
Copyright (c) Amer Koleci and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### meshoptimizer (MIT)

```text
Copyright (c) 2016-2026 Arseny Kapoulkine

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### stb (Dual: Public Domain / MIT)

```text
Copyright (c) 2017 Sean Barrett

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

*(Also available in the public domain under the Unlicense; see upstream repository.)*

### ufbx (Dual: MIT / Unlicense)

Used under the MIT or Unlicense dual license from [ufbx/ufbx](https://github.com/ufbx/ufbx) (`v0.23.0`). See the upstream `LICENSE` file for the full text.

### ANTLR 4 Runtime (BSD-3-Clause)

```text
Copyright (c) 2012-2022 The ANTLR Project. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software without
   specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### DirectX Shader Compiler — LLVM Release License (University of Illinois/NCSA)

DXC runtime binaries (`dxcompiler.dll`, `dxil.dll`) are restored from the `Microsoft.Direct3D.DXC` NuGet package, which ships `LICENSE-LLVM.txt` and `LICENSE-MS.txt`. Refer to those files in the NuGet package for the complete terms.

### Microsoft DirectX 12 Agility SDK

D3D12 runtime binaries (`D3D12Core.dll`, `d3d12SDKLayers.dll`) are restored from the `Microsoft.Direct3D.D3D12` NuGet package under the Microsoft Software License Terms (`LICENSE.txt` in the package).

### FMOD Core & Studio (Proprietary)

```text
FMOD Core & Studio API (2.3.9)
Copyright (c) Firelight Technologies Pty, Ltd. 2004-2025.
https://www.fmod.com/
```

FMOD is **not** open source and is governed by the FMOD Engine End User License Agreement. Projects using FMOD generally require project registration with Firelight Technologies, in-app credit (`FMOD` / `Firelight Technologies Pty Ltd`), and displaying the FMOD logo on startup (unless waived under an applicable paid license). SDK headers and static/import libraries must not be redistributed publicly.

### NVIDIA Texture Tools 3 (Proprietary)

NVIDIA Texture Tools (`nvtt.dll`, NVTT `3.2.3`) is **not** open source (unlike older MIT-licensed NVTT 2 releases). It is governed by the NVIDIA SDK End User License Agreement bundled with the NVIDIA Texture Tools SDK installation.
