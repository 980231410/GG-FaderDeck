using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public sealed class SonarEventClient : IAsyncDisposable
{
    internal const string VolumeEventName = "SONAR_EVENT_VOLUME_DATA";

    private static readonly TimeSpan[] ReconnectDelays =
        [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    private readonly object _sync = new();
    private CancellationTokenSource? _lifetimeCancellation;
    private Task? _receiveTask;
    private volatile bool _isConnected;

    public event Action<IReadOnlyList<ChannelVolumeUpdate>>? VolumeChanged;

    public event Action<bool>? ConnectionStateChanged;

    public bool IsConnected => _isConnected;

    public void Start(Uri sonarHttpAddress)
    {
        var socketAddress = CreateSocketAddress(sonarHttpAddress);
        CancellationTokenSource cancellation;
        lock (_sync)
        {
            _lifetimeCancellation?.Cancel();
            _lifetimeCancellation?.Dispose();
            cancellation = new CancellationTokenSource();
            _lifetimeCancellation = cancellation;
            _receiveTask = Task.Run(() => RunReceiveLoopAsync(socketAddress, cancellation.Token));
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? receiveTask;
        lock (_sync)
        {
            _lifetimeCancellation?.Cancel();
            receiveTask = _receiveTask;
        }

        if (receiveTask is not null)
        {
            try
            {
                await receiveTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        lock (_sync)
        {
            _lifetimeCancellation?.Dispose();
            _lifetimeCancellation = null;
            _receiveTask = null;
        }

        SetConnected(false);
    }

    internal static Uri CreateSocketAddress(Uri sonarHttpAddress)
    {
        if (sonarHttpAddress.Scheme != Uri.UriSchemeHttp ||
            !System.Net.IPAddress.TryParse(sonarHttpAddress.Host, out var address) ||
            !System.Net.IPAddress.IsLoopback(address))
        {
            throw new ArgumentException("The Sonar event address must be an HTTP loopback address.", nameof(sonarHttpAddress));
        }

        return new UriBuilder(sonarHttpAddress)
        {
            Scheme = "ws",
            Path = "/sock",
            Query = string.Empty
        }.Uri;
    }

    internal static IReadOnlyList<ChannelVolumeUpdate> ParseVolumeEvent(string message)
    {
        using var document = JsonDocument.Parse(message);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("event", out var eventName) ||
            eventName.ValueKind != JsonValueKind.String || eventName.GetString() != VolumeEventName ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<ChannelVolumeUpdate>();
        }

        var updates = new List<ChannelVolumeUpdate>();
        if (data.TryGetProperty("masters", out var masters))
            AddChannel("master", masters);

        if (data.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Object)
        {
            foreach (var device in devices.EnumerateObject())
            {
                AddChannel(device.Name, device.Value);
            }
        }

        return updates.Where(update => update.Volume.HasValue || update.Muted.HasValue).ToArray();

        void AddChannel(string channel, JsonElement branch)
        {
            if (branch.ValueKind != JsonValueKind.Object) return;
            if (branch.TryGetProperty("classic", out var classic) && classic.ValueKind == JsonValueKind.Object)
                updates.Add(ParseChannelUpdate(channel, classic));
            if (!branch.TryGetProperty("stream", out var stream) || stream.ValueKind != JsonValueKind.Object) return;
            foreach (var mix in stream.EnumerateObject())
                if (mix.Name is "streaming" or "monitoring" && mix.Value.ValueKind == JsonValueKind.Object)
                    updates.Add(ParseChannelUpdate(channel, mix.Value) with { Mix = mix.Name });
        }
    }

    private static ChannelVolumeUpdate ParseChannelUpdate(string channel, JsonElement classic)
    {
        float? volume = classic.TryGetProperty("volume", out var volumeElement) && volumeElement.ValueKind == JsonValueKind.Number && volumeElement.TryGetSingle(out var value) && float.IsFinite(value) && value is >= 0 and <= 1
            ? value
            : null;
        bool? muted = classic.TryGetProperty("muted", out var mutedElement) &&
                      mutedElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? mutedElement.GetBoolean()
            : null;
        return new ChannelVolumeUpdate(channel, volume, muted);
    }

    private async Task RunReceiveLoopAsync(Uri socketAddress, CancellationToken cancellationToken)
    {
        var failureCount = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = ReconnectDelays[Math.Min(failureCount, ReconnectDelays.Length - 1)];
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            using var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(socketAddress, cancellationToken).ConfigureAwait(false);
                failureCount = 0;
                SetConnected(true);
                await ReceiveMessagesAsync(socket, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                failureCount++;
            }
            finally
            {
                SetConnected(false);
            }
        }
    }

    private async Task ReceiveMessagesAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                await message.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken).ConfigureAwait(false);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            var raw = Encoding.UTF8.GetString(message.GetBuffer(), 0, checked((int)message.Length));
            try
            {
                var updates = ParseVolumeEvent(raw);
                if (updates.Count > 0)
                {
                    VolumeChanged?.Invoke(updates);
                }
            }
            catch (JsonException)
            {
                // A malformed or newer event must not terminate the receive loop.
            }
        }
    }

    private void SetConnected(bool connected)
    {
        if (_isConnected == connected)
        {
            return;
        }

        _isConnected = connected;
        ConnectionStateChanged?.Invoke(connected);
    }
}
