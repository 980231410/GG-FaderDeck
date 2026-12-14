const
  DownloadHelp = '请从 https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0 下载 Windows 桌面运行时 x64。离线时可在其他电脑下载并复制过来，安装后重试。';
  HostKey = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64';

  Prefix = 'Microsoft.WindowsDesktop.App 8.0.';
function IsDesktop8(Line: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  if Pos(Prefix, Line) <> 1 then exit;
  I := Length(Prefix) + 1;
  while (I <= Length(Line)) and (Line[I] >= '0') and (Line[I] <= '9') do I := I + 1;
  Result := (I > Length(Prefix) + 1) and (Copy(Line, I, 2) = ' [');
end;

function IsAmd64(const FileName: String): Boolean;
var
  Stream: TFileStream;
  Bytes: AnsiString;
begin
  Result := False;
  if not FileExists(FileName) then exit;
  Stream := TFileStream.Create(FileName, fmOpenRead or fmShareDenyNone);
  try
    SetLength(Bytes, 6);
    Stream.Position := 60;
    Stream.ReadBuffer(Bytes, 4);
    Stream.Position := Ord(Bytes[1]) + (Ord(Bytes[2]) shl 8) +
      (Ord(Bytes[3]) shl 16) + (Ord(Bytes[4]) shl 24);
    Stream.ReadBuffer(Bytes, 6);
    Result := (Copy(Bytes, 1, 4) = 'PE'#0#0) and (Ord(Bytes[5]) = $64) and (Ord(Bytes[6]) = $86);
  finally
    Stream.Free;
  end;
end;

function HasRuntime: Boolean;
var
  Host, Root: String;
  Output: TExecOutput;
  Code, I: Integer;
begin
  Result := False;
  try
    if not RegQueryStringValue(HKLM32, HostKey, 'InstallLocation', Root) then
      if not RegQueryStringValue(HKLM64, HostKey, 'InstallLocation', Root) then
        Root := ExpandConstant('{pf64}\dotnet');
    Host := AddBackslash(Root) + 'dotnet.exe';
    if not IsAmd64(Host) then exit;
    if not ExecAndCaptureOutput(Host, '--list-runtimes', Root, SW_HIDE,
      ewWaitUntilTerminated, Code, Output) then exit;
    if (Code <> 0) or Output.Error then exit;
    for I := 0 to GetArrayLength(Output.StdOut) - 1 do
      if IsDesktop8(Output.StdOut[I]) then begin
        Log('Desktop x64: ' + Output.StdOut[I]);
        Result := True;
        exit;
      end;
  except
    Log(GetExceptionMessage);
  end;
end;

function RuntimeError(Code: Integer): String;
begin
  case Code of
    10: Result := '下载失败，请检查网络。';
    11: Result := '运行时的 SHA-512 校验失败，已阻止运行。';
    12: Result := '无法验证微软数字签名，已阻止运行。';
    13: Result := '微软运行时安装失败。';
    14: Result := '等待运行时安装超时，请先确认微软安装程序已结束。';
    15: Result := '下载超时，请检查网络。';
    1223: Result := '已取消管理员授权或运行时安装。';
    3010: Result := '运行时安装需要重启。请保存工作并自行重启 Windows，再重新运行此安装包。';
    0: Result := '安装后仍未检测到 .NET 8 桌面运行时 x64。';
    else Result := Format('运行时安装助手未能完成，错误码 %d。', [Code]);
  end;
end;

function EnsureRuntime: String;
var
  Code: Integer;
  Helper, Params: String;
  Ready: Boolean;
  Page: TOutputProgressWizardPage;
begin
  Result := '';
  if HasRuntime then exit;
  Result := '需要 Microsoft .NET 8 桌面运行时 x64 才能运行 FD。' + #13#10 + DownloadHelp;
  if WizardSilent then exit;
  if MsgBox('FD 的界面依赖 Microsoft .NET 8 桌面运行时 x64。是否从微软下载 {#RuntimeVersion}，验证完整性和签名后请求管理员授权安装？' + #13#10#13#10 + DownloadHelp, mbConfirmation, MB_OKCANCEL) <> IDOK then exit;
  Helper := ExpandConstant('{tmp}\Runtime.ps1');
  if not FileExists(Helper) then ExtractTemporaryFile('Runtime.ps1');
  Params := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    Helper + '" -Version {#RuntimeVersion} -Sha512 {#RuntimeHash} -Install';
  Page := CreateOutputProgressPage('准备 .NET 桌面运行时', '正在从微软下载并验证安装程序，请稍候。');
  Page.Show;
  try
    Page.SetText('验证通过后，请确认 Windows 授权窗口中的 .NET 运行时安装请求。', '');
    if not ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      Params, ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code, nil) then
      Code := -1;
  finally
    Page.Hide;
  end;
  Ready := HasRuntime;
  if (Code = 0) and Ready then Result := ''
  else begin
    Result := RuntimeError(Code);
    if Code <> 3010 then Result := Result + #13#10 + DownloadHelp;
  end;
end;
