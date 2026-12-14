namespace FaderDeck.App;

public partial class MainWindow
{
    private bool _repairing;

    internal bool BeginAudioRepair()
    {
        if (AllowClose || _repairing || _isWriting || _switchingMode || IsEditingLevels ||
            _deviceVolumeEditing.Length > 0 || _deviceOutEditing.Length > 0) return false;

        _repairing = true;
        _modeRevision++;
        _refreshCancellation?.Cancel();
        MainTabs.IsEnabled = ClassicModeButton.IsEnabled = StreamModeButton.IsEnabled = false;
        foreach (var lane in _deviceVolumeLanes.Values) lane.Bind(null);
        StatusText.Text = "正在修复 Windows Audio…";
        StatusDot.Fill = System.Windows.Media.Brushes.Goldenrod;
        return true;
    }

    internal void EndAudioRepair(string result)
    {
        _sonarClient?.Dispose();
        _sonarClient = null;
        _failedRefreshes = 0;
        _timeouts = 0;
        _repairing = false;
        ReportStatus(result);
        _trayInterestUntil = DateTimeOffset.UtcNow.AddSeconds(30);
        LoadSonarStateAsync(includeRoutingData: MainTabs.SelectedIndex == 1);
    }
}
