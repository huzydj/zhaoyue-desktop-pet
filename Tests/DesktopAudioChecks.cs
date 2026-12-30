using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

// A fake bridge and speaker queue. No desktop, audio device, credentials or sockets.
internal static class DesktopAudioChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Audio coordination: " + reason);
    }

    sealed class Bridge : HttpMessageHandler
    {
        internal bool Legacy, Room, Coordinated = true, Unavailable, Cold;
        internal string? Busy, Hold;
        internal int Starts;
        internal readonly List<bool> Presets = [];
        internal readonly List<string> Actions = [], Ids = [];
        internal TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
            Check(request.Headers.Authorization?.ToString() == "Bearer mock", "missing desktop auth");
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/health")
            {
                Check(request.Method == HttpMethod.Get, "health method");
                if (Legacy) return Reply(new { owner = true });
                return Reply(new { audioCoordination = 1, roomVoiceEnabled = Room,
                    companion = new { available = !Unavailable, code = Cold ? "siwc_catalog_pending" : "offline",
                        reason = "共享模型不可用" } });
            }
            if (path.EndsWith("/voice/stream"))
                return new(HttpStatusCode.OK) { Content = new StringContent(
                    "{\"type\":\"audio\",\"pcm\":\"AQI=\"}\n{\"type\":\"audio\",\"pcm\":\"AwQ=\"}\n{\"type\":\"done\"}\n",
                    Encoding.UTF8, "application/x-ndjson") };
            Check(request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/json",
                "wrong voice method or type");
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            if (path == "/v1/companion/start")
            {
                Starts++;
                Check(!body.TryGetProperty("model", out _), "client forced a model");
                return Reply(new { id = "share", route = "api", provider = "demo", model = "vision-1",
                    reasoningEffort = "high", fallback = true, fallbackReason = "siwc_disconnected" });
            }
            if (path == "/v1/companion/share/chat")
            {
                Presets.Add(body.GetProperty("fromPreset").GetBoolean());
                return Reply(new { answer = "ok" });
            }
            string action = path["/v1/voice/".Length..];
            Check(action.StartsWith("audio/") || action.StartsWith("ptt/"), "unexpected request");
            string id = body.GetProperty("id").GetString()!;
            Check(body.EnumerateObject().Count() == 1 && Guid.TryParseExact(id, "N", out var parsed) &&
                parsed.ToString("N") == id, "a claim can only carry its own lowercase id");
            Actions.Add(action);
            Ids.Add(id);
            if (action == Hold) await Gate.Task.WaitAsync(token);
            if (action == Busy) return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { code = "audio_busy" }) };
            if (action == "ptt/stop") return Reply(new { ok = true, text = "transcribed" });
            return Reply(new { ok = true, coordinated = Coordinated });
        }

        internal void Reset()
        {
            Actions.Clear();
            Ids.Clear();
            Busy = Hold = null;
            Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    internal static async Task Run()
    {
        var bridge = new Bridge();
        using var client = new HttpClient(bridge) { BaseAddress = new Uri("http://mock.invalid/") };
        client.DefaultRequestHeaders.Authorization = new("Bearer", "mock");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token = limit.Token;
        var audio = new DesktopAudio(client);
        int losses = 0;
        void Lost() => losses++;
        async Task Until(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(10, token);
        }
        async Task Rejected(Task request, string reason)
        {
            try { await request; throw new InvalidOperationException(reason); }
            catch (VoiceUnavailable) { }
            await audio.Released;
        }

        var api = new CompanionApi(client, audio);
        bridge.Unavailable = true;
        await Rejected(api.Start(null, 15, "normal", token), "unavailable share still started");
        Check(bridge.Starts == 0, "preflight did not run");
        bridge.Cold = true;
        var share = await api.Start(null, 15, "normal", token);
        Check(share?.RouteLabel == "共享备用模型 · API · demo · vision-1 · high（siwc_disconnected）",
            "fallback route was hidden");
        bridge.Unavailable = bridge.Cold = false;
        await api.Chat("share", "same", null, false, token, fromPreset: true);
        await api.Chat("share", "same", null, false, token);
        Check(bridge.Presets is [true, false], "preset inferred from wording");

        bridge.Legacy = true;
        var legacy = await audio.Acquire(false, true, Lost, token);
        legacy.End(true);
        Check(bridge.Actions.Count == 0, "old server was sent audio controls");
        bridge.Legacy = bridge.Coordinated = false;
        var local = await audio.Acquire(false, true, Lost, token);
        local.End(true);
        await audio.Released;
        Check(bridge.Actions is ["audio/play", "audio/stop"], "desktop-only playback failed");

        bridge.Reset();
        bridge.Room = true;
        await Rejected(audio.Acquire(false, true, Lost, token), "unattended speech with an offline room");
        Check(bridge.Actions is ["audio/play", "audio/cancel"], "offline room not released");
        bridge.Coordinated = true;
        bridge.Reset();
        bridge.Busy = "audio/capture";
        await Rejected(audio.Acquire(true, false, Lost, token), "room wake allowed concurrent capture");
        bridge.Busy = "audio/play";
        await Rejected(audio.Acquire(false, false, Lost, token), "room wake allowed concurrent speakers");
        Check(!bridge.Actions.Any(a => a.StartsWith("ptt/")), "busy requests borrowed the array");

        bridge.Reset();
        await audio.Acquire(true, false, Lost, token);
        await Rejected(audio.Acquire(false, false, Lost, token), "played during recording");
        await Until(() => bridge.Actions.Contains("audio/ping"));
        audio.FinishCapture(true);
        await audio.Released;
        Check(bridge.Actions is ["audio/capture", "audio/ping", "audio/stop"] && bridge.Ids.Distinct().Count() == 1,
            "capture heartbeat or receipt");
        string recordingId = bridge.Ids[0];

        bridge.Reset();
        DesktopAudio.Lease? playback = null;
        int packets = 0;
        await ReplyStream.Read(client, Guid.NewGuid(), true, null, async (bytes, ct) =>
        {
            playback ??= await audio.Acquire(false, true, Lost, ct);
            packets++;
        }, token);
        Check(packets == 2 && bridge.Actions is ["audio/play"] && bridge.Ids[0] != recordingId,
            "NDJSON done released the speaker early or reused the microphone id");
        await Until(() => bridge.Actions.Contains("audio/ping"));
        playback!.End(true); // simulated hardware drain
        await audio.Released;
        Check(bridge.Actions is ["audio/play", "audio/ping", "audio/stop"] && bridge.Ids.Distinct().Count() == 1,
            "speaker queue not covered by one lease");

        bridge.Reset();
        bridge.Hold = "audio/cancel";
        await audio.Acquire(false, false, Lost, token);
        audio.CancelPlayback();
        var mic = new RoomMicrophone(client, token, audio);
        var opening = mic.Start();
        await Until(() => bridge.Actions.Contains("audio/cancel"));
        Check(!mic.Ready && !bridge.Actions.Contains("ptt/start"), "array started before cancellation");
        long now = Environment.TickCount64;
        bridge.Gate.SetResult();
        await opening;
        Check(Environment.TickCount64 - now >= 400 && await mic.Stop() == "transcribed", "array recorded the speaker tail");
        await mic.Cancel();
        Check(bridge.Actions is ["audio/play", "audio/cancel", "ptt/start", "ptt/stop"], "double claim on array PTT");

        bridge.Reset();
        bridge.Hold = "audio/cancel";
        await audio.Acquire(false, false, Lost, token);
        audio.CancelPlayback();
        mic = new RoomMicrophone(client, token, audio);
        opening = mic.Start();
        var release = mic.Stop();
        bridge.Gate.SetResult();
        await Rejected(release, "short hold opened array after release");
        Check(opening.IsFaulted && bridge.Actions is ["audio/play", "audio/cancel"], "early release reached array");
        await mic.Cancel();

        bridge.Reset();
        bridge.Hold = "audio/play";
        var blocked = audio.Acquire(false, true, Lost, token);
        await Until(() => bridge.Actions.Contains("audio/play"));
        audio.CancelPlayback();
        try { await blocked; throw new InvalidOperationException("cancelled playback started"); }
        catch (OperationCanceledException) { }
        await audio.Released;
        Check(bridge.Actions is ["audio/play", "audio/cancel"], "cancel during claim leaked a lease");

        bridge.Reset();
        await audio.Acquire(true, false, Lost, token);
        bridge.Coordinated = false;
        await Until(() => losses == 1);
        await audio.Released;
        Check(bridge.Actions is ["audio/capture", "audio/ping", "audio/cancel"], "lost room did not interrupt capture");

        bridge.Reset();
        bridge.Coordinated = true;
        bridge.Hold = "audio/ping";
        long started = Environment.TickCount64;
        await audio.Acquire(false, true, Lost, token);
        await Until(() => losses == 2);
        Check(Environment.TickCount64 - started < 2800, "expired lease kept playing");
        await audio.Released;
        Check(bridge.Actions is ["audio/play", "audio/ping", "audio/cancel"], "timeout did not release playback");
    }
}
