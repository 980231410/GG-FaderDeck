using System.Windows;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FaderDeck.Application;
using FaderDeck.Domain;
using FaderDeck.Sonar;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;
using WpfPoint = System.Windows.Point;

namespace FaderDeck.App;

public partial class MainWindow
{
    private void ApplyDeviceOut(IReadOnlyList<DeviceOutFeature> features)
    {
        var visible = features.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClassicHardwareCard.Visibility = visible;
        StreamerHardwareCard.Visibility = visible;

        if (features.Count == 0)
        {
            _deviceOutRows.Clear();
            return;
        }

        var rows = features
            .Select(feature => (
                feature.Feature,
                Label: DeviceOutLabel(feature.Feature),
                Percent: (int)Math.Round(feature.State.Volume * 100),
                Muted: feature.State.Muted))
            .ToArray();

        var topologyChanged = _deviceOutRows.Count != rows.Length ||
                              rows.Any(row => _deviceOutRows.All(existing =>
                                  !string.Equals(existing.Feature, row.Feature, StringComparison.Ordinal)));
        if (topologyChanged)
        {
            _deviceOutRows.Clear();
            foreach (var row in rows)
            {
                _deviceOutRows.Add(new DeviceOutRow(row.Feature, row.Label, row.Percent, row.Muted));
            }

            return;
        }

        foreach (var row in rows)
        {
            var existing = _deviceOutRows.First(item =>
                string.Equals(item.Feature, row.Feature, StringComparison.Ordinal));
            if (string.Equals(_deviceOutEditing, row.Feature, StringComparison.Ordinal))
            {
                // The user is dragging this row: do not let a snapshot taken before the write
                // snap the fader back under the thumb.
                existing.ApplyExternalState(row.Percent, row.Muted, updateDisplayedVolume: false);
                continue;
            }

            existing.ApplyExternalState(row.Percent, row.Muted, updateDisplayedVolume: true);
        }
    }

    private static string DeviceOutLabel(string feature) => feature switch
    {
        "HeadphoneOut" => "耳机输出",
        "LineOut" => "线路输出",
        _ => feature,
    };

    /// <summary>托盘悬停浮窗读取：个人合成器的设备名 + 该端点的音量百分比。</summary>
    internal bool HasPersonalOutput => MainTabs.IsEnabled && MonitoringVolumeSlider.IsEnabled;

    internal void RequestTrayState()
    {
        var now = DateTimeOffset.UtcNow;
        _trayInterestUntil = now.AddSeconds(10);
        if (IsVisible || now - _lastTrayRefresh < TimeSpan.FromSeconds(5)) return;
        _lastTrayRefresh = now;
        LoadSonarStateAsync(showConnecting: false);
    }

    internal (string Name, int Percent) GetPersonalOutputState()
    {
        var name = (MonitoringDeviceCombo.SelectedItem as DeviceOption)?.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "个人合成器";
        }

