#define InstallerTest
#define RuntimeVersion "8.0.0"
#define RuntimeHash "unused"

[Setup]
AppName=FD local checks
AppVersion=2.0
PrivilegesRequired=lowest
CreateAppDir=no
Uninstallable=no
CreateUninstallRegKey=no
OutputDir={#OutputPath}
OutputBaseFilename=InstallerTests
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os

[Code]
#include "../installer/Runtime.iss"
#include "../installer/Login.iss"

procedure Check(Ok: Boolean; const Name: String);
begin
  if not Ok then RaiseException('FAIL ' + Name);
  Log('PASS ' + Name);
end;

// Return before the installer wizard. Only use memory and shortcuts under {tmp}.
function InitializeSetup: Boolean;
var
  Exe, Old, Id, Stored, Link, Foreign: String;
begin
  Result := False;
  Memory := TStringList.Create;
  try
    Check(IsDesktop8('Microsoft.WindowsDesktop.App 8.0.34 [C:\Program Files\dotnet]'), 'Desktop 8 stable');
    Check(not IsDesktop8('Microsoft.WindowsDesktop.App 8.0.0-preview.1 [x]') and
      not IsDesktop8('Microsoft.WindowsDesktop.App 9.0.1 [x]') and
      not IsDesktop8('Microsoft.NETCore.App 8.0.10 [x]') and
      not IsDesktop8('Microsoft.AspNetCore.App 8.0.10 [x]'), 'reject wrong frameworks');
    Check(not IsAmd64(ExpandConstant('{syswow64}\cmd.exe')), 'reject x86 PE');
    Check(IsAmd64(ExpandConstant('{sysnative}\cmd.exe')), 'recognize x64 PE');
    if HasRuntime then Log('PASS installed Desktop 8 x64 detected') else Log('No system Desktop 8 x64 detected');
    Exe := ExpandConstant('{tmp}\中文 目录\FaderDeck.exe');
    Old := ExpandConstant('{tmp}\旧 版本\FaderDeck.exe');
    Id := '{0.0.0.00000000}.{9F2E0A28-7BC9-449D-9F3E-8DC6741D1F09}';
    Original := ReadRun;
    Check(PlanLogin(False, Exe) = '', 'initial state');
    ApplyLogin;
    Check(ReadRun = '', 'no startup by default');
    Check(PlanLogin(True, Exe) = '', 'FD-only plan');
    ApplyLogin;
    Check(ReadRun = '"' + Exe + '"', 'quoted executable without endpoint');
    PreviousExe := Old;
    Original := '"' + Old + '" --wait-for-output "' + Id + '"';
    WriteSetting(RunKey, Entry, Original);
    Stored := PlanLogin(True, Exe);
    Check(Stored = '', 'upgrade plan');
    ApplyLogin;
    Check(ReadRun = '"' + Exe + '" --wait-for-output "' + Id + '"', 'path migration with endpoint');
    Check(not OwnsRun(ReadRun + ' --other', Exe) and not OwnsRun(ReadRun, Old), 'reject foreign commands');
    PreviousExe := Exe;
    Original := ReadRun;
    Check(PlanLogin(False, Exe) = '', 'disable plan');
    ApplyLogin;
    Check((ReadRun = '') and ReadSetting(Outputs, Exe, Stored) and (Stored = Id), 'remember endpoint when disabled');
    Foreign := '"' + Old + '"';
    WriteSetting(RunKey, Entry, Foreign);
    Check(PlanLogin(True, Exe) <> '', 'refuse stale change after settings changed');
    Original := Foreign;
    Check(PlanLogin(False, Exe) = '', 'other copy can keep its startup entry');
    ApplyLogin;
    RemoveLogin(Exe);
    Check((ReadRun = Foreign) and not ReadSetting(Outputs, Exe, Stored), 'uninstall preserves other copy');
    WriteSetting(RunKey, Entry, BuildCommand(Exe, Id));
    RemoveLogin(Exe);
    Check(ReadRun = '', 'uninstall removes own command');
    Link := ExpandConstant('{tmp}\快捷 方式.lnk');
    SyncLink(Link, Exe, '', True);
    Check(FileExists(Link), 'create shortcut');
    SyncLink(Link, Exe, Exe, False);
    Check(not FileExists(Link), 'remove owned shortcut');
    SyncLink(Link, Exe, '', True);
    CreateShellLink(Link, 'manual', Exe, '', '', '', 0, SW_SHOWNORMAL);
    SyncLink(Link, Exe, Exe, False);
    Check(FileExists(Link) and not ReadSetting(Links, Link, Stored), 'preserve replaced manual shortcut');
    SyncLink(Link, Exe, Exe, False);
    Check(FileExists(Link), 'preserve unowned manual shortcut');
    Check(OtherStartup(ExpandConstant('{tmp}')), 'find renamed manual shortcut by target');
    Check(DeleteFile(Link) and not OtherStartup(ExpandConstant('{tmp}')), 'no false duplicate in empty folder');
    Check(SaveStringToFile(ExpandConstant('{tmp}\FaderDeck-2.0-win-x64.exe'), 'placeholder', False)
      and OtherStartup(ExpandConstant('{tmp}')), 'find executable placed directly in Startup');
    Log('FD TESTS PASSED');
  except
    Log('FD TEST FAILURE: ' + GetExceptionMessage);
  end;
  Memory.Free;
end;
