param(
    [string]$Version = "0.1.0",
    [string]$OutputDir = "$PSScriptRoot\..\artifacts\release",
    [switch]$SkipZip
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path "$PSScriptRoot\..").Path
$packageName = "GhostEngine-$Version-win-x64"
$stageDir = Join-Path $OutputDir $packageName
$zipPath = Join-Path $OutputDir "$packageName.zip"

if (Test-Path $stageDir) {
    Remove-Item $stageDir -Recurse -Force
}

New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\Studio" -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\Tools" -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\SDK\Runtime\Debug" -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\SDK\Runtime\Release" -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\SDK\Analyzers" -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\SDK\Optional" -Force | Out-Null
New-Item -ItemType Directory -Path "$stageDir\SDK\Assets" -Force | Out-Null

function Invoke-DotnetStep {
    param([string[]]$DotnetArgs)
    & dotnet @DotnetArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($DotnetArgs -join ' ') failed with exit code $LASTEXITCODE"
    }
}

Write-Host "[1/6] Building Ghost.Studio (Release_Editor|x64)..."
Invoke-DotnetStep @("publish", "$repoRoot\src\Editor\Ghost.Studio\Ghost.Studio.csproj", "-c", "Release_Editor", "-r", "win-x64", "--no-self-contained", "-o", "$stageDir\Studio", "-v", "q", "--nologo")
$studioBuiltInAssets = "$repoRoot\src\Editor\Ghost.Studio\bin\Release_Editor\net11.0\win-x64\BuiltInAssets"
if (-not (Test-Path "$studioBuiltInAssets\manifest.json")) {
    throw "BuiltInAssets\manifest.json not found at '$studioBuiltInAssets'."
}
Copy-Item $studioBuiltInAssets "$stageDir\Studio\BuiltInAssets" -Recurse -Force

Write-Host "[2/6] Building Tools (Ghost.AssetForge.CLI, Ghost.ShaderTool)..."
Invoke-DotnetStep @("publish", "$repoRoot\src\Tools\Ghost.AssetForge.CLI\Ghost.AssetForge.CLI.csproj", "-c", "Release", "-r", "win-x64", "--no-self-contained", "-o", "$stageDir\Tools", "-v", "q", "--nologo")
Invoke-DotnetStep @("publish", "$repoRoot\src\Tools\Ghost.ShaderTool\Ghost.ShaderTool.csproj", "-c", "Release", "-r", "win-x64", "--no-self-contained", "-o", "$stageDir\Tools", "-v", "q", "--nologo")

Write-Host "[3/6] Building Runtime SDK presets (Debug + Release)..."
Invoke-DotnetStep @("build", "$repoRoot\src\Runtime\Ghost.Graphics.D3D12\Ghost.Graphics.D3D12.csproj", "-c", "Debug", "-p:Platform=x64", "-p:CopyLocalLockFileAssemblies=true", "-v", "q", "--nologo")
Invoke-DotnetStep @("build", "$repoRoot\src\Runtime\Ghost.Engine\Ghost.Engine.csproj", "-c", "Debug", "-p:Platform=x64", "-p:CopyLocalLockFileAssemblies=true", "-v", "q", "--nologo")
Invoke-DotnetStep @("build", "$repoRoot\src\Runtime\Ghost.Graphics.D3D12\Ghost.Graphics.D3D12.csproj", "-c", "Release", "-p:Platform=x64", "-p:CopyLocalLockFileAssemblies=true", "-v", "q", "--nologo")
Invoke-DotnetStep @("build", "$repoRoot\src\Runtime\Ghost.Engine\Ghost.Engine.csproj", "-c", "Release", "-p:Platform=x64", "-p:CopyLocalLockFileAssemblies=true", "-v", "q", "--nologo")

Copy-Item "$repoRoot\src\Runtime\Ghost.Engine\bin\x64\Debug\net11.0\*" "$stageDir\SDK\Runtime\Debug\" -Recurse -Force
Copy-Item "$repoRoot\src\Runtime\Ghost.Graphics.D3D12\bin\x64\Debug\net11.0\*" "$stageDir\SDK\Runtime\Debug\" -Recurse -Force
Copy-Item "$repoRoot\src\Runtime\Ghost.Engine\bin\x64\Release\net11.0\*" "$stageDir\SDK\Runtime\Release\" -Recurse -Force
Copy-Item "$repoRoot\src\Runtime\Ghost.Graphics.D3D12\bin\x64\Release\net11.0\*" "$stageDir\SDK\Runtime\Release\" -Recurse -Force