        return (name!, Math.Clamp((int)Math.Round(MonitoringVolumeSlider.Value), 0, 100));
    }

    /// <summary>托盘滚轮调整个人合成器音量，走和面板音量条同一条写入路径。</summary>
    internal int NudgePersonalOutput(int deltaPercent)
    {
        if (!HasPersonalOutput || AllowClose)
            return (int)Math.Round(MonitoringVolumeSlider.Value);

        var target = Math.Clamp((int)Math.Round(MonitoringVolumeSlider.Value) + deltaPercent, 0, 100);
        _deviceVolumeEditing = MonitoringMix;
        _isApplyingDeviceVolume = true;
        try
        {
            MonitoringVolumeSlider.Value = target;
        }
        finally
        {
            _isApplyingDeviceVolume = false;
        }

        DeviceVolumePercentFor(MonitoringMix).Text = $"{target}%";
        WriteDeviceVolume(MonitoringMix, target);
        _deviceVolumeEditingResetTimer ??= BuildDeviceVolumeEditingResetTimer();
        _deviceVolumeEditingResetTimer.Stop();
        _deviceVolumeEditingResetTimer.Start();
        return target;
    }

    private DispatcherTimer BuildDeviceVolumeEditingResetTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (string.Equals(_deviceVolumeEditing, MonitoringMix, StringComparison.Ordinal))
            {
                _deviceVolumeEditing = string.Empty;
            }
        };
        return timer;
    }

    private void ApplyStreamDevices(StreamerSnapshot? streamer)
    {
        var previousGuard = _isApplyingStreamerState;
        _isApplyingStreamerState = true;
        try
        {
            if (streamer is null)
            {
                foreach (var lane in _deviceVolumeLanes.Values)
                    lane.Bind(null);
                _monitoringDeviceId = string.Empty;
                _micDeviceId = string.Empty;
                _streamingDeviceId = string.Empty;
                MonitoringDeviceCombo.ItemsSource = null;
                MicDeviceCombo.ItemsSource = null;
                StreamingDeviceCombo.ItemsSource = null;
                MonitoringDeviceCombo.IsEnabled = false;
                MicDeviceCombo.IsEnabled = false;
                StreamingDeviceCombo.IsEnabled = false;
                MonitoringVolumeSlider.IsEnabled = false;
                MicVolumeSlider.IsEnabled = false;
                StreamingVolumeSlider.IsEnabled = false;
                return;
            }

            _monitoringDeviceId = FindStreamOutput(streamer, MonitoringMix);
            _micDeviceId = FindStreamOutput(streamer, MicMix);
            _streamingDeviceId = FindStreamOutput(streamer, StreamingMix);
            PopulateStreamDeviceCombo(MonitoringDeviceCombo, "render", _monitoringDeviceId);
            PopulateStreamDeviceCombo(StreamingDeviceCombo, "render", _streamingDeviceId);
            PopulateStreamDeviceCombo(MicDeviceCombo, "capture", _micDeviceId);
            RefreshAllDeviceVolumes();
        }
        finally
        {
            _isApplyingStreamerState = previousGuard;
        }
    }

    private static string FindStreamOutput(StreamerSnapshot streamer, string mix) =>
        streamer.Outputs
            .FirstOrDefault(entry => string.Equals(entry.Mix, mix, StringComparison.Ordinal))
            ?.DeviceId ?? string.Empty;

    private static bool IsPhysicalDevice(AudioDevice device) =>
        !device.IsVirtual &&
        !device.FriendlyName.Contains("SteelSeries Sonar", StringComparison.OrdinalIgnoreCase);

    private void PopulateStreamDeviceCombo(System.Windows.Controls.ComboBox comboBox, string dataFlow, string deviceId)
    {
        var devices = _deviceCatalog
            .Where(device => device.State == "active" && !string.IsNullOrWhiteSpace(device.Id) &&
                             string.Equals(device.DataFlow, dataFlow, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var physical = devices.Where(IsPhysicalDevice).ToArray();
        // 优先只列物理设备；若一条都没有（例如机器上只有虚拟声卡），退回完整列表，避免无法选择。
        var pool = physical.Length > 0 ? physical : devices;
        var options = pool
            .OrderBy(device => device.FriendlyName, StringComparer.CurrentCulture)
            .Select(device => new DeviceOption(device.FriendlyName, device.Id))
            .ToList();
        var bound = devices.FirstOrDefault(
            device => string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        var selected = options.FirstOrDefault(
            option => string.Equals(option.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        if (selected is null && bound is not null)
        {
            // 当前绑定的仍是虚拟设备时，保留它作为选中项，但不出现在可选列表里。
            selected = new DeviceOption(bound.FriendlyName, bound.Id);
            options.Insert(0, selected);
        }

        if (comboBox.ItemsSource is not IReadOnlyList<DeviceOption> previous || !previous.SequenceEqual(options))
            comboBox.ItemsSource = options;
        if (!Equals(comboBox.SelectedItem, selected))
            comboBox.SelectedItem = selected;
        comboBox.ToolTip = selected?.Name ?? (string.IsNullOrEmpty(deviceId) ? null : deviceId);
        comboBox.IsEnabled = options.Count > 0;
    }

    private async void StreamDevice_ChoiceCommitted(object? sender, EventArgs e)
    {
        if (_currentMode != StreamMode || !MainTabs.IsEnabled || _isApplyingStreamerState ||
            _sonarClient is null ||
            sender is not System.Windows.Controls.ComboBox { SelectedItem: DeviceOption selected } comboBox)
        {
            return;
        }

        var mix = MixForCombo(comboBox);
        var current = DeviceIdForMix(mix);
        if (string.Equals(selected.Id, current, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await ExecuteWriteAsync(async () =>
        {
            var confirmed = await _sonarClient.SetStreamerOutputDeviceAsync(mix, selected.Id);
            switch (mix)
            {
                case MicMix:
                    _micDeviceId = confirmed.DeviceId;
                    break;
                case StreamingMix:
                    _streamingDeviceId = confirmed.DeviceId;
                    break;
                default:
                    _monitoringDeviceId = confirmed.DeviceId;
                    break;
            }

            // 换了设备，音量条要跟着新设备的端点音量走。
            RefreshDeviceVolume(mix);
        }, $"{StreamDeviceLabel(mix)}已切换到 {selected.Name}");
    }

    private string MixForCombo(System.Windows.Controls.ComboBox comboBox) =>
        ReferenceEquals(comboBox, MicDeviceCombo) ? MicMix
        : ReferenceEquals(comboBox, StreamingDeviceCombo) ? StreamingMix
        : MonitoringMix;

    private string DeviceIdForMix(string mix) => mix switch
    {
        MicMix => _micDeviceId,
        StreamingMix => _streamingDeviceId,
        _ => _monitoringDeviceId,
    };

    private void SetDeviceIdForMix(string mix, string deviceId)
    {
        switch (mix)
        {
            case MicMix:
                _micDeviceId = deviceId;
                break;
            case StreamingMix:
                _streamingDeviceId = deviceId;
                break;
            default:
                _monitoringDeviceId = deviceId;
                break;
        }
    }

    private Slider DeviceVolumeSliderFor(string mix) => mix switch
    {
        MicMix => MicVolumeSlider,
        StreamingMix => StreamingVolumeSlider,
        _ => MonitoringVolumeSlider,
    };

    private TextBlock DeviceVolumePercentFor(string mix) => mix switch
    {
        MicMix => MicVolumePercent,
        StreamingMix => StreamingVolumePercent,
        _ => MonitoringVolumePercent,
    };

    private void RefreshAllDeviceVolumes()
    {
        RefreshDeviceVolume(MonitoringMix);
        if (_currentMode == StreamMode && IsVisible)
        {
            RefreshDeviceVolume(StreamingMix);
            RefreshDeviceVolume(MicMix);
        }
        else
        {
            _deviceVolumeLanes[StreamingMix].Bind(null);
            _deviceVolumeLanes[MicMix].Bind(null);
        }
    }

    /// <summary>
    /// 主控里每一行的音量条编辑的是该行设备的 Windows 端点音量（GG 显示的就是这个百分比），
    /// 所以在设备变化和每次快照刷新时都要把它同步回 UI。
    /// </summary>
    private void RefreshDeviceVolume(string mix)
    {
        var deviceId = DeviceIdForMix(mix);
        var active = !string.IsNullOrWhiteSpace(deviceId) && _deviceCatalog.Any(device =>
            device.State == "active" && string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        var lane = _deviceVolumeLanes[mix];
        lane.Bind(active ? deviceId : null);
        if (_deviceVolumeEditing != mix)
            _ = lane.RequestAsync();
    }

    private VolumeState? AccessDeviceVolume(string device, float? volume)
    {
        VolumeState state;
        var ok = volume.HasValue
            ? _endpointVolume.TrySetDeviceVolume(device, volume.Value, out state)
            : _endpointVolume.TryGetDeviceVolume(device, out state);
        return ok ? state : null;
    }

    private void ApplyDeviceVolume(string mix, VolumeState? state)
    {
        var slider = DeviceVolumeSliderFor(mix);
        var label = DeviceVolumePercentFor(mix);
        if (state is not null && _deviceVolumeEditing == mix)
            return;

        if (state is null)
        {
            slider.IsEnabled = false;
            label.Text = "--";
            return;
        }

        var previous = _isApplyingDeviceVolume;
        _isApplyingDeviceVolume = true;
        try
        {
            slider.IsEnabled = true;
            slider.Value = Math.Round(state.Volume * 100d);
            label.Text = $"{slider.Value:0}%";
        }
        finally
        {
            _isApplyingDeviceVolume = previous;
        }
    }

    private void DeviceVolumeSlider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider { Tag: string mix } slider)
        {
            return;
        }

        _deviceVolumeEditing = mix;
        // 点轨道任意位置直接跳过去（和经典/主播音量条同一套拖动逻辑），而不是只按步长挪。
        BeginTrackDrag(slider, e, () => CompleteDeviceVolumeInteraction(slider, mix));
    }

    private void CompleteDeviceVolumeInteraction(Slider slider, string mix)
    {
        _deviceVolumeEditing = string.Empty;
        WriteDeviceVolume(mix, slider.Value);
    }

    private void DeviceVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isApplyingDeviceVolume || sender is not Slider { Tag: string mix } slider)
        {
            return;
        }

        var label = DeviceVolumePercentFor(mix);
        label.Text = $"{e.NewValue:0}%";
        if (!string.Equals(_deviceVolumeEditing, mix, StringComparison.Ordinal))
        {
            return;
        }

        WriteDeviceVolume(mix, e.NewValue);
    }

    private void DeviceVolumeSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider { Tag: string mix } slider)
        {
            Dispatcher.BeginInvoke(
                () => CompleteDeviceVolumeInteraction(slider, mix),
                DispatcherPriority.Input);
        }
    }

    private void DeviceVolumeSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Slider { Tag: string mix } slider)
        {
            if (_trackDrag?.Slider == slider)
            {
                return;
            }

            _deviceVolumeEditing = string.Empty;
            WriteDeviceVolume(mix, slider.Value);
        }
    }

    private void DeviceVolumeSlider_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is Slider { Tag: string mix } slider)
        {
            CompleteDeviceVolumeInteraction(slider, mix);
        }
    }

    private void DeviceOutSlider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider { DataContext: DeviceOutRow row } slider)
        {
            return;
        }

        _deviceOutEditing = row.Feature;
        BeginTrackDrag(slider, e, () => CompleteDeviceOutInteraction(slider, row));
    }

    private void DeviceOutSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider { DataContext: DeviceOutRow row } slider)
        {
            Dispatcher.BeginInvoke(
                () => CompleteDeviceOutInteraction(slider, row),
                DispatcherPriority.Input);
        }
    }

    private void DeviceOutSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not Slider { DataContext: DeviceOutRow row } slider)
        {
            return;
        }

        if (_trackDrag?.Slider == slider)
        {
            return;
        }

        _deviceOutEditing = string.Empty;
        WriteDeviceOutVolume(row, slider.Value);
    }

    private void DeviceOutSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sender is not Slider { DataContext: DeviceOutRow row } slider)
        {
            return;
        }

        if (!string.Equals(_deviceOutEditing, row.Feature, StringComparison.Ordinal))
        {
            return;
        }

        WriteDeviceOutVolume(row, e.NewValue, final: false);
    }

    private void DeviceOutSlider_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is Slider { DataContext: DeviceOutRow row } slider)
        {
            CompleteDeviceOutInteraction(slider, row);
        }
    }

    private void CompleteDeviceOutInteraction(Slider slider, DeviceOutRow row)
    {
        _deviceOutEditing = string.Empty;
        WriteDeviceOutVolume(row, slider.Value);
    }

    private void WriteDeviceOutVolume(DeviceOutRow row, double percent, bool final = true)
    {
        if (AllowClose || _switchingMode || !MainTabs.IsEnabled || _sonarClient is null) return;
        _levelRevision++;
        _hardwareWriter.Queue(row.Feature, (float)Math.Clamp(percent / 100d, 0d, 1d), final);
    }

    private async void DeviceOutMute_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: DeviceOutRow row } || _sonarClient is null)
        {
            return;
        }

        var target = !row.Muted;
        await ExecuteWriteAsync(async () =>
        {
            var confirmed = await _sonarClient.SetDeviceOutMutedAsync(row.Feature, target, CancellationToken.None);
            row.ApplyExternalState(
                (int)Math.Round(confirmed.State.Volume * 100),
                confirmed.State.Muted,
                updateDisplayedVolume: true);
        }, target ? $"已静音{row.Label}" : $"已取消{row.Label}静音");
    }

    private void WriteDeviceVolume(string mix, double percent)
    {
        if (!DeviceVolumeSliderFor(mix).IsEnabled)
        {
            return;
        }

        var volume = (float)Math.Clamp(percent / 100d, 0d, 1d);
        _ = _deviceVolumeLanes[mix].RequestAsync(volume);
    }

    private void StreamDevice_DropDownOpened(object sender, EventArgs e)
    {
        _isDeviceDropDownOpen = true;
    }

    private void StreamDevice_DropDownClosed(object sender, EventArgs e)
    {
        _isDeviceDropDownOpen = false;
    }

    private static string StreamDeviceLabel(string mix) => mix switch
    {
        MicMix => "麦克风输入",
        StreamingMix => "流式处理合成器",
        _ => "个人合成器",
    };

    private string DeviceDisplayName(string deviceId)
    {
        var device = _deviceCatalog.FirstOrDefault(
            entry => string.Equals(entry.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        return device is null ? deviceId : device.FriendlyName;
    }

    private async void DeviceComboBox_ChoiceCommitted(object? sender, EventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox { DataContext: ChannelRow row, SelectedItem: DeviceOption selected } ||
            _currentMode != ClassicMode || !MainTabs.IsEnabled || _sonarClient is null ||
            row.BindingChannel is null || selected.Id == row.BoundDeviceId)
        {
            return;
        }

        await ExecuteWriteAsync(async () =>
        {
            var confirmed = await _sonarClient.SetChannelBindingAsync(row.BindingChannel, selected.Id);
            row.UpdateDeviceOptions(row.DeviceOptions, confirmed.DeviceId);
        }, $"{row.DisplayName}已切换到 {selected.Name}");
    }

    private void DeviceComboBox_DropDownOpened(object sender, EventArgs e)
    {
        _isDeviceDropDownOpen = true;
    }

    private void DeviceComboBox_DropDownClosed(object sender, EventArgs e)
    {
        _isDeviceDropDownOpen = false;
    }
}
