using System.Net;
using System.Net.Sockets;
using FaderDeck.Application;
using FaderDeck.Domain;
using FaderDeck.Sonar;

var tests = new List<(string Name, Func<Task> Run)>
{
    ("Composite discovery falls back", CompositeDiscoveryFallsBack),
    ("TCP discovery finds a Sonar-shaped listener", TcpDiscoveryFindsListener),
    ("Sonar client rejects non-loopback endpoints", ClientRejectsRemoteEndpoint),
    ("Sonar client validates write commands", ClientValidatesWriteCommands),
    ("Empty device catalog skips mixer and routing queries", EmptyCatalogDuringHotPlug),
    ("Sonar event client builds a loopback socket address", EventClientBuildsSocketAddress),
    ("Sonar event client parses partial volume events", EventClientParsesPartialVolumeEvent),
    ("Sonar event client ignores unrelated events", EventClientIgnoresUnrelatedEvent),
    ("Virtual endpoint mapping selects the correct data flow", VirtualEndpointMappingSelectsDataFlow),
    ("Slider track clicks map to absolute volume", SliderTrackClicksMapToVolume),
    ("Volume writes collapse intermediate values", VolumeWritesCollapseIntermediateValues),
    ("Blocked endpoint I/O drops stale results and coalesces writes", EndpointHotPlugDuringRead),
    ("Routing composer separates unrouted applications", RoutingComposerSeparatesUnrouted)
};

var failures = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}");
    }
}

return failures == 0 ? 0 : 1;

static async Task CompositeDiscoveryFallsBack()
{
    var expected = new SonarEndpoint(new Uri("http://127.0.0.1:12345"), "test");
    var discovery = new CompositeSonarDiscovery([
        new StubDiscovery(null),
        new StubDiscovery(expected)
    ]);
    var actual = await discovery.DiscoverAsync();
    Assert(actual == expected, "Composite discovery did not return the fallback result.");
}

static async Task TcpDiscoveryFindsListener()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var ports = TcpTableSonarDiscovery.GetListeningPorts();
    Assert(ports.Any(entry => entry.Port == port && entry.ProcessId == Environment.ProcessId),
        "The current process listener was not present in the Windows TCP table.");
    await Task.CompletedTask;
}

static Task ClientRejectsRemoteEndpoint()
{
    AssertThrows<ArgumentException>(() => new SonarClient(new Uri("http://192.0.2.1:1234")));
    return Task.CompletedTask;
}

static async Task ClientValidatesWriteCommands()
{
    using var client = new SonarClient(new Uri("http://127.0.0.1:1"));
    await AssertThrowsAsync<ArgumentOutOfRangeException>(() => client.SetChannelVolumeAsync("game", 1.1f));
    await AssertThrowsAsync<ArgumentException>(() => client.SetChannelMutedAsync("unknown", true));
    await AssertThrowsAsync<ArgumentException>(() => client.SetChannelBindingAsync("master", "device"));
    AssertThrows<ArgumentException>(() => client.RouteApplicationAsync("invalid", "device", 1));
}

static async Task EmptyCatalogDuringHotPlug()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var address = (IPEndPoint)listener.LocalEndpoint;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    using var client = new SonarClient(new Uri($"http://127.0.0.1:{address.Port}"));
    var snapshotTask = client.GetSnapshotAsync(timeout.Token);
    foreach (var (path, json) in new[] { ("/audioDevices", "[]"), ("/mode", "\"stream\"") })
    {
        using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        Assert(await reader.ReadLineAsync(timeout.Token) == $"GET {path} HTTP/1.1",
            "Unexpected request while Sonar had no endpoints.");
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
        var response = $"HTTP/1.1 200 OK\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), timeout.Token);
    }
    var snapshot = await snapshotTask;
    Assert(snapshot.Mode == "stream" && snapshot.Devices.Count == 0 && snapshot.Streamer is null,
        "Expected a waiting snapshot while Sonar rebuilds its endpoints.");
}

static Task EventClientBuildsSocketAddress()
{
    var socketAddress = SonarEventClient.CreateSocketAddress(new Uri("http://127.0.0.1:12345"));
    Assert(socketAddress == new Uri("ws://127.0.0.1:12345/sock"), "The Sonar socket address was incorrect.");
    AssertThrows<ArgumentException>(() => SonarEventClient.CreateSocketAddress(new Uri("http://192.0.2.1:12345")));
    return Task.CompletedTask;
}

static Task EventClientParsesPartialVolumeEvent()
{
    const string json = """
        {
          "event": "SONAR_EVENT_VOLUME_DATA",
          "data": {
            "masters": { "classic": { "muted": true } },
            "devices": {
              "game": { "classic": { "volume": 0.42, "muted": false } }
            }
          }
        }
        """;
    var updates = SonarEventClient.ParseVolumeEvent(json);
    var master = updates.Single(update => update.Channel == "master");
    var game = updates.Single(update => update.Channel == "game");
    Assert(master.Volume is null && master.Muted == true, "The partial master update was not preserved.");
    Assert(Math.Abs(game.Volume!.Value - 0.42f) < 0.001f && game.Muted == false,
        "The game volume event was parsed incorrectly.");
    return Task.CompletedTask;
}

static Task EventClientIgnoresUnrelatedEvent()
{
    var updates = SonarEventClient.ParseVolumeEvent("""{"event":"OTHER_EVENT","data":{}}""");
    Assert(updates.Count == 0, "An unrelated event produced volume updates.");
    return Task.CompletedTask;
}

