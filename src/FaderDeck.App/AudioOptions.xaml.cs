using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace FaderDeck.App;

public partial class AudioOptions : Window
{
    private readonly LoginSettings _settings = new();
    private string? _configuredId;

    public AudioOptions()
    {
        InitializeComponent();
        _configuredId = _settings.RememberedId;
        EnabledAtLogin.IsChecked = _settings.Enabled;
        DelayGg.IsChecked = _settings.Enabled && _settings.Current?.OutputId != null;
        if (_settings.HasConflict) StartupWarning.Text = "已有同名启动项，此副本未启用登录启动。";
        if (_settings.HasDuplicates) StartupWarning.Text += "发现其他 FD 启动项。请检查启动文件夹中的程序或快捷方式，避免旧版抢先启动。";
        Loaded += Scan;
    }

    private void DisableDelay(object sender, RoutedEventArgs e) => DelayGg.IsChecked = false;

    private void ShowStartupLog(object sender, RoutedEventArgs e)
    {
        if (!System.IO.File.Exists(StartupLog.CurrentFile))
        {
            MessageBox.Show(this, "暂无启动日志。下次由 FD 延迟启动 GG 时会自动记录。", "启动日志");
            return;
        }
        try
        {
            using var viewer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"))
                { UseShellExecute = false, ArgumentList = { StartupLog.CurrentFile } });
        }
        catch (Exception)
        {
            MessageBox.Show(this, $"请手动打开日志文件：\n{StartupLog.CurrentFile}", "启动日志");
        }
    }

    private async void Scan(object sender, RoutedEventArgs e)
    {
        var previous = (Outputs.SelectedItem as PlaybackEndpoint)?.Id ?? _configuredId;
        _configuredId = previous;
        RefreshButton.IsEnabled = false;
        ScanStatus.Text = "正在读取 Windows 音频端点…";
        HandsFree.Text = "";
        try
        {
            var devices = await AudioTools.ListEndpointsAsync();
            var outputs = devices.Where(device => device.IsOutput && !device.IsHandsFree &&
                !device.Name.Contains("SteelSeries Sonar", StringComparison.OrdinalIgnoreCase)).ToArray();
            Outputs.ItemsSource = outputs;
            Outputs.SelectedItem = outputs.FirstOrDefault(device => device.Id.Equals(previous, StringComparison.OrdinalIgnoreCase));
            ScanStatus.Text = Outputs.SelectedItem is not null ? "已选中上次保存的设备" :
                previous is null ? "启用延迟启动时请选择耳机或扬声器。" : "上次选择的设备当前不可用，保存时将保留该选择。";
            var names = devices.Where(device => device.IsHandsFree).Select(device => device.Name).Distinct().ToArray();
            HandsFree.Text = names.Length == 0 ? "未发现名称带免提标记的端点。部分驱动会合并显示音频端点。"
                : $"发现 {string.Join("、", names)}。若重连卡死，可在耳机属性的「服务」中取消「免提电话」，这会停用该耳机的麦克风。";
        }
        catch (Exception ex) { ScanStatus.Text = $"检测失败：{ex.Message}"; }
        finally { RefreshButton.IsEnabled = true; }
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            _settings.Save(EnabledAtLogin.IsChecked == true, DelayGg.IsChecked == true,
                (Outputs.SelectedItem as PlaybackEndpoint)?.Id ?? _configuredId,
                path => MessageBox.Show(this, $"将登录启动从以下副本转移到当前 FD？\n{path}",
                    "转移登录启动", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
            DialogResult = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法保存启动设置"); }
    }
}
