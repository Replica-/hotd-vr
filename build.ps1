param([string]$GameDir = "D:\SteamLibrary\steamapps\common\THE HOUSE OF THE DEAD Remake")
# Builds the plugin and the test harness. Nothing is copied into the game; see install.ps1 for that.
$ErrorActionPreference = "Stop"
$ref = "$PSScriptRoot\build\ref"
New-Item -ItemType Directory -Force $ref | Out-Null

# Unpack the VR injector from the mod, only to compile against it.
$asm = [Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes("$GameDir\BepInEx\plugins\TheHouseOfTheDead_VR.dll"))
$packed = $asm.GetManifestResourceStream("costura.unityvr_bepinex_post2020_x64.dll.compressed")
$inflate = New-Object IO.Compression.DeflateStream($packed, [IO.Compression.CompressionMode]::Decompress)
$file = [IO.File]::Create("$ref\UnityVR_Bepinex_post2020_x64.dll")
$inflate.CopyTo($file); $file.Close()

foreach ($p in "plugin\HotdVrPlus.csproj", "test\HotdVrPlus.Test.csproj") {
    if (-not (Test-Path "$PSScriptRoot\$p")) { continue }
    $name = [IO.Path]::GetFileNameWithoutExtension($p)
    dotnet build "$PSScriptRoot\$p" -c Release -o "$PSScriptRoot\build\$name" --nologo -v q -clp:ErrorsOnly "-p:GameDir=$GameDir"
    if ($LASTEXITCODE -ne 0) { throw "$name failed to build" }
    "$name built"
}
