using System.Windows;
using System.Drawing;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace FaderDeck.App;

public partial class App : System.Windows.Application
{
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _applicationIcon;
    private MainWindow? _mainWindow;
    private Mutex? _singleInstanceMutex;
    private readonly CancellationTokenSource _relay = new();
    private bool _acceptedDelay;
    private TrayWheelWatcher? _wheelWatcher;
    private DateTime _hoverUntil = DateTime.MinValue;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--verify-package"])
        {
            _ = new MainWindow();
            using var icon = TrayIconFactory.Create();
            Shutdown(0);
            return;
        }
        var isSmokeTest = e.Args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase);
        var pipe = $"FaderDeck.Login.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        var delayed = e.Args is [FaderDeck.Application.LoginCommand.Flag, var id] &&
            FaderDeck.Application.LoginCommand.ValidId(id) ? id : null;
        var mutexName = isSmokeTest
            ? $"Local\\FaderDeck.SmokeTest.{Environment.ProcessId}"
            : "Local\\FaderDeck.SingleInstance";
        _singleInstanceMutex = new Mutex(true, mutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            if (delayed != null && !StartupRelay.Send(pipe, delayed))
                System.Windows.MessageBox.Show("无法通知正在运行的 FD。请从托盘手动打开 GG。", "GG FaderDeck");
            Shutdown();
            return;
        }

        if (!isSmokeTest)
            _ = StartupRelay.ListenAsync(pipe, output => Dispatcher.BeginInvoke(() => AcceptDelay(output)), _relay.Token);
        _mainWindow = new MainWindow();
        _mainWindow.HideOnDeactivate = !isSmokeTest;
        MainWindow = _mainWindow;

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new TrayMenuRenderer(),
            BackColor = TrayMenuRenderer.Background,
            ForeColor = TrayMenuRenderer.Text,
            ShowImageMargin = false,
            DropShadowEnabled = false,
            Font = new Font("Microsoft YaHei UI", 9F),
            Padding = new Forms.Padding(TrayMenuRenderer.MenuInset, TrayMenuRenderer.MenuInset, TrayMenuRenderer.MenuInset, TrayMenuRenderer.MenuInset),
            MinimumSize = new System.Drawing.Size(0, 0),
        };
        menu.Opened += (_, _) => TrayMenuRenderer.ApplyRoundedRegion(menu);
        menu.SizeChanged += (_, _) => TrayMenuRenderer.ApplyRoundedRegion(menu);
        menu.Items.Add("打开 SteelSeries GG", null, (_, _) => LaunchGg());
        menu.Items.Add("登录启动与蓝牙检测…", null, (_, _) => ShowAudioOptions());
        menu.Items.Add("修复音频服务…", null, (_, _) => RepairAudioAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApplication());
        foreach (Forms.ToolStripItem item in menu.Items)
        {
            item.Padding = new Forms.Padding(10, 7, 10, 7);
        }

        _applicationIcon = TrayIconFactory.Create();
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _applicationIcon,
            // 悬停时的系统提示框直接显示音量；内容由 UpdateTrayText 实时刷新。
            Text = "GG FaderDeck",
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                TogglePanel();
            }
        };

        _trayIcon.MouseMove += (_, _) => OnTrayHover();

        _wheelWatcher = new TrayWheelWatcher(
            () => DateTime.UtcNow < _hoverUntil,
            delta => Dispatcher.BeginInvoke(() => OnTrayWheel(delta)));


        if (delayed != null) AcceptDelay(delayed);

        if (isSmokeTest)
        {
            ShowPanel();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                ExitApplication();
            };
            timer.Start();
        }
    }

    private void AcceptDelay(string id)
    {
        if (_acceptedDelay || _repairInProgress || _mainWindow is not { AllowClose: false }) return;
        _acceptedDelay = true;
        StartGgWhenReadyAsync(id);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _relay.Cancel();
        _relay.Dispose();
        CancelStartupWait("退出 FD");
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        _wheelWatcher?.Dispose();

        _applicationIcon?.Dispose();

        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }

    private void OnTrayHover()
    {
        if (_mainWindow is null)
        {
            return;
        }

        _hoverUntil = DateTime.UtcNow.AddMilliseconds(1200);
        _mainWindow.RequestTrayState();
        var (name, percent) = _mainWindow.GetPersonalOutputState();
        UpdateTrayText(name, percent);
    }

    private void OnTrayWheel(int wheelDelta)
    {
        if (_mainWindow is null || !_mainWindow.HasPersonalOutput || DateTime.UtcNow >= _hoverUntil)
        {
            return;
        }

        var step = wheelDelta > 0 ? 2 : -2;
        var percent = _mainWindow.NudgePersonalOutput(step);
        var (name, _) = _mainWindow.GetPersonalOutputState();
        UpdateTrayText(name, percent);
        _hoverUntil = DateTime.UtcNow.AddMilliseconds(1200);
    }

    /// <summary>
    /// 系统托盘提示框最多 63 个字符，超长会被 WinForms 直接拒掉，所以这里先截断再写入。
    /// </summary>
    private void UpdateTrayText(string name, int percent)
    {
        if (_trayIcon is null)
        {
            return;
        }

        var text = _mainWindow?.HasPersonalOutput == true ? $"{name}：{percent}%" : "GG FaderDeck · 等待 Sonar 音量";
        if (text.Length > 63)
        {
            text = text[..60] + "...";
        }

        try
        {
            _trayIcon.Text = text;
        }
        catch (ArgumentException)
        {
            // 极端情况下（名字里有非法字符）保持上一次的提示文本。
        }
    }

    private static bool OpenSteelSeriesGg(StartupLog? log = null)
    {
        var programFolders = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 };
        var directories = programFolders.Select(folder => Environment.GetFolderPath(folder))
            .Where(System.IO.Path.IsPathFullyQualified)
            .Select(root => System.IO.Path.Combine(root, "SteelSeries", "GG"));

        foreach (var launcher in FaderDeck.Application.AudioStartup.GetGgLaunchers(directories))
        {
            try
            {
                log?.Write($"调用 {launcher.FileName}");
                using var process = System.Diagnostics.Process.Start(launcher);
                log?.Write(process == null ? "启动请求已提交，未返回进程信息" : $"已启动 SteelSeriesGGEZ.exe，PID {process.Id}");
                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException)
            {
                log?.Write($"调用失败 {ex.GetType().Name} 0x{ex.HResult:X8}");
                // If the installation is incomplete, try the other Program Files directory.
            }
        }
        return false;
    }

    private void TogglePanel()
    {
        if (_mainWindow?.IsVisible == true)
        {
            _mainWindow.Hide();
        }
        else
        {
            ShowPanel();
        }
    }

    private void ShowPanel()
    {
        if (_mainWindow is null)
        {
            return;
        }

        var workArea = SystemParameters.WorkArea;
        _mainWindow.Left = workArea.Right - _mainWindow.Width - 12;
        _mainWindow.Top = workArea.Bottom - _mainWindow.Height - 12;
        _mainWindow.Show();
        _mainWindow.Activate();
        _mainWindow.LoadSonarStateAsync();
    }

    private async void ExitApplication()
    {
        if (_mainWindow is not null)
        {
            if (_mainWindow.AllowClose) return;
            await _mainWindow.StopAsync();
            _mainWindow.Close();
        }

        Shutdown();
    }
}
