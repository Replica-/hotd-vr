param([string]$Out = "$PSScriptRoot\build\weapons", [string[]]$Weapons = @('pistol','assaultrifle','crossbow','grenadelauncher','stakegun'), [int]$Size = 2048)
# One at a time: they all share a single GPU, so running them together is slower.
$blender = "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe"
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($w in $Weapons) {
    $t = Get-Date
    & $blender -b --factory-startup --python-exit-code 1 -P "$PSScriptRoot\blender\build_weapons.py" -- $w $Out --size $Size *> "$Out\$w.log"
    "$w exit=$LASTEXITCODE seconds=$([int]((Get-Date) - $t).TotalSeconds)"
}
