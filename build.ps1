param([string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake")
# Builds the plugin and the test harness. Nothing is copied into the game; see install.ps1 for that.
$ErrorActionPreference = "Stop"
if (-not (Test-Path "$PSScriptRoot\build\runtime\managed\Unity.XR.OpenXR.dll")) { & "$PSScriptRoot\get-runtime.ps1" -GameDir $GameDir }

foreach ($p in "plugin\HotdVrPlus.csproj", "test\HotdVrPlus.Test.csproj") {
    if (-not (Test-Path "$PSScriptRoot\$p")) { continue }
    $name = [IO.Path]::GetFileNameWithoutExtension($p)
    dotnet build "$PSScriptRoot\$p" -c Release -o "$PSScriptRoot\build\$name" --nologo -v q -clp:ErrorsOnly "-p:GameDir=$GameDir"
    if ($LASTEXITCODE -ne 0) { throw "$name failed to build" }
    "$name built"
}
