using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed partial class SonarClient
{
    public async Task<StreamerSnapshot> GetStreamerSnapshotAsync(CancellationToken cancellationToken = default)
        => await GetStreamerSnapshotAsync(await GetModeAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    private async Task<StreamerSnapshot> GetStreamerSnapshotAsync(string mode, CancellationToken cancellationToken,
        StreamerVolumeDocument? knownVolumes = null)
    {
        var volumesTask = knownVolumes is not null ? Task.FromResult(knownVolumes)
            : GetAsync<StreamerVolumeDocument>("/volumeSettings/streamer", cancellationToken);
        var redirectionsTask = GetAsync<List<StreamRedirectionDto>>("/streamRedirections", cancellationToken);
        var monitoringTask = GetAsync<bool>("/streamRedirections/isStreamMonitoringEnabled", cancellationToken);
        var lockedTask = GetAsync<bool>("/streamRedirections/isStreamMonitoringLocked", cancellationToken);
        var audioPathTask = GetOptionalAsync("/deviceOut/audioPath", string.Empty, cancellationToken);
        var deviceOutTask = GetOptionalAsync("/deviceOut", new DeviceOutDocument(null, null), cancellationToken);
        await Task.WhenAll(
            volumesTask,
            redirectionsTask,
            monitoringTask,
            lockedTask,
            audioPathTask,
            deviceOutTask).ConfigureAwait(false);

        var document = await volumesTask.ConfigureAwait(false);
        var redirections = (await redirectionsTask.ConfigureAwait(false))
            .Where(redirection => StreamOutputTargets.Contains(redirection.StreamRedirectionId, StringComparer.Ordinal))
            .ToArray();

        var volumes = new List<StreamerVolume>();
        foreach (var mix in StreamMixes)
        {
            if (TryGetMixState(document.Masters?.Stream, mix, out var master))
            {
                volumes.Add(new StreamerVolume(mix, "master", master));
            }

            foreach (var role in StreamRoles)
            {
                if (TryGetMixState(document.Devices?.GetValueOrDefault(role)?.Stream, mix, out var channelState))
                {
                    volumes.Add(new StreamerVolume(mix, role, channelState));
                }
            }
        }

        return new StreamerSnapshot(
            mode,
            volumes,
            redirections
                .SelectMany(redirection => (redirection.Status ?? [])
                    .Where(status => !string.IsNullOrEmpty(status.Role))
                    .Select(status => new StreamerSource(redirection.StreamRedirectionId!, status.Role!, status.IsEnabled)))
                .ToArray(),
            redirections
                .Select(redirection => new StreamerOutput(
                    redirection.StreamRedirectionId!,
                    redirection.DeviceId ?? string.Empty,
                    redirection.IsRunning))
                .ToArray(),
            await monitoringTask.ConfigureAwait(false),
            await lockedTask.ConfigureAwait(false),
            await audioPathTask.ConfigureAwait(false),
            (await deviceOutTask.ConfigureAwait(false)).DeviceOutSettings?
                .Where(setting => !string.IsNullOrWhiteSpace(setting.Feature))
                .Select(setting => new DeviceOutFeature(setting.Feature!, new VolumeState(setting.Volume, setting.Mute)))
                .ToArray() ?? []);
    }

    public async Task<VolumeState> SetStreamerVolumeAsync(
        string mix,
        string channel,
        float volume,
        CancellationToken cancellationToken = default)
    {
        EnsureStreamTarget(mix, channel);
        EnsureVolumeRange(volume);
        var value = volume.ToString("R", CultureInfo.InvariantCulture);
        await PutAsync($"/volumeSettings/streamer/{mix}/{channel}/volume/{value}", cancellationToken)
            .ConfigureAwait(false);
        return await ReadStreamerVolumeAsync(mix, channel, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VolumeState> SetStreamerMutedAsync(
        string mix,
        string channel,
        bool muted,
        CancellationToken cancellationToken = default)
    {
        EnsureStreamTarget(mix, channel);
        await PutAsync($"/volumeSettings/streamer/{mix}/{channel}/isMuted/{ToPathBoolean(muted)}", cancellationToken)
            .ConfigureAwait(false);
        return await ReadStreamerVolumeAsync(mix, channel, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StreamerSource> SetStreamSourceEnabledAsync(
        string mix,
        string role,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        EnsureStreamTarget(mix, role);
        var confirmed = await PutAsync<StreamRedirectionDto>(
            $"/streamRedirections/{mix}/redirections/{role}/isEnabled/{ToPathBoolean(enabled)}",
            cancellationToken).ConfigureAwait(false);
        var status = confirmed.Status?.FirstOrDefault(entry => string.Equals(entry.Role, role, StringComparison.Ordinal));
        return status is null
            ? throw new InvalidDataException($"Sonar did not confirm the '{role}' routing change.")
            : new StreamerSource(mix, role, status.IsEnabled);
    }

    public async Task<StreamerOutput> SetStreamerOutputDeviceAsync(
        string mix,
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        if (!StreamOutputTargets.Contains(mix, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "Streamer output must be 'streaming', 'monitoring', or 'mic'.",
                nameof(mix));
        }

        if (string.IsNullOrWhiteSpace(deviceId))
        {
            throw new ArgumentException("A device id is required.", nameof(deviceId));
        }

        var confirmed = await PutAsync<StreamRedirectionDto>(
            $"/streamRedirections/{mix}/deviceId/{Uri.EscapeDataString(deviceId)}",
            cancellationToken).ConfigureAwait(false);
        if (!string.Equals(confirmed.StreamRedirectionId, mix, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Sonar did not confirm the '{mix}' output device change.");
        }

        return new StreamerOutput(mix, confirmed.DeviceId ?? deviceId, confirmed.IsRunning);
    }

    public Task<bool> SetStreamMonitoringEnabledAsync(bool enabled, CancellationToken cancellationToken = default) =>
        PutAsync<bool>(
            $"/streamRedirections/isStreamMonitoringEnabled/{ToPathBoolean(enabled)}",
            cancellationToken);

    public async Task<DeviceOutFeature> SetDeviceOutVolumeAsync(
        string feature,
        float volume,
        CancellationToken cancellationToken = default)
    {
        EnsureDeviceOutFeature(feature);
        EnsureVolumeRange(volume);
        var value = volume.ToString("R", CultureInfo.InvariantCulture);
        await PutAsync($"/deviceOut/volume/{Uri.EscapeDataString(feature)}/{value}", cancellationToken)
            .ConfigureAwait(false);
        return await ReadDeviceOutFeatureAsync(feature, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DeviceOutFeature> SetDeviceOutMutedAsync(
        string feature,
        bool muted,
        CancellationToken cancellationToken = default)
    {
        EnsureDeviceOutFeature(feature);
        await PutAsync($"/deviceOut/mute/{Uri.EscapeDataString(feature)}/{ToPathBoolean(muted)}", cancellationToken)
            .ConfigureAwait(false);
        return await ReadDeviceOutFeatureAsync(feature, cancellationToken).ConfigureAwait(false);
    }

    public async Task SelectAudioPathAsync(string feature, CancellationToken cancellationToken = default)
    {
        EnsureDeviceOutFeature(feature);
        await PutAsync($"/deviceOut/audioPath/{Uri.EscapeDataString(feature)}", cancellationToken)
            .ConfigureAwait(false);
        var confirmed = await GetAsync<string>("/deviceOut/audioPath", cancellationToken).ConfigureAwait(false);
        if (!string.Equals(confirmed, feature, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Sonar reported '{confirmed}' instead of '{feature}' after the output path switch.");
        }
    }
}
