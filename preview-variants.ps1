param([string]$Out = "$PSScriptRoot\build\variants", [string]$Only = "")
# Renders a preview of every version of every weapon and puts them on one sheet. Bakes and installs nothing.
$blender = "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe"
$versions = [ordered]@{
    pistol = 'standard', 'compact', 'hunter'; assaultrifle = 'standard', 'cqb', 'marksman'; crossbow = 'standard', 'scout', 'tactical'
    grenadelauncher = 'standard', 'sawnoff', 'heavy'; stakegun = 'standard', 'silver', 'industrial'
}
New-Item -ItemType Directory -Force $Out | Out-Null
$jobs = @(foreach ($w in $versions.Keys) { foreach ($v in $versions[$w]) { if (-not $Only -or "${w}_$v" -match $Only) { , @($w, $v) } } })
# Two at a time: modelling runs on the processor and only the short render needs the GPU.
$running = @()
foreach ($j in $jobs) {
    while (@($running | Where-Object { -not $_.HasExited }).Count -ge 2) { Start-Sleep -Milliseconds 200 }
    $log = "$Out\$($j[0])_$($j[1]).log"
    $running += Start-Process $blender -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError "$log.err" -ArgumentList `
        "-b --factory-startup --python-exit-code 1 -P `"$PSScriptRoot\blender\build_weapons.py`" -- $($j[0]) `"$Out`" --variant $($j[1]) --preview-only"
}
$running | Wait-Process
foreach ($j in $jobs) {
    $log = "$Out\$($j[0])_$($j[1]).log"
    $r = Select-String -Path $log -Pattern "^RESULT"
    if ($r) { $r.Line } else { "FAILED $($j -join ' ')"; Get-Content $log, "$log.err" -Tail 8 }
}
Add-Type -AssemblyName System.Drawing
$sheet = New-Object Drawing.Bitmap 1920, 1800
$g = [Drawing.Graphics]::FromImage($sheet); $g.InterpolationMode = 'HighQualityBicubic'; $g.TextRenderingHint = 'AntiAlias'
$font = New-Object Drawing.Font "Segoe UI", 17
$y = 0
foreach ($w in $versions.Keys) {
    $x = 0
    foreach ($v in $versions[$w]) {
        $file = if ($v -eq 'standard') { "$Out\${w}_preview.png" } else { "$Out\${w}_${v}_preview.png" }
        if (Test-Path $file) { $m = [Drawing.Image]::FromFile($file); $g.DrawImage($m, $x, $y, 640, 360); $m.Dispose() }
        $g.DrawString("$w - $v", $font, [Drawing.Brushes]::White, ($x + 12), ($y + 8))
        $x += 640
    }
    $y += 360
}
$g.Dispose(); $sheet.Save("$Out\all-variants.png"); $sheet.Dispose()
"sheet: $Out\all-variants.png"
