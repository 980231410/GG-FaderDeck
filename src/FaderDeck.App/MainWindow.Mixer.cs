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
    private void VolumeSlider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider { DataContext: ChannelRow row } slider)
        {
            return;
        }

        _volumeDragChannels.Add(row.Channel);
        if (string.Equals(row.Channel, "master", StringComparison.Ordinal))
        {
            CaptureClassicMasterBaseline(slider.Value);
        }

        BeginTrackDrag(slider, e, () => CompleteVolumeInteraction(slider, row));
    }

    private void CaptureStreamerMasterBaseline(StreamerChannelRow masterRow, double startPercent)
    {
        _masterDragStartPercent = startPercent;
        _masterDragBaseline.Clear();
        foreach (var sibling in _streamerRows.Values)
        {
            if (sibling is StreamerChannelRow { Channel: not "master" } channelRow &&
                string.Equals(channelRow.Mix, masterRow.Mix, StringComparison.Ordinal))
            {
                _masterDragBaseline[channelRow.Channel] = channelRow.Percent;
            }
        }
    }

    private void CaptureClassicMasterBaseline(double startPercent)
    {
        _classicMasterDragStartPercent = startPercent;
        _classicMasterBaseline.Clear();
        foreach (var sibling in _channelRows.Values)
        {
            if (!string.Equals(sibling.Channel, "master", StringComparison.Ordinal))
            {
                _classicMasterBaseline[sibling.Channel] = sibling.Percent;
            }
        }
    }

    private void StreamerSlider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider { DataContext: StreamerVolumeRow row } slider ||
            string.IsNullOrEmpty(row.ActiveKey))
        {
            return;
        }

        var key = row.ActiveKey;
        if (row is StreamerChannelRow { Channel: "master" } masterRow)
        {
            CaptureStreamerMasterBaseline(masterRow, slider.Value);
        }

        _volumeDragChannels.Add(key);
        BeginTrackDrag(slider, e, () => CompleteStreamerInteraction(slider, key));
    }

    private void BeginTrackDrag(Slider slider, MouseButtonEventArgs e, Action complete)
    {
        if (e.OriginalSource is not DependencyObject source || IsThumbSource(source))
        {
            return;
        }

        if (slider.Template.FindName("PART_Track", slider) is not Track track ||
            !SetSliderValueFromPointer(slider, track, e))
        {
            return;
        }

        _trackDrag = new TrackDragSession(slider, track, complete);
        _trackDragHasWindowCapture = false;
        e.Handled = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (_trackDrag?.Slider != slider)
            {
                return;
            }

            if (Mouse.LeftButton != MouseButtonState.Pressed || !Mouse.Capture(this, CaptureMode.SubTree))
            {
                FinishTrackVolumeDrag();
                return;
            }

            _trackDragHasWindowCapture = Mouse.Captured == this;
            if (!_trackDragHasWindowCapture)
            {
                FinishTrackVolumeDrag();
            }
        }, DispatcherPriority.Input);
    }

    private void Window_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_trackDrag is not { } session)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishTrackVolumeDrag();
            return;
        }

        SetSliderValueFromPointer(session.Slider, session.Track, e);
        e.Handled = true;
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_trackDrag is not { } session)
        {
            return;
        }

        SetSliderValueFromPointer(session.Slider, session.Track, e);
        FinishTrackVolumeDrag();
        e.Handled = true;
    }

    private void Window_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isFinishingTrackDrag &&
            _trackDrag is not null &&
            _trackDragHasWindowCapture &&
            Mouse.Captured != this)
        {
            FinishTrackVolumeDrag();
        }
    }

    private void FinishTrackVolumeDrag()
    {
        if (_isFinishingTrackDrag || _trackDrag is not { } session)
        {
            return;
        }

        _isFinishingTrackDrag = true;
        _trackDrag = null;
        _trackDragHasWindowCapture = false;
        try
        {
            if (Mouse.Captured == this)
            {
                Mouse.Capture(null);
            }

            session.Complete();
        }
        finally
        {
            _isFinishingTrackDrag = false;
        }
    }

    private static bool SetSliderValueFromPointer(
        Slider slider,
        Track track,
        System.Windows.Input.MouseEventArgs e)
    {
        if (track.ActualWidth <= 0)
        {
            return false;
        }

        slider.SetCurrentValue(Slider.ValueProperty, VolumeSliderMath.ValueFromTrackPosition(
            e.GetPosition(track).X,
            track.ActualWidth,
            track.Thumb?.ActualWidth ?? 0,
            slider.Minimum,
            slider.Maximum));
        return true;
    }

    private static bool IsThumbSource(DependencyObject source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Thumb)
            {
                return true;
            }
        }

        return false;
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isApplyingRemoteVolume ||
            sender is not Slider { DataContext: ChannelRow row } slider ||
            !_volumeDragChannels.Contains(row.Channel))
        {
            return;
        }

        if (string.Equals(row.Channel, "master", StringComparison.Ordinal))
        {
            if (_classicMasterDragStartPercent < 0d)
            {
                CaptureClassicMasterBaseline(e.OldValue);
            }

            ScaleClassicSiblings(e.NewValue);
            if (e.NewValue == 0) _classicMasterDragStartPercent = 0;
        }

        QueueClassicLevel(row, e.NewValue, false);
        ActionStatusText.Text = $"正在调整{row.DisplayName}音量…";
    }

    /// <summary>
    /// Classic master is a multiplier too: writing it rescales every other channel on the server.
    /// Mirror that immediately from the values captured when the drag started.
    /// </summary>
    private void ScaleClassicSiblings(double newPercent)
    {
        if (_classicMasterBaseline.Count == 0)
        {
            return;
        }

        foreach (var (channel, baseline) in _classicMasterBaseline)
        {
            if (!_channelRows.TryGetValue(channel, out var sibling) ||
                _volumeDragChannels.Contains(channel))
            {
                continue;
            }

            sibling.Percent = VolumeSliderMath.ScaleChannel(baseline, _classicMasterDragStartPercent, newPercent);
        }
    }

    private void QueueClassicLevel(ChannelRow row, double percent, bool final)
    {
        _levelRevision++;
        _volumeWriter.Queue(row.Channel, (float)Math.Clamp(percent / 100d, 0d, 1d), final,
            row.Channel == "master" ? _channelRows.Values.Where(r => r.Channel != "master")
                .ToDictionary(r => r.Channel, r => r.Percent) : null);
    }

    private void MixerSlider_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
            return;
        if (sender is Slider { DataContext: ChannelRow classic })
            _volumeDragChannels.Add(classic.Channel);
        else if (sender is Slider { DataContext: StreamerVolumeRow stream })
            _volumeDragChannels.Add(stream.ActiveKey);
    }

    private void VolumeSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider { DataContext: ChannelRow row } slider)
            Dispatcher.BeginInvoke(() => CompleteVolumeInteraction(slider, row), DispatcherPriority.Input);
    }

    private void MixerSlider_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed || sender is not Slider slider) return;
        if (slider.DataContext is ChannelRow classic)
            CompleteVolumeInteraction(slider, classic);
        else if (slider.DataContext is StreamerVolumeRow stream)
            CompleteStreamerInteraction(slider, stream.ActiveKey);
    }

    private void VolumeSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Slider { DataContext: ChannelRow row } slider)
        {
            if (_trackDrag?.Slider == slider)
            {
                return;
            }

            CompleteVolumeInteraction(slider, row);
        }
    }

    private void VolumeSlider_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is Slider { DataContext: ChannelRow row } slider &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CompleteVolumeInteraction(slider, row);
        }
    }

    private void CompleteVolumeInteraction(Slider slider, ChannelRow row)
    {
        if (!_volumeDragChannels.Remove(row.Channel))
        {
            return;
        }

        _classicMasterBaseline.Clear();
        _classicMasterDragStartPercent = -1d;
        QueueClassicLevel(row, slider.Value, true);
    }

    private Task<VolumeState> WriteVolumeAsync(MixerLevelChange change, CancellationToken cancellationToken)
    {
        var client = _sonarClient ?? throw new InvalidOperationException("Sonar is not connected.");
        return change.ChannelTargets is { } targets
            ? client.SetMixerMasterAsync(null, change.Volume, targets, cancellationToken)
            : client.SetChannelVolumeAsync(change.Channel, change.Volume, cancellationToken);
    }

    private void VolumeWriteCompleted(string channel, VolumeState confirmed, bool isFinal)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_volumeDragChannels.Contains(channel) && !_volumeWriter.HasPending(channel))
            {
                ApplyVolumeUpdates([new ChannelVolumeUpdate(channel, confirmed.Volume, null)]);
            }

            if (isFinal && _channelRows.TryGetValue(channel, out var row))
            {
                ActionStatusText.Text = string.Equals(row.DisplayName, "主音量", StringComparison.Ordinal)
                    ? "已更新主音量，通道音量已等比跟随"
                    : $"已更新{row.DisplayName}音量";
            }
        });
    }

    private void VolumeWriteFailed(string channel, Exception exception)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ActionStatusText.Text = $"音量同步失败：{exception.Message}";
            RefreshVolumesFallbackAsync();
        });
    }

    private Task<VolumeState> WriteStreamerVolumeAsync(MixerLevelChange change, CancellationToken cancellationToken)
    {
        var client = _sonarClient ?? throw new InvalidOperationException("Sonar is not connected.");
        var parts = change.Channel.Split('|');
        return change.ChannelTargets is { } targets
            ? client.SetMixerMasterAsync(parts[1], change.Volume, targets, cancellationToken)
            : client.SetStreamerVolumeAsync(parts[1], parts[2], change.Volume, cancellationToken);
    }

    private void StreamerWriteCompleted(string key, VolumeState confirmed, bool isFinal)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var row = FindStreamerRow(key);
            var mix = key.Split('|')[1];
            var masterKey = $"stream|{mix}|master";
            if (row is StreamerChannelRow channelRow && !_volumeDragChannels.Contains(key) &&
                !_volumeDragChannels.Contains(masterKey) && !_streamerWriter.HasPending(key) &&
                !_streamerWriter.HasPending(masterKey))
                channelRow.ConfirmMix(mix, volume: confirmed.Volume);


            if (isFinal)
            {
                var mixLabel = _streamerMix == MonitoringMix ? "监听" : "直播";
                ActionStatusText.Text = row is null
                    ? $"已更新{mixLabel}混音"
                    : string.Equals(row.DisplayName, "主音量", StringComparison.Ordinal)
                        ? $"已更新{mixLabel}主音量，通道音量已等比跟随"
                        : $"已更新{mixLabel}·{row.DisplayName}音量（Sonar 已确认 {confirmed.Volume * 100:0}%）";
            }
        });
    }

    private void StreamerWriteFailed(string key, Exception exception)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ActionStatusText.Text = $"主播混音同步失败：{exception.Message}";
            LoadSonarStateAsync(showConnecting: false, includeRoutingData: true);
        });
    }

    private StreamerVolumeRow? FindStreamerRow(string key)
    {
        var separator = key.LastIndexOf('|');
        return separator < 0 ? null : _streamerRows.GetValueOrDefault(key[(separator + 1)..]);
    }

    private void CompleteStreamerInteraction(Slider slider, string key)
    {
        if (!_volumeDragChannels.Remove(key))
        {
            return;
        }

        _masterDragBaseline.Clear();
        _masterDragStartPercent = -1d;
        QueueStreamerLevel(key, slider.Value, true);
    }

    private void StreamerSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isApplyingRemoteVolume || _isApplyingStreamerState)
        {
            return;
        }

        if (sender is not Slider { DataContext: StreamerVolumeRow row } slider ||
            string.IsNullOrEmpty(row.ActiveKey) ||
            !_volumeDragChannels.Contains(row.ActiveKey))
        {
            return;
        }

        if (row is StreamerChannelRow { Channel: "master" } masterRow)
        {
            if (_masterDragStartPercent < 0d)
            {
                CaptureStreamerMasterBaseline(masterRow, e.OldValue);
            }

            ScaleStreamerSiblings(masterRow.Mix, e.NewValue);
            if (e.NewValue == 0) _masterDragStartPercent = 0;
        }

        QueueStreamerLevel(row.ActiveKey, e.NewValue, false);
        ActionStatusText.Text = $"正在调整{row.DisplayName}音量…";
    }

    /// <summary>
    /// Sonar's streamer master is a multiplier: writing it rescales every channel of that mix on
    /// the server (master 1.0 -> 0.5 turns game 0.8 into 0.4 and chat 0.6 into 0.3).  Mirror that
    /// on the other rows immediately, always computing from the values captured when the drag
    /// started so intermediate snapshots cannot compound the ratio.
    /// </summary>
    private void ScaleStreamerSiblings(string mix, double newPercent)
    {
        if (_masterDragBaseline.Count == 0)
        {
            return;
        }

        foreach (var sibling in _streamerRows.Values)
        {
            if (sibling is not StreamerChannelRow { Channel: not "master" } channelRow ||
                !string.Equals(channelRow.Mix, mix, StringComparison.Ordinal) ||
                !_masterDragBaseline.TryGetValue(channelRow.Channel, out var baseline) ||
                _volumeDragChannels.Contains($"stream|{mix}|{channelRow.Channel}"))
            {
                continue;
            }

            channelRow.PreviewMixVolume(mix, VolumeSliderMath.ScaleChannel(baseline, _masterDragStartPercent, newPercent));
        }
    }

    private void QueueStreamerLevel(string key, double percent, bool final)
    {
        _levelRevision++;
        _streamerWriter.Queue(key, (float)Math.Clamp(percent / 100d, 0d, 1d), final,
            key.EndsWith("|master", StringComparison.Ordinal)
                ? _streamerRows.Values.Where(r => r.Channel != "master").ToDictionary(r => r.Channel, r => r.Percent)
                : null);
    }

    private void StreamerSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider { DataContext: StreamerVolumeRow row } slider && !string.IsNullOrEmpty(row.ActiveKey))
        {
            var key = row.ActiveKey;
            Dispatcher.BeginInvoke(() => CompleteStreamerInteraction(slider, key), DispatcherPriority.Input);
        }
    }

    private void StreamerSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Slider { DataContext: StreamerVolumeRow row } slider && !string.IsNullOrEmpty(row.ActiveKey))
        {
            if (_trackDrag?.Slider == slider)
            {
                return;
            }

            CompleteStreamerInteraction(slider, row.ActiveKey);
        }
    }

    private void StreamerSlider_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is Slider { DataContext: StreamerVolumeRow row } slider &&
            !string.IsNullOrEmpty(row.ActiveKey) &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CompleteStreamerInteraction(slider, row.ActiveKey);
        }
    }

    private async void StreamerMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: StreamerChannelRow row } button || _sonarClient is null)
            return;
        var client = _sonarClient;
        var mix = row.Mix;
        var target = !row.Muted;
        button.IsEnabled = false;
        _levelRevision++;
        try
        {
            await ExecuteWriteAsync(async () =>
            {
                var confirmed = await client.SetStreamerMutedAsync(mix, row.Channel, target);
                row.ConfirmMix(mix, muted: confirmed.Muted);
            }, target ? $"已静音{row.DisplayName}" : $"已取消{row.DisplayName}静音");
        }
        finally { _levelRevision++; button.IsEnabled = true; }
    }

    private async void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: ChannelRow row } || _sonarClient is null)
        {
            return;
        }

        var target = !row.Muted;
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        _levelRevision++;
        try
        {
            await ExecuteWriteAsync(async () =>
            {
                var confirmed = await _sonarClient.SetChannelMutedAsync(row.Channel, target);
                row.Muted = confirmed.Muted;
            }, target ? $"已静音{row.DisplayName}" : $"已取消{row.DisplayName}静音");
        }
        finally { _levelRevision++; button.IsEnabled = true; }
    }
}
