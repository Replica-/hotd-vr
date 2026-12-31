param([string]$Out = "$PSScriptRoot\assets\effects", [string[]]$Kinds = @("pistol", "rifle", "launcher", "gas"), [switch]$SkipFlash)
# Renders the muzzle flashes and makes the empty shells with Blender. The results are in the repository, so this is only needed to change them.
$ErrorActionPreference = "Stop"
$blender = "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe"
$frames = "$PSScriptRoot\build\flash-frames"
New-Item -ItemType Directory -Force $Out, $frames | Out-Null

# Other tools on this PC time games on the same graphics card, so take turns with them.
$turn = New-Object Threading.Mutex $false, "Local\vr-gpu-timing"
function Use-Card([scriptblock]$Work) {
    try { $mine = $turn.WaitOne(300000) } catch [Threading.AbandonedMutexException] { $mine = $true }
    if (-not $mine) { throw "The graphics card is still taken." }
    try { & $Work } finally { $turn.ReleaseMutex() }
}
function Invoke-Blender([string]$Name, [string]$Arguments) {
    $p = Start-Process $blender "-b --factory-startup --python-exit-code 1 $Arguments" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$frames\$Name.log" -RedirectStandardError "$frames\$Name.err"
    $null = $p.Handle   # keeps the exit code
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { Get-Content "$frames\$Name.log", "$frames\$Name.err" -Tail 12; throw "Blender failed on $Name" }
}

Use-Card { Invoke-Blender "shells" "-P `"$PSScriptRoot\blender\shells.py`" -- `"$Out`"" }
"shells ok"
if ($SkipFlash) { return }
foreach ($kind in $Kinds) {
    Use-Card { Invoke-Blender $kind "-P `"$PSScriptRoot\blender\muzzle_flash.py`" -- $kind `"$frames`" --size 512 --variants 2" }
    # One picture each: a row for every flash, a column for every step.
    foreach ($view in "side", "front") {
        $in = foreach ($v in 0, 1) { foreach ($s in 0..3) { "-i"; "$frames\${kind}_${view}_${v}_${s}.png" } }
        & ffmpeg -v error -y @in -filter_complex "[0][1][2][3]hstack=4[a];[4][5][6][7]hstack=4[b];[a][b]vstack,format=rgb24" -frames:v 1 "$Out\flash_${kind}_$view.png"
        if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on $kind $view" }
        python "$PSScriptRoot\blender\flash_alpha.py" "$Out\flash_${kind}_$view.png"
        if ($LASTEXITCODE -ne 0) { throw "flash_alpha.py failed on $kind $view" }
    }
    "$kind ok"
}
