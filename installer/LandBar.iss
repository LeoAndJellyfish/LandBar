#ifndef MyAppVersion
  #define MyAppVersion "0.9.5"
#endif
#ifndef PayloadDir
  #define PayloadDir "..\artifacts\release\payload"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\release"
#endif

[Setup]
AppId={{7E4A2C91-9B3D-4F18-8E6A-2D5C1B9F3E04}
AppName=LandBar
AppVersion={#MyAppVersion}
AppVerName=LandBar {#MyAppVersion}
AppPublisher=LeoAndJellyfish
AppPublisherURL=https://github.com/LeoAndJellyfish/LandBar
AppSupportURL=https://github.com/LeoAndJellyfish/LandBar/issues
AppUpdatesURL=https://github.com/LeoAndJellyfish/LandBar/releases
DefaultDirName={localappdata}\Programs\LandBar
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
LicenseFile=..\LICENSE
SetupIconFile=..\src\LandBar\Assets\Brand\LandBar.ico
UninstallDisplayName=LandBar
UninstallDisplayIcon={app}\app\LandBar.exe
OutputDir={#OutputDir}
OutputBaseFilename=LandBar-Setup-v{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany=LeoAndJellyfish
VersionInfoProductName=LandBar
VersionInfoDescription=LandBar Setup

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\LandBar"; Filename: "{app}\app\LandBar.exe"; WorkingDir: "{app}\app"
Name: "{autodesktop}\LandBar"; Filename: "{app}\app\LandBar.exe"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Run]
Filename: "{app}\app\LandBar.exe"; WorkingDir: "{app}\app"; Description: "{cm:LaunchProgram,LandBar}"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopRunningLandBar();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM LandBar.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if ResultCode = 0 then
    Sleep(300);
end;

function IsDeveloperModeEnabled(): Boolean;
var
  Value: Cardinal;
begin
  if IsWin64 then
    Result := RegQueryDWordValue(
      HKLM64,
      'SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock',
      'AllowDevelopmentWithoutDevLicense',
      Value
    ) and (Value = 1)
  else
    Result := RegQueryDWordValue(
      HKLM,
      'SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock',
      'AllowDevelopmentWithoutDevLicense',
      Value
    ) and (Value = 1);
end;

function GetPowerShellPath(): String;
begin
  if IsWin64 then
  begin
    Result := ExpandConstant('{win}\Sysnative\WindowsPowerShell\v1.0\powershell.exe');
    if FileExists(Result) then
      Exit;
  end;
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

function RunPowerShellScript(const ScriptPath: String; const ExtraArgs: String): Integer;
var
  PowerShellPath: String;
  EscapedScript: String;
  Params: String;
  ResultCode: Integer;
begin
  PowerShellPath := GetPowerShellPath();
  EscapedScript := ScriptPath;
  StringChangeEx(EscapedScript, '''', '''''', True);
  Params := '-NoProfile -ExecutionPolicy Bypass -Command "$env:PSModulePath = [System.IO.Path]::Combine($env:WINDIR, ''System32\WindowsPowerShell\v1.0\Modules''); & ''' + EscapedScript + '''' + ExtraArgs + '"';
  Log('Running PowerShell script via: ' + PowerShellPath);
  if Exec(PowerShellPath, Params, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Log(ExtractFileName(ScriptPath) + ' exited with code ' + IntToStr(ResultCode));
    Result := ResultCode;
  end
  else
  begin
    Log('Failed to launch ' + ExtractFileName(ScriptPath) + ': ' + SysErrorMessage(ResultCode));
    Result := -1;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningLandBar();
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  InstallScript: String;
begin
  if CurStep = ssPostInstall then
  begin
    if IsDeveloperModeEnabled() then
    begin
      InstallScript := ExpandConstant('{app}\Install.ps1');
      if FileExists(InstallScript) then
      begin
        Log('Developer Mode enabled; registering package identity.');
        RunPowerShellScript(InstallScript, ' -NoLaunch');
      end;
    end
    else
      Log('Developer Mode not enabled; skipping package identity registration.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  UninstallScript: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningLandBar();
    UninstallScript := ExpandConstant('{app}\Uninstall.ps1');
    if FileExists(UninstallScript) then
    begin
      Log('Removing package identity.');
      RunPowerShellScript(UninstallScript, '');
    end;
  end;
end;
