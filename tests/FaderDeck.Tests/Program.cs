using System.Net;
using System.Net.Sockets;
using FaderDeck.Application;
using FaderDeck.Domain;
using FaderDeck.Sonar;
using static FaderDeck.Sonar.OutputReadiness;

var tests = new List<(string Name, Func<Task> Run)>
{
    ("Composite discovery falls back", CompositeDiscoveryFallsBack),
    ("TCP discovery finds a Sonar-shaped listener", TcpDiscoveryFindsListener),
    ("Sonar client rejects non-loopback endpoints", ClientRejectsRemoteEndpoint),
    ("Sonar client validates write commands", ClientValidatesWriteCommands),
    ("Empty GG catalog defers all mixer reads (simulated transport)", EmptyGgCatalog),
    ("Empty device catalog skips mixer and routing queries", EmptyCatalogDuringHotPlug),
    ("Playing in streamer mode survives a monitor-only device transition", StreamerDeviceTransition),
    ("Mode-only change skips device wait and checks the target mixer", ModeOnlyTransition),
    ("Streamer events preserve independent mixes and partial updates", StreamerEvents),
    ("Boot with an already-connected headset waits for Sonar and recovers", HeadsetAtBoot),
    ("Sonar event client builds a loopback socket address", EventClientBuildsSocketAddress),
    ("Sonar event client parses partial volume events", EventClientParsesPartialVolumeEvent),
    ("Sonar event client ignores unrelated events", EventClientIgnoresUnrelatedEvent),
    ("GG startup only uses SteelSeriesGGEZ in the installation root", GgLauncherPath),
    ("Login command preserves paths, ownership and old endpoint IDs", LoginCommands),
    ("Two consecutive reads start a further 15 seconds with a final probe", AudioStartupChecks),
    ("Disconnect or read failure resets the stable countdown", ResetStability),
    ("A failed final probe never triggers launch", LastProbeFailure),
    ("The 45 second deadline can cancel an active countdown", CancelCountdown),
    ("Offline headset still allows automatic GG startup", OfflineAudioStartup),
    ("Late connection and failed reads interrupt the offline countdown", LateAudioStartup),
    ("Delayed launch cancels while a driver is blocked", BlockedAudioStartup),
    ("GG already running or started during waiting suppresses automatic launch", AlreadyRunning),
    ("Driver exceptions restart the offline count", AudioProbeFailure),
    ("Slider track clicks map to absolute volume", SliderTrackClicksMapToVolume),
    ("Mode switch waits for the last queued mixer write", ModeWaitsForFinalWrite),
    ("Volume writes collapse intermediate values", VolumeWritesCollapseIntermediateValues),
    ("Mixer master ratios, zero reset, isolated channels and mute", MixerLevelTests.RunAsync),
    ("Blocked endpoint I/O drops stale results and coalesces writes", EndpointHotPlugDuringRead),
    ("Routing composer separates unrouted applications", RoutingComposerSeparatesUnrouted)
};

if (args.Contains("--timing"))
    tests.Add(("Production timers without starting GG", StartupTimers));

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

static Task LoginCommands()
{
    var path = Path.GetFullPath("中文 目录/FaderDeck.exe");
    var portable = Path.GetFullPath("other/FaderDeck-2.0-Portable.exe");
    const string id = "{0.0.0.00000000}.{5f453a84-348b-433d-a1bd-41231899b83e}";
    var simple = $"\"{path}\"";
    var old = $"{simple} --wait-for-output \"{id}\"";
    Assert(LoginCommand.Parse(null) == null && LoginCommand.Parse(simple) == new LoginCommand(path, null),
        "Disabled or FD-only state incorrect");
    var parsed = LoginCommand.Parse(old)!;
    Assert(parsed.OutputId == id && parsed.Targets(path.ToUpperInvariant()) && !parsed.Targets(portable),
        "Wrong owner or endpoint");
    Assert(parsed.Format() == old && (parsed with { OutputId = null }).Format() == simple &&
        (parsed with { Executable = portable }).Format() == old.Replace(path, portable), "Wrong migration");
    foreach (var cmd in new[] { "unquoted", old + " /custom", simple + " --other \"x\"",
        simple + " --wait-for-output \"\"", old + " \"another\"" })
        Assert(LoginCommand.Parse(cmd) == null, "Accepted a foreign command");
    AssertThrows<InvalidOperationException>(() => new LoginCommand(path, new string('x', 260)).Format());
    return Task.CompletedTask;
}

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

