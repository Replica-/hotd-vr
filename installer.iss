; Windows installer. Build it with build-installer.ps1, which passes AppVersion.
; It contains the mod, BepInEx (the mod loader) and Unity's OpenXR plugin. Nothing in it is from the game.
#ifndef AppVersion
  #error Run build-installer.ps1 instead
#endif
#define GameExe "The House of the Dead Remake.exe"
#define Mine "{app}\BepInEx\plugins\HotdVrPlus"
#define Data "{app}\The House of the Dead Remake_Data"

[Setup]
AppId={{7C5E0B7A-52C1-4B0E-9C4B-3B0D7C0A61F2}
AppName=House of the Dead VR Plus
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
OutputDir=build\installer
OutputBaseFilename=HotdVrPlus-Setup-{#AppVersion}
DefaultDirName={code:GameFolder}
AppendDefaultDirName=no
DisableDirPage=no
DirExistsWarning=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UninstallFilesDir={app}\BepInEx\HotdVrPlus-uninstall
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
SetupLogging=yes

[Messages]
WelcomeLabel2=This lets you play THE HOUSE OF THE DEAD: Remake in VR, with motion controls, two ways to reload, changeable buttons and 15 weapon models.%n%nYou need the game and a headset that works with SteamVR or another OpenXR program. Close the game before you continue.
SelectDirDesc=Where is the game installed?
SelectDirLabel3=Setup will add the files to the game in this folder. No game file is changed.
SelectDirBrowseLabel=If this is not the folder with "{#GameExe}", click Browse.
FinishedLabelNoIcons=The mod is installed. Start SteamVR first, then the game. The settings are on the VR tab in the game's options.%n%nIf it is not smooth, set Graphics detail to Fastest.
FinishedLabel=The mod is installed. Start SteamVR first, then the game. The settings are on the VR tab in the game's options.%n%nIf it is not smooth, set Graphics detail to Fastest.

[Files]
Source: "build\HotdVrPlus\HotdVrPlus.dll"; DestDir: "{#Mine}"; Flags: ignoreversion
Source: "build\runtime\managed\*.dll"; DestDir: "{#Mine}"; Flags: ignoreversion
Source: "build\runtime\data\*"; DestDir: "{#Data}"; Flags: ignoreversion recursesubdirs
; The mod loader stays behind on uninstall, because other mods may use it. One that is already there is kept.
Source: "build\runtime\loader\*"; DestDir: "{app}"; Flags: onlyifdoesntexist uninsneveruninstall recursesubdirs
Source: "build\weapons\*.hvm"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\*_base.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\*_mrao.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\*_normal.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\flash_*.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "THIRD-PARTY-LICENSES.txt"; DestDir: "{#Mine}"; Flags: ignoreversion

[UninstallDelete]
; Only when empty, in case install.ps1 made these folders before.
Type: dirifempty; Name: "{#Mine}\weapons"
Type: dirifempty; Name: "{#Mine}"
Type: dirifempty; Name: "{#Data}\UnitySubsystems\UnityOpenXR"
Type: dirifempty; Name: "{#Data}\UnitySubsystems"

[Code]
var
  Found: String;

function IsGame(Folder: String): Boolean;
begin
  Result := (Folder <> '') and FileExists(AddBackslash(Folder) + '{#GameExe}');
end;

{ The part of a "key" "value" line after the key, or nothing if it is another key. }
function VdfValue(Line, Key: String): String;
var
  At: Integer;
begin
  Result := '';
  Line := Trim(Line);
  if Pos('"' + Key + '"', Line) <> 1 then Exit;
  Delete(Line, 1, Length(Key) + 2);
  At := Pos('"', Line);
  if At = 0 then Exit;
  Delete(Line, 1, At);
  At := Pos('"', Line);
  if At = 0 then Exit;
  Result := Copy(Line, 1, At - 1);
  StringChangeEx(Result, '\\', '\', True);
end;

function InLibrary(Library: String): String;
begin
  Result := AddBackslash(Library) + 'steamapps\common\THE HOUSE OF THE DEAD Remake';
  if not IsGame(Result) then Result := '';
end;

function FindGame: String;
var
  Steam, Library: String;
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  if not RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', Steam) then
    if not RegQueryStringValue(HKLM32, 'SOFTWARE\Valve\Steam', 'InstallPath', Steam) then
      Steam := ExpandConstant('{commonpf32}\Steam');
  StringChangeEx(Steam, '/', '\', True);
  Log('Steam: ' + Steam);
  Result := InLibrary(Steam);
  if (Result <> '') or not LoadStringsFromFile(Steam + '\steamapps\libraryfolders.vdf', Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Library := VdfValue(Lines[I], 'path');
    if Library <> '' then Result := InLibrary(Library);
    if Result <> '' then Exit;
  end;
end;

function InitializeSetup: Boolean;
begin
  Found := FindGame;
  Log('Game found: ' + Found);
  Result := True;
end;

function GameFolder(Param: String): String;
begin
  Result := Found;
  if Result = '' then Result := ExpandConstant('{commonpf32}\Steam\steamapps\common\THE HOUSE OF THE DEAD Remake');
end;

function GameRunning: Boolean;
var
  Locator, Wmi, Games: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Locator.ConnectServer('.', 'root\CIMV2');
    Games := Wmi.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = "{#GameExe}"');
    Result := Games.Count > 0;
  except
    Log('Could not check whether the game is running: ' + GetExceptionMessage);
  end;
end;

{ What is wrong with the chosen folder, or nothing. }
function Problem(Folder: String): String;
begin
  Result := '';
  if not IsGame(Folder) then
    Result := 'The game was not found in this folder:' + #13#10 + Folder + #13#10#13#10 + 'Choose the folder that contains "{#GameExe}".'
  else if FileExists(AddBackslash(Folder) + 'BepInEx\plugins\TheHouseOfTheDead_VR.dll') then
    Result := 'Another VR mod (TheHouseOfTheDead_VR.dll) is installed in this game.' + #13#10#13#10 + 'Two VR mods cannot run together. Take that one out of BepInEx\plugins, then run this setup again.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Text: String;
begin
  Result := True;
  if (CurPageID <> wpSelectDir) or WizardSilent then Exit;
  Text := Problem(WizardDirValue);
  if Text <> '' then
  begin
    MsgBox(Text, mbError, MB_OK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := Problem(WizardDirValue);
  if (Result = '') and GameRunning then
    Result := 'The game is running. Close it, then try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := not GameRunning;
  if not Result then
    SuppressibleMsgBox('The game is running. Close it, then try again.', mbError, MB_OK, IDOK);
end;
