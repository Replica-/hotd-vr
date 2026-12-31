param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake",
    [string]$RunDir = "$PSScriptRoot\build\testrun",
    [int]$Seconds = 200,
    [string[]]$Parts = @("looks", "controls", "realistic", "menu"),   # also: speed, profile, scripts
    [string]$GameArgs = "-force-gfx-mt"   # with no window Unity draws on one thread; real play does not, so timings force it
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
Get-ChildItem $out -File | Where-Object { $_.Name -match '^(result\.txt|player\.log|(game|eye|ads|clip|menu)_.*\.png)$' } | Remove-Item
foreach ($part in $Parts) { if (Test-Path "$out\$part") { Remove-Item "$out\$part" -Recurse } }

$env:XR_RUNTIME_JSON = "$out\no-headset.json"   # does not exist, so no VR software is started
$runs = [ordered]@{}
# Timings only count while nothing else tests on this graphics card. Other test tools on this PC use the same name.
$turn = New-Object Threading.Mutex $false, "Local\vr-gpu-timing"
$timing = [bool]($Parts | Where-Object { $_ -in "speed", "profile", "scripts" })
if ($timing) {
    try { $mine = $turn.WaitOne(300000) } catch [Threading.AbandonedMutexException] { $mine = $true }
    if (-not $mine) { "The graphics card is still taken."; exit 1 }
    "GPU before (load, clock): $(nvidia-smi --query-gpu=utilization.gpu,clocks.gr --format=csv,noheader)"
}
foreach ($part in $Parts) {
    # One at a time: a second copy of the game hangs at startup while another is running.
    foreach ($p in $runs.Values) { if (-not $p.WaitForExit(($Seconds + 30) * 1000)) { $p.Kill() } }
    New-Item -ItemType Directory -Force "$out\$part" | Out-Null
    $env:HOTD_TEST_ONLY = $part
    $env:HOTD_TEST_OUT = "$out\$part"
    $runs[$part] = Start-Process "$RunDir\$exe" "-batchmode $(if ($timing) { $GameArgs }) -logFile `"$out\$part\player.log`"" -WorkingDirectory $RunDir -PassThru -WindowStyle Hidden
}
$bad = 0
foreach ($part in $Parts) {
    $p = $runs[$part]
    # The test ends itself after 200 s; this is for a game that hangs.
    $left = [int]($Seconds + 30 - ((Get-Date) - $p.StartTime).TotalSeconds)
    if (-not $p.WaitForExit([Math]::Max($left, 1) * 1000)) { $p.Kill(); "killed $part" }
    "== $part"
    if (Test-Path "$out\$part\result.txt") {
        $lines = Get-Content "$out\$part\result.txt"
        $lines | Where-Object { $_ -match '^(PASS|FAIL|DONE|SPEED)' }
        if (-not ($lines -match '^DONE failures=0')) { $bad++ }
    } else { $bad++; "no result written" }
}
if ($timing) { $turn.ReleaseMutex() }
exit $bad
