using System.Globalization;
using System.Text.Json;
using FaderDeck.Application;
using FaderDeck.Domain;
using FaderDeck.Sonar;

internal static class MixerLevelTests
{
    public static async Task RunAsync()
    {
        foreach (var mix in new string?[] { null, "streaming", "monitoring" })
        foreach (var serverScales in new[] { true, false })
        {
            using var api = new MixerTransport(mix, serverScales);
            using var client = new SonarClient(new Uri("http://127.0.0.1:12345"), api, null);
            async Task Master(int from, int to)
            {
                var targets = new Dictionary<string, int>();
                foreach (var channel in new[] { "game", "media" })
                    targets[channel] = VolumeSliderMath.ScaleChannel(api.Level(channel), from, to);
                await client.SetMixerMasterAsync(mix, to / 100f, targets, default);
            }
            await Master(100, 50);
            Check(api.Level("game") == 40 && api.Level("media") == 30 && api.Level("master") == 50);
            Check(api.Writes == (serverScales ? 1 : 3));
            await Master(50, 0);
            Check(api.Level("game") == 0 && api.Level("media") == 0);
            await Master(0, 65);
            Check(api.Level("game") == 65 && api.Level("media") == 65);
            if (mix is null) await client.SetChannelVolumeAsync("media", 0.27f);
            else await client.SetStreamerVolumeAsync(mix, "media", 0.27f);
            Check(api.Level("game") == 65 && api.Level("master") == 65);
            foreach (var channel in new[] { "master", "media" })
            foreach (var muted in new[] { true, false })
            {
                var writes = api.Writes;
                var result = mix is null ? await client.SetChannelMutedAsync(channel, muted)
                    : await client.SetStreamerMutedAsync(mix, channel, muted);
                Check(result.Muted == muted && api.Writes == writes + 1);
                Check(api.Level("master") == 65 && api.Level("media") == 27 && api.Level("game") == 65);
            }
        }
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Unexpected mixer volume, mute flag or write count.");
    }

    private sealed class MixerTransport(string? mix, bool serverScales) : HttpMessageHandler
    {
        private readonly Dictionary<string, VolumeState> _states = new()
        {
            ["master"] = new(1, false), ["game"] = new(.8f, false), ["media"] = new(.6f, false)
        };
        public int Writes { get; private set; }
        public int Level(string channel) => (int)Math.Round(_states[channel].Volume * 100);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var branch = mix is null ? "classic" : "streamer";
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Put)
            {
                var prefix = $"/volumeSettings/{branch}/" + (mix is null ? "" : $"{mix}/");
                Check(path.StartsWith(prefix, StringComparison.Ordinal));
                var parts = path[prefix.Length..].Split('/');
                var (channel, action, value) = (parts[0], parts[1], parts[2]);
                var old = _states[channel];
                if (action == (mix is null ? "Mute" : "isMuted"))
                    _states[channel] = old with { Muted = bool.Parse(value) };
                else
                {
                    Check(action == (mix is null ? "Volume" : "volume"));
                    var level = float.Parse(value, CultureInfo.InvariantCulture);
                    if (channel == "master" && serverScales)
                        foreach (var child in new[] { "game", "media" })
                            _states[child] = _states[child] with { Volume = old.Volume == 0 ? level :
                                Math.Clamp(_states[child].Volume * level / old.Volume, 0, 1) };
                    _states[channel] = old with { Volume = level };
                }
                Writes++;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            }
            Check(path == $"/volumeSettings/{branch}");
            object Wrap(VolumeState state) => mix is null ? new { classic = state }
                : new { stream = new Dictionary<string, VolumeState> { [mix] = state } };
            var body = new { masters = Wrap(_states["master"]), devices = new { game = Wrap(_states["game"]), media = Wrap(_states["media"]) } };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            });
        }
    }
}