static Task VirtualEndpointMappingSelectsDataFlow()
{
    AudioDevice[] devices =
    [
        new("Mic monitor", "render-mic", "render", "chatCapture", "active", true),
        new("Sonar microphone", "capture-mic", "capture", "chatCapture", "active", true),
        new("Sonar gaming", "render-game", "render", "game", "active", true),
        new("Inactive gaming", "inactive-game", "render", "game", "inactive", true)
    ];

    Assert(WindowsAudioEndpointVolume.FindEndpointId("chatCapture", devices) == "capture-mic",
        "The microphone channel did not select its capture endpoint.");
    Assert(WindowsAudioEndpointVolume.FindEndpointId("game", devices) == "render-game",
        "The game channel did not select its active render endpoint.");
    Assert(WindowsAudioEndpointVolume.FindEndpointId("master", devices) is null,
        "Master unexpectedly selected a Windows endpoint.");
    return Task.CompletedTask;
}

static Task SliderTrackClicksMapToVolume()
{
    const double trackWidth = 120;
    const double thumbWidth = 20;
    Assert(VolumeSliderMath.ValueFromTrackPosition(0, trackWidth, thumbWidth, 0, 100) == 0,
        "A click at the left edge did not map to minimum volume.");
    Assert(Math.Abs(VolumeSliderMath.ValueFromTrackPosition(60, trackWidth, thumbWidth, 0, 100) - 50) < 0.001,
        "A click at the track center did not map to 50 percent.");
    Assert(VolumeSliderMath.ValueFromTrackPosition(120, trackWidth, thumbWidth, 0, 100) == 100,
        "A click at the right edge did not map to maximum volume.");
    return Task.CompletedTask;
}

static async Task VolumeWritesCollapseIntermediateValues()
{
    var writes = new List<float>();
    var writeLock = new object();
    await using var coordinator = new VolumeWriteCoordinator(async (_, volume, cancellationToken) =>
    {
        lock (writeLock)
        {
            writes.Add(volume);
        }

        await Task.Delay(20, cancellationToken);
        return new VolumeState(volume, false);
    }, TimeSpan.FromMilliseconds(75));

    coordinator.Queue("game", 0.1f, isFinal: false);
    await Task.Delay(5);
    coordinator.Queue("game", 0.2f, isFinal: false);
    coordinator.Queue("game", 0.3f, isFinal: true);
    await Task.Delay(180);

    float[] captured;
    lock (writeLock)
    {
        captured = writes.ToArray();
    }

    Assert(captured.Length is >= 1 and <= 2, "Intermediate volume values were not collapsed.");
    Assert(Math.Abs(captured[^1] - 0.3f) < 0.001f, "The final volume value was not written.");
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertThrows<T>(Action action) where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }

    throw new InvalidOperationException($"Expected exception {typeof(T).Name} was not thrown.");
}

static async Task AssertThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try
    {
        await action();
    }
    catch (T)
    {
        return;
    }

    throw new InvalidOperationException($"Expected exception {typeof(T).Name} was not thrown.");
}

static async Task EndpointHotPlugDuringRead()
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var release = new ManualResetEventSlim();
    var calls = new List<(string Device, float? Volume)>();
    var results = new List<VolumeState>();
    var lane = new DeviceVolumeLane((device, volume) =>
    {
        calls.Add((device, volume));
        if (device == "old")
        {
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(3)))
                throw new TimeoutException();
        }
        return new VolumeState(volume ?? 0.1f, false);
    });
    lane.Completed += state => { if (state is not null) results.Add(state); };

    lane.Bind("old");
    var draining = lane.RequestAsync();
    await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Assert(!draining.IsCompleted, "The caller blocked on the audio service.");
    await lane.RequestAsync(0.3f);
    lane.Bind(null);
    await lane.RequestAsync(0.4f);
    lane.Bind("new");
    await lane.RequestAsync(0.6f);
    await lane.RequestAsync(0.8f);
    await lane.RequestAsync();
    release.Set();
    await draining.WaitAsync(TimeSpan.FromSeconds(3));
    Assert(calls.SequenceEqual(new (string, float?)[] { ("old", null), ("new", 0.8f) }),
        "An obsolete request reached the endpoint.");
    Assert(results.SequenceEqual([new VolumeState(0.8f, false)]), "An obsolete result reached the UI.");
}

static Task RoutingComposerSeparatesUnrouted()
{
    static AudioSession Session(int pid, string name, string state = "active", bool system = false) =>
        new($"{pid}-{name}", name, pid, name, state, system, false);

    var unrouted = RoutingComposer.CollectUnrouted(new List<DeviceSessions>
    {
        new("game", "game", "render", [Session(11, "Counter-Strike 2")]),
        new("chat", "chatRender", "render", [Session(11, "Counter-Strike 2")]),
        new("stream", "stream", "render", [Session(22, "Spotify"), Session(23, "Idle", "inactive")]),
        new("media", "media", "render", [Session(24, "VLC")]),
        new("aux", "aux", "render", [Session(25, "Discord"), Session(26, "System", system: true)]),
        new("unrouted", "none", "render", [Session(11, "Counter-Strike 2"), Session(22, "Spotify")]),
        new("capture", "chatCapture", "capture", [Session(27, "Mic")])
    });

    Assert(unrouted.Count == 1, $"Expected exactly one unrouted app, got {unrouted.Count}.");
    Assert(unrouted[0].DisplayName == "Spotify", "Unrouted app name mismatch.");
    Assert(unrouted[0].ProcessId == 22, "Unrouted app process id mismatch.");
    Assert(unrouted[0].SessionCount == 2, "Unrouted app session count should merge duplicates.");
    return Task.CompletedTask;
}

file sealed class StubDiscovery(SonarEndpoint? endpoint) : ISonarDiscovery
{
    public Task<SonarEndpoint?> DiscoverAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(endpoint);
}
