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
    private CancellationTokenSource? _refreshCancellation;
    private const string RecoveryHint = "连续超时。若系统也无法播放，右键托盘 → 修复音频服务";
    private int _timeouts;

    public async void LoadSonarStateAsync(
        bool showConnecting = true,
        bool includeRoutingData = false,
        bool includeEqPresets = false)
    {
        if (AllowClose || _repairing || _isLoading || _isWriting || _switchingMode || IsEditingLevels)
        {
            return;
        }

        _isLoading = true;
        var revision = _modeRevision;
        var levelRevision = _levelRevision;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        _refreshCancellation = budget;
        if (showConnecting && _sonarClient is null)
        {
            StatusText.Text = "正在连接 Sonar…";
            StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(97, 105, 122));
        }

        try
        {
            if (_sonarClient is null)
            {
                var endpoint = await Task.Run(() => _discovery.DiscoverAsync(budget.Token), budget.Token)
                    ?? throw new InvalidOperationException("未找到 Sonar 服务");
                budget.Token.ThrowIfCancellationRequested();
                _sonarClient = new SonarClient(endpoint.BaseAddress);
            }
            var snapshot = await _sonarClient.GetSnapshotAsync(includeRoutingData, includeEqPresets,
                budget.Token, activeModeOnly: true);
            if (AllowClose || revision != _modeRevision || levelRevision != _levelRevision || IsEditingLevels)
                return;
            _failedRefreshes = 0;
            _timeouts = 0;
            if (ActionStatusText.Text == RecoveryHint) ActionStatusText.Text = string.Empty;
            _deviceCatalog = snapshot.Devices;
            MainTabs.IsEnabled = !snapshot.WaitingForDevices && !snapshot.WaitingForMixer &&
                (snapshot.Mode != StreamMode || snapshot.Streamer is not null);
            if (MainTabs.IsEnabled) StartEventClient(_sonarClient.BaseAddress);
            _syncTimer.Interval = TimeSpan.FromSeconds(!MainTabs.IsEnabled && snapshot.Devices.Any(d => d.State == "active") ? 1.5 : 5);
            ClassicModeButton.IsEnabled = StreamModeButton.IsEnabled = MainTabs.IsEnabled;
            if (!MainTabs.IsEnabled)
            {
                foreach (var lane in _deviceVolumeLanes.Values)
                    lane.Bind(null);
                _currentMode = snapshot.Mode;
                ApplyModeLayout();
                StatusText.Text = snapshot.WaitingForDevices ? "Sonar 未报告活动设备，正在重试"
                    : "Sonar 虚拟通道或混音数据尚未就绪";
                StatusDot.Fill = System.Windows.Media.Brushes.Goldenrod;
                return;
            }
            ApplyChannelRows(snapshot, includeEqPresets);
            _currentMode = snapshot.Mode;
            ApplyStreamerState(snapshot.Streamer, snapshot.SelectedEqPresets);
            ApplyDeviceOut(snapshot.Streamer?.DeviceOut ?? []);

            if (includeRoutingData) ApplyRouting(snapshot);
            StatusText.Text = snapshot.Mode == StreamMode
                ? $"Sonar 已连接 · 主播模式 · {snapshot.Devices.Count(device => device.State == "active")} 个活动设备"
                : $"Sonar 已连接 · 经典模式 · {snapshot.Devices.Count(device => device.State == "active")} 个活动设备";
            StatusDot.Fill = new SolidColorBrush(MainTabs.IsEnabled && (snapshot.Mode != StreamMode || _hasStreamerData)
                ? MediaColor.FromRgb(2, 221, 188) : MediaColor.FromRgb(240, 184, 72));
        }
        catch (Exception exception)
        {
            if (AllowClose || revision != _modeRevision || levelRevision != _levelRevision)
                return;
            ClassicModeButton.IsEnabled = StreamModeButton.IsEnabled = MainTabs.IsEnabled = false;
            _syncTimer.Interval = TimeSpan.FromSeconds(5);
            if (++_failedRefreshes >= 2)
            {
                _failedRefreshes = 0;
                _sonarClient?.Dispose();
                _sonarClient = null;
            }
            _deviceCatalog = [];
            foreach (var lane in _deviceVolumeLanes.Values)
                lane.Bind(null);
            StatusText.Text = exception switch
            {
                TimeoutException => exception.Message,
                OperationCanceledException => "Sonar 整体刷新超时",
                _ => $"Sonar 不可用：{exception.Message}"
            };
            _timeouts = exception is TimeoutException or OperationCanceledException ? _timeouts + 1 : 0;
            if (_timeouts >= 2) ActionStatusText.Text = RecoveryHint;
            StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(255, 83, 89));
        }
        finally
        {
            _refreshCancellation = null;
            _isLoading = false;
            if (revision != _modeRevision && !_switchingMode && !_repairing)
                LoadSonarStateAsync(showConnecting: false, includeRoutingData: MainTabs.SelectedIndex == 1);
        }
    }

    private void SonarVolumeChanged(IReadOnlyList<ChannelVolumeUpdate> updates)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!AllowClose && MainTabs.IsEnabled && !_switchingMode && !_isWriting)
                ApplyVolumeUpdates(updates);
        }, DispatcherPriority.DataBind);
    }

    private void SonarEventConnectionChanged(bool connected)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ActionStatusText.Text = connected
                ? "Sonar 实时同步已连接"
                : "实时同步已断开，正在使用轮询并尝试重连";
            if (connected)
            {
                RefreshVolumesFallbackAsync();
            }
        });
    }

    private void StartEventClient(Uri baseAddress)
    {
        if (_eventBaseAddress == baseAddress)
        {
            return;
        }

        _eventBaseAddress = baseAddress;
        _sonarEventClient.Start(baseAddress);
    }

    private async void RefreshVolumesFallbackAsync()
    {
        if (_isFallbackLoading || _sonarClient is null || !MainTabs.IsEnabled || _currentMode != ClassicMode || IsEditingLevels)
        {
            return;
        }

        var revision = _levelRevision;
        _isFallbackLoading = true;
        try
        {
            var volumes = await _sonarClient.GetClassicVolumesAsync();
            if (AllowClose || revision != _levelRevision || IsEditingLevels || !MainTabs.IsEnabled || _currentMode != ClassicMode) return;
            ApplyVolumeUpdates(volumes.Select(volume =>
                new ChannelVolumeUpdate(volume.Channel, volume.State.Volume, volume.State.Muted)).ToArray());
        }
        catch
        {
            if (!AllowClose && !_isLoading)
            {
                LoadSonarStateAsync(showConnecting: false);
            }
        }
        finally
        {
            _isFallbackLoading = false;
        }
    }

    private void ApplyChannelRows(SonarSnapshot snapshot, bool includesCompleteEqCatalog)
    {
        var bindings = snapshot.Bindings.ToDictionary(binding => NormalizeBindingChannel(binding.Channel));
        var devices = snapshot.Devices.Where(device => device.State == "active" && !device.IsVirtual)
            .GroupBy(device => device.DataFlow)
            .ToDictionary(group => group.Key, group => group.Select(device => new DeviceOption(device.FriendlyName, device.Id)).ToArray());
        var rebuild = _channelRows.Count != snapshot.Volumes.Count ||
            snapshot.Volumes.Any(volume => !_channelRows.ContainsKey(volume.Channel));
        if (rebuild) _channelRows.Clear();

        _isApplyingRemoteVolume = true;
        try
        {
            foreach (var volume in snapshot.Volumes)
            {
                var channel = volume.Channel;
                var percent = (int)Math.Round(volume.State.Volume * 100);
                var deviceId = bindings.GetValueOrDefault(channel)?.DeviceId;
                var flow = channel == "chatCapture" ? "capture" : "render";
                DeviceOption[] options = channel == "master" ? [] : devices.GetValueOrDefault(flow) ?? [];
                var selected = snapshot.SelectedEqPresets.FirstOrDefault(preset => preset.Channel == channel);
                if (rebuild)
                {
                    _channelRows[channel] = new ChannelRow(channel, ToBindingChannel(channel),
                        ChannelNames.GetValueOrDefault(channel, channel), percent, volume.State.Muted, options, deviceId,
                        snapshot.EqPresets.Where(preset => preset.Channel == channel).ToArray(), selected, CreateRoleBrush(channel));
                }
                else
                {
                    var row = _channelRows[channel];
                    row.ApplyExternalState(percent, volume.State.Muted, !_volumeDragChannels.Contains(channel));
                    row.UpdateDeviceOptions(options, deviceId);
                    if (includesCompleteEqCatalog) row.EqMenu.SetOptions(snapshot.EqPresets);
                    row.EqMenu.SetApplied(selected);
                }
            }
            if (rebuild)
                ChannelList.ItemsSource = _channelRows.Values.OrderBy(row => VolumeSortOrder(row.Channel)).ToArray();
        }
        finally
        {
            _isApplyingRemoteVolume = false;
        }
    }

    private void ApplyVolumeUpdates(IReadOnlyList<ChannelVolumeUpdate> updates)
    {
        _isApplyingRemoteVolume = true;
        try
        {
            foreach (var update in updates)
            {
                if (update.Mix is { } mix)
                {
                    var key = $"stream|{mix}|{update.Channel}";
                    var master = $"stream|{mix}|master";
                    if (_currentMode == StreamMode && _streamerRows.TryGetValue(update.Channel, out var streamRow) &&
                        !_volumeDragChannels.Contains(key) && !_volumeDragChannels.Contains(master) &&
                        !_streamerWriter.HasPending(key) && !_streamerWriter.HasPending(master))
                        streamRow.ConfirmMix(mix, update.Volume, update.Muted);
                    continue;
                }

                if (_currentMode != ClassicMode || !_channelRows.TryGetValue(update.Channel, out var row))
                {
                    continue;
                }

                if (update.Muted.HasValue)
                    row.Muted = update.Muted.Value;
                if (update.Volume is { } level && !_volumeDragChannels.Contains("master") &&
                    !_volumeDragChannels.Contains(update.Channel) && !_volumeWriter.HasPending("master") &&
                    !_volumeWriter.HasPending(update.Channel))
                    row.Percent = (int)Math.Round(Math.Clamp(level, 0f, 1f) * 100);
            }
        }
        finally
        {
            _isApplyingRemoteVolume = false;
        }
    }
}
