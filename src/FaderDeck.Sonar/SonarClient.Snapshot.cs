using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed partial class SonarClient
{
    public Task<SonarSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        GetSnapshotAsync(includeHeavyData: true, cancellationToken);

    public async Task<SonarSnapshot> GetSnapshotAsync(
        bool includeHeavyData,
        CancellationToken cancellationToken = default)
        => await GetSnapshotAsync(includeHeavyData, includeHeavyData, cancellationToken).ConfigureAwait(false);

    public async Task<SonarSnapshot> GetSnapshotAsync(
        bool includeRoutingData,
        bool includeEqPresets,
        CancellationToken cancellationToken = default,
        DeviceTopology? topology = null)
    {
        var devices = (await GetAsync<List<AudioDeviceDto>>("/audioDevices", cancellationToken)
            .ConfigureAwait(false)).Select(MapDevice).ToArray();
        var mode = await GetModeAsync(cancellationToken).ConfigureAwait(false);
        if (!(topology?.IsReady(devices) ?? devices.Any(device => device.State == "active")))
        {
            return new SonarSnapshot(mode, [], devices, [], [], [], [], DateTimeOffset.UtcNow,
                WaitingForDevices: true);
        }
        // At login Windows may have restored the headset long before Sonar's virtual
        // endpoints or mixer exist. A stable list of physical devices is not readiness.
        SonarSnapshot PendingMixer() => new(mode, [], devices, [], [], [], [], DateTimeOffset.UtcNow, WaitingForMixer: true);
        VolumeSettingsDocument? classic = null;
        StreamerVolumeDocument? stream = null;
        if (topology is not null)
        {
            if (!devices.Any(d => d.IsVirtual && d.DataFlow == "render" && d.State == "active"))
                return PendingMixer();
            if (mode == "classic")
            {
                classic = await GetOptionalAsync<VolumeSettingsDocument?>("/volumeSettings/classic", null, cancellationToken).ConfigureAwait(false);
                if (classic?.Masters?.Classic?.ToDomain() is null ||
                    classic.Devices?.Values.Any(branch => branch.Classic?.ToDomain() is not null) != true)
                    return PendingMixer();
            }
            else if (mode == "stream")
            {
                stream = await GetOptionalAsync<StreamerVolumeDocument?>("/volumeSettings/streamer", null, cancellationToken).ConfigureAwait(false);
                if (stream is null || !StreamMixes.All(mix => TryGetMixState(stream.Masters?.Stream, mix, out _) &&
                    stream.Devices?.Values.Any(branch => TryGetMixState(branch.Stream, mix, out _)) == true))
                    return PendingMixer();
            }
            else return PendingMixer();
        }
        var readClassic = topology is null || mode == "classic";
        var volumesTask = classic is not null ? Task.FromResult(classic)
            : readClassic ? GetAsync<VolumeSettingsDocument>("/volumeSettings/classic", cancellationToken)
            : Task.FromResult(new VolumeSettingsDocument(null, null));
        var bindingsTask = readClassic ? GetAsync<List<ChannelBindingDto>>("/classicRedirections", cancellationToken)
            : Task.FromResult(new List<ChannelBindingDto>());
        var selectedPresetsTask = GetAsync<List<SelectedEqPresetDto>>("/configs/selected", cancellationToken);
        var routingTask = includeRoutingData
            ? GetAsync<List<DeviceSessionsDto>>("/AudioDeviceRouting", cancellationToken)
            : Task.FromResult(new List<DeviceSessionsDto>());
        var presetsTask = includeEqPresets
            ? GetAllEqPresetsAsync(cancellationToken)
            : Task.FromResult<IReadOnlyList<EqPreset>>(Array.Empty<EqPreset>());

        var streamerTask = GetStreamerSnapshotSafeAsync(mode, cancellationToken, stream);
        await Task.WhenAll(volumesTask, bindingsTask, routingTask, presetsTask, selectedPresetsTask, streamerTask).ConfigureAwait(false);
        return new SonarSnapshot(
            mode,
            MapVolumes(await volumesTask.ConfigureAwait(false)),
            devices,
            (await bindingsTask.ConfigureAwait(false)).Select(MapBinding).ToArray(),
            (await routingTask.ConfigureAwait(false)).Select(MapDeviceSessions).ToArray(),
            await presetsTask.ConfigureAwait(false),
            (await selectedPresetsTask.ConfigureAwait(false)).Select(MapSelectedEqPreset).ToArray(),
            DateTimeOffset.UtcNow,
            await streamerTask.ConfigureAwait(false));
    }
}
