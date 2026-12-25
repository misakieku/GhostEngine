param(
    [string]$FmodSdkDir = $(if ($env:FMOD_SDK_DIR) { $env:FMOD_SDK_DIR } else { "${env:ProgramFiles(x86)}\FMOD SoundSystem\FMOD Studio API Windows" }),
    [string]$NvttSdkDir = $(if ($env:NVTT_SDK_DIR) { $env:NVTT_SDK_DIR } else { "${env:ProgramFiles}\NVIDIA Corporation\NVIDIA Texture Tools" })
)

$ErrorActionPreference = "Stop"
$missing = @()

# Sync FMOD Core & Studio runtime DLLs
$fmodTargetDir = Join-Path $PSScriptRoot "Ghost.FMOD\runtimes\win-x64\native"
$fmodDll = Join-Path $FmodSdkDir "api\core\lib\x64\fmod.dll"
$fmodStudioDll = Join-Path $FmodSdkDir "api\studio\lib\x64\fmodstudio.dll"

if ((Test-Path $fmodDll) -and (Test-Path $fmodStudioDll)) {
    New-Item -ItemType Directory -Path $fmodTargetDir -Force | Out-Null
    Copy-Item $fmodDll (Join-Path $fmodTargetDir "fmod.dll") -Force
    Copy-Item $fmodStudioDll (Join-Path $fmodTargetDir "fmodstudio.dll") -Force
    Write-Host "[OK] Synced FMOD DLLs from '$FmodSdkDir'"
} else {
    Write-Warning "[MISSING] FMOD SDK DLLs not found under '$FmodSdkDir'. Install FMOD Engine API Windows or pass -FmodSdkDir / set FMOD_SDK_DIR."
    $missing += "FMOD"
}

# Sync NVIDIA Texture Tools (NVTT 3) runtime DLL
$nvttTargetDir = Join-Path $PSScriptRoot "Ghost.Nvtt\runtimes\win-x64\native"
$nvttDll = $null
if (Test-Path $NvttSdkDir) {
    $nvttDll = Get-ChildItem -Path $NvttSdkDir -Filter "nvtt*.dll" -File |
        Where-Object { $_.Name -match '^nvtt\d*\.dll$' } |
        Sort-Object Name -Descending |
        Select-Object -First 1
}

if ($nvttDll) {
    New-Item -ItemType Directory -Path $nvttTargetDir -Force | Out-Null
    Copy-Item $nvttDll.FullName (Join-Path $nvttTargetDir "nvtt.dll") -Force
    Write-Host "[OK] Synced $($nvttDll.Name) -> nvtt.dll from '$NvttSdkDir'"
} else {
    Write-Warning "[MISSING] NVTT DLL not found under '$NvttSdkDir'. Install NVIDIA Texture Tools 3 or pass -NvttSdkDir / set NVTT_SDK_DIR."
    $missing += "NVTT"
}

if ($missing.Count -gt 0) {
    Write-Error "Missing external SDK(s): $($missing -join ', ')."
    exit 1
}

Write-Host "All external SDK binaries synced."
