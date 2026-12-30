using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class EventSessionChecks
{
    // Tick 2 is the only settlement. Newer captures must not displace its
    // approved single image or cause another automatic upload.
    sealed class Capture : IWindowCapture
    {
        internal int Tick = -1;
        public event Action? Closed { add { } remove { } }
        public Task Refresh(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
        public async Task<BitmapSource?> Next(CancellationToken token)
        {
            // Leave a margin over the 900ms sampling gate despite timer rounding.
            await Task.Delay(35, token);
            int shade = ++Tick switch { 0 => 48, 1 => 80, 2 => 224, _ => 120 + Tick % 3 * 28 };
            var pixels = new byte[128 * 72 * 3];
            Array.Fill(pixels, (byte)shade);
            var frame = BitmapSource.Create(128, 72, 96, 96, PixelFormats.Bgr24, null, pixels, 128 * 3);
            frame.Freeze();
            return frame;
        }
    }

    static int Shade(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg);
        var image = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        var pixel = new byte[3];
        var center = new Int32Rect(64, 36, 1, 1);
        rgb.CopyPixels(center, pixel, 3, 0);
        return pixel[0];
    }

    sealed class Worker(bool hold) : ILocalVisionWorker
    {
        internal readonly TaskCompletionSource Detected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Classify(byte[] jpeg)
        {
            int shade = Shade(jpeg);
            if (shade < 100) return "battle";
            if (shade < 200) return "quiet";
            Detected.TrySetResult();
            if (hold && !Resume.Task.Wait(TimeSpan.FromSeconds(6))) throw new TimeoutException();
            return "win";
        }
        public void Dispose() => Resume.TrySetResult();
    }

    sealed record Observation(long At, string? Epoch, string? Round, byte[] Image, string? Observations);

    sealed class Server : HttpMessageHandler
    {
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal readonly List<Observation> Seen = [];
        internal readonly List<byte[]> Chats = [];
        internal readonly List<JsonElement> Heartbeats = [], Questions = [], Stops = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string? Header(string key) => request.Headers.TryGetValues(key, out var values) ? values.Single() : null;
            static HttpResponseMessage Reply(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/v1/companion/start":
                    return Reply(new { id = "events", state = "active", deliveryVersion = 2 });
                case "/v1/companion/events/heartbeat":
                    Heartbeats.Add(await request.Content!.ReadFromJsonAsync<JsonElement>(token));
                    return Reply(new { state = "active", observeHint = new { paused = false, minIntervalMs = 8000 } });
                case "/v1/companion/events/observe":
                    var obs = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                    Seen.Add(new(Clock.ElapsedMilliseconds, Header("X-Source-Epoch"), Header("X-Game-Round"),
                        obs.GetProperty("imageBase64").GetBytesFromBase64(), obs.GetProperty("observations").GetString()));
                    return Reply(new { state = "active", activity = "game" });
                case "/v1/companion/events/chat":
                    var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                    Questions.Add(body);
                    if (body.TryGetProperty("imageBase64", out var frame)) Chats.Add(frame.GetBytesFromBase64());
                    return Reply(new { answer = "ok" });
                case "/v1/companion/events/stop":
                    var stop = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                    Stops.Add(stop);
                    return Reply(new { pending = stop.GetProperty("pending").GetBoolean(), remembered = false });
                default:
                    throw new InvalidOperationException("Unexpected event replay request");
            }
        }
    }

    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Event session: " + why);
    }

    internal static Task Run() => Task.WhenAll(Replay(false), Replay(true));

    static async Task Replay(bool interrupt)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new Server();
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://companion.invalid/") };
        var session = new CompanionSession(new CompanionApi(http), Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, typing) => new LocalTelemetry(typing, 0, true, true, false, null));
        var capture = new Capture();
        var worker = new Worker(interrupt);
        // Next() can finish a dispatcher turn before the session adds that image to its history.
        var previewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Preview += (frame, _) =>
        {
            if (frame != null && capture.Tick >= 3) previewReady.TrySetResult();
        };
        var reactions = new List<string>();
        session.SilentReaction += reactions.Add;
        session.SetLocalVision(() => worker);
        try
        {
            await session.Start(capture, null, 15, shareScreen: true);
            await worker.Detected.Task.WaitAsync(timeout.Token);
            Check(server.Seen.Count == 0, "ordinary scene triggered an upload before settlement");
            if (interrupt)
            {
                await previewReady.Task.WaitAsync(timeout.Token);
                var samples = new double[20];
                for (int i = 0; i < samples.Length; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    Check(await session.Ask("test").WaitAsync(TimeSpan.FromSeconds(2)), "chat blocked by classification");
                    samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                Check(!worker.Resume.Task.IsCompleted, "model returned before manual questions completed");
                Check(server.Chats.Count == samples.Length, "incomplete chat sample");
                Check(server.Chats.All(image => Shade(image) is > 100 and < 200), "chat reused the settlement image");
                worker.Resume.TrySetResult();
                Array.Sort(samples);
                Console.WriteLine($"Offline chat during classification: n={samples.Length}, P95={samples[18]:F2} ms");
            }

            // The bridge suggests an 8s cadence. No timer may cause a cloud call.
            while (server.Clock.ElapsedMilliseconds < 9400) await Task.Delay(25, timeout.Token);
            Check(session.CanShareNow, "replay unexpectedly stopped");
            if (interrupt)
            {
                Check(!reactions.Contains("cheer") && server.Seen.Count == 0,
                    "late inference leaked a reaction, event or image after chat");
                return;
            }
            Check(server.Seen.Count == 1, $"expected one local trigger, got {server.Seen.Count}");
            var shot = server.Seen.Single();
            Check(shot.Epoch == "0" && int.TryParse(shot.Round, out int round) && round > 0, "missing round or epoch");
            Check(Shade(shot.Image) is >= 220 and <= 228 && shot.Observations?.Contains("胜利") == true,
                "missing classified single-frame settlement or local history");
            using var image = new MemoryStream(shot.Image);
            var decoded = new JpegBitmapDecoder(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(decoded.PixelWidth == 128 && decoded.PixelHeight == 72, "unexpected montage");
            Check(server.Heartbeats.Any(h => h.TryGetProperty("observations", out var o) && o.GetString()!.Contains("胜利")) &&
                !server.Heartbeats.Any(h => h.TryGetProperty("imageBase64", out _)), "missing text-only backup");
            Check(await session.Ask("刚才赢了吗？"), "history chat failed");
            var asked = server.Questions.Single();
            Check(asked.GetProperty("observations").GetString()!.Contains("胜利") &&
                Shade(asked.GetProperty("historyImageBase64").GetBytesFromBase64()) >= 220 &&
                Shade(asked.GetProperty("imageBase64").GetBytesFromBase64()) < 200, "wrong history/current pair");
            Check(await session.Ask("现在呢？") && !server.Questions[^1].TryGetProperty("historyImageBase64", out _),
                "history image attached without a past reference");
            var fresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Preview += (frame, _) => { if (frame != null) fresh.TrySetResult(); };
            session.SetLocalVision(null);
            await fresh.Task.WaitAsync(timeout.Token);
            Check(await session.Ask("刚才赢了吗？"), "manual chat lost after disabling observation");
            var manual = server.Questions[^1];
            Check(manual.GetProperty("sourceEpoch").GetInt32() > asked.GetProperty("sourceEpoch").GetInt32() &&
                manual.TryGetProperty("imageBase64", out _) && !manual.TryGetProperty("observations", out _) &&
                !manual.TryGetProperty("historyImageBase64", out _), "changing observation settings reused live clues");
            session.SetPrivacyPaused(true);
            Check(await session.Ask("刚才赢了吗？") && !server.Questions[^1].TryGetProperty("historyImageBase64", out _) &&
                !server.Questions[^1].TryGetProperty("observations", out _), "privacy pause leaked local data");
            session.Stop("lock", pendingReason: "locked");
            while (server.Stops.Count == 0) await Task.Delay(10, timeout.Token);
            var final = server.Stops.Single();
            Check(final.GetProperty("pending").GetBoolean() && !final.GetProperty("remember").GetBoolean() &&
                final.GetProperty("reason").GetString() == "locked" && final.GetProperty("observations").GetString()!.Contains("胜利"),
                "lock failed to preserve approved text for review");
        }
        finally
        {
            worker.Resume.TrySetResult();
            session.Stop("offline replay", remember: false);
        }
    }
}
