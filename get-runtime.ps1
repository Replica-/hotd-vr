param([string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake")
# Collects what the game does not come with into build\runtime: BepInEx (the mod loader) and Unity's OpenXR plugin.
# They come from a game folder that has them already. None of it is from another VR mod's own code.
$ErrorActionPreference = "Stop"
$data = "$GameDir\The House of the Dead Remake_Data"
$out = "$PSScriptRoot\build\runtime"
New-Item -ItemType Directory -Force "$out\managed", "$out\loader\BepInEx\core", "$out\data\Plugins\x86_64", "$out\data\UnitySubsystems\UnityOpenXR" | Out-Null
foreach ($f in "Unity.InputSystem.dll", "Unity.XR.Management.dll", "Unity.XR.OpenXR.dll") {
    $from = "$data\Managed\$f", "$GameDir\BepInEx\plugins\HotdVrPlus\$f" | Where-Object { Test-Path $_ } | Select-Object -First 1
    Copy-Item $from "$out\managed"
}
Copy-Item "$data\Plugins\x86_64\UnityOpenXR.dll", "$data\Plugins\x86_64\openxr_loader.dll" "$out\data\Plugins\x86_64"
Copy-Item "$data\UnitySubsystems\UnityOpenXR\UnitySubsystemsManifest.json" "$out\data\UnitySubsystems\UnityOpenXR"
Copy-Item "$GameDir\winhttp.dll", "$GameDir\doorstop_config.ini" "$out\loader"
Copy-Item "$GameDir\BepInEx\core\*" "$out\loader\BepInEx\core" -Recurse -Force
"$(@(Get-ChildItem $out -Recurse -File).Count) files in $out"
