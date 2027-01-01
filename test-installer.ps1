# Runs the setup file silently against a stand-in game folder. The real game is not touched.
$ErrorActionPreference = "Stop"
$setup = Get-ChildItem "$PSScriptRoot\build\installer\HotdVrPlus-Setup-*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C5E0B7A-52C1-4B0E-9C4B-3B0D7C0A61F2}_is1"
if (Test-Path $key) { throw "The mod is already installed with the setup file. Uninstall it before this test, or the test would remove its entry." }
$root = "$PSScriptRoot\build\installertest"
if (Test-Path $root) { Remove-Item $root -Recurse }
$game = "$root\Game with spaces"
$mine = "$game\BepInEx\plugins\HotdVrPlus"
$data = "$game\The House of the Dead Remake_Data"
New-Item -ItemType Directory -Force "$game\BepInEx\plugins", "$game\BepInEx\config", "$data\Plugins\x86_64" | Out-Null
Set-Content "$data\Plugins\x86_64\fmodstudio.dll" "stand-in"
$failures = 0
function Test-That($name, $ok) { if ($ok) { "PASS $name" } else { "FAIL $name"; $script:failures++ } }
# Laid out like a player's own Unity build, from the files on this PC.
$unity = "$root\Unity build"
$unityFiles = [ordered]@{
    "Managed\Unity.InputSystem.dll" = "$mine\Unity.InputSystem.dll"; "Managed\Unity.XR.Management.dll" = "$mine\Unity.XR.Management.dll"
    "Managed\Unity.XR.OpenXR.dll" = "$mine\Unity.XR.OpenXR.dll"; "Plugins\x86_64\UnityOpenXR.dll" = "$data\Plugins\x86_64\UnityOpenXR.dll"
    "UnitySubsystems\UnityOpenXR\UnitySubsystemsManifest.json" = "$data\UnitySubsystems\UnityOpenXR\UnitySubsystemsManifest.json" }
