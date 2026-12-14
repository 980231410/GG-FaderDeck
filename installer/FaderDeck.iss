#if Ver < EncodeVer(6, 5, 0)
  #error Requires Inno Setup 6.5 or later
#endif
#if Ver >= EncodeVer(7, 0, 0)
  #error Use Inno Setup 6
#endif

[Setup]
AppId={{9BDEC17E-47F0-4F1D-B9FD-D35F71F663CB}
AppName=GG FaderDeck
AppVersion=2.0
AppPublisher=FaderDeck contributors
VersionInfoVersion=2.0.0.0
VersionInfoProductVersion=2.0.0.0
VersionInfoProductTextVersion=2.0
VersionInfoDescription=GG FaderDeck 2.0 安装程序（非官方）
DefaultDirName={localappdata}\Programs\GG FaderDeck
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
UsePreviousAppDir=yes
UsePreviousTasks=yes
DisableDirPage=no
DisableProgramGroupPage=yes
CloseApplications=no
RestartApplications=no
RestartIfNeededByRun=no
SetupMutex=Local\FaderDeck.Setup
SetupIconFile=..\src\FaderDeck.App\Assets\faderdeck.ico
UninstallDisplayIcon={app}\FaderDeck.exe
OutputDir={#OutputPath}
OutputBaseFilename=FaderDeck-2.0-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no

[Languages]
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "startmenu"; Description: "创建开始菜单快捷方式"; GroupDescription: "快捷方式"
Name: "desktop"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式"; Flags: unchecked
Name: "login"; Description: "登录 Windows 时启动 FD（保留已有延迟设置）"; GroupDescription: "登录启动"; Flags: unchecked

[Files]
Source: "Runtime.ps1"; Flags: dontcopy
Source: "{#InputPath}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Run]
Filename: "{app}\FaderDeck.exe"; WorkingDir: "{app}"; Description: "运行 GG FaderDeck"; Flags: nowait postinstall unchecked skipifsilent runasoriginaluser

[Code]
#include "Runtime.iss"
#include "Login.iss"

const
  MenuLink = '{userprograms}\GG FaderDeck.lnk';
  DesktopLink = '{userdesktop}\GG FaderDeck.lnk';
  QuitHint = '请右键单击 FD 托盘图标，选择“退出”，然后重试。无需退出 SteelSeries GG。';

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then InitLogin;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Find: TFindRec;
begin
  Result := '';
  InitLogin;
  if CheckForMutexes('Local\FaderDeck.SingleInstance') then begin
    Result := QuitHint;
    exit;
  end;
  if not SamePath(PreviousExe, ExpandConstant('{app}\FaderDeck.exe')) and
     FindFirst(ExpandConstant('{app}\*'), Find) then begin
    try
      repeat
        if (Find.Name <> '.') and (Find.Name <> '..') then begin
          Result := '为保护已有文件，首次安装或更换位置时请选择空文件夹。';
          exit;
        end;
      until not FindNext(Find);
    finally
      FindClose(Find);
    end;
  end;
  Result := PlanLogin(WizardIsTaskSelected('login'), ExpandConstant('{app}\FaderDeck.exe'));
  if Result = '' then Result := EnsureRuntime;
  if (Result = '') and CheckForMutexes('Local\FaderDeck.SingleInstance') then Result := QuitHint;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'InstalledExe', ExpandConstant('{app}\FaderDeck.exe'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    ApplyLogin;
    SyncLink(ExpandConstant(MenuLink), Destination, PreviousExe, WizardIsTaskSelected('startmenu'));
    SyncLink(ExpandConstant(DesktopLink), Destination, PreviousExe, WizardIsTaskSelected('desktop'));
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := not CheckForMutexes('Local\FaderDeck.SingleInstance');
  if not Result then SuppressibleMsgBox(QuitHint, mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Exe: String;
begin
  if CurUninstallStep = usUninstall then begin
    Exe := ExpandConstant('{app}\FaderDeck.exe');
    RemoveLogin(Exe);
    RegDeleteKeyIfEmpty(HKCU, Outputs);
    SyncLink(ExpandConstant(MenuLink), Exe, Exe, False);
    SyncLink(ExpandConstant(DesktopLink), Exe, Exe, False);
    RegDeleteKeyIfEmpty(HKCU, Links);
    RegDeleteKeyIfEmpty(HKCU, Settings);
  end;
end;
