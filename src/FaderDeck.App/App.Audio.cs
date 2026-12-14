using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using FaderDeck.Application;
using MessageBox = System.Windows.MessageBox;

namespace FaderDeck.App;

public partial class App
{
    private CancellationTokenSource? _startupWait;
    private readonly StartupLog _startupLog = new();
    private AudioOptions? _options;
    private bool _repairInProgress;

    private void CancelStartupWait(string reason)
    {
        var wait = _startupWait;
        if (wait == null) return;
        _startupWait = null;
        _startupLog.Write($"取消延迟启动，原因：{reason}");
        wait.Cancel();
    }

    private void ShowAudioOptions()
    {
        if (_options is not null)
        {
            _options.Activate();
            return;
        }
        try
        {
            _options = new AudioOptions();
            if (_options.ShowDialog() == true) CancelStartupWait("已保存设置");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "无法加载音频设置"); }
        finally { _options = null; }
    }

    private static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    private static bool GgIsRunning() => IsRunning("SteelSeriesGG") || IsRunning("SteelSeriesGGEZ");

    private void LaunchGg()
    {
        if (_repairInProgress) return;
        CancelStartupWait("从托盘手动打开 GG");
        if (!OpenSteelSeriesGg())
            MessageBox.Show("请在开始菜单中手动启动 SteelSeries GG。", "无法启动 GG");
    }

    private async void StartGgWhenReadyAsync(string id)
    {
        using var wait = new CancellationTokenSource(AudioStartup.Timeout);
        _startupWait = wait;
        try
        {
            var suffix = id.TrimEnd('}');
            _startupLog.Write($"开始延迟启动，端点尾号 {suffix[Math.Max(0, suffix.Length - 8)..]}，总时限 45 秒");
            var audio = new FaderDeck.Sonar.WindowsAudioEndpointVolume();
            var pending = AudioStartup.WaitUnlessRunningAsync(GgIsRunning,
                () => audio.ProbeDeviceVolume(id, out _), wait.Token, _startupLog.Write);
            if (!pending.IsCompleted) _mainWindow?.ReportStatus("正在检查设备，连续两次可读后再等 15 秒启动 GG");
            var status = await pending;
            wait.Token.ThrowIfCancellationRequested();
            if (status is null || GgIsRunning())
            {
                _startupLog.Write("GG 已运行，跳过自动启动");
                return;
            }
            var reason = status == FaderDeck.Sonar.OutputReadiness.Ready
                ? "设备持续可读满 15 秒，复检通过" : "连续四次离线";
            _startupLog.Write($"准备启动 GG，原因：{reason}");
            wait.Token.ThrowIfCancellationRequested();
            if (!OpenSteelSeriesGg(_startupLog))
            {
                _startupLog.Write("未能启动 GG，请检查安装位置或手动启动");
                MessageBox.Show("请在开始菜单中手动启动 SteelSeries GG。", "无法启动 GG");
                return;
            }
            _mainWindow?.ReportStatus(status == FaderDeck.Sonar.OutputReadiness.Ready
                ? "播放设备已就绪，正在启动 GG" : "所选设备未连接，正在启动 GG");
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            if (_startupWait == wait) _startupLog.Write("达到 45 秒总时限，停止自动启动");
            if (_startupWait == wait && _mainWindow?.AllowClose == false && !GgIsRunning())
                _trayIcon?.ShowBalloonTip(5000, "GG FaderDeck", "等待设备已结束，可右键托盘手动打开 GG。", System.Windows.Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _startupLog.Write($"延迟启动异常 {ex.GetType().Name} 0x{ex.HResult:X8}");
            _mainWindow?.ReportStatus($"无法检测播放设备：{ex.Message}");
        }
        finally { _startupWait = null; }
    }

    private async void RepairAudioAsync()
    {
        if (_mainWindow is not { AllowClose: false } window || _repairInProgress) return;
        _repairInProgress = true;
        try
        {
            if (GgIsRunning() || IsRunning("SteelSeriesSonar"))
            {
                MessageBox.Show("请从 SteelSeries GG 托盘菜单退出 GG，等待 Sonar 也退出后，再点击「修复音频服务」。", "修复音频服务");
                return;
            }
            if (MessageBox.Show("重启 Windows Audio 会中断所有应用的播放、录音、通话及直播。请先结束相关任务。\n\n是否请求管理员权限重启音频服务，并在成功后启动 GG、重新连接 Sonar？",
                "修复音频服务", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (GgIsRunning() || IsRunning("SteelSeriesSonar"))
            {
                MessageBox.Show("检测到 GG 或 Sonar 已重新启动，已取消修复。", "修复音频服务");
                return;
            }
            if (!window.BeginAudioRepair())
            {
                MessageBox.Show("请等待当前音量调整或模式切换完成后重试。", "GG FaderDeck");
                return;
            }
            CancelStartupWait("手动修复音频服务");
            var result = "音频服务已重启，正在重新连接 Sonar";
            try
            {
                await AudioTools.RestartAudioAsync();
                if (!window.AllowClose && !GgIsRunning() && !OpenSteelSeriesGg())
                    result = "音频服务已重启，请手动启动 GG";
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { result = "已取消管理员授权"; }
            catch (TimeoutException) { result = "等待音频服务重启超时，请确认服务状态"; }
            catch (Exception ex) { result = $"修复未完成：{ex.Message}"; }
            if (!window.AllowClose)
            {
                window.EndAudioRepair(result);
                _trayIcon?.ShowBalloonTip(5000, "GG FaderDeck", result, System.Windows.Forms.ToolTipIcon.Info);
            }
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "无法检查 GG 状态"); }
        finally { _repairInProgress = false; }
    }
}
