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
    private sealed class DeviceOutRow : INotifyPropertyChanged
    {
        private int _percent;
        private bool _muted;

        public DeviceOutRow(string feature, string label, int percent, bool muted)
        {
            Feature = feature;
            Label = label;
            _percent = Math.Clamp(percent, 0, 100);
            _muted = muted;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Feature { get; }

        public string Label { get; }

        public int Percent
        {
            get => _percent;
            set
            {
                var clamped = Math.Clamp(value, 0, 100);
                if (_percent == clamped)
                {
                    return;
                }

                _percent = clamped;

                OnPropertyChanged();
                OnPropertyChanged(nameof(PercentLabel));
            }
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                if (_muted == value)
                {
                    return;
                }

                _muted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MuteToolTip));
            }
        }

        public string PercentLabel => $"{Percent}%";

        public string MuteToolTip => Muted ? "取消静音" : "静音";

        public void ApplyExternalState(int percent, bool muted, bool updateDisplayedVolume)
        {
            if (updateDisplayedVolume)
            {
                Percent = percent;
            }

            Muted = muted;
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class ChannelRow : INotifyPropertyChanged
    {
        private int _percent;
        private bool _muted;

        public ChannelRow(
            string channel,
            string? bindingChannel,
            string displayName,
            int percent,
            bool muted,
            IReadOnlyList<DeviceOption> deviceOptions,
            string? boundDeviceId,
            IReadOnlyList<EqPreset> eqOptions,
            SelectedEqPreset? selectedEq,
            MediaBrush accentBrush)
        {
            Channel = channel;
            BindingChannel = bindingChannel;
            DisplayName = displayName;
            _muted = muted;
            _percent = percent;
            DeviceOptions = deviceOptions;
            BoundDeviceId = boundDeviceId;
            SelectedDevice = deviceOptions.FirstOrDefault(device => device.Id == boundDeviceId);
            EqMenu = new FavoriteEqMenu(channel);
            EqMenu.SetOptions(eqOptions);
            EqMenu.SetApplied(selectedEq);
            AccentBrush = accentBrush;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Channel { get; }

        public string? BindingChannel { get; }

        public string DisplayName { get; }

        public IReadOnlyList<DeviceOption> DeviceOptions { get; private set; }

        public DeviceOption? SelectedDevice { get; private set; }

        public string? BoundDeviceId { get; private set; }

        public FavoriteEqMenu EqMenu { get; }

        public MediaBrush AccentBrush { get; }

        public Visibility DeviceVisibility => BindingChannel is null ? Visibility.Collapsed : Visibility.Visible;

        public Visibility MasterVisibility => BindingChannel is null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility EqVisibility => BindingChannel is null ? Visibility.Collapsed : Visibility.Visible;

        public int Percent
        {
            get => _percent;
            set
            {
                if (_percent == value)
                {
                    return;
                }

                _percent = Math.Clamp(value, 0, 100);

                OnPropertyChanged();
                OnPropertyChanged(nameof(PercentLabel));
            }
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                if (_muted == value)
                {
                    return;
                }

                _muted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MuteToolTip));
            }
        }

        public string PercentLabel => $"{Percent}%";

        public string MuteToolTip => Muted ? "取消静音" : "静音";

        public void ApplyExternalState(int volumePercent, bool muted, bool updateDisplayedVolume)
        {
            Muted = muted;
            if (updateDisplayedVolume)
            {
                Percent = volumePercent;
            }
        }

        public void UpdateDeviceOptions(IReadOnlyList<DeviceOption> deviceOptions, string? boundDeviceId)
        {
            var optionsChanged = DeviceOptions.Count != deviceOptions.Count ||
                                 !DeviceOptions.SequenceEqual(deviceOptions);
            var bindingChanged = BoundDeviceId != boundDeviceId;
            if (!optionsChanged && !bindingChanged)
            {
                return;
            }

            DeviceOptions = deviceOptions;
            BoundDeviceId = boundDeviceId;
            SelectedDevice = deviceOptions.FirstOrDefault(device => device.Id == boundDeviceId);
            OnPropertyChanged(nameof(DeviceOptions));
            OnPropertyChanged(nameof(SelectedDevice));
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed record TrackDragSession(Slider Slider, Track Track, Action Complete);

    private abstract class StreamerVolumeRow : INotifyPropertyChanged
    {
        private int _percent;
        private bool _muted;

        protected StreamerVolumeRow(string displayName, MediaBrush accentBrush)
        {
            DisplayName = displayName;
            AccentBrush = accentBrush;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string DisplayName { get; }

        public MediaBrush AccentBrush { get; }

        public string ActiveKey { get; protected set; } = string.Empty;

        public virtual string? EqChannel => null;

        public Visibility EqVisibility => EqChannel is null ? Visibility.Collapsed : Visibility.Visible;

        public int Percent
        {
            get => _percent;
            set
            {
                var clamped = Math.Clamp(value, 0, 100);
                if (_percent == clamped)
                {
                    return;
                }

                _percent = clamped;

                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Percent)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PercentLabel)));
            }
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                if (_muted == value)
                {
                    return;
                }

                _muted = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Muted)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MuteToolTip)));
            }
        }

        public string PercentLabel => $"{Percent}%";

        public string MuteToolTip => Muted ? "取消静音" : "静音";


        protected void ApplyState(VolumeState state, bool updateDisplayedVolume)
        {
            var percent = (int)Math.Round(Math.Clamp(state.Volume, 0f, 1f) * 100);

            Muted = state.Muted;
            if (updateDisplayedVolume)
            {
                Percent = percent;
            }
        }
    }

    private sealed class StreamerChannelRow : StreamerVolumeRow
    {
        private readonly Dictionary<string, VolumeState> _mixes = new(StringComparer.Ordinal);

        public StreamerChannelRow(string channel, string displayName, MediaBrush accentBrush)
            : base(displayName, accentBrush)
        {
            EqMenu = new FavoriteEqMenu(channel);
            Channel = channel;
        }

        public string Channel { get; }

        public FavoriteEqMenu EqMenu { get; }

        public override string? EqChannel =>
            string.Equals(Channel, "master", StringComparison.Ordinal) ? null : Channel;

        public string Mix { get; private set; } = StreamingMix;

        public void PreviewMixVolume(string mix, int percent)
        {
            var muted = _mixes.TryGetValue(mix, out var state) && state.Muted;
            _mixes[mix] = new VolumeState(percent / 100f, muted);
            Percent = percent;
        }

        public void UpdateMix(string mix, VolumeState state) => _mixes[mix] = state;

        public void ShowMix(string mix, bool updateDisplayedVolume)
        {
            Mix = mix;
            ActiveKey = $"stream|{mix}|{Channel}";
            if (_mixes.TryGetValue(mix, out var state))
            {
                ApplyState(state, updateDisplayedVolume);
            }
        }

        public void ConfirmMix(string mix, float? volume = null, bool? muted = null)
        {
            if (!_mixes.TryGetValue(mix, out var current)) return;
            var state = new VolumeState(volume ?? current.Volume, muted ?? current.Muted);
            _mixes[mix] = state;
            if (Mix != mix) return;
            if (volume.HasValue) Percent = (int)Math.Round(state.Volume * 100);
            if (muted.HasValue) Muted = state.Muted;
        }
    }

    private sealed class StreamSourceChip(string mix, string role, string label, bool isEnabled)
        : INotifyPropertyChanged
    {
        private bool _isEnabled = isEnabled;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Mix { get; } = mix;

        public string Role { get; } = role;

        public string Label { get; } = label;

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled == value)
                {
                    return;
                }

                _isEnabled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            }
        }
    }

    private sealed record DeviceOption(string Name, string Id);
}
