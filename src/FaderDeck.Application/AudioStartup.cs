using System.Diagnostics;
using FaderDeck.Sonar;

namespace FaderDeck.Application;

public static class AudioStartup
{
    // Use GG's own startup entry point for both cold starts and tray activation.
    public static IEnumerable<ProcessStartInfo> GetGgLaunchers(IEnumerable<string> installDirectories)
    {
        foreach (var directory in installDirectories)
        {
            var path = Path.Combine(directory, "SteelSeriesGGEZ.exe");
            if (File.Exists(path))
                yield return new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = directory };
        }
    }

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StableDelay = TimeSpan.FromSeconds(15);

    public static Task<OutputReadiness?> WaitUnlessRunningAsync(Func<bool> running,
        Func<OutputReadiness> probe, CancellationToken token, Action<string>? log = null)
    {
        var clock = Stopwatch.StartNew();
        return WaitUnlessRunningAsync(running, probe, token, () => clock.Elapsed, Task.Delay, log);
    }

    internal static async Task<OutputReadiness?> WaitUnlessRunningAsync(Func<bool> running,
        Func<OutputReadiness> probe, CancellationToken token, Func<TimeSpan> elapsed,
        Func<TimeSpan, CancellationToken, Task> delay, Action<string>? log = null)
    {
        if (running()) return null;
        var ready = 0;
        var offline = 0;
        var attempt = 0;
        TimeSpan? stableUntil = null;
        while (true)
        {
            // The last interval is normally one second. Always probe again at the deadline.
            var next = PollInterval;
            if (stableUntil is { } due)
            {
                var remaining = due - elapsed();
                if (remaining < next)
                    next = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(remaining.TotalMilliseconds)));
            }
            await delay(next, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (running()) return null;
            var started = elapsed();
            log?.Invoke($"检测 #{++attempt} 开始");
            // Bound the wait even if an audio driver stops responding inside a COM call.
            OutputReadiness status;
            try { status = await Task.Run(probe, token).WaitAsync(token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.Runtime.InteropServices.COMException or TimeoutException)
            {
                log?.Invoke($"读取异常 {ex.GetType().Name} 0x{ex.HResult:X8}");
                status = OutputReadiness.Pending;
            }
            token.ThrowIfCancellationRequested();
            var now = elapsed();
            ready = status == OutputReadiness.Ready ? ready + 1 : 0;
            offline = status == OutputReadiness.Offline ? offline + 1 : 0;
            log?.Invoke($"检测 #{attempt} {status} 耗时 {(now - started).TotalMilliseconds:F0} ms，连续可读 {ready}，连续离线 {offline}");
            if (stableUntil != null && status != OutputReadiness.Ready)
            {
                stableUntil = null;
                log?.Invoke("设备断开或读取失败，重置 15 秒倒计时");
            }
            if (ready == 2)
            {
                stableUntil = now + StableDelay;
                log?.Invoke("连续两次可读，开始 15 秒倒计时");
            }
            if (offline >= 4 || (stableUntil is { } deadline && started >= deadline))
            {
                token.ThrowIfCancellationRequested();
                return running() ? null : status;
            }
        }
    }
}
