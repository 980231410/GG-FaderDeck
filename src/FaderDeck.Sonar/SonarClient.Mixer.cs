using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed partial class SonarClient
{
    public async Task<IReadOnlyList<ChannelVolume>> GetClassicVolumesAsync(
        CancellationToken cancellationToken = default)
    {
        var document = await GetAsync<VolumeSettingsDocument>("/volumeSettings/classic", cancellationToken)
            .ConfigureAwait(false);
        return MapVolumes(document);
    }

    public async Task<VolumeState> SetChannelVolumeAsync(
        string channel,
        float volume,
        CancellationToken cancellationToken = default)
    {
        EnsureVolumeChannel(channel);
        if (volume is < 0 or > 1 || float.IsNaN(volume))
        {
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 1.");
        }

        var value = volume.ToString("R", CultureInfo.InvariantCulture);
        await PutAsync($"/volumeSettings/classic/{channel}/Volume/{value}", cancellationToken)
            .ConfigureAwait(false);
        return await ReadClassicVolumeAsync(channel, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VolumeState> SetMixerMasterAsync(string? mix, float volume,
        IReadOnlyDictionary<string, int> targets, CancellationToken cancellationToken)
    {
        EnsureVolumeRange(volume);
        if (mix is not null) EnsureStreamTarget(mix, "master");
        foreach (var (channel, percent) in targets)
        {
            if (channel == "master" || percent is < 0 or > 100)
                throw new ArgumentException("Invalid child volume target.", nameof(targets));
            EnsureVolumeChannel(channel);
        }

        string PathFor(string channel, float value) =>
            (mix is null ? $"/volumeSettings/classic/{channel}/Volume/" : $"/volumeSettings/streamer/{mix}/{channel}/volume/") +
            value.ToString("R", CultureInfo.InvariantCulture);

        await PutAsync(PathFor("master", volume), cancellationToken).ConfigureAwait(false);
        Dictionary<string, VolumeState> states;
        if (mix is null)
        {
            states = (await GetClassicVolumesAsync(cancellationToken).ConfigureAwait(false))
                .ToDictionary(item => item.Channel, item => item.State);
        }
        else
        {
            var doc = await GetAsync<StreamerVolumeDocument>("/volumeSettings/streamer", cancellationToken).ConfigureAwait(false);
            states = [];
            if (TryGetMixState(doc.Masters?.Stream, mix, out var master)) states["master"] = master;
            foreach (var channel in targets.Keys)
                if (TryGetMixState(doc.Devices?.GetValueOrDefault(channel)?.Stream, mix, out var state))
                    states[channel] = state;
        }

        // GG may have already scaled these channels. Never multiply a server-scaled value again.
        foreach (var (channel, target) in targets)
        {
            if (!states.TryGetValue(channel, out var state))
                throw new InvalidDataException($"Sonar did not return volume state for '{channel}'.");
            if (Math.Round(state.Volume * 100d) != target)
                await PutAsync(PathFor(channel, target / 100f), cancellationToken).ConfigureAwait(false);
        }
        return states["master"];
    }

    public async Task<VolumeState> SetChannelMutedAsync(
        string channel,
        bool muted,
        CancellationToken cancellationToken = default)
    {
        EnsureVolumeChannel(channel);
        await PutAsync($"/volumeSettings/classic/{channel}/Mute/{muted.ToString().ToLowerInvariant()}", cancellationToken)
            .ConfigureAwait(false);
        return await ReadClassicVolumeAsync(channel, cancellationToken).ConfigureAwait(false);
    }
}
