; FastDeploy Windows Installer (Inno Setup 6)
; Copyright Shashank Agrahari (doc-shashank) 2026-27
; Licensed under GNU AGPL-3.0

#ifndef AppVersion
  #define AppVersion "0.0.4"
#endif

[Setup]
AppId={{8D6B2A1E-59C4-4E21-9A7D-3F1C2B8E4091}
AppName=FastDeploy
AppVersion={#AppVersion}
AppVerName=FastDeploy {#AppVersion}
AppPublisher=Shashank Agrahari (doc-shashank)
AppCopyright=Copyright Shashank Agrahari (doc-shashank) 2026-27
DefaultDirName={autopf}\FastDeploy
DefaultGroupName=FastDeploy
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\artifacts
OutputBaseFilename=fast-deploy-v{#AppVersion}-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ChangesEnvironment=yes
UninstallDisplayName=FastDeploy CLI {#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addtopath"; Description: "Add FastDeploy to PATH so 'fastdeploy' can be invoked from anywhere"; GroupDescription: "Environment:"

[Files]
Source: "..\staging\cli\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\staging\companion\fastdeploy-companion.apk"; DestDir: "{app}\companion"; Flags: ignoreversion

[Code]
const
  WM_SETTINGCHANGE = $001A;
  SMTO_ABORTIFHUNG = $0002;

function SendMessageTimeoutW(
  hWnd: Integer;
  Msg: Cardinal;
  wParam: LongInt;
  lParam: string;
  fuFlags: Cardinal;
  uTimeout: Cardinal;
  var lpdwResult: Cardinal): LongInt;
  external 'SendMessageTimeoutW@user32.dll stdcall';

procedure BroadcastEnvironmentChange();
var
  MsgResult: Cardinal;
begin
  MsgResult := 0;
  SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, 0, 'Environment', SMTO_ABORTIFHUNG, 5000, MsgResult);
end;

function GetPathRootKey(): Integer;
begin
  if IsAdminInstallMode then
    Result := HKEY_LOCAL_MACHINE
  else
    Result := HKEY_CURRENT_USER;
end;

function GetPathSubKey(): string;
begin
  if IsAdminInstallMode then
    Result := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
  else
    Result := 'Environment';
end;

function NormalizePathEntry(const S: string): string;
var
  Cleaned: string;
begin
  Cleaned := Trim(S);
  if (Length(Cleaned) >= 2) and (Cleaned[1] = '"') and (Cleaned[Length(Cleaned)] = '"') then
    Cleaned := Copy(Cleaned, 2, Length(Cleaned) - 2);
  Result := LowerCase(RemoveBackslashUnlessRoot(Trim(Cleaned)));
end;

function PathContains(const PathValue, Entry: string): Boolean;
var
  Remaining, Part, Target: string;
  SepPos: Integer;
begin
  Result := False;
  Target := NormalizePathEntry(Entry);
  Remaining := PathValue;
  while Length(Remaining) > 0 do
  begin
    SepPos := Pos(';', Remaining);
    if SepPos > 0 then
    begin
      Part := Copy(Remaining, 1, SepPos - 1);
      Delete(Remaining, 1, SepPos);
    end
    else
    begin
      Part := Remaining;
      Remaining := '';
    end;
    if NormalizePathEntry(Part) = Target then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure AddAppToPath(const Entry: string);
var
  CurrentPath, Remaining, Part, Rebuilt, CleanEntry: string;
  SepPos: Integer;
begin
  CleanEntry := RemoveBackslashUnlessRoot(Trim(Entry));
  if CleanEntry = '' then
    Exit;

  if not RegQueryStringValue(GetPathRootKey(), GetPathSubKey(), 'Path', CurrentPath) then
    CurrentPath := '';

  if PathContains(CurrentPath, CleanEntry) then
  begin
    BroadcastEnvironmentChange();
    Exit;
  end;

  Remaining := CurrentPath;
  Rebuilt := '';
  while Length(Remaining) > 0 do
  begin
    SepPos := Pos(';', Remaining);
    if SepPos > 0 then
    begin
      Part := Copy(Remaining, 1, SepPos - 1);
      Delete(Remaining, 1, SepPos);
    end
    else
    begin
      Part := Remaining;
      Remaining := '';
    end;

    if Trim(Part) <> '' then
    begin
      if Rebuilt <> '' then
        Rebuilt := Rebuilt + ';' + Trim(Part)
      else
        Rebuilt := Trim(Part);
    end;
  end;

  if Rebuilt <> '' then
    Rebuilt := Rebuilt + ';' + CleanEntry
  else
    Rebuilt := CleanEntry;

  if RegWriteExpandStringValue(GetPathRootKey(), GetPathSubKey(), 'Path', Rebuilt) then
    BroadcastEnvironmentChange();
end;

procedure RemoveAppFromPath(const Entry: string);
var
  CurrentPath, Remaining, Part, Rebuilt, Target: string;
  SepPos: Integer;
begin
  if not RegQueryStringValue(GetPathRootKey(), GetPathSubKey(), 'Path', CurrentPath) then
    Exit;

  Target := NormalizePathEntry(Entry);
  Remaining := CurrentPath;
  Rebuilt := '';

  while Length(Remaining) > 0 do
  begin
    SepPos := Pos(';', Remaining);
    if SepPos > 0 then
    begin
      Part := Copy(Remaining, 1, SepPos - 1);
      Delete(Remaining, 1, SepPos);
    end
    else
    begin
      Part := Remaining;
      Remaining := '';
    end;

    if (Trim(Part) <> '') and (NormalizePathEntry(Part) <> Target) then
    begin
      if Rebuilt <> '' then
        Rebuilt := Rebuilt + ';' + Trim(Part)
      else
        Rebuilt := Trim(Part);
    end;
  end;

  if RegWriteExpandStringValue(GetPathRootKey(), GetPathSubKey(), 'Path', Rebuilt) then
    BroadcastEnvironmentChange();
end;

function InitializeSetup(): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
  if not WizardSilent then
  begin
    if not Exec('cmd.exe', '/C dotnet --list-runtimes | findstr /I /L /C:"Microsoft.NETCore.App 10."', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    begin
      MsgBox(
        'FastDeploy requires the .NET 10 Runtime and Android Platform Tools (adb) on PATH.' + #13#10 + #13#10 +
        'The .NET 10 Runtime was not detected on this system. You can continue installing FastDeploy now and install the .NET 10 Runtime afterward from https://dotnet.microsoft.com/download/dotnet/10.0.',
        mbInformation, MB_OK);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
  begin
    AddAppToPath(ExpandConstant('{app}'));
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveAppFromPath(ExpandConstant('{app}'));
  end;
end;
