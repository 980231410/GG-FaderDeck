using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed class DeviceTopology(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);
    private long _changedAt;

    // The target mode is validated by reading its mixer after the device check.
    public bool IsReady(string mode, IReadOnlyList<AudioDevice> devices) => IsReady(devices);

    public bool IsReady(IReadOnlyList<AudioDevice> devices)
    {
        var active = devices.Where(d => d.State == "active" && !string.IsNullOrWhiteSpace(d.Id))
            .Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!_active.SetEquals(active))
        {
            _active = active;
            _changedAt = _clock.GetTimestamp();
            return false;
        }
        return active.Count > 0 && _clock.GetElapsedTime(_changedAt) >= TimeSpan.FromSeconds(1);
    }
}
