using FaderDeck.Domain;

namespace FaderDeck.Application;

/// <summary>One mixer's endpoint I/O, scheduled from the UI synchronization context.</summary>
public sealed class DeviceVolumeLane(Func<string, float?, VolumeState?> access)
{
    private string? _device;
    private long _revision;
    private bool _running;
    private bool _pending;
    private float? _volume;

    public event Action<VolumeState?>? Completed;

    public void Bind(string? device)
    {
        if (string.Equals(_device, device, StringComparison.OrdinalIgnoreCase))
            return;

        _device = device;
        _pending = device is not null;
        _volume = null;
        _revision++;
        Completed?.Invoke(null);
    }

    public async Task RequestAsync(float? volume = null)
    {
        if (_device is null || (_running && volume is null && !_pending))
            return;

        if (volume.HasValue || !_pending)
        {
            _volume = volume;
            _revision++;
        }
        _pending = true;
        if (_running)
            return;

        _running = true;
        try
        {
            while (_pending && _device is { } device)
            {
                var revision = _revision;
                var value = _volume;
                _pending = false;
                VolumeState? result;
                try
                {
                    result = await Task.Run(() => access(device, value));
                }
                catch (Exception)
                {
                    // An invalidated Windows audio endpoint can fail at any COM call.
                    result = null;
                }
                if (revision == _revision)
                    Completed?.Invoke(result);
            }
        }
        finally
        {
            _running = false;
        }
    }
}
