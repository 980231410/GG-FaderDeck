using FaderDeck.Application;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;

namespace FaderDeck.App;

internal sealed class LoginSettings
{
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "GG FaderDeck - delayed GG";
    private const string OutputsKey = @"Software\GG FaderDeck\Outputs";
    private readonly string _exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法读取程序路径。");
    private readonly object? _original;
    public LoginCommand? Current { get; }
    public bool Enabled => Current?.Targets(_exe) == true;
    public string? RememberedId { get; }
    public bool HasConflict => _original != null && !Enabled;
    public bool HasDuplicates { get; }

    public LoginSettings()
    {
        using var run = Registry.CurrentUser.OpenSubKey(StartupKey);
        _original = ReadEntry(run);
        Current = LoginCommand.Parse(_original as string);
        using var outputs = Registry.CurrentUser.OpenSubKey(OutputsKey);
        RememberedId = (Enabled ? Current?.OutputId : null) ?? outputs?.GetValue(_exe) as string
            ?? (IsOtherCopy() ? Current?.OutputId : null);
        HasDuplicates = run?.GetValueNames().Any(name => !name.Equals(Entry, StringComparison.OrdinalIgnoreCase) &&
            run.GetValue(name) is string cmd && cmd.Contains("FaderDeck", StringComparison.OrdinalIgnoreCase)) == true
            || HasStartupFile(Environment.GetFolderPath(Environment.SpecialFolder.Startup))
            || HasStartupFile(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
    }

    private static object? ReadEntry(RegistryKey? key) =>
        key?.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

    internal static bool HasStartupFile(string path)
    {
        try
        {
            return Directory.Exists(path) && Directory.EnumerateFiles(path).Any(file =>
                Path.GetFileName(file).Contains("FaderDeck", StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".lnk");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool IsOtherCopy()
    {
        if (Current is null || Enabled) return false;
        if (File.Exists(Current.Executable))
            return FileVersionInfo.GetVersionInfo(Current.Executable).ProductName == "GG FaderDeck";
        return Path.GetFileName(Current.Executable).StartsWith("FaderDeck", StringComparison.OrdinalIgnoreCase);
    }

    public void Save(bool enabled, bool delay, string? id, Func<string, bool> confirmMove)
    {
        if (Path.GetFileName(_exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请从 FD 的 EXE 文件启动后再设置。");
        if (delay && (!enabled || !LoginCommand.ValidId(id)))
            throw new InvalidOperationException("请先开启登录启动 FD 并选择播放设备。");
        var command = enabled ? new LoginCommand(_exe, delay ? id : null).Format() : null;
        if (enabled && HasConflict)
        {
            if (!IsOtherCopy()) throw new InvalidOperationException("同名启动项不属于此副本，已保留原值。请先在 Windows 中检查。");
            if (!confirmMove(Current!.Executable)) throw new OperationCanceledException();
        }
        using var run = Registry.CurrentUser.CreateSubKey(StartupKey);
        if ((enabled || Enabled) && !Equals(ReadEntry(run), _original))
            throw new InvalidOperationException("启动项已变化，请重新打开设置。");
        if (LoginCommand.ValidId(id))
        {
            using var outputs = Registry.CurrentUser.CreateSubKey(OutputsKey);
            outputs.SetValue(_exe, id!);
        }
        if (command != null) run.SetValue(Entry, command);
        else if (Enabled) run.DeleteValue(Entry, throwOnMissingValue: false);
    }
}
