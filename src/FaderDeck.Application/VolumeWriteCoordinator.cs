using FaderDeck.Domain;

namespace FaderDeck.Application;

public sealed record MixerLevelChange(string Channel, float Volume, bool IsFinal,
    IReadOnlyDictionary<string, int>? ChannelTargets = null);

public sealed class VolumeWriteCoordinator(
    Func<MixerLevelChange, CancellationToken, Task<VolumeState>> writeAsync,
    TimeSpan? minimumInterval = null) : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly LinkedList<MixerLevelChange> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _worker;
    private string? _active;

    public VolumeWriteCoordinator(Func<string, float, CancellationToken, Task<VolumeState>> writeAsync,
        TimeSpan? minimumInterval = null)
        : this((change, token) => writeAsync(change.Channel, change.Volume, token), minimumInterval) { }

    public event Action<string, VolumeState, bool>? WriteCompleted;
    public event Action<string, Exception>? WriteFailed;

    public bool IsBusy
    {
        get { lock (_sync) return _active is not null || _pending.Count > 0; }
    }

    public bool HasPending(string key)
    {
        lock (_sync) return _active == key || _pending.Any(change => change.Channel == key);
    }

    public Task WaitForWritesAsync()
    {
        lock (_sync) return _active is null && _pending.Count == 0 ? Task.CompletedTask : _worker!;
    }

    public void Queue(string channel, float volume, bool isFinal, IReadOnlyDictionary<string, int>? targets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (!float.IsFinite(volume) || volume is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(volume));

        lock (_sync)
        {
            if (_stop.IsCancellationRequested) return;
            var next = new MixerLevelChange(channel, volume, isFinal, targets);
            if (_pending.Last is { } tail && tail.Value.Channel == channel && !tail.Value.IsFinal)
                tail.Value = next;
            else
                _pending.AddLast(next);
            _worker ??= Task.Run(DrainAsync);
        }
    }

    private async Task DrainAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            MixerLevelChange next;
            lock (_sync)
            {
                if (_pending.First is not { } head)
                {
                    _worker = null;
                    return;
                }
                next = head.Value;
                _pending.RemoveFirst();
                _active = next.Channel;
            }
            try
            {
                var state = await writeAsync(next, _stop.Token).ConfigureAwait(false);
                lock (_sync) _active = null;
                WriteCompleted?.Invoke(next.Channel, state, next.IsFinal);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                lock (_sync) _active = null;
                WriteFailed?.Invoke(next.Channel, ex);
            }
            // Each write includes a mixer readback. Space consecutive requests even
            // across mouse-up events while the UI continues to preview immediately.
            await Task.Delay(minimumInterval ?? TimeSpan.FromMilliseconds(200), _stop.Token).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? worker;
        lock (_sync)
        {
            _stop.Cancel();
            _pending.Clear();
            worker = _worker;
        }
        try { if (worker is not null) await worker.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        _stop.Dispose();
    }
}
