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

public partial class MainWindow : Window
{
    private static readonly IReadOnlyDictionary<string, string> ChannelNames = new Dictionary<string, string>
    {
        ["master"] = "主音量",
        ["game"] = "游戏",
        ["chatRender"] = "聊天",
        ["chatCapture"] = "麦克风",
        ["media"] = "媒体",
        ["aux"] = "辅助",
        ["unrouted"] = "未路由"
    };

    private readonly CompositeSonarDiscovery _discovery = new([
        new GgCoreDiscovery(),
        new TcpTableSonarDiscovery()
    ]);
    private DeviceTopology _topology = new();
    private int _failedRefreshes;
    private DateTimeOffset _trayInterestUntil;
    private DateTimeOffset _lastTrayRefresh;
    private int _modeRevision;
    private bool _switchingMode;
    private SonarClient? _sonarClient;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _volumeFallbackTimer;
    private readonly SonarEventClient _sonarEventClient = new();
    private readonly WindowsAudioEndpointVolume _endpointVolume = new();
    private readonly Dictionary<string, DeviceVolumeLane> _deviceVolumeLanes = [];
    private const string ClassicMode = "classic";
    private const string StreamMode = "stream";
    private const string StreamingMix = "streaming";
    private const string MonitoringMix = "monitoring";
    private const string MicMix = "mic";

    private readonly VolumeWriteCoordinator _volumeWriter;
    private readonly VolumeWriteCoordinator _streamerWriter;
    private readonly VolumeWriteCoordinator _hardwareWriter;
    private readonly Dictionary<string, ChannelRow> _channelRows = [];
    private readonly Dictionary<string, StreamerChannelRow> _streamerRows = [];
    private readonly HashSet<string> _volumeDragChannels = [];
    private readonly Dictionary<string, int> _masterDragBaseline = new(StringComparer.Ordinal);
    private double _masterDragStartPercent = -1d;
    private readonly Dictionary<string, int> _classicMasterBaseline = new(StringComparer.Ordinal);
    private double _classicMasterDragStartPercent = -1d;
    private IReadOnlyList<StreamSourceChip> _streamSources = [];
    private StreamerSnapshot? _lastStreamer;
    private IReadOnlyList<AudioDevice> _deviceCatalog = [];
    private TrackDragSession? _trackDrag;
    private Uri? _eventBaseAddress;
    private string _streamerMix = MonitoringMix;
    private DateTimeOffset _monitoringGuardUntil = DateTimeOffset.MinValue;
    private string _monitoringDeviceId = string.Empty;
    private string _micDeviceId = string.Empty;
    private string _streamingDeviceId = string.Empty;
    private string _deviceVolumeEditing = string.Empty;
    private DispatcherTimer? _deviceVolumeEditingResetTimer;
    private bool _isApplyingDeviceVolume;
    private readonly System.Collections.ObjectModel.ObservableCollection<DeviceOutRow> _deviceOutRows = [];
    private string _deviceOutEditing = string.Empty;

    private string _currentMode = ClassicMode;
    private bool _hasStreamerData;
    private bool _isApplyingStreamerState;
    private bool _isLoading;
    private bool _isFallbackLoading;
    private readonly SemaphoreSlim _commandLock = new(1);
    private int _activeCommands;
    private bool _refreshAfterCommands;
    private bool _isWriting => _activeCommands > 0;
    private bool _isDragging;
    private bool _isDeviceDropDownOpen;
    private bool _isApplyingRemoteVolume;
    private long _levelRevision;
    private bool IsEditingLevels => _volumeDragChannels.Count != 0 || _volumeWriter.IsBusy || _streamerWriter.IsBusy || _hardwareWriter.IsBusy;
    private WpfPoint _dragStartPoint;
    private FrameworkElement? _draggedElement;
    private RoutingLane? _dropTargetLane;
    private Border? _dropTargetBorder;
    private bool _isFinishingTrackDrag;
    private bool _trackDragHasWindowCapture;

    public bool AllowClose { get; private set; }

    public bool HideOnDeactivate { get; set; } = true;

