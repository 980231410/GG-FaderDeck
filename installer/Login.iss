const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  Entry = 'GG FaderDeck - delayed GG';
  Settings = 'Software\GG FaderDeck';
  Outputs = 'Software\GG FaderDeck\Outputs';
  Links = 'Software\GG FaderDeck\SetupLinks';
  DelayFlag = ' --wait-for-output "';

var
  PreviousExe, Original, SourceExe, Endpoint, Planned, Destination: String;
  LoginInitialized, UpdateLogin: Boolean;

#ifndef InstallerTest
function ReadSetting(const Key, Name: String; var Value: String): Boolean;
begin
  Result := RegQueryStringValue(HKCU, Key, Name, Value);
end;

function WriteSetting(const Key, Name, Value: String): Boolean;
begin
  Result := RegWriteStringValue(HKCU, Key, Name, Value);
end;

function RemoveSetting(const Key, Name: String): Boolean;
begin
  Result := RegDeleteValue(HKCU, Key, Name);
end;

function HasRunValue: Boolean;
begin
  Result := RegValueExists(HKCU, RunKey, Entry);
end;
#else
#include "../tests/MemorySettings.iss"
#endif

function SamePath(const A, B: String): Boolean;
begin
  Result := (A <> '') and (CompareText(A, B) = 0);
end;

function ReadRun: String;
begin
  Result := '';
  if HasRunValue then
    if not ReadSetting(RunKey, Entry, Result) or (Result = '') then
      Result := '<reserved>';
end;

function ParseRun(const Value: String; var Path, Id: String): Boolean;
var
  N: Integer;
  Tail: String;
