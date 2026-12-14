using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace FaderDeck.App;

internal sealed record PlaybackEndpoint(string Name, string Id)
{
    public bool IsOutput => Id.StartsWith("{0.0.0.", StringComparison.Ordinal);
    public bool IsHandsFree => Name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("Hands Free", StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("Handsfree", StringComparison.OrdinalIgnoreCase) || Name.Contains("免提");
}

internal static class AudioTools
{
    private static ProcessStartInfo PowerShell(string script)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add(script);
        return info;
    }

    internal static async Task<PlaybackEndpoint[]> ListEndpointsAsync()
    {
        var info = PowerShell("""
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $items = @(Get-PnpDevice -Class AudioEndpoint -PresentOnly | Where-Object {
                $_.Status -eq 'OK' -and $_.FriendlyName -and $_.InstanceId -like 'SWD\MMDEVAPI\*'
            } | ForEach-Object {
                [pscustomobject]@{Name=$_.FriendlyName; Id=$_.InstanceId.Split('\')[-1]}
            })
            ConvertTo-Json -InputObject $items -Compress
            """);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        using var scan = Process.Start(info) ?? throw new IOException("无法启动 Windows 设备检测。");
        var output = scan.StandardOutput.ReadToEndAsync();
        try { await scan.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12)); }
        catch (TimeoutException)
        {
            if (!scan.HasExited) scan.Kill();
            throw new TimeoutException("Windows 设备检测超时。");
        }
        if (scan.ExitCode != 0) throw new IOException("无法读取 Windows 音频设备。");
        return JsonSerializer.Deserialize<PlaybackEndpoint[]>(await output) ?? [];
    }

    internal static async Task RestartAudioAsync()
    {
        var info = PowerShell("""
            $ErrorActionPreference = 'Stop'
            try {
                Restart-Service -Name Audiosrv -Force
                (Get-Service -Name Audiosrv).WaitForStatus('Running', [TimeSpan]::FromSeconds(10))
                exit 0
            } catch { exit 1 }
            """);
        info.UseShellExecute = true;
        info.Verb = "runas";
        using var repair = await Task.Run(() => Process.Start(info)) ?? throw new IOException("未启动修复进程。");
        await repair.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        if (repair.ExitCode != 0) throw new IOException("Windows Audio 重启失败，请检查服务状态。");
    }
}
