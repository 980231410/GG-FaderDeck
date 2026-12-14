using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed partial class SonarClient : ISonarClient, IDisposable
{
    private static readonly HashSet<string> VolumeChannels =
        ["master", "game", "chatRender", "chatCapture", "media", "aux"];

    private static readonly HashSet<string> BindingChannels =
        ["game", "chat", "media", "aux", "mic"];

    private static readonly string[] EqChannels = ["game", "chatRender", "chatCapture", "media", "aux"];
    private static readonly TimeSpan EqPresetCacheLifetime = TimeSpan.FromSeconds(5);

    // Streamer mode exposes the same Sonar channels twice, once per mix.  These identifiers are
    // the ones both /volumeSettings/streamer and /streamRedirections use.
    private static readonly string[] StreamMixes = ["streaming", "monitoring"];
    private static readonly string[] StreamRoles = ["game", "chatRender", "chatCapture", "media", "aux"];

    // /streamRedirections also carries the microphone redirection, which has no mix branches
    // of its own but does expose a device picker in GG.
    private static readonly string[] StreamOutputTargets = ["streaming", "monitoring", "mic"];
    private static readonly string[] StreamModes = ["classic", "stream"];

    private readonly HttpClient _httpClient;
    public Uri BaseAddress => _httpClient.BaseAddress!;
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IReadOnlyList<EqPreset> Presets, DateTimeOffset UpdatedAt)> _eqPresetCache = new();

    public SonarClient(Uri baseAddress, TimeSpan? timeout = null)
        : this(baseAddress, new HttpClientHandler { UseProxy = false }, timeout)
    {
    }

    internal SonarClient(Uri baseAddress, HttpMessageHandler handler, TimeSpan? timeout)
    {
        EnsureLoopbackHttpAddress(baseAddress);
        _httpClient = new HttpClient(handler)
        {
            BaseAddress = baseAddress,
            Timeout = timeout ?? TimeSpan.FromSeconds(3)
        };
    }

    public async Task<ChannelBinding> SetChannelBindingAsync(
        string channel,
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        if (!BindingChannels.Contains(channel))
        {
            throw new ArgumentException($"Unknown Sonar binding channel '{channel}'.", nameof(channel));
        }

        if (string.IsNullOrWhiteSpace(deviceId))
        {
            throw new ArgumentException("A target device ID is required.", nameof(deviceId));
        }

        var response = await PutAsync<ChannelBindingDto>(
            $"/classicRedirections/{channel}/deviceId/{Uri.EscapeDataString(deviceId)}",
            cancellationToken).ConfigureAwait(false);
        return MapBinding(response);
    }

    public async Task SelectEqPresetAsync(string presetId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(presetId, out _))
        {
            throw new ArgumentException("A valid EQ preset ID is required.", nameof(presetId));
        }

        // GG submits this as a JSON PUT, then refreshes /configs/selected.  Matching both steps
        // avoids treating a locally changed ComboBox selection as a completed Sonar configuration switch.
        await PutJsonAsync($"/configs/{Uri.EscapeDataString(presetId)}/select", cancellationToken)
            .ConfigureAwait(false);
        var selected = await GetAsync<List<SelectedEqPresetDto>>("/configs/selected", cancellationToken)
            .ConfigureAwait(false);
        if (!selected.Any(config => string.Equals(config.Id, presetId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Sonar did not confirm the EQ preset switch.");
        }
    }

    public Task RouteApplicationAsync(
        string dataFlow,
        string targetDeviceId,
        int processId,
        CancellationToken cancellationToken = default)
    {
        if (dataFlow is not ("render" or "capture"))
        {
            throw new ArgumentException("Data flow must be 'render' or 'capture'.", nameof(dataFlow));
        }

        if (string.IsNullOrWhiteSpace(targetDeviceId))
        {
            throw new ArgumentException("A target device ID is required.", nameof(targetDeviceId));
        }

        if (processId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(processId), "A positive process ID is required.");
        }

        return PutAsync(
            $"/AudioDeviceRouting/{dataFlow}/{Uri.EscapeDataString(targetDeviceId)}/{processId}",
            cancellationToken);
    }

    public async Task<string> GetModeAsync(CancellationToken cancellationToken = default)
    {
        return await GetAsync<string>("/mode", cancellationToken).ConfigureAwait(false);
    }

    public async Task SetModeAsync(string mode, CancellationToken cancellationToken = default)
    {
        if (!StreamModes.Contains(mode, StringComparer.Ordinal))
        {
            throw new ArgumentException("Sonar mode must be 'classic' or 'stream'.", nameof(mode));
        }

        var confirmed = await PutAsync<string>($"/mode/{mode}", cancellationToken).ConfigureAwait(false);
        if (!string.Equals(confirmed, mode, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Sonar reported '{confirmed}' instead of '{mode}' after the mode switch.");
        }
    }

    public void Dispose() => _httpClient.Dispose();

    /// <summary>
    /// Streamer mode arrived with Sonar 1.104.  A missing endpoint must not take down the
    /// classic panel, so a failed probe degrades to <c>null</c> instead of failing the refresh.
    /// </summary>
    private async Task<StreamerSnapshot?> GetStreamerSnapshotSafeAsync(string mode, CancellationToken cancellationToken,
        StreamerVolumeDocument? knownVolumes = null)
    {
        try
        {
            return await GetStreamerSnapshotAsync(mode, cancellationToken, knownVolumes).ConfigureAwait(false);
        }
        catch (Exception exception) when (mode != "stream" && !cancellationToken.IsCancellationRequested &&
                                          exception is HttpRequestException or TimeoutException or TaskCanceledException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private async Task<VolumeState> ReadStreamerVolumeAsync(
        string mix,
        string channel,
        CancellationToken cancellationToken)
    {
        var document = await GetAsync<StreamerVolumeDocument>("/volumeSettings/streamer", cancellationToken)
            .ConfigureAwait(false);
        var states = channel == "master"
            ? document.Masters?.Stream
            : document.Devices?.GetValueOrDefault(channel)?.Stream;
        return TryGetMixState(states, mix, out var state)
            ? state
            : throw new InvalidDataException($"Sonar did not return the '{mix}' volume for channel '{channel}'.");
    }

    private async Task<DeviceOutFeature> ReadDeviceOutFeatureAsync(
        string feature,
        CancellationToken cancellationToken)
    {
        var document = await GetAsync<DeviceOutDocument>("/deviceOut", cancellationToken).ConfigureAwait(false);
        var setting = document.DeviceOutSettings?.FirstOrDefault(
            entry => string.Equals(entry.Feature, feature, StringComparison.OrdinalIgnoreCase));
        return setting is null
            ? throw new InvalidDataException($"Sonar did not return the '{feature}' output state.")
            : new DeviceOutFeature(feature, new VolumeState(setting.Volume, setting.Mute));
    }

    private static bool TryGetMixState(
        Dictionary<string, VolumeStateDto?>? states,
        string mix,
        out VolumeState state)
    {
        if (states is not null && states.TryGetValue(mix, out var dto) && dto?.ToDomain() is { } valid)
        {
            state = valid;
            return true;
        }

        state = new VolumeState(0f, false);
        return false;
    }

    private static bool IsStreamMix(string? id) =>
        id is not null && StreamMixes.Contains(id, StringComparer.Ordinal);

    private static void EnsureStreamTarget(string mix, string channel)
    {
        if (!IsStreamMix(mix))
        {
            throw new ArgumentException($"Unknown Streamer mix '{mix}'.", nameof(mix));
        }

        if (channel != "master" && !StreamRoles.Contains(channel, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Unknown Streamer channel '{channel}'.", nameof(channel));
        }
    }

    private static void EnsureDeviceOutFeature(string feature)
    {
        if (string.IsNullOrWhiteSpace(feature))
        {
            throw new ArgumentException("A device output feature is required.", nameof(feature));
        }
    }

    private static void EnsureVolumeRange(float volume)
    {
        if (volume is < 0 or > 1 || float.IsNaN(volume))
        {
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 1.");
        }
    }

    private static string ToPathBoolean(bool value) => value ? "true" : "false";

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(path, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<T>(stream, _jsonOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Sonar returned an empty JSON response for {path}.");
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Sonar {path} 响应超时", ex);
        }
    }

    private async Task<T> GetOptionalAsync<T>(string path, T fallback, CancellationToken cancellationToken)
    {
        try
        {
            return await GetAsync<T>(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is HttpRequestException or TimeoutException or TaskCanceledException or JsonException or InvalidDataException)
        {
            return fallback;
        }
    }

    private async Task PutAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private async Task PutJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, "application/json")
        };
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private async Task<T> PutAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(stream, _jsonOptions, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Sonar returned an empty JSON response for {path}.");
    }

    private async Task<VolumeState> ReadClassicVolumeAsync(string channel, CancellationToken cancellationToken)
    {
        var document = await GetAsync<VolumeSettingsDocument>("/volumeSettings/classic", cancellationToken)
            .ConfigureAwait(false);
        var state = channel == "master"
            ? document.Masters?.Classic
            : document.Devices?.GetValueOrDefault(channel)?.Classic;
        return state?.ToDomain()
            ?? throw new InvalidDataException($"Sonar did not return volume state for channel '{channel}'.");
    }

    private static void EnsureVolumeChannel(string channel)
    {
        if (!VolumeChannels.Contains(channel))
        {
            throw new ArgumentException($"Unknown Sonar volume channel '{channel}'.", nameof(channel));
        }
    }

    private static IReadOnlyList<ChannelVolume> MapVolumes(VolumeSettingsDocument document)
    {
        var result = new List<ChannelVolume>();
        if (document.Masters?.Classic?.ToDomain() is { } master)
        {
            result.Add(new ChannelVolume("master", master));
        }

        if (document.Devices is not null)
        {
            foreach (var (channel, branch) in document.Devices)
                if (branch.Classic?.ToDomain() is { } state)
                    result.Add(new ChannelVolume(channel, state));
        }

        return result;
    }

    private static AudioDevice MapDevice(AudioDeviceDto device) => new(
        device.FriendlyName ?? "Unknown device",
        device.Id ?? string.Empty,
        device.DataFlow ?? "unknown",
        device.Role ?? "none",
        device.State ?? "unknown",
        device.IsVad);

    public async Task<IReadOnlyList<EqPreset>> GetEqPresetsAsync(
        string channel,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false)
    {
        if (!EqChannels.Contains(channel, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Unknown EQ channel '{channel}'.", nameof(channel));
        }

        if (!forceRefresh && _eqPresetCache.TryGetValue(channel, out var cached) &&
            DateTimeOffset.UtcNow - cached.UpdatedAt < EqPresetCacheLifetime)
        {
            return cached.Presets;
        }

        var presets = (await GetAsync<List<EqPresetDto>>($"/presets/{channel}", cancellationToken).ConfigureAwait(false))
            .Select(preset => MapEqPreset(preset, channel))
            .ToArray();
        _eqPresetCache[channel] = (presets, DateTimeOffset.UtcNow);
        return presets;
    }

    private async Task<IReadOnlyList<EqPreset>> GetAllEqPresetsAsync(CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(EqChannels.Select(channel => GetEqPresetsAsync(channel, cancellationToken)))
            .ConfigureAwait(false);
        return results.SelectMany(presets => presets).ToArray();
    }

    private static EqPreset MapEqPreset(EqPresetDto preset, string channel) => new(
        preset.Id ?? string.Empty,
        preset.Name ?? "Unknown EQ",
        channel,
        preset.IsFavorite,
        preset.FavoritePosition);

    private static SelectedEqPreset MapSelectedEqPreset(SelectedEqPresetDto preset) => new(
        preset.Id ?? string.Empty,
        preset.Name ?? "Unknown EQ",
        preset.VirtualAudioDevice ?? string.Empty);

    private static ChannelBinding MapBinding(ChannelBindingDto binding) => new(
        binding.Id ?? "unknown",
        binding.DeviceId ?? string.Empty,
        binding.IsRunning);

    private static DeviceSessions MapDeviceSessions(DeviceSessionsDto routing) => new(
        routing.DeviceId ?? string.Empty,
        routing.Role ?? "none",
        routing.DataFlow ?? "unknown",
        (routing.AudioSessions ?? []).Select(session => new AudioSession(
            session.Id ?? string.Empty,
            session.ProcessName ?? "Unknown",
            session.ProcessId,
            session.DisplayName ?? session.ProcessName ?? "Unknown",
            session.State ?? "unknown",
            session.IsSystemSound,
            session.RoutingErrorDetected)).ToArray());

    private static void EnsureLoopbackHttpAddress(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttp ||
            !System.Net.IPAddress.TryParse(address.Host, out var ip) ||
            !System.Net.IPAddress.IsLoopback(ip))
        {
            throw new ArgumentException("The Sonar API address must be an HTTP loopback address.", nameof(address));
        }
    }

}
