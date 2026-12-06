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
    private void ApplyModeLayout()
    {
        ClassicModeButton.IsChecked = _currentMode == ClassicMode;
        StreamModeButton.IsChecked = _currentMode == StreamMode;
        var streamerVisible = _currentMode == StreamMode;
        StreamerPanel.IsEnabled = _hasStreamerData && !_switchingMode;
        StreamerPanel.Visibility = streamerVisible ? Visibility.Visible : Visibility.Collapsed;
        ClassicPanel.Visibility = streamerVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { Tag: string mode } || _sonarClient is null || _isApplyingStreamerState ||
            string.Equals(mode, _currentMode, StringComparison.Ordinal))
        {
            return;
        }

        var client = _sonarClient;
        var previous = _currentMode;
        _switchingMode = true;
        _modeRevision++;
        _currentMode = mode;
        MainTabs.IsEnabled = false;
        ClassicModeButton.IsEnabled = StreamModeButton.IsEnabled = false;
        ApplyModeLayout();
        await ExecuteWriteAsync(async () =>
        {
            // Sonar's /mode switch is what GG's own "Streamer mode" toggle writes, so there is no
            // need to touch the GG window at all: GG picks the new mode up again as soon as it is
            // restored, and a minimized or tray-only GG switches exactly the same way.
            await Task.WhenAll(_volumeWriter.WaitForWritesAsync(), _streamerWriter.WaitForWritesAsync(), _hardwareWriter.WaitForWritesAsync());
            await client.SetModeAsync(mode);
            using var confirmation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (await client.GetModeAsync(confirmation.Token) != mode)
                await Task.Delay(100, confirmation.Token);
        }, mode == StreamMode ? "已切换到主播模式" : "已切换到经典模式",
            onFailure: () => _currentMode = previous);
        _switchingMode = false;
        ApplyModeLayout();
        LoadSonarStateAsync(showConnecting: false, includeRoutingData: MainTabs.SelectedIndex == 1);
    }

    private void ApplyMixSelection()
    {
        // The monitoring switch doubles as the mix selector, following GG's own wiring:
        // monitoring off edits the personal mixer (monitoring), monitoring on edits the
        // streaming processor (streaming).
        var mix = StreamMonitoringToggle.IsChecked == true ? StreamingMix : MonitoringMix;
        var changed = !string.Equals(_streamerMix, mix, StringComparison.Ordinal);
        _streamerMix = mix;
        foreach (var row in _streamerRows.Values)
        {
            row.ShowMix(mix, updateDisplayedVolume: !_volumeDragChannels.Contains($"stream|{mix}|{row.Channel}"));
        }

        ApplyStreamSources(_lastStreamer);
        if (changed && !_isApplyingStreamerState)
        {
            ActionStatusText.Text = mix == StreamingMix ? "正在调整直播混音" : "正在调整监听混音";
        }
    }

    private async void StreamMonitoring_Click(object sender, RoutedEventArgs e)
    {
        if (_sonarClient is null || _isApplyingStreamerState)
        {
            return;
        }

        var client = _sonarClient;
        var enabled = StreamMonitoringToggle.IsChecked == true;
        _monitoringGuardUntil = DateTimeOffset.UtcNow.AddSeconds(4);
        // Bind the rows to the new mix first: the switch is the user's intent, so the very next
        // drag must hit the mix they just selected even if the Sonar call below fails.
        ApplyMixSelection();
        await ExecuteWriteAsync(async () =>
        {
            var confirmed = await client.SetStreamMonitoringEnabledAsync(enabled);
            _isApplyingStreamerState = true;
            try
            {
                StreamMonitoringToggle.IsChecked = confirmed;
            }
            finally
            {
                _isApplyingStreamerState = false;
            }

            ApplyMixSelection();
        }, enabled
            ? "已开启监听，现在调整的是流式处理器（直播）音量"
            : "已关闭监听，现在调整的是个人合成器（监听）音量",
            onFailure: () =>
            {
                _monitoringGuardUntil = DateTimeOffset.MinValue;
                _isApplyingStreamerState = true;
                try
                {
                    StreamMonitoringToggle.IsChecked = !enabled;
                }
                finally
                {
                    _isApplyingStreamerState = false;
                }

                ApplyMixSelection();
            });
    }

    private async void StreamSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: StreamSourceChip chip } toggle || _sonarClient is null)
        {
            return;
        }

        var client = _sonarClient;
        var enabled = toggle.IsChecked == true;
        await ExecuteWriteAsync(async () =>
        {
            var confirmed = await client.SetStreamSourceEnabledAsync(chip.Mix, chip.Role, enabled);
            chip.IsEnabled = confirmed.IsEnabled;
        }, $"{chip.Label}已{(enabled ? "加入" : "移出")}{(chip.Mix == StreamingMix ? "直播" : "监听")}混音");
    }

    private void ApplyStreamerState(StreamerSnapshot? streamer, IReadOnlyList<SelectedEqPreset>? selectedEqPresets = null)
    {
        _lastStreamer = streamer;
        _hasStreamerData = streamer is not null;
        _isApplyingStreamerState = true;
        try
        {
            ApplyModeLayout();

            StreamMonitoringToggle.IsChecked = streamer?.IsMonitoringEnabled ?? false;
            StreamMonitoringToggle.IsEnabled = streamer is not null && !streamer.IsMonitoringLocked;
            if (DateTimeOffset.UtcNow < _monitoringGuardUntil && streamer is not null)
            {
                // A snapshot captured before the user's toggle would otherwise flip the switch back
                // and send the next drag to the other mix. Keep the user's intent for a moment.
                StreamMonitoringToggle.IsChecked = _streamerMix == StreamingMix;
            }
            StreamMonitoringHint.Text = streamer is null
                ? "当前 Sonar 未提供直播监听状态。"
                : streamer.IsMonitoringLocked
                    ? "直播监听已被 GG 锁定，当前调整的是流式处理器（直播）音量。"
                    : "关闭监听时调整个人合成器（监听）音量；开启后调整流式处理器（直播）音量。";
            StreamMonitoringHint.Visibility = streamer is null || streamer.IsMonitoringLocked
                ? Visibility.Visible
                : Visibility.Collapsed;

            ApplyMixSelection();
            StreamerEmptyText.Visibility = streamer is null ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _isApplyingStreamerState = false;
        }

        ApplyStreamerVolumes(streamer);
        foreach (var row in _streamerRows.Values)
            row.EqMenu.SetApplied(selectedEqPresets?.FirstOrDefault(preset => preset.Channel == row.Channel));
        ApplyStreamDevices(streamer);
    }

    private void ApplyStreamerVolumes(StreamerSnapshot? streamer)
    {
        if (streamer is null)
        {
            _streamerRows.Clear();
            StreamerChannelList.ItemsSource = null;
            return;
        }

        var channels = streamer.Volumes
            .Select(volume => volume.Channel)
            .Distinct()
            .OrderBy(VolumeSortOrder)
            .ToArray();
        var needsRebuild = _streamerRows.Count != channels.Length ||
                           channels.Any(channel => !_streamerRows.ContainsKey(channel));
        if (needsRebuild)
        {
            _streamerRows.Clear();
            foreach (var channel in channels)
            {
                _streamerRows.Add(channel, new StreamerChannelRow(
                    channel,
                    ChannelNames.GetValueOrDefault(channel, channel),
                    CreateRoleBrush(channel)));
            }

            StreamerChannelList.ItemsSource = channels.Select(channel => _streamerRows[channel]).ToArray();
        }

        foreach (var volume in streamer.Volumes)
            _streamerRows[volume.Channel].UpdateMix(volume.Mix, volume.State);

        foreach (var row in _streamerRows.Values)
        {
            var channel = row.Channel;

            var masterHold = _masterDragStartPercent > 0d && !string.Equals(channel, "master", StringComparison.Ordinal);
            row.ShowMix(
                _streamerMix,
                updateDisplayedVolume: !masterHold && !_volumeDragChannels.Contains($"stream|{_streamerMix}|{channel}"));
        }
    }

    private void ApplyStreamSources(StreamerSnapshot? streamer)
    {
        if (streamer is null)
        {
            _streamSources = [];
            StreamSourceList.ItemsSource = null;
            return;
        }

        var sources = streamer.Sources
            .Where(source => string.Equals(source.Mix, _streamerMix, StringComparison.Ordinal))
            .OrderBy(source => RouteSortOrder(source.Role))
            .ToArray();
        var needsRebuild = _streamSources.Count != sources.Length ||
                           _streamSources.Any(chip => !string.Equals(chip.Mix, _streamerMix, StringComparison.Ordinal)) ||
                           !_streamSources.Select(chip => chip.Role)
                               .SequenceEqual(sources.Select(source => source.Role), StringComparer.Ordinal);
        if (needsRebuild)
        {
            _streamSources = sources
                .Select(source => new StreamSourceChip(
                    _streamerMix,
                    source.Role,
                    ChannelNames.GetValueOrDefault(source.Role, source.Role),
                    source.IsEnabled))
                .ToArray();
            StreamSourceList.ItemsSource = _streamSources;
        }
        else
        {
            foreach (var source in sources)
            {
                var chip = _streamSources.FirstOrDefault(
                    entry => string.Equals(entry.Role, source.Role, StringComparison.Ordinal));
                if (chip is not null)
                {
                    chip.IsEnabled = source.IsEnabled;
                }
            }
        }
    }
}
