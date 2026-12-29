param(
    [string]$MiniaudioRef = "0.11.22",
    [string]$MiniaudioSourceDir = ""
)

$ErrorActionPreference = "Stop"
. "$PSScriptRoot\..\Generate.Common.ps1"

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("ghost_miniaudio_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

try {
    if (-not $MiniaudioSourceDir) {
        $MiniaudioSourceDir = Get-GitHubArchive -Repo "mackron/miniaudio" -Ref $MiniaudioRef -TempDir $tempDir
    }

    $outDll = "$PSScriptRoot\runtimes\win-x64\native\miniaudio.dll"
    Build-CMakeNativeDll -SourceDir "$PSScriptRoot\native" -TempDir $tempDir -OutDllPath $outDll -BuiltDllName "miniaudio.dll" -CMakeArgs @(
        "-DMINIAUDIO_SOURCE_DIR=$MiniaudioSourceDir"
    )
    Write-Host "[OK] Built $outDll"
}
finally {
    Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}
