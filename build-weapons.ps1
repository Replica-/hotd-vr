param([string]$Out = "$PSScriptRoot\build\weapons", [string]$Only = "", [int]$Size = 2048)
# Models, bakes and exports every version of every weapon. -Only takes a pattern such as "pistol".
$blender = "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe"
$names = 'pistol_black', 'assaultrifle_black', 'grenadelauncher_black', 'stakegun_black', 'pistol', 'pistol_compact', 'pistol_hunter', 'assaultrifle', 'assaultrifle_cqb', 'assaultrifle_marksman', 'crossbow', 'crossbow_scout',
    'crossbow_tactical', 'grenadelauncher', 'grenadelauncher_sawnoff', 'grenadelauncher_heavy', 'stakegun', 'stakegun_silver', 'stakegun_industrial'
New-Item -ItemType Directory -Force $Out | Out-Null
$todo = @($names | Where-Object { $_ -match $Only })
# Two at a time: modelling uses the processor, only baking needs the GPU.
$running = @{}
foreach ($n in $todo) {
    while (@($running.Values | Where-Object { -not $_.HasExited }).Count -ge 2) { Start-Sleep -Milliseconds 200 }
    $weapon, $variant = $n -split '_'
    if (-not $variant) { $variant = 'standard' }
    $running[$n] = Start-Process $blender -PassThru -WindowStyle Hidden -RedirectStandardOutput "$Out\$n.log" -RedirectStandardError "$Out\$n.err" -ArgumentList `
        "-b --factory-startup --python-exit-code 1 -P `"$PSScriptRoot\blender\build_weapons.py`" -- $weapon `"$Out`" --variant $variant --size $Size"
}
$running.Values | Wait-Process
$bad = 0
foreach ($n in $todo) {
    $ok = Select-String -Path "$Out\$n.log" -Pattern "^EXPORTED" -Quiet
    if ($ok) { "$n ok" } else { $bad++; "$n FAILED"; Get-Content "$Out\$n.log", "$Out\$n.err" | Select-String "BLOCKED|Error" | Select-Object -First 4 | ForEach-Object Line }
}
exit $bad
