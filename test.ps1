param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake",
    [string]$RunDir = "$PSScriptRoot\build\testrun",
    [int]$Seconds = 170
)
# Headless test: no window, no sound, no headset, no Steam, no saving. The installed game is only read.
$ErrorActionPreference = "Stop"
$data = "The House of the Dead Remake_Data"
$exe = "The House of the Dead Remake.exe"
$out = "$PSScriptRoot\build\testout"

# Tip: loading is slow and uneven from a hard drive. Put a real copy of the data folder in RunDir on an SSD first and it is used instead of a link.
if (-not (Test-Path "$RunDir\$exe")) {
    New-Item -ItemType Directory -Force $RunDir | Out-Null
    foreach ($f in $exe, "UnityPlayer.dll", "UnityCrashHandler64.exe", "winhttp.dll", "doorstop_config.ini") { Copy-Item "$GameDir\$f" $RunDir }
    Copy-Item "$GameDir\MonoBleedingEdge" $RunDir -Recurse
    # A link to the 7 GB of game data. To delete this folder safely, remove the link first: cmd /c rmdir "<link>"
    if (-not (Test-Path "$RunDir\$data")) { New-Item -ItemType Junction -Path "$RunDir\$data" -Target "$GameDir\$data" | Out-Null }
    New-Item -ItemType Directory -Force "$RunDir\BepInEx" | Out-Null
    foreach ($d in "core", "config") { Copy-Item "$GameDir\BepInEx\$d" "$RunDir\BepInEx" -Recurse }
    New-Item -ItemType Directory -Force "$RunDir\BepInEx\plugins" | Out-Null
    Copy-Item "$GameDir\BepInEx\plugins\*" "$RunDir\BepInEx\plugins" -Recurse
}
$mine = "$RunDir\BepInEx\plugins\HotdVrPlus"
New-Item -ItemType Directory -Force "$mine\weapons", $out | Out-Null
Copy-Item "$PSScriptRoot\build\HotdVrPlus\HotdVrPlus.dll", "$PSScriptRoot\build\HotdVrPlus.Test\HotdVrPlus.Test.dll" $mine
Copy-Item "$PSScriptRoot\build\weapons\*" "$mine\weapons" -Include *.hvm, *_base.png, *_mrao.png, *_normal.png
Get-ChildItem $out -File | Where-Object { $_.Name -match '^(result\.txt|player\.log|(game|eye)_.*\.png)$' } | Remove-Item

$env:HOTD_TEST_OUT = $out
$env:XR_RUNTIME_JSON = "$out\no-headset.json"   # does not exist, so no VR software is started
$p = Start-Process "$RunDir\$exe" "-batchmode -logFile `"$out\player.log`"" -WorkingDirectory $RunDir -PassThru -WindowStyle Hidden
if (-not $p.WaitForExit($Seconds * 1000)) { $p.Kill(); "killed after $Seconds s" }
if (Test-Path "$out\result.txt") { Get-Content "$out\result.txt" } else { "no result written" }