    public MainWindow()
    {
        InitializeComponent();
        ClassicModeButton.IsEnabled = StreamModeButton.IsEnabled = MainTabs.IsEnabled = false;
        foreach (var mix in new[] { MonitoringMix, StreamingMix, MicMix })
        {
            var lane = new DeviceVolumeLane(AccessDeviceVolume);
            lane.Completed += state => ApplyDeviceVolume(mix, state);
            _deviceVolumeLanes.Add(mix, lane);
            ApplyDeviceVolume(mix, null);
        }
        _volumeWriter = new VolumeWriteCoordinator(WriteVolumeAsync);
        _volumeWriter.WriteCompleted += VolumeWriteCompleted;
        _volumeWriter.WriteFailed += VolumeWriteFailed;
        _streamerWriter = new VolumeWriteCoordinator(WriteStreamerVolumeAsync);
        _streamerWriter.WriteCompleted += StreamerWriteCompleted;
        _streamerWriter.WriteFailed += StreamerWriteFailed;
        _hardwareWriter = new VolumeWriteCoordinator(async (change, token) =>
        {
            var client = _sonarClient ?? throw new InvalidOperationException("Sonar is not connected.");
            return (await client.SetDeviceOutVolumeAsync(change.Channel, change.Volume, token)).State;
        });
        _hardwareWriter.WriteCompleted += (feature, state, final) => Dispatcher.BeginInvoke(() =>
        {
            if (AllowClose || !final || _deviceOutEditing == feature || _hardwareWriter.HasPending(feature)) return;
            var row = _deviceOutRows.FirstOrDefault(item => item.Feature == feature);
            if (row is not null) row.Percent = (int)Math.Round(state.Volume * 100);
        });
        _hardwareWriter.WriteFailed += (_, ex) => Dispatcher.BeginInvoke(() =>
            ActionStatusText.Text = $"硬件输出音量写入失败：{ex.Message}");
        _sonarEventClient.VolumeChanged += SonarVolumeChanged;
        _sonarEventClient.ConnectionStateChanged += SonarEventConnectionChanged;

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _syncTimer.Tick += (_, _) =>
        {
            if ((IsVisible || DateTimeOffset.UtcNow < _trayInterestUntil) &&
                !_isLoading && !_isWriting && !_isDragging && !_isDeviceDropDownOpen &&
                Mouse.LeftButton == MouseButtonState.Released)
            {
                LoadSonarStateAsync(showConnecting: false, includeRoutingData: MainTabs.SelectedIndex == 1);
            }
        };
        _syncTimer.Start();

        _volumeFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _volumeFallbackTimer.Tick += (_, _) =>
        {
            if (IsVisible && MainTabs.IsEnabled && !_sonarEventClient.IsConnected && !_isLoading && !_isFallbackLoading &&
                !_isWriting && !_isDeviceDropDownOpen && Mouse.LeftButton == MouseButtonState.Released)
            {
                RefreshVolumesFallbackAsync();
            }
        };
        _volumeFallbackTimer.Start();

        ClassicHardwareList.ItemsSource = _deviceOutRows;
        StreamerHardwareList.ItemsSource = _deviceOutRows;
    }

    /// <summary>Shows a short message in the footer, used by tray commands.</summary>
    public void ReportStatus(string message)
    {
        ActionStatusText.Text = message;
    }

    private static string NormalizeBindingChannel(string channel) => channel switch
    {
        "chat" => "chatRender",
        "mic" => "chatCapture",
        _ => channel
    };

    private static string? ToBindingChannel(string channel) => channel switch
    {
        "master" => null,
        "chatRender" => "chat",
        "chatCapture" => "mic",
        _ => channel
    };

    private static int RouteSortOrder(string role) => role switch
    {
        "game" => 0,
        "chatRender" => 1,
        "media" => 2,
        "aux" => 3,
        _ => 99
    };

    private static int VolumeSortOrder(string channel) => channel switch
    {
        "master" => 0,
        "game" => 1,
        "chatRender" => 2,
        "media" => 3,
        "aux" => 4,
        "chatCapture" => 5,
        _ => 99
    };

    private static MediaBrush CreateRoleBrush(string role) => role switch
    {
        "game" => new SolidColorBrush(MediaColor.FromRgb(0, 209, 169)),
        "chatRender" => new SolidColorBrush(MediaColor.FromRgb(46, 155, 245)),
        "media" => new SolidColorBrush(MediaColor.FromRgb(255, 59, 103)),
        "aux" => new SolidColorBrush(MediaColor.FromRgb(110, 75, 242)),
        _ => new SolidColorBrush(MediaColor.FromRgb(97, 105, 122))
    };

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (!HideOnDeactivate)
        {
            return;
        }

        FinishTrackVolumeDrag();
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isDeviceDropDownOpen && !_isDragging && !IsKeyboardFocusWithin)
            {
                Hide();
            }
        }, DispatcherPriority.ContextIdle);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    internal async Task StopAsync()
    {
        AllowClose = true;
        _refreshCancellation?.Cancel();
        MainTabs.IsEnabled = ClassicModeButton.IsEnabled = StreamModeButton.IsEnabled = false;
        _syncTimer.Stop();
        _volumeFallbackTimer.Stop();
        _deviceVolumeEditingResetTimer?.Stop();
        foreach (var lane in _deviceVolumeLanes.Values) lane.Bind(null);
        await _commandLock.WaitAsync();
        try
        {
            await Task.WhenAll(_sonarEventClient.DisposeAsync().AsTask(), _volumeWriter.DisposeAsync().AsTask(),
                _streamerWriter.DisposeAsync().AsTask(), _hardwareWriter.DisposeAsync().AsTask());
            _sonarClient?.Dispose();
        }
        finally
        {
            _commandLock.Release();
        }
    }

    private void CaptionPin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        // 置顶时不再因为失焦自动收起，否则切到别的窗口面板就没了。
        HideOnDeactivate = !Topmost;
        CaptionPinIcon.Fill = Topmost
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8F, 0x9B, 0xFF))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8B, 0x96, 0xA8));
        CaptionPinButton.ToolTip = Topmost ? "取消置顶" : "置顶显示";
    }

    private void CaptionClose_Click(object sender, RoutedEventArgs e) => Close();

    private async Task ExecuteWriteAsync(Func<Task> operation, string successMessage, Action? onFailure = null)
    {
        if (AllowClose) return;
        _activeCommands++;
        _levelRevision++;
        await _commandLock.WaitAsync();
        ActionStatusText.Text = "正在应用…";
        try
        {
            await operation();
            ActionStatusText.Text = successMessage;
        }
        catch (Exception exception)
        {
            ActionStatusText.Text = $"操作失败：{exception.Message}";
            onFailure?.Invoke();
            _refreshAfterCommands = true;
        }
        finally
        {
            _levelRevision++;
            _activeCommands--;
            _commandLock.Release();
            if (_activeCommands == 0 && _refreshAfterCommands)
            {
                _refreshAfterCommands = false;
                LoadSonarStateAsync(showConnecting: false, includeRoutingData: MainTabs.SelectedIndex == 1);
            }
        }
    }

}
