param([string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake")
# Builds the plugin and the test harness. Nothing is copied into the game; see install.ps1 for that.
$ErrorActionPreference = "Stop"
if (-not (Test-Path "$PSScriptRoot\build\runtime\managed\Unity.XR.OpenXR.dll")) { & "$PSScriptRoot\get-runtime.ps1" -GameDir $GameDir }

# The finished weapons are in the repository. build-weapons.ps1 makes them again.
if (-not (Test-Path "$PSScriptRoot\build\weapons\*.hvm")) {
    New-Item -ItemType Directory -Force "$PSScriptRoot\build\weapons" | Out-Null
    Copy-Item "$PSScriptRoot\assets\weapons\*" "$PSScriptRoot\build\weapons"
}

# The muzzle flashes and empty shells go with them.
Copy-Item "$PSScriptRoot\assets\effects\*" "$PSScriptRoot\build\weapons"

# And the glove for the other hand, made by blender\glove.py.
Copy-Item "$PSScriptRoot\assets\hand\*" "$PSScriptRoot\build\weapons"

New-Item -ItemType Directory -Force "$PSScriptRoot\build\sounds" | Out-Null
Copy-Item "$PSScriptRoot\assets\sounds\*.wav" "$PSScriptRoot\build\sounds"

foreach ($p in "plugin\HotdVrPlus.csproj", "test\HotdVrPlus.Test.csproj") {
    if (-not (Test-Path "$PSScriptRoot\$p")) { continue }
    $name = [IO.Path]::GetFileNameWithoutExtension($p)
    dotnet build "$PSScriptRoot\$p" -c Release -o "$PSScriptRoot\build\$name" --nologo -v q -clp:ErrorsOnly "-p:GameDir=$GameDir"
    if ($LASTEXITCODE -ne 0) { throw "$name failed to build" }
    "$name built"
}
