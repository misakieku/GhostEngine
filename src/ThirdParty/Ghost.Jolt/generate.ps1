param(
    [string]$JoltcCommit = "add2fadd57f06468c1a5f70d0833ad6cf669a95d",
    [string]$JoltTag = "v5.7.0",
    [string]$SourceDir = "",
    [string]$JoltSourceDir = "",
    [string]$OutputDir = "$PSScriptRoot\Generated",
    [switch]$SkipNativeBuild
)

$ErrorActionPreference = "Stop"
. "$PSScriptRoot\..\Generate.Common.ps1"

$repoRoot = Resolve-Path "$PSScriptRoot\..\..\.."
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("ghost_jolt_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

function Patch-JoltcJobSystemCreateJobs {
    param([Parameter(Mandatory = $true)][string]$JoltcCppPath)

    $content = Get-Content -Path $JoltcCppPath -Raw
    $oldBlock = @'
		for (uint32 i = 0; i < inNumJobs; ++i)
		{
			JobHandle job = CreateJob(inName, inColor, inJobFunction, inNumDependencies);
			outJobs[i] = job;
		}
'@
    $newBlock = @'
		for (uint32 i = 0; i < inNumJobs; ++i)
		{
			uint32_t index;
			for (;;)
			{
				index = mJobs.ConstructObject(inName, inColor, this, inJobFunction, inNumDependencies);
				if (index != FixedSizeFreeList<Job>::cInvalidObjectIndex)
					break;
				JPH_ASSERT(false, "No jobs available!");
				std::this_thread::sleep_for(std::chrono::microseconds(100));
			}

			outJobs[i] = JobHandle(&mJobs.Get(index));
		}
'@

    # Normalize line endings before matching so the patch works across CRLF/LF archives.
    $normalizedContent = $content -replace "`r`n", "`n"
    $normalizedOld = $oldBlock -replace "`r`n", "`n"
    $normalizedNew = $newBlock -replace "`r`n", "`n"

    if (-not $normalizedContent.Contains($normalizedOld)) {
        if ($normalizedContent.Contains($normalizedNew)) {
            Write-Host "JobSystemCallback::CreateJobs already patched."
            return
        }
        throw "Could not locate JobSystemCallback::CreateJobs double-queue block in '$JoltcCppPath'. Verify joltc commit."
    }

    $patched = $normalizedContent.Replace($normalizedOld, $normalizedNew)
    Set-Content -Path $JoltcCppPath -Value $patched -NoNewline -Encoding UTF8
    Write-Host "Patched JobSystemCallback::CreateJobs to avoid double-queuing jobs when inNumDependencies == 0."
}

try {
    if (-not $SourceDir) {
        $joltcTemp = Join-Path $tempDir "joltc"
        New-Item -ItemType Directory -Path $joltcTemp -Force | Out-Null
        $SourceDir = Get-GitHubArchive -Repo "amerkoleci/joltc" -Ref $JoltcCommit -TempDir $joltcTemp -IsCommit
    }

    $joltcCpp = Join-Path $SourceDir "src\joltc.cpp"
    if (-not (Test-Path $joltcCpp)) {
        throw "joltc.cpp not found at '$joltcCpp'."
    }
    Patch-JoltcJobSystemCreateJobs -JoltcCppPath $joltcCpp

    if (-not $SkipNativeBuild) {
        if (-not $JoltSourceDir) {
            $joltTemp = Join-Path $tempDir "jolt"
            New-Item -ItemType Directory -Path $joltTemp -Force | Out-Null
            $JoltSourceDir = Get-GitHubArchive -Repo "jrouwe/JoltPhysics" -Ref $JoltTag -TempDir $joltTemp
        }

        $joltSourceDirCmake = $JoltSourceDir.Replace('\', '/')
        $outDll = "$PSScriptRoot\runtimes\win-x64\native\joltc.dll"
        $cmakeArgs = @(
            "-DJOLT_PHYSICS_ROOT=$joltSourceDirCmake",
            "-DJPH_BUILD_SHARED=ON",
            "-DJPH_SAMPLES=OFF",
            "-DJPH_TESTS=OFF",
            "-DJPH_INSTALL=OFF",
            "-DJPH_USE_DX12=OFF",
            "-DJPH_USE_VK=OFF",
            "-DJPH_USE_MTL=OFF",
            "-DJPH_USE_CPU_COMPUTE=OFF",
            "-DDOUBLE_PRECISION=OFF",
            "-DFLOATING_POINT_EXCEPTIONS_ENABLED=OFF",
            "-DENABLE_ALL_WARNINGS=OFF",
            "-DDEBUG_RENDERER_IN_DEBUG_AND_RELEASE=ON",
            "-DDEBUG_RENDERER_IN_DISTRIBUTION=ON"
        )
        Build-CMakeNativeDll -SourceDir $SourceDir -TempDir $tempDir -OutDllPath $outDll -BuiltDllName "joltc.dll" -CMakeArgs $cmakeArgs
    }

    $header = Join-Path $SourceDir "include\joltc.h"
    if (-not (Test-Path $header)) {
        throw "joltc.h not found at '$header'."
    }

    $rspContent = @"
--language
c
--std
c11
--config
codegen=latest
file=multi
--generate
aggressive-inlining
disable-runtime-marshalling
doc-includes
enum-operators=false
file-scoped-namespaces
funcs-with-body=false
helper-types
macro-bindings
--define-macro
JPH_SHARED_LIBRARY_BUILD=1
--library-path
joltc
--namespace
Ghost.Jolt
--method-class-name
Api
--file
$header
--traverse
$header
--output
$OutputDir
"@

    Write-Host "Generating Ghost.Jolt (joltc $JoltcCommit / Jolt $JoltTag) bindings..."
    Invoke-ClangSharpGenerator -RspContent $rspContent -TempDir $tempDir -OutputDir $OutputDir

    Write-Host "Generating Ghost.Jolt wrappers..."
    Invoke-GhostNativeWrapperGen -RepoRoot $repoRoot -ConfigPath "$repoRoot\src\Tools\Ghost.NativeWrapperGen\configs\jolt.json" -InputDir $OutputDir -OutputDir "$PSScriptRoot\Wrapper"
}
finally {
    Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}
