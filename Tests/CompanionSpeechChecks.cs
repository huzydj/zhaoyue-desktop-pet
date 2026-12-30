using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

// No audio device, desktop capture, real credentials or network.
internal static class CompanionSpeechChecks
{
    sealed class Capture : IWindowCapture
    {
        public event Action? Closed { add { } remove { } }
        public Task Refresh(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
        public Task<BitmapSource?> Next(CancellationToken token)
        {
            var frame = BitmapSource.Create(32, 24, 96, 96, PixelFormats.Gray8, null,
                Enumerable.Repeat((byte)115, 32 * 24).ToArray(), 32);
            frame.Freeze();
            return Task.FromResult<BitmapSource?>(frame);
        }
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Shared speech: " + reason);
    }

    sealed class Server : HttpMessageHandler
    {
        internal bool Support = true, Advertised, BadAudio, Background;
        internal string? Offer;
        internal int Chats, Heartbeats;
        internal readonly List<(string?, int)> Requests = [];
        internal TaskCompletionSource? Hold;
        internal CancellationToken VoiceToken;
        internal bool ExtraFields;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/companion/test/observe") return Reply(new { emote = "cheer" });
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            switch (path)
            {
                case "/v1/companion/start":
                    Advertised = body.GetProperty("voice").GetBoolean();
                    return Reply(new { id = "test", deliveryVersion = 2, displayAck = true, voice = Support });
                case "/v1/companion/test/heartbeat":
                    Heartbeats++;
                    return Reply(new { state = Background ? "paused" : "active",
                        say = Offer == null ? null : new { id = Offer, text = "hello", ttlMs = 7000 } });
                case "/v1/companion/test/chat":
                    await Task.Yield(); // The real bridge responds on a later dispatcher turn.
                    return Reply(new { answer = "visible answer", voiceId = $"reply{++Chats}" });
                case "/v1/companion/test/voice":
                    ExtraFields |= request.Method != HttpMethod.Post || body.EnumerateObject().Count() != 2;
                    Requests.Add((body.GetProperty("voiceId").GetString(), body.GetProperty("sourceEpoch").GetInt32()));
                    VoiceToken = token;
                    if (Hold is { } hold) await hold.Task.WaitAsync(token);
                    var content = new ByteArrayContent([23, 0, 12, 0]);
                    content.Headers.ContentType = new MediaTypeHeaderValue(BadAudio ? "text/plain" : "audio/pcm");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                case "/v1/companion/test/stop": return Reply(new { });
                default: throw new InvalidOperationException("Unexpected route " + path);
            }
        }
    }

    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        async Task Until(Func<bool> ok)
        {
            while (!ok()) await Task.Delay(10, deadline.Token);
        }