Write-Host "[4/6] Building optional wrappers and analyzers..."
Invoke-DotnetStep @("build", "$repoRoot\src\Runtime\Ghost.Generator\Ghost.Generator.csproj", "-c", "Release", "-v", "q", "--nologo")
Invoke-DotnetStep @("build", "$repoRoot\src\Editor\Ghost.AssetForge.Nvtt\Ghost.AssetForge.Nvtt.csproj", "-c", "Release", "-p:Platform=x64", "-v", "q", "--nologo")
Invoke-DotnetStep @("build", "$repoRoot\src\Runtime\Ghost.Engine.Audio.Fmod\Ghost.Engine.Audio.Fmod.csproj", "-c", "Release", "-p:Platform=x64", "-v", "q", "--nologo")

Copy-Item "$repoRoot\src\Runtime\Ghost.Generator\bin\Release\netstandard2.0\Ghost.Generator.dll" "$stageDir\SDK\Analyzers\" -Force
Copy-Item "$repoRoot\src\Editor\Ghost.AssetForge.Nvtt\bin\x64\Release\net11.0\Ghost.AssetForge.Nvtt.dll" "$stageDir\SDK\Optional\" -Force
Copy-Item "$repoRoot\src\Editor\Ghost.AssetForge.Nvtt\bin\x64\Release\net11.0\Ghost.Nvtt.dll" "$stageDir\SDK\Optional\" -Force
Copy-Item "$repoRoot\src\Runtime\Ghost.Engine.Audio.Fmod\bin\x64\Release\net11.0\Ghost.Engine.Audio.Fmod.dll" "$stageDir\SDK\Optional\" -Force
Copy-Item "$repoRoot\src\Runtime\Ghost.Engine.Audio.Fmod\bin\x64\Release\net11.0\Ghost.FMOD.dll" "$stageDir\SDK\Optional\" -Force

Write-Host "[5/6] Copying SDK props/targets, built-in assets, and engine.json..."
Copy-Item "$repoRoot\src\Ghost.Sdk.props" "$stageDir\SDK\" -Force
Copy-Item "$repoRoot\src\Ghost.Sdk.targets" "$stageDir\SDK\" -Force
Copy-Item "$repoRoot\src\GhostEngine.targets" "$stageDir\SDK\" -Force
Copy-Item "$repoRoot\src\Runtime\Ghost.Engine\Assets\*" "$stageDir\SDK\Assets\" -Recurse -Force

$engineMeta = @{
    version = $Version
    mode    = "binary"
    rid     = "win-x64"
} | ConvertTo-Json
Set-Content -Path "$stageDir\engine.json" -Value $engineMeta -Encoding UTF8

# Strip any accidentally copied proprietary binaries and assert clean redistribution.
$forbidden = Get-ChildItem -Path $stageDir -Recurse -File | Where-Object {
    $_.Name -match '^(nvtt\d*|fmod|fmodstudio)\.dll$'
}
foreach ($file in $forbidden) {
    Remove-Item $file.FullName -Force
}

$remainingForbidden = Get-ChildItem -Path $stageDir -Recurse -File | Where-Object {
    $_.Name -match '^(nvtt\d*|fmod|fmodstudio)\.dll$'
}
if ($remainingForbidden.Count -gt 0) {
    throw "Forbidden proprietary DLL(s) remain in release staging: $($remainingForbidden.FullName -join ', ')"
}

if (-not $SkipZip) {
    Write-Host "[6/6] Creating $zipPath..."
    if (Test-Path $zipPath) {
        Remove-Item $zipPath -Force
    }

    Compress-Archive -Path "$stageDir\*" -DestinationPath $zipPath -Force
    Write-Host "[OK] Created $zipPath"
}
else {
    Write-Host "[6/6] Staged at $stageDir (-SkipZip specified)"
}
