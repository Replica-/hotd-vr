param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake",
    [switch]$Uninstall
)
# Adds one folder to the VR mod's plugins, or removes it with -Uninstall. No existing file is changed.
$ErrorActionPreference = "Stop"
if (Get-Process "The House of the Dead Remake" -ErrorAction SilentlyContinue) { throw "Close the game first." }
$target = "$GameDir\BepInEx\plugins\HotdVrPlus"
$models = "pistol", "pistol_compact", "pistol_hunter", "assaultrifle", "assaultrifle_cqb", "assaultrifle_marksman", "crossbow", "crossbow_scout", "crossbow_tactical",
    "grenadelauncher", "grenadelauncher_sawnoff", "grenadelauncher_heavy", "stakegun", "stakegun_silver", "stakegun_industrial"
$files = @("HotdVrPlus.dll") + @($models | ForEach-Object {
    "weapons\$_.hvm"; "weapons\${_}_base.png"; "weapons\${_}_mrao.png"; "weapons\${_}_normal.png" })
if ($Uninstall) {
    foreach ($f in $files) { if (Test-Path "$target\$f") { Remove-Item "$target\$f" } }
    foreach ($d in "$target\weapons", $target) { if ((Test-Path $d) -and -not (Get-ChildItem $d)) { Remove-Item $d } }
    "Removed. The original VR mod works as before."
    return
}
if (-not (Test-Path "$GameDir\BepInEx\plugins\TheHouseOfTheDead_VR.dll")) { throw "The VR mod was not found in $GameDir." }
New-Item -ItemType Directory -Force "$target\weapons" | Out-Null
foreach ($f in $files) {
    $source = if ($f -like "weapons\*") { "$PSScriptRoot\build\$f" } else { "$PSScriptRoot\build\HotdVrPlus\$f" }
    Copy-Item $source "$target\$f"
}
"Installed $($files.Count) files to $target. Settings appear in BepInEx\config\HotdVrPlus.cfg after the first start."
