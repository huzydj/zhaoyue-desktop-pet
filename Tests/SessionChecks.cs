using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class SessionChecks
{
    internal sealed class Capture(BitmapSource frame) : IWindowCapture
    {
        internal BitmapSource Frame = frame;
        internal Task<BitmapSource?>? Deferred;
        internal bool Disposed;
        public event Action? Closed;
        public Task<BitmapSource?> Next(CancellationToken token)
        {
            var pending = Deferred;
            Deferred = null;
            return pending ?? Task.FromResult<BitmapSource?>(Frame);
        }
        public Task Refresh(CancellationToken token) => Task.CompletedTask;
        public void Dispose() => Disposed = true;
        internal void Revoke() => Closed?.Invoke();
    }

    sealed class Worker(Func<int, LocalObservation>? observe = null) : ILocalVisionWorker
    {
        internal int Loads, Calls;
        internal bool Disposed;
        public void Load() => Interlocked.Increment(ref Loads);
        public string Classify(byte[] jpeg) => "win";
        public LocalObservation Observe(byte[] jpeg) => observe?.Invoke(Interlocked.Increment(ref Calls)) ?? new("win", "test");
        public void Dispose() => Disposed = true;
    }

    // No network transport. Hold the first heartbeat until the preview changes.
    sealed class Server : HttpMessageHandler
    {
        internal bool FlagSensitive;
        internal readonly TaskCompletionSource AllowSay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource AllowManual = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly List<JsonElement> Beats = new();
        internal JsonElement LastObservation;
        internal readonly List<JsonElement> Chats = new();
        internal readonly List<JsonElement> Stops = new();
        internal readonly List<bool> Remember = new();
        internal bool AckSupported, AckRequested, LocalRequested;
        internal bool RefuseStop;
        internal int Version, Heartbeats, Observations;
        internal bool ValidJpeg;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            static HttpResponseMessage Reply(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/companion/test/observe")
            {
                var data = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                LastObservation = data;
                byte[] bytes = data.GetProperty("imageBase64").GetBytesFromBase64();
                ValidJpeg = request.Content!.Headers.ContentType?.MediaType == "application/json" &&
                    !request.Headers.Contains("X-Window-Title") && bytes is [0xff, 0xd8, .., 0xff, 0xd9];
                Observations++;
                if (FlagSensitive) return Reply(new { state = "paused", sensitive = true });
                return Reply(new { activity = "editing", emote = "curious" });
            }
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            switch (path)
            {
                case "/v1/companion/start":
                    Version = body.GetProperty("deliveryVersion").GetInt32();
                    AckRequested = body.GetProperty("displayAck").GetBoolean();
                    LocalRequested = body.GetProperty("localObservation").GetBoolean();
                    if (AckSupported) return Reply(new { id = "test", state = "active", deliveryVersion = 2, displayAck = true });
                    return Reply(new { id = "test", state = "active", deliveryVersion = 2 });
                case "/v1/companion/test/heartbeat":
                    Heartbeats++;
                    Beats.Add(body);
                    await AllowSay.Task.WaitAsync(token);
                    if (AckSupported) return Reply(new { state = "active", say = new { id = "n1", text = "hello", emote = "cheer", ttlMs = 7000 } });
                    return Reply(new { state = "active", say = new { id = $"n{Heartbeats}", text = "hello", emote = "cheer" } });
                case "/v1/companion/test/chat":
                    Chats.Add(body);
                    if (body.GetProperty("text").GetString() == "hold")
                        await Task.Delay(Timeout.Infinite, token);
                    if (body.GetProperty("text").GetString() == "wait-for-private-result")
                        await AllowManual.Task.WaitAsync(token);
                    return Reply(new { answer = "ok" });
                case "/v1/companion/test/stop":
                    Remember.Add(body.GetProperty("remember").GetBoolean());
                    Stops.Add(body);
                    if (RefuseStop) throw new HttpRequestException("offline");
                    return Reply(new { remembered = Remember[^1], pending = body.GetProperty("pending").GetBoolean(),
                        summary = Remember[^1] ? "test summary" : null });
                default:
                    throw new InvalidOperationException("Unexpected companion path " + path);
            }
        }
    }

    internal static BitmapSource Frame(byte shade)
    {
        var pixels = new byte[128 * 72 * 3];
        Array.Fill(pixels, shade);
        var frame = BitmapSource.Create(128, 72, 96, 96, PixelFormats.Bgr24, null, pixels, 128 * 3);
        frame.Freeze();
        return frame;
    }

    static bool Dark(JsonElement chat)
    {
        using var data = new MemoryStream(chat.GetProperty("imageBase64").GetBytesFromBase64());
        var image = new JpegBitmapDecoder(data, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        byte[] pixel = new byte[1];
        gray.CopyPixels(new System.Windows.Int32Rect(64, 36, 1, 1), pixel, 1, 0);
        return pixel[0] < 128;
    }

    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Session: " + why);
    }

    internal static async Task Run()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task Until(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(10, timeout.Token);
        }

        var server = new Server();
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://companion.invalid/") };
        bool sensitive = false;
        var session = new CompanionSession(new CompanionApi(http), Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, typing) => new LocalTelemetry(typing, 3, true, false, sensitive, null));
        var capture = new Capture(Frame(224));
        var spoken = new List<CompanionSay>();
        var silent = new List<string>();
        var answers = new List<string>();
        BitmapSource? preview = null;
        session.Preview += (frame, _) => preview = frame;
        session.Spoken += spoken.Add;
        session.SilentReaction += silent.Add;
        session.ChatExchange += (_, answer, _) => answers.Add(answer);
        try
        {
            await session.Start(capture, null, 15);
            await Until(() => preview != null);
            Check(session.CanShareNow && server.Version == 2 && server.AckRequested && server.LocalRequested, "missing local v2 handshake");
            capture.Frame = Frame(48);
            await Until(() => preview == capture.Frame);
            Check(server.Observations == 0 && silent.Count == 0 && spoken.Count == 0,
                "no local model allowed an unsolicited cloud call");
            server.AllowSay.SetResult();
            await Until(() => spoken.Count > 0);
            Check(server.Heartbeats >= 1 && spoken is [{ Id: "n1", Text: "hello" }], "heartbeat delivery");

            session.PinTalkFrame();
            capture.Frame = Frame(224);
            await Until(() => preview == capture.Frame);
            Check(await session.Ask("pinned", useTalkFrame: true) && Dark(server.Chats[0]), "lost pinned frame");
            Check(!server.Chats[0].TryGetProperty("feedback", out _), "unnegotiated display feedback");
            Check(await session.Ask("next", useTalkFrame: true) && !Dark(server.Chats[1]), "reused pin");
            Check(answers is ["ok", "ok"], "missing answers");
            session.PinTalkFrame();
            var pending = session.Ask("hold");
            await Until(() => server.Chats.Count == 3);
            session.SetPrivacyPaused(true);
            Check(!await pending.WaitAsync(timeout.Token) && answers.Count == 2, "paused chat delivered");
            Check(!session.CanShareNow && preview == null && !capture.Disposed, "pause did not clear preview");
            Check(!await session.Ask("blocked", useTalkFrame: true) && server.Chats.Count == 3, "paused PTT sent");
            Check(await session.Ask("text") && !server.Chats[3].TryGetProperty("imageBase64", out _), "paused image sent");

            capture.Frame = Frame(48);
            session.SetPrivacyPaused(false);
            await Until(() => preview == capture.Frame);
            Check(await session.Ask("after pause", useTalkFrame: true) && Dark(server.Chats[4]), "old pin survived pause");
            session.PinTalkFrame();
            sensitive = true;
            Check(!session.CheckTalkPrivacy() && !await session.Ask("sensitive", useTalkFrame: true) &&
                  server.Chats.Count == 5, "sensitive frame sent");
            session.Stop("test", remember: false, pending: false);
            await Until(() => server.Remember.Count == 1);
            Check(!session.Active && capture.Disposed && !server.Remember[0] &&
                !server.Stops[0].GetProperty("pending").GetBoolean(), "stop did not revoke or forgot opt-out");

            sensitive = false;
            var next = new Capture(Frame(224));
            await session.Start(next, null, 15);
            await Until(() => preview != null);
            var key = session.SessionKey;
            var rejected = new Capture(Frame(120));
            Check(!session.SwitchSource(null, rejected, resume: true) && rejected.Disposed && !next.Disposed,
                "unpaused switch replaced the live source");

            // Finish the old source's pending read after the new one has been selected.
            var late = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            next.Deferred = late.Task;
            await Until(() => next.Deferred == null);
            session.PinTalkFrame();
            Check(session.MarkFrame(new System.Windows.Point(.5, .5)) != null, "missing original marker");
            session.SetPrivacyPaused(true);
            var paused = new Capture(Frame(160));
            Check(session.SwitchSource(null, paused, resume: false) && session.SessionKey == key &&
                  next.Disposed && session.PrivacyPaused && !session.CanShareNow && preview == null,
                "switch failed to preserve pause or revoke the old preview");
            var replacement = new Capture(Frame(48));
            Check(session.SwitchSource(null, replacement, resume: true) && session.SessionKey == key &&
                  paused.Disposed && session.CanShareNow && preview == null, "switch did not resume in place");
            bool stalePreview = false;
            session.Preview += (frame, _) => stalePreview |= frame == next.Frame;
            next.Revoke();
            paused.Revoke();
            late.SetResult(next.Frame);
            await Until(() => preview == replacement.Frame || !session.Active);
            Check(session.CanShareNow && !stalePreview && !await session.Ask("old marker", useMarker: true),
                "old callback, frame or marker survived the switch");
            var closing = session.Ask("hold", useTalkFrame: true);
            await Until(() => server.Chats.Count == 6);
            Check(Dark(server.Chats[^1]), "old pinned image sent after switching");
            replacement.Revoke();
            Check(!session.CanShareNow, "closed capture still authorized");
            Check(!await closing.WaitAsync(timeout.Token) && answers.Count == 4, "late answer after revocation");
            await Until(() => server.Remember.Count == 2);
            Check(replacement.Disposed && session.SessionKey == null && preview == null && !server.Remember[1], "grant not released or saved");
            server.FlagSensitive = true;
            session.SetLocalVision(() => new Worker());
            var flagged = new Capture(Frame(50));
            await session.Start(flagged, null, 15);
            await Until(() => preview != null);
            flagged.Frame = Frame(230);
            await Until(() => session.ServerState == "paused");
            Check(server.Observations == 1 && server.ValidJpeg && !session.CanShareNow && preview == null &&
                session.MarkFrame(new System.Windows.Point(.5,.5)) == null,
                "sensitive observation did not block frames immediately");
            Check(!await session.Ask("blocked", useTalkFrame: true), "sensitive observation allowed voice");
            Check(await session.Ask("text") && !server.Chats[^1].TryGetProperty("imageBase64", out _),
                "model-sensitive pause leaked a frame");
            session.Stop("discard", pending: false);
            await session.StopCompletion;
            Check(!server.Stops[^1].TryGetProperty("observations", out _) && !server.Stops[^1].GetProperty("pending").GetBoolean(),
                "explicit discard shipped local text");
            var legacy = new Worker(_ => new("win", "private", true));
            session.SetLocalVision(() => legacy);
            await session.Start(new Capture(Frame(90)), null, 15);
            await Until(() => session.LocalVisionStatus == "隐私保护中");
            Check(session.CanShareNow && !session.PrivacyPaused && preview != null && !legacy.Disposed &&
                server.Observations == 1, "legacy sensitive result leaked or revoked the grant");
        }
        finally { session.Stop("cleanup", remember: false); }

        // Reuse the same note id across grants. Never leak pending closures
        // or successful display from one sharing session into another.
        var tracked = new Server { AckSupported = true };
        tracked.AllowSay.SetResult();
        using var live = new HttpClient(tracked) { BaseAddress = new Uri("https://companion.invalid/") };
        var panel = new CompanionSession(new CompanionApi(live), Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, _) => new LocalTelemetry(false, 1, true, true, false, null));
        int presentations = 0, notifications = 0;
        string? status = null, summary = null;
        panel.Status += text => status = text;
        panel.Activity += text => summary = text;
        panel.Spoken += _ => notifications++;
        panel.PresentSay = _ => ++presentations == 1;
        try
        {
            await panel.Start(new Capture(Frame(80)), null, 15);
            await Until(() => presentations == 1);
            Check(await panel.Ask("seen"), "chat when line shown");
            var batch = tracked.Chats[0].GetProperty("feedback");
            Check(batch.GetArrayLength() == 1 && batch[0].GetProperty("action").GetString() == "shown",
                "question did not include shown confirmation");
            panel.RecordFeedback("n1", "replied", 1000);
            panel.Stop("test", showSummary: true, remember: true);
            await panel.StopCompletion;
            await Until(() => tracked.Stops.Count == 1);
            batch = tracked.Stops[0].GetProperty("feedback");
            Check(tracked.Remember[0] && !tracked.Stops[0].GetProperty("pending").GetBoolean() && summary == "test summary" &&
                status!.Contains("已记下") && batch.GetArrayLength() == 1 && batch[0].GetProperty("action").GetString() == "replied",
                "stop missed feedback or replayed confirmed chat batch");
            await panel.Start(new Capture(Frame(80)), null, 15);
            await Until(() => presentations == 2);
            panel.Stop("test", showSummary: true, remember: false, pending: false);
            await panel.StopCompletion;
            await Until(() => tracked.Stops.Count == 2);
            batch = tracked.Stops[1].GetProperty("feedback");
            Check(!tracked.Remember[1] && status!.Contains("已丢弃") && notifications == 0 && batch.GetArrayLength() == 1 &&
                batch[0].GetProperty("action").GetString() == "suppressed",
                "suppressed bubble was treated as a visible reply");
            foreach (string reason in new[] { "expired", "disconnected", "closed" })
            {
                await panel.Start(new Capture(Frame(80)), null, 15);
                panel.Stop("stopped", pendingReason: reason);
                await panel.StopCompletion;
                Check(status!.Contains("7 天") && tracked.Stops[^1].GetProperty("pending").GetBoolean() &&
                    tracked.Stops[^1].GetProperty("reason").GetString() == reason, "missing review inbox result");
            }
            tracked.RefuseStop = true;
            await panel.Start(new Capture(Frame(80)), null, 15);
            panel.Stop("stopped", showSummary: true, remember: true);
            await panel.StopCompletion;
            Check(status!.Contains("未收到"), "lost stop receipt claimed success");
        }
        finally { panel.Stop("cleanup"); }

        await AutomaticPrivacy();
    }

    // Deliberately deliver a classification after the owner asks, then a
    // restrictive result while an explicit HTTP question is awaiting a reply.
    static async Task AutomaticPrivacy()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        async Task Until(Func<bool> done)
        {
            while (!done()) await Task.Delay(10, timeout.Token);
        }
        var server = new Server();
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://companion.invalid/") };
        var session = new CompanionSession(new CompanionApi(http), Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, typing) => new LocalTelemetry(typing, 0, true, false, false, null));
        var first = new TaskCompletionSource<LocalObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var block = new TaskCompletionSource<LocalObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool safe = false;
        var worker = new Worker(n => n switch
        {
            1 => first.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult(),
            2 => new("win", "PRIVATE_SKIP", true, "skip"),
            3 => block.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult(),
            _ when !Volatile.Read(ref safe) => new("win", "PRIVATE_BLOCK", true, "block"),
            _ => new("win", "visible")
        });
        var capture = new Capture(Frame(48));
        BitmapSource? preview = null;
        int interruptions = 0;
        session.Preview += (frame, _) => preview = frame;
        session.Spoken += _ => interruptions++;
        session.SilentReaction += _ => interruptions++;
        session.SetLocalVision(() => worker);
        try
        {
            await session.Start(capture, null, 15);
            var grant = session.SessionKey;
            await Until(() => worker.Calls == 1);
            Check(await session.Ask("manual", detail: true).WaitAsync(TimeSpan.FromSeconds(2)) &&
                Dark(server.Chats[^1]), "explicit question waited for the model or lost its frame");
            session.PinTalkFrame();
            capture.Frame = Frame(210);
            await Until(() => preview == capture.Frame);
            Check(await session.Ask("voice", useTalkFrame: true).WaitAsync(TimeSpan.FromSeconds(2)) &&
                Dark(server.Chats[^1]), "pin was replaced while inference was pending");
            first.SetResult(new("win", "PRIVATE_LATE"));

            await Until(() => session.LocalVisionStatus == "跳过私密画面");
            Check(session.CanShareNow && !session.PrivacyPaused && session.SessionKey == grant && !worker.Disposed &&
                preview == capture.Frame, "skip paused sharing, discarded preview or unloaded the worker");
            server.AllowSay.SetResult();
            Check(await session.Ask("刚才赢了吗？") && !Dark(server.Chats[^1]), "skip blocked a manual screenshot");
            capture.Frame = Frame(82);
            await Until(() => worker.Calls == 3);
            session.PinTalkFrame();
            var manual = session.Ask("wait-for-private-result", useTalkFrame: true);
            await Until(() => server.Chats.Count == 4);
            block.SetResult(new("win", "PRIVATE_BLOCK", true, "block"));
            await Until(() => session.LocalVisionStatus == "隐私保护中");
            Check(!manual.IsCompleted && session.CanShareNow && !session.PrivacyPaused && session.SessionKey == grant &&
                preview == capture.Frame && !worker.Disposed, "local protection revoked a manual request or the grant");
            server.AllowManual.SetResult();
            Check(await manual.WaitAsync(timeout.Token) && Dark(server.Chats[^1]), "late block cancelled manual speech");
            session.PinTalkFrame();
            Check(await session.Ask("voice during protection", useTalkFrame: true) && Dark(server.Chats[^1]),
                "block prevented a new voice question");
            var marker = session.MarkFrame(new System.Windows.Point(.5, .5));
            Check(marker != null && await session.Ask("刚才这里呢？", useMarker: true) &&
                marker.AsSpan().SequenceEqual(server.Chats[^1].GetProperty("imageBase64").GetBytesFromBase64()),
                "block prevented or substituted the marked image");
            // The first offer was already in flight. A second, distinct offer
            // starts during protection and must be suppressed as well.
            await Until(() => server.Beats.Count >= 2);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(server.Observations == 0 && interruptions == 0 &&
                server.Beats.TrueForAll(x => !x.TryGetProperty("observations", out _)) &&
                server.Chats.TrueForAll(x => !x.TryGetProperty("observations", out _) &&
                    !x.TryGetProperty("historyImageBase64", out _)),
                "private or interrupted observation leaked via speech, reaction, history, chat or heartbeat");

            Volatile.Write(ref safe, true);
            capture.Frame = Frame(228);
            await Until(() => server.Observations > 0);
            Check(server.Observations == 1 && worker.Loads == 1 &&
                CompanionFrames.Encode(capture.Frame).AsSpan().SequenceEqual(
                    server.LastObservation.GetProperty("imageBase64").GetBytesFromBase64()) &&
                !worker.Disposed && session.LocalVisionStatus == "观察中" && session.SessionKey == grant,
                "safe frame did not resume automatic observation in place");
            session.Stop("save", remember: true);
            await session.StopCompletion;
            foreach (var payload in new[] { server.LastObservation, server.Stops[^1] })
            {
                string text = payload.GetProperty("observations").GetString()!;
                Check(text.Contains("visible") && !text.Contains("PRIVATE_"), "unsafe observation in upload or summary");
            }
        }
        finally
        {
            first.TrySetCanceled();
            block.TrySetCanceled();
            server.AllowManual.TrySetResult();
            session.Stop("cleanup");
        }
    }
}
