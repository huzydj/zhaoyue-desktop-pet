using System;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// Explicit live smoke tests only. Synthetic image, no capture source or persistent summary.
internal static class LiveEventChecks
{
    static BitmapSource Card(int round, int tick)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            void Center(string text, double y, int size, Brush color)
            {
                var line = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size, color, 1);
                dc.DrawText(line, new Point((960 - line.Width) / 2, y));
            }
            bool won = round == 4;
            dc.DrawRectangle(Brushes.MidnightBlue, null, new Rect(0, 0, 960, 540));
            Center("霜塔试炼   ·   守门巨像", 42, 29, Brushes.LightSkyBlue);
            if (tick == 0)
            {
                Center(won ? "挑战成功" : "挑战失败", 165, 79, won ? Brushes.Gold : Brushes.Salmon);
                Center($"战斗用时  0{round % 2 + 1}:{14 + round * 7}", 280, 29, Brushes.WhiteSmoke);
                Center(won ? "领取奖励      返回营地" : "全队阵亡       再次挑战", 408, 34, Brushes.White);
            }
            else
            {
                dc.DrawEllipse(Brushes.LightSteelBlue, null, new Point(420 + tick * 38, 253), 78, 78);
                Center("营地   ·   恢复中", 381, 27, Brushes.White);
                dc.DrawRectangle(Brushes.MediumSeaGreen, null, new Rect(265, 448, 105 * tick, 12));
            }
        }
        var frame = new RenderTargetBitmap(960, 540, 96, 96, PixelFormats.Pbgra32);
        frame.Render(drawing);
        frame.Freeze();
        return frame;
    }

    static byte[] Story(int round)
    {
        var frames = new CompanionFrames();
        var key = Card(round, 0);
        frames.Add(TimeSpan.Zero, key);
        for (int i = 1; i <= 4; i++) frames.Add(TimeSpan.FromMilliseconds(900 * i), Card(round, i));
        if (frames.Version != 5 || !frames.KeepEvent(TimeSpan.Zero, 1, key, round == 4 ? "win" : "loss"))
            throw new InvalidOperationException("Expected the outcome to have rolled out of the live four slots.");
        return frames.Story(TimeSpan.FromSeconds(4)) ?? throw new InvalidOperationException("No storyboard");
    }

    // Use a disposable local test gateway only. Never inherit the desktop
    // app's connection, SSH forwarding settings, credentials, or live share.
    static HttpClient TestClient()
    {
        if (Environment.GetEnvironmentVariable("ZHAOYUE_TEST_COMPANION_ISOLATED") != "1")
            throw new InvalidOperationException("Only for a disposable local test gateway. Set ZHAOYUE_TEST_COMPANION_ISOLATED=1 to opt in.");
        if (!int.TryParse(Environment.GetEnvironmentVariable("ZHAOYUE_TEST_COMPANION_PORT"),
                NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
            throw new InvalidOperationException("Set ZHAOYUE_TEST_COMPANION_PORT to the isolated test port.");
        string? secret = Environment.GetEnvironmentVariable("ZHAOYUE_TEST_COMPANION_TOKEN");
        if (secret is not { Length: >= 24 } || secret.Contains('\n') || secret.Contains('\r'))
            throw new InvalidOperationException("Set ZHAOYUE_TEST_COMPANION_TOKEN to a dedicated test token.");
        var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return http;
    }

    internal static async Task Run(bool probe, bool voice = false)
    {
        using var http = TestClient();
        var api = new CompanionApi(http);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        using (var health = JsonDocument.Parse(await http.GetStringAsync("v1/health", token)))
        {
            if (health.RootElement.GetProperty("companion").GetProperty("active").ValueKind != JsonValueKind.False)
                throw new InvalidOperationException("The isolated test gateway must have no active share.");
        }
        var start = await api.Start(voice ? "只测试合成画面和数字语音，不使用工具。" : "陪我打几局合成游戏试炼，只聊本次游戏。", 15, "normal", token);
        if (start?.Id is not { } id || !CompanionApi.ValidId(id)) throw new InvalidOperationException("No test grant");
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Heartbeat()
        {
            CompanionFeedback[]? feedback = null;
            while (!lease.IsCancellationRequested)
            {
                var status = await api.Heartbeat(id, new(false, 0, true, true, false, 0, feedback), lease.Token);
                feedback = null;
                if (status?.Say?.Id is { } noteId)
                {
                    feedback = [new(noteId, "suppressed", 0)];
                }
                await Task.Delay(3000, lease.Token);
            }
        }
        var heartbeat = Heartbeat();
        try
        {
            if (voice)
            {
                if (!start.Voice) throw new InvalidOperationException("No speech support");
                string code = Random.Shared.Next(10000, 100000).ToString(CultureInfo.InvariantCulture);
                string request = $"这是合成语音测试。请只回复「测试码是{code}」，保留阿拉伯数字，不调用工具。";
                var reply = await api.Chat(id, request, CompanionFrames.EncodeLocal(Card(1, 1)), false, token);
                string spoken = reply?.Answer ?? reply?.Text ?? "";
                if (reply?.VoiceId == null || !spoken.Contains(code) || spoken.Length > 50)
                    throw new InvalidOperationException("Missing code or voice grant");
                var pcm = await api.Voice(id, reply.VoiceId, 0, token);
                int peak = 0;
                for (int i = 0; i + 1 < pcm.Length; i += 2)
                    peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(pcm, i)));
                if (peak < 100 || pcm.Length < 12000) throw new InvalidOperationException("Empty speech");
                Console.WriteLine($"PASS synthetic voice response. Received {pcm.Length} bytes, peak {peak}.");
                return;
            }
            for (int round = 1; round <= (probe ? 1 : 4); round++)
            {
                if (heartbeat.IsCompleted) await heartbeat;
                var jpeg = Story(round);
                var watch = Stopwatch.StartNew();
                var obs = await api.Observe(id, jpeg, null, token, 0, round);
                Console.WriteLine($"Round {round}: {jpeg.Length} B / {watch.ElapsedMilliseconds} ms");
                if (obs?.State != "active" || obs.Sensitive) throw new InvalidOperationException("Inactive observation");
                if (!probe && round < 4 && watch.ElapsedMilliseconds < 8000)
                    await Task.Delay(TimeSpan.FromMilliseconds(8000 - watch.ElapsedMilliseconds), token);
            }
            string question = probe ? "刚刚闪过去的那一幕，挑战结果是什么？只说游戏结果。"
                : "刚才那几局打得怎么样？之前输了几次，最后结果呢？像刚才陪我玩的感觉那样说一句就好。";
            var timer = Stopwatch.StartNew();
            var answer = await api.Chat(id, question, null, false, token);
            if (string.IsNullOrWhiteSpace(answer?.Answer)) throw new InvalidOperationException("Empty reply");
            Console.WriteLine($"Text-only follow-up ({timer.ElapsedMilliseconds} ms).");
        }
        catch (CompanionRequestFailure error)
        {
            Console.WriteLine($"Bridge response: {error.StatusCode} {error.Code}");
            throw;
        }
        finally
        {
            lease.Cancel();
            try { await heartbeat; } catch (OperationCanceledException) { }
            finally
            {
                var stopped = await api.Stop(id, remember: false);
                if (stopped?.Summary != null) throw new InvalidOperationException("Unexpected summary");
                Console.WriteLine("Stopped without summary.");
            }
        }
    }
}