foreach ($f in $unityFiles.Keys) {
    New-Item -ItemType Directory -Force (Split-Path "$unity\Empty_Data\$f") | Out-Null
    Copy-Item "$PSScriptRoot\build\runtime\$(if ($f -like 'Managed*') { $f } else { "data\$f" })" "$unity\Empty_Data\$f"
}
function Start-Setup($log, $from = $unity) {
    $more = if ($from) { " /UNITYFILES=`"$from`"" } else { "" }
    $p = Start-Process $setup.FullName "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /DIR=`"$game`" /LOG=`"$root\$log.txt`"$more" -PassThru
    if (-not $p.WaitForExit(120000)) { $p.Kill(); return -1 }
    $p.ExitCode
}
function Get-Mine { @(Get-ChildItem $mine -Recurse -File -ErrorAction SilentlyContinue) }

$code = Start-Setup "nogame"
Test-That "refuses a folder without the game" ($code -ne 0 -and -not (Test-Path $mine))
Set-Content "$game\The House of the Dead Remake.exe" "stand-in"
Set-Content "$game\BepInEx\plugins\TheHouseOfTheDead_VR.dll" "stand-in"
$code = Start-Setup "othermod"
Test-That "refuses a game with another VR mod" ($code -ne 0 -and -not (Test-Path $mine))
Remove-Item "$game\BepInEx\plugins\TheHouseOfTheDead_VR.dll"
Set-Content "$game\BepInEx\config\HotdVrPlus.cfg" "my settings"

# A harmless program under the game's name stands in for the running game.
Copy-Item "$env:SystemRoot\System32\PING.EXE" "$root\The House of the Dead Remake.exe"
$running = Start-Process "$root\The House of the Dead Remake.exe" "-n 60 127.0.0.1" -PassThru -WindowStyle Hidden
$code = Start-Setup "running"
Test-That "refuses while the game is running" (-not $running.HasExited -and $code -ne 0 -and -not (Test-Path $mine))
if (-not $running.HasExited) { $running.Kill(); $running.WaitForExit() }

$code = Start-Setup "nounity" ""
Test-That "refuses without the Unity files" ($code -ne 0 -and -not (Test-Path $mine))
Copy-Item $unity "$root\Partial" -Recurse
Remove-Item "$root\Partial\Empty_Data\Plugins\x86_64\UnityOpenXR.dll"
$code = Start-Setup "partial" "$root\Partial"
Test-That "refuses when one Unity file is missing, and names it" ($code -ne 0 -and -not (Test-Path $mine) -and (Select-String "$root\partial.txt" -Pattern "    UnityOpenXR.dll" -Quiet) -and -not (Select-String "$root\partial.txt" -Pattern "    Unity.InputSystem.dll" -Quiet))
Copy-Item "$env:SystemRoot\System32\PING.EXE" "$root\Partial\Empty_Data\Plugins\x86_64\UnityOpenXR.dll"
$code = Start-Setup "wrongversion" "$root\Partial"
Test-That "refuses another version of a Unity file" ($code -ne 0 -and -not (Test-Path $mine) -and (Select-String "$root\wrongversion.txt" -Pattern "needs OpenXR Plugin 1.4.2" -Quiet))

# The second round gives no folder: the Unity files are in the game by then.
foreach ($round in "install", "install again over it") {
    if ($round -ne "install") { Set-Content "$mine\HotdVrPlus.dll" "old version" }
    $code = Start-Setup ($round -replace ' ', '') $(if ($round -eq "install") { $unity } else { "" })
    $files = Get-Mine
    $wrong = @($files | Where-Object {
        $rel = $_.FullName.Substring($mine.Length + 1)
        $source = if ($rel -like "weapons\*" -or $rel -like "sounds\*") { "$PSScriptRoot\build\$rel" } elseif ($rel -like "*.txt") { "$PSScriptRoot\$rel" } elseif ($rel -like "Unity*") { "$PSScriptRoot\build\runtime\managed\$rel" } else { "$PSScriptRoot\build\HotdVrPlus\$rel" }
        (Get-FileHash $source).Hash -ne (Get-FileHash $_.FullName).Hash })
    Test-That "${round}: 100 correct files (exit $code, $($files.Count) files, $($wrong.Count) wrong)" ($code -eq 0 -and $files.Count -eq 100 -and $wrong.Count -eq 0)
}
foreach ($part in "loader", "data") {
    $from = "$PSScriptRoot\build\runtime\$part"; $to = if ($part -eq "data") { $data } else { $game }
    $bad = @(Get-ChildItem $from -Recurse -File | Where-Object { $f = $to + $_.FullName.Substring((Resolve-Path $from).Path.Length); -not (Test-Path $f) -or (Get-FileHash $f).Hash -ne (Get-FileHash $_.FullName).Hash })
    Test-That "every $part file is in place ($($bad.Count) wrong)" ($bad.Count -eq 0)
}
$taken = @(Select-String "$root\install.txt" -Pattern "Source: .*Unity build" ).Count
foreach ($f in $unityFiles.Keys) { if (-not (Test-Path $unityFiles[$f]) -or (Get-FileHash $unityFiles[$f]).Hash -ne (Get-FileHash "$unity\Empty_Data\$f").Hash) { $taken = "wrong $f" } }
Test-That "the Unity files are the player's own ($taken)" ($taken -notlike "wrong*")
$packed = @(Select-String "$PSScriptRoot\build\installer\packed.txt" -Pattern "UnityOpenXR.dll|Unity\.InputSystem|Unity\.XR|UnitySubsystemsManifest")
Test-That "no Unity file is packed in the setup file ($($packed.Count))" ((Get-Item "$PSScriptRoot\build\installer\packed.txt").Length -gt 0 -and $packed.Count -eq 0)
Test-That "appears in Windows' list of apps" (Test-Path $key)

$uninstaller = "$game\BepInEx\HotdVrPlus-uninstall"
$p = Start-Process "$uninstaller\unins000.exe" "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" -PassThru
[void]$p.WaitForExit(60000)
for ($i = 0; $i -lt 40 -and ((Test-Path $mine) -or (Test-Path $uninstaller)); $i++) { Start-Sleep -Milliseconds 250 }   # it finishes from a temporary copy
Test-That "uninstall removes its folders" (-not (Test-Path $mine) -and -not (Test-Path $uninstaller))
Test-That "uninstall removes its entry" (-not (Test-Path $key))
$left = @(Get-ChildItem $game -Recurse -File | Where-Object FullName -notlike "*\BepInEx\core\*" | ForEach-Object Name | Sort-Object) -join ", "
Test-That "the game, the mod loader and the settings stay ($left)" ($left -eq "doorstop_config.ini, fmodstudio.dll, HotdVrPlus.cfg, The House of the Dead Remake.exe, winhttp.dll" -and (Test-Path "$game\BepInEx\core\BepInEx.dll"))
"found through Steam: " + (Select-String "$root\install.txt" -Pattern "Game found: (.*)$" | ForEach-Object { $_.Matches[0].Groups[1].Value })
"DONE failures=$failures"
