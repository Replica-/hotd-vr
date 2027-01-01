; Windows installer. Build it with build-installer.ps1, which passes AppVersion.
; It contains the mod, BepInEx (the mod loader) and Khronos' OpenXR loader. Nothing in it is from the game or from Unity:
; the player supplies Unity's files, because its licences do not clearly allow a mod to pass them on.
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
FinishedLabelNoIcons=The mod is installed. Start SteamVR first, then the game. The settings are on the VR tab in the game's options.%n%nIf it is not smooth, turn Sharpness down.
FinishedLabel=The mod is installed. Start SteamVR first, then the game. The settings are on the VR tab in the game's options.%n%nIf it is not smooth, turn Sharpness down.

[Files]
Source: "build\HotdVrPlus\HotdVrPlus.dll"; DestDir: "{#Mine}"; Flags: ignoreversion
Source: "build\runtime\data\Plugins\x86_64\openxr_loader.dll"; DestDir: "{#Data}\Plugins\x86_64"; Flags: ignoreversion
; Unity's files come from the player's own folder. Ones that are in the game already stay as they are.
Source: "{code:UnitySource|0}"; DestDir: "{#Mine}"; DestName: "Unity.InputSystem.dll"; Flags: external ignoreversion; Check: UnityWanted(0)
Source: "{code:UnitySource|1}"; DestDir: "{#Mine}"; DestName: "Unity.XR.Management.dll"; Flags: external ignoreversion; Check: UnityWanted(1)
Source: "{code:UnitySource|2}"; DestDir: "{#Mine}"; DestName: "Unity.XR.OpenXR.dll"; Flags: external ignoreversion; Check: UnityWanted(2)
Source: "{code:UnitySource|3}"; DestDir: "{#Data}\Plugins\x86_64"; DestName: "UnityOpenXR.dll"; Flags: external ignoreversion; Check: UnityWanted(3)
Source: "{code:UnitySource|4}"; DestDir: "{#Data}\UnitySubsystems\UnityOpenXR"; DestName: "UnitySubsystemsManifest.json"; Flags: external ignoreversion; Check: UnityWanted(4)
Source: "UNITY-FILES.txt"; DestDir: "{#Mine}"; Flags: ignoreversion
; The mod loader stays behind on uninstall, because other mods may use it. One that is already there is kept.
Source: "build\runtime\loader\*"; DestDir: "{app}"; Flags: onlyifdoesntexist uninsneveruninstall recursesubdirs
Source: "build\weapons\*.hvm"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\*_base.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\*_mrao.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\*_normal.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\weapons\flash_*.png"; DestDir: "{#Mine}\weapons"; Flags: ignoreversion
Source: "build\sounds\*.wav"; DestDir: "{#Mine}\sounds"; Flags: ignoreversion
Source: "THIRD-PARTY-LICENSES.txt"; DestDir: "{#Mine}"; Flags: ignoreversion

[UninstallDelete]
; Only when empty, in case install.ps1 made these folders before.
Type: dirifempty; Name: "{#Mine}\weapons"
Type: dirifempty; Name: "{#Mine}\sounds"
Type: dirifempty; Name: "{#Mine}"
Type: dirifempty; Name: "{#Data}\UnitySubsystems\UnityOpenXR"
Type: dirifempty; Name: "{#Data}\UnitySubsystems"

[Code]
const
  UnityLast = 4;

var
  Found: String;
  UnityPage: TInputDirWizardPage;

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

function UnityName(I: Integer): String;
begin
  case I of
    0: Result := 'Unity.InputSystem.dll';
    1: Result := 'Unity.XR.Management.dll';
    2: Result := 'Unity.XR.OpenXR.dll';
    3: Result := 'UnityOpenXR.dll';
  else
    Result := 'UnitySubsystemsManifest.json';
  end;
end;

{ Where the mod needs the file, inside the game folder. }
function UnityTarget(I: Integer): String;
begin
  Result := AddBackslash(WizardDirValue);
  case I of
    0, 1, 2: Result := Result + 'BepInEx\plugins\HotdVrPlus\';
    3: Result := Result + 'The House of the Dead Remake_Data\Plugins\x86_64\';
  else
    Result := Result + 'The House of the Dead Remake_Data\UnitySubsystems\UnityOpenXR\';
  end;
  Result := Result + UnityName(I);
end;

{ Looks in the folder itself and in the places where a Unity build keeps the file. }
function UnityIn(Folder: String; I: Integer): String;
var
  Place: String;
begin
  case I of
    0, 1, 2: Place := 'Managed\';
    3: Place := 'Plugins\x86_64\';
  else
    Place := 'UnitySubsystems\UnityOpenXR\';
  end;
  Result := AddBackslash(Folder) + UnityName(I);
  if FileExists(Result) then Exit;
  Result := AddBackslash(Folder) + Place + UnityName(I);
  if not FileExists(Result) then Result := '';
end;

function UnityFind(Folder: String; I: Integer): String;
var
  Rec: TFindRec;
begin
  Result := '';
  Folder := RemoveBackslashUnlessRoot(Trim(Folder));
  if Folder = '' then Exit;
  Result := UnityIn(Folder, I);
  if (Result <> '') or not FindFirst(AddBackslash(Folder) + '*_Data', Rec) then Exit;
  try
    repeat
      if Rec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
        Result := UnityIn(AddBackslash(Folder) + Rec.Name, I);
    until (Result <> '') or not FindNext(Rec);
  finally
    FindClose(Rec);
  end;
end;

function UnityWanted(I: Integer): Boolean;
begin
  Result := not FileExists(UnityTarget(I));
end;

function UnityWantedAny: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to UnityLast do Result := Result or UnityWanted(I);
end;

function UnitySource(Param: String): String;
begin
  Result := UnityFind(UnityPage.Values[0], StrToInt(Param));
end;

{ What is wrong with the folder for the Unity files, or nothing. }
function UnityProblem: String;
var
  I: Integer;
  Path, Version, Missing: String;
begin
  Result := '';
  Missing := '';
  for I := 0 to UnityLast do
    if UnityWanted(I) then
    begin
      Path := UnityFind(UnityPage.Values[0], I);
      if Path = '' then
        Missing := Missing + #13#10 + '    ' + UnityName(I)
      else if (I = 0) or (I = 3) then
      begin
        { The mod is made for these versions. The other files do not say which version they are. }
        if not GetVersionNumbersString(Path, Version) then Version := 'unknown';
        if (I = 0) and (Pos('1.6.', Version) <> 1) then
          Result := UnityName(I) + ' is version ' + Version + '. The mod needs Input System 1.6.3.';
        if (I = 3) and (Pos('1.4.', Version) <> 1) then
          Result := UnityName(I) + ' is version ' + Version + '. The mod needs OpenXR Plugin 1.4.2.';
      end;
    end;
  if Missing <> '' then
    Result := 'These Unity files were not found in the folder you chose:' + Missing + #13#10#13#10 +
      'Click "How to get them" for the steps. From a command line, use /UNITYFILES="folder".';
end;

procedure UnityHelp(Sender: TObject);
var
  Code: Integer;
begin
  ExtractTemporaryFile('UNITY-FILES.txt');
  ShellExec('open', ExpandConstant('{tmp}\UNITY-FILES.txt'), '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

procedure InitializeWizard;
var
  Help: TNewButton;
begin
  UnityPage := CreateInputDirPage(wpSelectDir, 'Unity files', 'The mod needs five files that you get from Unity.',
    'Unity makes the part that talks to your headset, and its licences do not clearly allow a mod to include it. ' +
    'You make your own copy with Unity''s free editor, once.' + #13#10#13#10 +
    'When you have it, choose the folder of your Unity build, then click Next.', False, '');
  UnityPage.Add('');
  UnityPage.Values[0] := ExpandConstant('{param:UNITYFILES|}');
  Help := TNewButton.Create(UnityPage);
  Help.Parent := UnityPage.Surface;
  Help.Caption := 'How to get them';
  Help.Width := ScaleX(130);
  Help.Height := ScaleY(25);
  Help.Top := UnityPage.Edits[0].Top + UnityPage.Edits[0].Height + ScaleY(14);
  Help.OnClick := @UnityHelp;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = UnityPage.ID) and not UnityWantedAny;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Text: String;
begin
  Result := True;
  if WizardSilent then Exit;
  if CurPageID = wpSelectDir then Text := Problem(WizardDirValue)
  else if CurPageID = UnityPage.ID then Text := UnityProblem
  else Exit;
  if Text <> '' then
  begin
    MsgBox(Text, mbError, MB_OK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := Problem(WizardDirValue);
  if Result = '' then Result := UnityProblem;
  if (Result = '') and GameRunning then
    Result := 'The game is running. Close it, then try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := not GameRunning;
  if not Result then
    SuppressibleMsgBox('The game is running. Close it, then try again.', mbError, MB_OK, IDOK);
end;
