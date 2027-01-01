param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake",
    [switch]$Uninstall
)
# Installs the VR mod into a copy of the game, or removes it with -Uninstall. None of the game's own files are changed.
$ErrorActionPreference = "Stop"
$data = "The House of the Dead Remake_Data"
if (-not (Test-Path "$GameDir\The House of the Dead Remake.exe")) { throw "The game was not found in $GameDir." }
if (Get-Process "The House of the Dead Remake" -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$GameDir\*" }) { throw "Close the game first." }
$plugins = "$GameDir\BepInEx\plugins"
$target = "$plugins\HotdVrPlus"
$models = "pistol_black", "assaultrifle_black", "grenadelauncher_black", "stakegun_black", "pistol", "pistol_compact", "pistol_hunter", "assaultrifle", "assaultrifle_cqb", "assaultrifle_marksman", "crossbow", "crossbow_scout", "crossbow_tactical",
    "grenadelauncher", "grenadelauncher_sawnoff", "grenadelauncher_heavy", "stakegun", "stakegun_silver", "stakegun_industrial"
$runtime = "$PSScriptRoot\build\runtime"

# Where each file goes, and where it comes from.
$files = [ordered]@{ "$target\HotdVrPlus.dll" = "$PSScriptRoot\build\HotdVrPlus\HotdVrPlus.dll" }
foreach ($m in $models) { foreach ($end in ".hvm", "_base.png", "_mrao.png", "_normal.png") { $files["$target\weapons\$m$end"] = "$PSScriptRoot\build\weapons\$m$end" } }
foreach ($end in ".hvm", "_base.png", "_mrao.png", "_normal.png") { $files["$target\weapons\glove$end"] = "$PSScriptRoot\build\weapons\glove$end" }
foreach ($s in "pistol", "assaultrifle", "grenadelauncher") { foreach ($end in ".hvm", "_base.png", "_mrao.png", "_normal.png") { $files["$target\weapons\shell_$s$end"] = "$PSScriptRoot\build\weapons\shell_$s$end" } }
foreach ($k in "pistol", "rifle", "launcher", "gas") { foreach ($view in "side", "front") { $files["$target\weapons\flash_${k}_$view.png"] = "$PSScriptRoot\build\weapons\flash_${k}_$view.png" } }
foreach ($gun in "pistol", "rifle") { foreach ($s in "take", "eject", "insert", "back", "forward") { $files["$target\sounds\${gun}_$s.wav"] = "$PSScriptRoot\build\sounds\${gun}_$s.wav" } }
$files["$target\THIRD-PARTY-LICENSES.txt"] = "$PSScriptRoot\THIRD-PARTY-LICENSES.txt"
foreach ($f in "Unity.InputSystem.dll", "Unity.XR.Management.dll", "Unity.XR.OpenXR.dll") { $files["$target\$f"] = "$runtime\managed\$f" }
# Unity only looks for these inside the game's data folder.
foreach ($f in "Plugins\x86_64\UnityOpenXR.dll", "Plugins\x86_64\openxr_loader.dll", "UnitySubsystems\UnityOpenXR\UnitySubsystemsManifest.json") { $files["$GameDir\$data\$f"] = "$runtime\data\$f" }

if ($Uninstall) {
    foreach ($f in $files.Keys) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f } }
    foreach ($d in "$target\weapons", "$target\sounds", $target, "$GameDir\$data\UnitySubsystems\UnityOpenXR", "$GameDir\$data\UnitySubsystems") {
        if ((Test-Path $d) -and -not (Get-ChildItem $d -Force)) { Remove-Item $d }
    }
    "Removed. BepInEx, the mod loader, is still there in case other mods use it."
    return
}
if (Test-Path "$plugins\TheHouseOfTheDead_VR.dll") { throw "Another VR mod (TheHouseOfTheDead_VR.dll) is installed. Two VR mods cannot run together, so take that one out first." }
foreach ($source in $files.Values) { if (-not (Test-Path $source)) { throw "$source is missing. Run build.ps1 first." } }
if (-not (Test-Path "$GameDir\BepInEx\core\BepInEx.dll")) { Copy-Item "$runtime\loader\*" $GameDir -Recurse -Force }
foreach ($f in $files.Keys) {
    New-Item -ItemType Directory -Force (Split-Path $f) | Out-Null
    Copy-Item -LiteralPath $files[$f] $f -Force
}
"Installed $($files.Count) files. Settings appear in BepInEx\config\HotdVrPlus.cfg after the first start."