static async Task EmptyGgCatalog()
{
    using var transport = new PlaybackTransport { Devices = [], VirtualReady = false };
    using var client = new SonarClient(new Uri("http://127.0.0.1:12345"), transport, null);
    var snapshot = await client.GetSnapshotAsync();
    Assert(snapshot.WaitingForDevices && transport.Paths.SequenceEqual(["/audioDevices", "/mode"]),
        "An empty GG device catalog triggered mixer reads.");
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

static async Task StreamerDeviceTransition()
{
    using var transport = new PlaybackTransport();
    using var client = new SonarClient(new Uri("http://127.0.0.1:12345"), transport, null);
    Task<SonarSnapshot> Refresh() => client.GetSnapshotAsync(false, false, activeModeOnly: true);

    Assert((await Refresh()).Streamer is not null, "Optional hardware output failure hid the streamer.");
    foreach (var devices in new[] { new[] { "monitor" }, new[] { "monitor", "headset" } })
    {
        transport.Devices = devices;
        transport.Paths.Clear();
        var current = await Refresh();
        Assert(current.Streamer is not null && current.Mode == "stream", "Ready devices were deferred.");
        Assert(current.Devices.Count(d => !d.IsVirtual) == devices.Length, "Stale device list.");
    }
    transport.Devices = ["headset", "monitor"];
    transport.StreamerAvailable = false;
    await AssertThrowsAsync<HttpRequestException>(() => Refresh());
    transport.StreamerAvailable = true;
    foreach (var path in new[] { "/audioDevices", "/volumeSettings/streamer", "/streamRedirections" })
    {
        transport.TimeoutPath = path;
        try
        {
            await Refresh();
            throw new Exception("Timeout mistaken for mixer initialization.");
        }
        catch (TimeoutException ex) { Assert(ex.Message.Contains(path), "Lost timeout source."); }
    }
    transport.TimeoutPath = null;
    var recovered = await Refresh();
    Assert(recovered.Streamer?.Outputs.Single().DeviceId == "headset", "The refreshed headset binding was lost.");
    Assert(!transport.Paths.Any(path => path.Contains("classic", StringComparison.OrdinalIgnoreCase)),
        "The streamer refresh should not depend on classic endpoints.");
}

static async Task ModeOnlyTransition()
{
    using var transport = new PlaybackTransport { Mode = "classic" };
    using var client = new SonarClient(new Uri("http://127.0.0.1:12345"), transport, null);
    Task<SonarSnapshot> Refresh() => client.GetSnapshotAsync(false, false, activeModeOnly: true);
    Assert((await Refresh()).Volumes.Count > 0, "Classic mixer failed to initialize.");
    transport.Mode = "stream";
    transport.LevelsReady = false;
    Assert((await Refresh()).WaitingForMixer, "New mode bypassed mixer validation.");
    transport.LevelsReady = true;
    Assert((await Refresh()).Streamer is not null, "Pure mode change incurred device stabilization.");
    transport.Mode = "classic";
    transport.Devices = ["headset"];
    Assert((await Refresh()).Volumes.Count > 0, "Valid mixer was blocked by a device change.");
}

static Task StreamerEvents()
{
    var updates = SonarEventClient.ParseVolumeEvent("""
        {"event":"SONAR_EVENT_VOLUME_DATA","data":{"devices":{"game":{"stream":{
        "monitoring":{"muted":true},"streaming":{"volume":0.25}}}}}}
        """);
    Assert(updates.SequenceEqual([new ChannelVolumeUpdate("game", null, true) { Mix = "monitoring" },
        new ChannelVolumeUpdate("game", 0.25f, null) { Mix = "streaming" }]), "Streamer event lost mix or partial state.");
    return Task.CompletedTask;
}

static async Task HeadsetAtBoot()
{
    foreach (var mode in new[] { "classic", "stream" })
    {
        using var transport = new PlaybackTransport { Mode = mode, Devices = ["headset"], VirtualReady = false };
        using var client = new SonarClient(new Uri("http://127.0.0.1:12345"), transport, null);
        Task<SonarSnapshot> Refresh() => client.GetSnapshotAsync(false, false, activeModeOnly: true);
        transport.Paths.Clear();
        Assert((await Refresh()).WaitingForMixer, "Physical headset was mistaken for a ready mixer.");
        Assert(transport.Paths.SequenceEqual(["/audioDevices", "/mode"]), "Probed the mixer before virtual endpoints appeared.");
        transport.VirtualReady = true;
        transport.LevelsReady = false;
        Assert((await Refresh()).WaitingForMixer, "Missing levels were displayed as zero.");
        transport.LevelsReady = true;
        var ready = await Refresh();
        Assert(!ready.WaitingForDevices && !ready.WaitingForMixer, "Recovery required reconnecting the headset.");
        Assert(mode == "classic" ? ready.Volumes.Any(v => v.State.Volume == 0)
            : ready.Streamer!.Volumes.Any(v => v.State.Volume == 0), "Legitimate zero level was discarded.");
    }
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

static Task GgLauncherPath()
{
    var root = Directory.CreateTempSubdirectory("FD test ");
    try
    {
        var other = root.CreateSubdirectory("other").FullName;
        File.WriteAllText(Path.Combine(root.FullName, "SteelSeriesGG.exe"), "");
        Assert(!AudioStartup.GetGgLaunchers([root.FullName]).Any(), "Unexpected fallback to the GG process.");
        var launcher = Path.Combine(other, "SteelSeriesGGEZ.exe");
        File.WriteAllText(launcher, "");
        var start = AudioStartup.GetGgLaunchers([root.FullName, other]).Single();
        Assert(start.FileName == launcher && start.WorkingDirectory == other, "Incorrect GG launch path.");
        var primary = Path.Combine(root.FullName, "SteelSeriesGGEZ.exe");
        File.WriteAllText(primary, "");
        Assert(AudioStartup.GetGgLaunchers([root.FullName, other]).First().FileName == primary,
            "GG startup order changed when both executables were present.");
    }
    finally { root.Delete(recursive: true); }
    return Task.CompletedTask;
}

static async Task AudioStartupChecks()
{
    await CheckStartup(Ready, 19, Ready);
    await CheckStartup(Ready, 25, Pending, Ready, Offline, Ready);
    using var stop = new CancellationTokenSource();
    stop.Cancel();
    await AssertThrowsAsync<OperationCanceledException>(() =>
        AudioStartup.WaitUnlessRunningAsync(() => false, () => Ready, stop.Token));
}

static async Task ResetStability()
{
    await CheckStartup(Ready, 27, Ready, Ready, Ready, Offline, Ready);
    await CheckStartup(Ready, 25, Ready, Ready, Pending, Ready);
    await CheckStartup(Offline, 12, Ready, Ready, Offline);
}

static async Task LastProbeFailure()
{
    // Samples at 2,4,6,...,18 succeed. The final check at 19 fails.
    var trace = await CheckStartup(Ready, 38, [.. Enumerable.Repeat(Ready, 9), Pending, Ready]);
    Assert(trace.Count(line => line.Contains("开始 15 秒")) == 2 &&
        trace.Any(line => line.Contains("重置 15 秒")) &&
        trace.Any(line => line.Contains("#10 Pending")), "Missing diagnostic timeline");
}

static async Task CancelCountdown()
{
    using var stop = new CancellationTokenSource();
    var now = TimeSpan.Zero;
    var log = new List<string>();
    await AssertThrowsAsync<OperationCanceledException>(() =>
        AudioStartup.WaitUnlessRunningAsync(() => false,
            () => now.TotalSeconds >= 32 ? Ready : Pending, stop.Token, () => now,
            (pause, _) =>
            {
                now += pause;
                if (now >= AudioStartup.Timeout) stop.Cancel();
                return Task.CompletedTask;
            }, log.Add));
    Assert(AudioStartup.Timeout.TotalSeconds == 45 && log.Any(line => line.Contains("开始 15 秒")),
        "Expected cancellation during the stability delay");
}

static async Task StartupTimers()
{
    async Task Measure(OutputReadiness input, int seconds)
    {
        using var timeout = new CancellationTokenSource(AudioStartup.Timeout);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var status = await AudioStartup.WaitUnlessRunningAsync(() => false, () => input, timeout.Token,
            line => Console.WriteLine($"{input} +{clock.Elapsed.TotalSeconds:F3}s {line}"));
        var actual = clock.Elapsed.TotalSeconds;
        Console.WriteLine($"{status} result after {actual:F3}s");
        Assert(status == input && actual >= seconds - 0.05 && actual < seconds + 2, "Unexpected timer duration");
    }
    await Task.WhenAll(Measure(Ready, 19), Measure(Offline, 8));
}

static async Task AlreadyRunning()
{
    var probes = 0;
    OutputReadiness Probe() { probes++; return Ready; }
    Task<OutputReadiness?> Wait(Func<bool> running) =>
        AudioStartup.WaitUnlessRunningAsync(running, Probe, CancellationToken.None,
            () => TimeSpan.Zero, (_, _) => Task.CompletedTask);
    Assert(await Wait(() => true) == null && probes == 0, "Probed while GG was running");
    Assert(await Wait(() => probes >= 3) == null && probes == 3, "Ignored GG during the countdown");
}

static async Task AudioProbeFailure()
{
    var attempts = 0;
    var status = await AudioStartup.WaitUnlessRunningAsync(() => false,
        () => ++attempts == 4 ? throw new IOException() : Offline, CancellationToken.None,
        () => TimeSpan.Zero, (_, _) => Task.CompletedTask);
    Assert(status == Offline && attempts == 8, "A driver error counted as offline");
}

static Task OfflineAudioStartup() =>
    CheckStartup(Offline, 8, Offline);

static async Task LateAudioStartup()
{
    await CheckStartup(Ready, 25, Offline, Offline, Offline, Ready);
    await CheckStartup(Ready, 35, Offline, Offline, Offline, Pending, Pending, Pending, Pending, Offline, Ready);
    await CheckStartup(Offline, 10, Ready, Offline);
}

static async Task<List<string>> CheckStartup(OutputReadiness expected, int seconds, params OutputReadiness[] readings)
{
    var now = TimeSpan.Zero;
    var count = 0;
    var trace = new List<string>();
    var status = await AudioStartup.WaitUnlessRunningAsync(() => false,
        () => readings[Math.Min(count++, readings.Length - 1)], CancellationToken.None, () => now,
        (pause, _) =>
        {
            now += pause;
            Assert(pause > TimeSpan.Zero && pause.TotalSeconds <= 2 && now <= AudioStartup.Timeout,
                "Invalid polling interval or missed deadline");
            return Task.CompletedTask;
        }, trace.Add);
    Assert(status == expected && now.TotalSeconds == seconds, $"Expected {expected} at {seconds}s, got {status} at {now}");
    return trace;
}

static async Task BlockedAudioStartup()
{
    using var stop = new CancellationTokenSource();
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var release = new ManualResetEventSlim();
    var wait = AudioStartup.WaitUnlessRunningAsync(() => false, () =>
    {
        started.TrySetResult();
        release.Wait(TimeSpan.FromSeconds(5));
        return Offline;
    }, stop.Token, () => TimeSpan.Zero, (_, _) => Task.CompletedTask);
    try
    {
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stop.Cancel();
        await AssertThrowsAsync<OperationCanceledException>(() => wait.WaitAsync(TimeSpan.FromSeconds(2)));
    }
    finally { release.Set(); }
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

static async Task ModeWaitsForFinalWrite()
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var applied = new List<float>();
    await using var writer = new VolumeWriteCoordinator(async (change, token) =>
    {
        entered.TrySetResult();
        await release.Task.WaitAsync(token);
        applied.Add(change.Volume);
        return new VolumeState(change.Volume, false);
    }, TimeSpan.Zero);
    writer.Queue("game", 0.4f, false);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
    writer.Queue("game", 0.6f, true);
    var drained = writer.WaitForWritesAsync();
    Assert(!drained.IsCompleted, "Transition proceeded while the first write was blocked.");
    release.SetResult();
    await drained.WaitAsync(TimeSpan.FromSeconds(2));
    Assert(applied.SequenceEqual([0.4f, 0.6f]) && !writer.IsBusy, "Lost the final value before switching.");
}

static async Task VolumeWritesCollapseIntermediateValues()
{
    var writes = new List<float>();
    var writeLock = new object();
    await using var coordinator = new VolumeWriteCoordinator(async (change, cancellationToken) =>
    {
        var volume = change.Volume;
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

file sealed class PlaybackTransport : HttpMessageHandler
{
    public string? TimeoutPath { get; set; }
    public string Mode { get; set; } = "stream";
    public bool VirtualReady { get; set; } = true;
    public bool LevelsReady { get; set; } = true;
    public string[] Devices { get; set; } = ["speaker", "monitor"];
    public List<string> Paths { get; } = [];
    public bool StreamerAvailable { get; set; } = true;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get)
            throw new InvalidOperationException("A passive refresh attempted a write.");
        var path = request.RequestUri!.AbsolutePath;
        Paths.Add(path);
        if (path == TimeoutPath) throw new TaskCanceledException("Simulated Sonar timeout");
        string? json = path switch
        {
            "/audioDevices" => System.Text.Json.JsonSerializer.Serialize((VirtualReady ? Devices.Append("sonar-game") : Devices)
                .Select(id => new { id, state = "active", dataFlow = "render", isVad = id == "sonar-game" })),
            "/mode" => System.Text.Json.JsonSerializer.Serialize(Mode),
            "/classicRedirections" => "[]",
            "/volumeSettings/classic" => LevelsReady
                ? """{"masters":{"classic":{"volume":0}},"devices":{"game":{"classic":{"volume":0}}}}"""
                : """{"masters":{"classic":{"muted":false}}}""",
            "/volumeSettings/streamer" => !StreamerAvailable ? null : LevelsReady
                ? """{"masters":{"stream":{"streaming":{"volume":0},"monitoring":{"volume":0}}},"devices":{"game":{"stream":{"streaming":{"volume":0},"monitoring":{"volume":0}}}}}"""
                : "{}",
            "/configs/selected" => "[]",
            "/streamRedirections" => """[{"streamRedirectionId":"monitoring","deviceId":"headset","isRunning":true}]""",
            "/streamRedirections/isStreamMonitoringEnabled" or "/streamRedirections/isStreamMonitoringLocked" => "false",
            "/deviceOut" or "/deviceOut/audioPath" => null,
            _ => throw new InvalidOperationException($"Unexpected endpoint {path}.")
        };
        return Task.FromResult(new HttpResponseMessage(json is null ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
        {
            Content = new StringContent(json ?? "")
        });
    }
}