begin
  Result := False;
  Path := '';
  Id := '';
  if Copy(Value, 1, 1) <> '"' then exit;
  N := 2;
  while (N <= Length(Value)) and (Value[N] <> '"') do N := N + 1;
  if (N < 6) or (N > Length(Value)) then exit;
  Path := Copy(Value, 2, N - 2);
  Tail := Copy(Value, N + 1, Length(Value));
  if (CompareText(ExtractFileExt(Path), '.exe') <> 0) or
     ((Copy(Path, 2, 2) <> ':\') and (Copy(Path, 1, 2) <> '\\')) then exit;
  if Tail <> '' then begin
    if (Pos(DelayFlag, Tail) <> 1) or (Copy(Tail, Length(Tail), 1) <> '"') then exit;
    Id := Copy(Tail, Length(DelayFlag)+1, Length(Tail)-Length(DelayFlag)-1);
    if (Trim(Id) = '') or (Pos('"', Id) > 0) or (Pos(#13, Id) > 0) or
       (Pos(#10, Id) > 0) or (Copy(Id, Length(Id), 1) = '\') then exit;
  end;
  Result := True;
end;

function BuildCommand(const Exe, Id: String): String;
begin
  Result := '"' + Exe + '"';
  if Id <> '' then Result := Result + DelayFlag + Id + '"';
end;

function OwnsRun(const Value, Exe: String): Boolean;
var
  Path, Id: String;
begin
  Result := ParseRun(Value, Path, Id) and SamePath(Path, Exe);
end;

function OtherStartup(const Folder: String): Boolean;
var
  Find: TFindRec;
  Shell, Link: Variant;
begin
  Result := False;
  if FindFirst(AddBackslash(Folder) + '*FaderDeck*.exe', Find) then begin
    FindClose(Find);
    Result := True;
    exit;
  end;
  if FindFirst(AddBackslash(Folder) + '*.lnk', Find) then begin
    try
      repeat
        if Pos('faderdeck', Lowercase(Find.Name)) > 0 then Result := True
        else begin
          try
            Shell := CreateOleObject('WScript.Shell');
            Link := Shell.CreateShortcut(AddBackslash(Folder) + Find.Name);
            if Pos('faderdeck', Lowercase(ExtractFileName(Link.TargetPath))) > 0 then Result := True;
          except
            Log('Cannot inspect shortcut: ' + Find.Name);
          end;
        end;
      until Result or not FindNext(Find);
    finally
      FindClose(Find);
    end;
  end;
end;

function HasDuplicate: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  Value: String;
begin
  Result := OtherStartup(ExpandConstant('{userstartup}')) or OtherStartup(ExpandConstant('{commonstartup}'));
  if RegGetValueNames(HKCU, RunKey, Names) then
    for I := 0 to GetArrayLength(Names)-1 do
      if (CompareText(Names[I], Entry) <> 0) and ReadSetting(RunKey, Names[I], Value) then
        if Pos('faderdeck', Lowercase(Value)) > 0 then Result := True;
end;

function ExplicitTasks: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if (Pos('/TASKS=', Uppercase(ParamStr(I))) = 1) or
       (Pos('/MERGETASKS=', Uppercase(ParamStr(I))) = 1) then Result := True;
end;

procedure InitLogin;
var
  Hint, Path, Id: String;
begin
  if LoginInitialized then exit;
  LoginInitialized := True;
  Original := ReadRun;
  PreviousExe := GetPreviousData('InstalledExe', '');
  if not ExplicitTasks then begin
    if OwnsRun(Original, PreviousExe) or OwnsRun(Original, AddBackslash(WizardDirValue) + 'FaderDeck.exe') then
      WizardSelectTasks('login')
    else WizardSelectTasks('!login');
  end;
  Hint := '';
  if HasDuplicate then
    Hint := '发现其他 FD 启动项。请自行检查启动文件夹中的程序或快捷方式，避免旧版抢先启动。安装程序会保留这些文件。';
  if ParseRun(Original, Path, Id) and not SamePath(Path, PreviousExe) and
     not SamePath(Path, AddBackslash(WizardDirValue) + 'FaderDeck.exe') and
     (Pos('faderdeck', Lowercase(ExtractFileName(Path))) = 1) then
    Hint := Hint + #13#10 + '已有其他副本的登录启动项。勾选“登录 Windows 时启动 FD”并确认转移，可保留原有延迟设置。不勾选会保留原启动项。';
  if (Hint <> '') and not WizardSilent then MsgBox(Trim(Hint), mbInformation, MB_OK);
end;

function PlanLogin(Enable: Boolean; const Target: String): String;
var
  Mine: Boolean;
begin
  Result := '';
  UpdateLogin := False;
  Planned := '';
  Destination := Target;
  Endpoint := '';
  if Original <> ReadRun then begin
    Result := '登录启动项已变化，请退出并重新运行安装程序。';
    exit;
  end;

  Mine := OwnsRun(Original, PreviousExe) or OwnsRun(Original, Destination);
  if Original <> '' then begin
    if not Mine and not Enable then exit;
    if not ParseRun(Original, SourceExe, Endpoint) or
       (not Mine and (Pos('faderdeck', Lowercase(ExtractFileName(SourceExe))) <> 1)) then begin
      Result := '同名启动项格式或归属未知，已保留。请返回并取消勾选登录启动。';
      exit;
    end;
    if not Mine then begin
      if SuppressibleMsgBox('已有其他 FD 副本的启动项：' + #13#10 + SourceExe + #13#10 +
        '是否转移到安装版并保留原有延迟设置？选择“否”可返回取消勾选。', mbConfirmation,
        MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then begin
        Result := '已保留原启动项，请返回并取消勾选登录启动。';
        exit;
      end;
    end;
  end;
  if Enable then Planned := BuildCommand(Destination, Endpoint);
  if Length(Planned) > 260 then begin
    Result := '登录启动命令超过 260 个字符，请选择较短的安装路径。';
    exit;
  end;
  UpdateLogin := True;
end;

procedure ApplyLogin;
var
  Saved: String;
  Ok: Boolean;
begin
  if ReadRun <> Original then begin
    SuppressibleMsgBox('登录启动项已变化，已保留现值。请在 FD 托盘中检查。', mbInformation, MB_OK, IDOK);
    exit;
  end;
  Saved := '';
  if PreviousExe <> '' then ReadSetting(Outputs, PreviousExe, Saved);
  if UpdateLogin and (Endpoint <> '') then Saved := Endpoint;
  if Saved <> '' then begin
    if not WriteSetting(Outputs, Destination, Saved) then
      RaiseException('无法保存所选设备。');
    if (PreviousExe <> '') and not SamePath(PreviousExe, Destination) then
      RemoveSetting(Outputs, PreviousExe);
  end;
  if not UpdateLogin or (Original = Planned) then exit;
  if Planned = '' then Ok := RemoveSetting(RunKey, Entry)
  else Ok := WriteSetting(RunKey, Entry, Planned);
  if not Ok then SuppressibleMsgBox('未能更新启动项，请在 FD 托盘中重新保存登录设置。', mbError, MB_OK, IDOK);
end;

procedure RemoveLogin(const Exe: String);
begin
  if OwnsRun(ReadRun, Exe) then RemoveSetting(RunKey, Entry);
  RemoveSetting(Outputs, Exe);
end;

// Only replace/remove the unmodified .lnk previously created for this installation.
procedure SyncLink(const Name, Exe, OldExe: String; Wanted: Boolean);
var
  Fingerprint: String;
begin
  try
    if FileExists(Name) then begin
      if not ReadSetting(Links, Name, Fingerprint) or
         (Fingerprint <> OldExe + '|' + GetSHA256OfFile(Name)) then begin
        if (OldExe <> '') and (Pos(OldExe + '|', Fingerprint) = 1) then RemoveSetting(Links, Name);
        if Wanted then SuppressibleMsgBox('已保留现有快捷方式，未覆盖：' + Name, mbInformation, MB_OK, IDOK);
        exit;
      end;
      if not DeleteFile(Name) then RaiseException('无法更新快捷方式。');
    end;
    RemoveSetting(Links, Name);
    if Wanted then begin
      CreateShellLink(Name, 'GG FaderDeck', Exe, '', ExtractFileDir(Exe), '', 0, SW_SHOWNORMAL);
      if not WriteSetting(Links, Name, Exe + '|' + GetSHA256OfFile(Name)) then
        RaiseException('无法记录快捷方式的归属。');
    end;
  except
    SuppressibleMsgBox(Name + #13#10 + GetExceptionMessage, mbError, MB_OK, IDOK);
  end;
end;