        var server = new Server();
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://companion.invalid/") };
        bool enabled = true, recording = false, visible = true, sensitive = false;
        var session = new CompanionSession(new CompanionApi(http), Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, typing) => new LocalTelemetry(typing, 0, !server.Background, false, sensitive, null));
        int played = 0, displayed = 0, failures = 0;
        CancellationToken playing = default;
        bool holdPlay = false, validOutput = true;
        session.PresentSay = _ => { displayed++; return visible; };
        session.SpeechEnabled = () => enabled && !recording;
        session.PlaySpeech = async (bytes, ct) =>
        {
            validOutput &= !recording && !session.Asking && session.CanShareNow && bytes is [23, 0, 12, 0];
            playing = ct;
            played++;
            if (holdPlay) await Task.Delay(Timeout.Infinite, ct);
        };
        session.SpeechFailed += () => failures++;
        async Task Start()
        {
            int before = server.Heartbeats;
            await session.Start(new Capture(), null, 15, shareScreen: true);
            await Until(() => server.Heartbeats > before);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }

        try
        {
            server.Offer = "say-1";
            holdPlay = true;
            await Start();
            await Until(() => played == 1);
            Check(server.Advertised && displayed == 1 && server.Requests is [("say-1", 0)], "displayed line not spoken");
            session.RecordFeedback(server.Offer, "dismissed", 50);
            Check(playing.IsCancellationRequested, "dismissed voice still playing");
            session.Stop("reset");

            visible = false;
            holdPlay = false;
            await Start();
            Check(displayed == 2 && server.Requests.Count == 1, "suppressed line spoken");
            session.Stop("reset");

            server.Offer = null;
            server.Background = true; // Focusing the question box can take focus away from a shared game.
            await Start();
            session.PinTalkFrame();
            recording = true;
            var talkFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await TalkRequest.Send(500, () => Task.FromResult("question"),
                    () => session.Ready, text => session.Ask(text, useTalkFrame: true, talkFinished: talkFinished.Task),
                    _ => { }, deadline.Token);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(server.Requests.Count == 1, "voice started before push-to-talk cleanup");
            }
            finally { recording = false; talkFinished.SetResult(); }
            await Until(() => played == 2);
            Check(server.Requests[^1] == ("reply1", 0) && validOutput, "answer lost during push-to-talk cleanup");
            enabled = false;
            Check(await session.Ask("disabled"), "disabled speech blocked text");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(server.Requests.Count == 2, "auto speech ignored setting");
            enabled = true;
            server.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Check(await session.Ask("delayed"), "speech blocked text answer");
            await Until(() => server.Requests.Count == 3);
            var old = server.VoiceToken;
            server.Hold = null;
            Check(await session.Ask("newer"), "newer question blocked");
            await Until(() => played == 3);
            Check(old.IsCancellationRequested && server.Requests[^1] == ("reply4", 0), "late voice after new question");
            // Request a stop after the text arrives, before the audio is scheduled.
            void StopAtAnswer(string q, string _, string? __) => session.StopSpeech();
            session.ChatExchange += StopAtAnswer;
            Check(await session.Ask("stop"), "manual stop setup failed");
            session.ChatExchange -= StopAtAnswer;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(played == 3 && server.Requests.Count == 4, "manual stop resurrected voice");
            holdPlay = true;
            Check(await session.Ask("pause"), "privacy setup failed");
            await Until(() => played == 4);
            session.SetPrivacyPaused(true);
            Check(playing.IsCancellationRequested, "privacy pause did not stop output");
            Check(await session.Ask("private text"), "paused chat blocked");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(played == 4 && server.Requests.Count == 5, "privacy pause synthesized speech");
            Check(session.SwitchSource(null, new Capture(), resume: true), "source switch failed");
            holdPlay = false;
            server.BadAudio = true;
            Check(await session.Ask("bad clip"), "bad audio affected text");
            await Until(() => failures == 1);
            Check(played == 4 && server.Requests[^1].Item2 > 0 && !server.ExtraFields, "invalid media or epoch");
            server.BadAudio = false;
            server.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Check(await session.Ask("sensitive"), "sensitivity setup failed");
            await Until(() => server.Requests.Count == 7);
            sensitive = true;
            Check(!session.CheckTalkPrivacy() && server.VoiceToken.IsCancellationRequested, "sensitive transfer survived");
            session.Stop("reset");
            server.Hold = null;
            sensitive = false;
            server.Support = false;
            await Start();
            Check(await session.Ask("old server"), "legacy chat failed");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(server.Requests.Count == 7 && failures == 1, "unexpected voice request or error");
            session.Stop("reset");

            server.Support = true;
            server.Background = false;
            await Start();
            holdPlay = true;
            Check(await session.Ask("mute"), "snooze setup failed");
            await Until(() => played == 5);
            session.Snooze(30);
            Check(playing.IsCancellationRequested, "snooze did not stop playback");
            Check(await session.Ask("quiet"), "snooze suppressed text");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(server.Requests.Count == 8 && validOutput, "snoozed answer played");
        }
        finally { session.Stop("test complete", remember: false); }
    }
}
