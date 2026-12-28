$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

echo "Cleaning old CLI publish directory"
$publishDir = "src/Tools/Ghost.AssetForge.CLI/bin/Release/Publish"
if (Test-Path $publishDir) {
    Remove-Item -Recurse -Force $publishDir
}
echo "Publishing Ghost.AssetForge.CLI"
dotnet publish src/Tools/Ghost.AssetForge.CLI/Ghost.AssetForge.CLI.csproj -p:PublishProfile=FolderProfile q --nologo
echo "Cleaning old asset caches"
dotnet clean src/Test/TestGame/TestGame.csproj q --nologo $args
echo "Building TestGame"
dotnet build src/Test/TestGame/TestGame.csproj q --nologo $args
