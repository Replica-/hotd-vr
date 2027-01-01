# Packs the built mod into one setup file in build\installer. Needs Inno Setup 6.
# Run build.ps1 and build-weapons.ps1 first; this refuses to pack anything missing or out of date.
$ErrorActionPreference = "Stop"
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe" |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 was not found." }

$dll = Get-Item "$PSScriptRoot\build\HotdVrPlus\HotdVrPlus.dll"
$newer = Get-ChildItem "$PSScriptRoot\plugin" -File | Where-Object { $_.LastWriteTime -gt $dll.LastWriteTime }
if ($newer) { throw "Run build.ps1 first. Changed since the last build: $($newer.Name -join ', ')" }

if (@(Get-ChildItem "$PSScriptRoot\build\runtime" -Recurse -File).Count -lt 26) { throw "build\runtime is not complete. Run get-runtime.ps1." }
$weapons = "$PSScriptRoot\build\weapons"
$models = @(Get-ChildItem $weapons -Filter *.hvm)
if ($models.Count -ne 23) { throw "Expected 19 weapon models, 3 shells and the glove in build\weapons, found $($models.Count). Run build-weapons.ps1." }
foreach ($m in $models) {
    foreach ($map in "base", "mrao", "normal") {
        if (-not (Test-Path "$weapons\$($m.BaseName)_$map.png")) { throw "Missing $($m.BaseName)_$map.png. Run build-weapons.ps1." }
    }
}

foreach ($kind in "pistol", "rifle", "launcher", "gas") {
    foreach ($view in "side", "front") { if (-not (Test-Path "$weapons\flash_${kind}_$view.png")) { throw "Missing flash_${kind}_$view.png. Run build.ps1." } }
}

if (@(Get-ChildItem "$PSScriptRoot\build\sounds" -Filter *.wav).Count -ne 10) { throw "Expected 10 sounds in build\sounds. Run build.ps1." }

$version = ([xml](Get-Content "$PSScriptRoot\plugin\HotdVrPlus.csproj")).Project.PropertyGroup.Version
New-Item -ItemType Directory -Force "$PSScriptRoot\build\installer" | Out-Null
$log = & $iscc "/DAppVersion=$version" "$PSScriptRoot\installer.iss"
if ($LASTEXITCODE -ne 0) { $log | Select-Object -Last 15; throw "Inno Setup failed" }
# Every file that went in. Unity's must not be among them.
$packed = @($log | Where-Object { $_ -match "^\s*Compressing: " })
$packed | Set-Content "$PSScriptRoot\build\installer\packed.txt" -Encoding utf8
if ($packed.Count -lt 80) { throw "Could not list what was packed." }
if ($packed -match "UnityOpenXR.dll|Unity\.InputSystem|Unity\.XR|UnitySubsystemsManifest") { throw "A Unity file was packed. Its licence does not allow that." }
$setup = Get-Item "$PSScriptRoot\build\installer\HotdVrPlus-Setup-$version.exe"
"$($setup.FullName) ($([math]::Round($setup.Length / 1MB)) MB)"
