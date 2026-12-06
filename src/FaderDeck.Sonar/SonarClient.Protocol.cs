using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed partial class SonarClient
{
    internal sealed record VolumeSettingsDocument(
        [property: JsonPropertyName("masters")] VolumeBranches? Masters,
        [property: JsonPropertyName("devices")] Dictionary<string, VolumeBranches>? Devices);

    internal sealed record VolumeBranches(
        [property: JsonPropertyName("classic")] VolumeStateDto? Classic);

    internal sealed record VolumeStateDto(
        [property: JsonPropertyName("volume")] float? Volume,
        [property: JsonPropertyName("muted")] bool Muted)
    {
        public VolumeState? ToDomain() => Volume is >= 0 and <= 1 ? new(Volume.Value, Muted) : null;
    }

    internal sealed record AudioDeviceDto(
        [property: JsonPropertyName("friendlyName")] string? FriendlyName,
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("dataFlow")] string? DataFlow,
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("isVad")] bool IsVad);

    internal sealed record ChannelBindingDto(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("deviceId")] string? DeviceId,
        [property: JsonPropertyName("isRunning")] bool IsRunning);

    internal sealed record EqPresetDto(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("isFavorite")] bool IsFavorite,
        [property: JsonPropertyName("favoritePosition")] int FavoritePosition);

    internal sealed record SelectedEqPresetDto(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("virtualAudioDevice")] string? VirtualAudioDevice);

    internal sealed record DeviceSessionsDto(
        [property: JsonPropertyName("deviceId")] string? DeviceId,
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("dataFlow")] string? DataFlow,
        [property: JsonPropertyName("audioSessions")] List<AudioSessionDto>? AudioSessions);

    internal sealed record AudioSessionDto(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("processName")] string? ProcessName,
        [property: JsonPropertyName("processId")] int ProcessId,
        [property: JsonPropertyName("displayName")] string? DisplayName,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("isSystemSound")] bool IsSystemSound,
        [property: JsonPropertyName("routingErrorDetected")] bool RoutingErrorDetected);

    internal sealed record StreamerVolumeDocument(
        [property: JsonPropertyName("masters")] StreamerMastersDto? Masters,
        [property: JsonPropertyName("devices")] Dictionary<string, StreamerChannelBranchesDto>? Devices);

    internal sealed record StreamerMastersDto(
        [property: JsonPropertyName("stream")] Dictionary<string, VolumeStateDto?>? Stream,
        [property: JsonPropertyName("classic")] VolumeStateDto? Classic);

    internal sealed record StreamerChannelBranchesDto(
        [property: JsonPropertyName("stream")] Dictionary<string, VolumeStateDto?>? Stream,
        [property: JsonPropertyName("classic")] VolumeStateDto? Classic);

    internal sealed record StreamRedirectionDto(
        [property: JsonPropertyName("streamRedirectionId")] string? StreamRedirectionId,
        [property: JsonPropertyName("deviceId")] string? DeviceId,
        [property: JsonPropertyName("status")] List<StreamRedirectionStatusDto>? Status,
        [property: JsonPropertyName("isRunning")] bool IsRunning);

    internal sealed record StreamRedirectionStatusDto(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("isEnabled")] bool IsEnabled);

    internal sealed record DeviceOutDocument(
        [property: JsonPropertyName("selectedDeviceOut")] string? SelectedDeviceOut,
        [property: JsonPropertyName("deviceOutSettings")] List<DeviceOutSettingDto>? DeviceOutSettings);

    internal sealed record DeviceOutSettingDto(
        [property: JsonPropertyName("volume")] float Volume,
        [property: JsonPropertyName("mute")] bool Mute,
        [property: JsonPropertyName("feature")] string? Feature);
}
