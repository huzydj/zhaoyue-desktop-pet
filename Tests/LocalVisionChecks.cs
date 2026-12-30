using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class LocalVisionChecks
{
    sealed class Worker(string label) : ILocalVisionWorker
    {
        internal string Label = label;
        internal string Fact = "", Privacy = "safe";
        internal bool Sensitive;
        internal volatile bool Disposed;
        internal int Calls, Loads;
        internal byte[]? Jpeg;
        internal TaskCompletionSource? HoldLoad;
        internal TaskCompletionSource<string>? Hold;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAlive { get; set; } = true;
        public void Load()
        {
            Interlocked.Increment(ref Loads);
            HoldLoad?.Task.WaitAsync(At(12)).GetAwaiter().GetResult();
        }
        public string Classify(byte[] jpeg)
        {
            Interlocked.Increment(ref Calls);
            Jpeg = jpeg;
            Started.TrySetResult();
            return Hold?.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() ?? Label;
        }
        public LocalObservation Observe(byte[] jpeg) => new(Classify(jpeg), Fact, Sensitive, Privacy);
        public void Dispose() { Disposed = true; IsAlive = false; }
    }

    sealed class Capture(BitmapSource? frame) : IWindowCapture
    {
        internal BitmapSource? Frame = frame;
        internal int Reads;
        internal TaskCompletionSource<BitmapSource?>? FirstFrame;
        public event Action? Closed;
        public Task<BitmapSource?> Next(CancellationToken token) =>
            ++Reads == 1 && FirstFrame != null ? FirstFrame.Task.WaitAsync(token) : Task.FromResult(Frame);
        public Task Refresh(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
        internal void Close() => Closed?.Invoke();
    }

    static BitmapSource Frame(byte value, int width = 100)
    {
        var bytes = new byte[width * width * 3 / 2];
        Array.Fill(bytes, value);
        var image = BitmapSource.Create(width, width / 2, 96, 96, PixelFormats.Bgr24, null, bytes, width * 3);
        image.Freeze();
        return image;
    }

    static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException("Local vision: " + message);
    }

    static TimeSpan At(int seconds) => TimeSpan.FromSeconds(seconds);

    static async Task Until(Func<bool> done, string why)
    {
        long end = Environment.TickCount64 + 6_000;
        while (!done() && Environment.TickCount64 < end) await Task.Delay(10);
        Check(done(), why);
    }

    internal static async Task Run()
    {
        Check(LocalVisionWorker.Parse("""{"id":5,"event":"loss"}""", 5) == "loss", "valid result rejected");
        Check(LocalVisionWorker.ParseObservation("""{"id":1,"event":"other","fact":"编译提示两个错误"}""", 1)
            == new LocalObservation("other", "编译提示两个错误"), "caption was lost");
        PrivacyProtocol();
        await PrivateFrames();
        Journal();
        foreach (var line in new[] { """{"id":4,"event":"loss"}""", """{"id":5,"event":"unknown"}""" })
        {
            try { LocalVisionWorker.Parse(line, 5); throw new Exception("accepted stale or invalid response"); }
            catch (InvalidDataException) { }
        }

        var frame = Frame(130, 1600);
        var history = new CompanionFrames();
        history.Add(At(0), frame);
        Check(history.Story(At(3)) != null, "first static document lost");
        int previous = history.Version;
        history.Add(At(16), frame);
        Check(previous == history.Version && history.Story(At(19), newScene: true) == null,
            "history rollover retriggered static screen");
        history.Add(At(32), Frame(220));
        Check(previous != history.Version && history.Story(At(35), newScene: true) != null &&
            history.Story(At(36), newScene: true) == null, "single new scene after idle must go to Astra once");
        var worker = new Worker("battle");
        var vision = new LocalVision(() => worker);
        Check(!vision.DeferAstra(At(0), At(0), At(5)), "cold worker blocked Astra");
        Check(await vision.Sample(At(0), 1, frame) == "focused" && vision.NewScene, "missing battle");
        using (var source = new MemoryStream(worker.Jpeg!))
        {
            var image = new JpegBitmapDecoder(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(image.PixelWidth == 960 && image.PixelHeight == 480, "oversized or distorted frame");
        }
        Check(!vision.CanSample(TimeSpan.FromMilliseconds(899), 2) &&
            vision.CanSample(TimeSpan.FromMilliseconds(900), 2) && !vision.CanSample(At(3), 1),
            "no battle rate gate or repeated static frame");
        vision.AstraSent();
        Check(await vision.Sample(At(4), 2, frame) == null && !vision.NewScene &&
            vision.DeferAstra(At(5), At(5), At(5)), "repeat not filtered");
        Check(!vision.DeferAstra(At(13), At(5), At(5)), "stale classification blocked Astra");
        await vision.Sample(At(14), 3, frame);
        Check(!vision.DeferAstra(At(15), At(5), At(5)), "repeats silenced Astra indefinitely");
        worker.Label = "win";
        Check(await vision.Sample(At(17), 4, frame) == "cheer" && !vision.DeferAstra(At(17), At(17), At(5)),
            "missed transition");
        worker.Label = "other";
        await vision.Sample(At(20), 5, frame);
        vision.AstraSent();
        Check(!vision.DeferAstra(At(21), At(21), At(5)), "unknown scene blocked Astra");
        worker.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = vision.Sample(At(24), 6, frame);
        Check(!vision.CanSample(At(44), 7), "overlapping requests");
        vision.Reset();
        worker.Hold.SetResult("loss");
        Check(await result == null && worker.Disposed && !vision.Failed, "late reaction after reset");

        var stuck = new Worker("loss") { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var broken = new LocalVision(() => stuck, TimeSpan.FromMilliseconds(150));
        await broken.Sample(At(0), 1, frame);
        stuck.Hold.SetResult("loss");
        Check(broken.Failed && stuck.Disposed && !broken.CanSample(At(60), 2) && !broken.DeferAstra(At(5), At(5), At(5)),
            "failed inference bypassed the explicit retry gate");

        await Loading();
        await Lifecycle();
        await Grants();
        if (Environment.GetEnvironmentVariable("ZHAOYUE_TEST_VISION_PIPE") == "1") await Pipe();
        if (Environment.GetEnvironmentVariable("ZHAOYUE_TEST_VISION_LIVE") == "1") await Live();
    }

    static void PrivacyProtocol()
    {
        static LocalObservation Read(string fields) =>
            LocalVisionWorker.ParseObservation("""{"id":3,"event":"win","fact":"private",""" + fields + "}", 3);

        var block = new LocalObservation("other", "", true, "block");
        Check(Read("\"sensitive\":true") == block, "legacy sensitive result was not blocked");
        Check(Read("\"privacy\":\"safe\",\"sensitive\":true") == block, "safe label bypassed sensitive flag");
        Check(Read("\"privacy\":\"safe\",\"sensitive\":false") == new LocalObservation("win", "private"),
            "safe result lost event or caption");
        foreach (string mode in new[] { "skip", "block" })
        {
            string field = $"\"privacy\":\"{mode}\"";
            var expected = new LocalObservation("other", "", true, mode);
            Check(Read(field) == expected && Read(field + ",\"sensitive\":true") == expected,
                $"{mode} retained event or fact, or lost the privacy class");
        }
        foreach (string invalid in new[] { "\"unknown\"", "\"\"", "true", "42", "null", "{}", "[]" })
        {
            try { Read("\"privacy\":" + invalid); throw new Exception($"accepted invalid privacy {invalid}"); }
            catch (InvalidDataException) { }
        }
    }

    static async Task PrivateFrames()
    {
        foreach (var (privacy, legacy) in new[] { ("skip", false), ("block", false), ("safe", true) })
        {
            // Even a custom worker returning a private event with a caption must
            // not turn it into a reaction, summary, historical JPEG or trigger.
            var worker = new Worker("win") { Fact = "private", Privacy = privacy, Sensitive = legacy };
            var vision = new LocalVision(() => worker);
            await vision.EnsureLoaded(At(0));
            Check(await vision.Sample(At(1), 1, Frame(48)) == null && !vision.NewScene &&
                vision.Context(At(6)) == "" && vision.HistoryJpeg("刚才赢了？", At(6)) == null &&
                !vision.TakeTrigger(At(6), "normal", 1) && vision.TriggerJpeg == null,
                $"{privacy}/{legacy} released an automatic observation");
            Check(vision.Loaded && !worker.Disposed && vision.CanSample(At(30), 2),
                "local privacy unloaded or permanently paused the model");
            worker.Privacy = "safe";
            worker.Sensitive = false;
            worker.Fact = "visible";
            Check(await vision.Sample(At(30), 2, Frame(204)) == "cheer" &&
                vision.TakeTrigger(At(31), "normal", 2) && vision.Context(At(31)).Contains("visible") &&
                !vision.Context(At(31)).Contains("private") && worker.Loads == 1, "safe scene failed to resume");
            worker.Privacy = privacy;
            worker.Sensitive = legacy;
            worker.Fact = "private";
            await vision.Sample(At(34), 3, Frame(48));
            Check(vision.HistoryJpeg("刚才赢了？", At(40)) == null && vision.TriggerJpeg == null &&
                !vision.Context(At(40)).Contains("private"), "protection retained a keyframe or private caption");
            vision.Reset();
        }

        var late = new Worker("win") { Fact = "late", Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var interrupted = new LocalVision(() => late);
        var result = interrupted.Sample(At(0), 1, Frame(70));
        await late.Started.Task.WaitAsync(At(3));
        interrupted.Interrupt();
        late.Hold.SetResult("win");
        Check(await result == null && interrupted.Context(At(4)) == "" &&
            interrupted.HistoryJpeg("刚才？", At(4)) == null && !interrupted.TakeTrigger(At(4), "normal", 1),
            "interrupted result escaped via context, history or automatic observation");
        interrupted.Reset();
    }

    static void Journal()
    {
        var journal = new ObservationJournal();
        var frame = Frame(128, 1600);
        var jpeg = CompanionFrames.EncodeLocal(frame);
        void Record(int time, string kind, string text, string? key = null) =>
            journal.Record(At(time), new(kind, text), jpeg, frame, key);
        Record(0, "win", "用时02:31", "win");
        Check(journal.TakeTrigger(At(1), "normal") && journal.TriggerKind == "win" &&
            journal.TriggerJpeg?.Length > 0, "important event did not trigger");
        using (var buf = new MemoryStream(journal.TriggerJpeg!))
            Check(new JpegBitmapDecoder(buf, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].PixelWidth
                == 1600, "proactive trigger did not preserve full resolution");
        Check(journal.HistoryJpeg("现在呢？", At(5)) == null &&
            journal.HistoryJpeg("刚才赢了用了多久？", At(5)) == jpeg, "history sent or suppressed incorrectly");
        Record(5, "win", "用时02:31", "win");
        Check(!journal.TakeTrigger(At(6), "normal"), "same event triggered twice");
        Record(15, "reward", "金币300", "reward");
        Check(!journal.TakeTrigger(At(16), "normal") && !journal.TakeTrigger(At(122), "normal"),
            "cooldown or event expiration failure");
        Record(135, "other", "编辑文档");
        Record(300, "other", "运行程序");
        var text = journal.Context(At(300));
        Check(text.Contains("用时02:31") && text.Contains("编辑文档") && text.Contains("运行程序")
            && text.IndexOf("用时02:31") == text.LastIndexOf("用时02:31"), "history tiers or deduplication failed");
        for (int i = 301; i < 2400; i++) Record(i, "other", "软件状态" + i);
        text = journal.Context(At(2400));
        Check(text.Length <= 2000 && text.Contains("用时02:31") && text.Contains("软件状态2399")
            && !text.Contains("编辑文档") && journal.HistoryJpeg("刚才赢了？", At(2400)) == null,
            "history did not expire, preserve highlights or fit the limit");
        journal.ClearImages();
        Check(journal.HistoryJpeg("刚才呢？", At(2400)) == null && journal.Context(At(2400)) == text
            && !journal.TakeTrigger(At(2401), "normal"), "image clear retained data or erased authorized text");
        journal.Clear();
        Check(journal.Context(At(2400)) == "", "reset retained prior grant");
        Record(3700, "other", "编译失败，有两个错误");
        Check(journal.TakeTrigger(At(3701), "normal") && journal.TriggerKind == "error" &&
            journal.Context(At(3701)).Contains("[01:01:40]"), "software error or hour timestamp");
        Record(3705, "other", "编译失败，显示两个错误");
        Check(!journal.TakeTrigger(At(3706), "normal") &&
            journal.HistoryJpeg("刚才的错误，不要发图", At(3706)) == null, "error repeated or opt out ignored");
        Record(3900, "other", "编译成功");
        Check(journal.TakeTrigger(At(3901), "normal") && journal.TriggerKind == "complete", "task completion missed");
        journal.Clear();
        journal.Record(At(0), new("other", "静态页面"), jpeg, frame, null, 1);
        Check(!journal.TakeTrigger(At(0), "normal", 1) && journal.TakeTrigger(At(600), "normal", 1)
            && !journal.TakeTrigger(At(1201), "normal", 1), "static page did not receive exactly one ambient slot");
        journal.Clear();
        journal.Record(At(0), new("other", "旧画面"), jpeg, frame, null, 1);
        Check(!journal.TakeTrigger(At(0), "normal", 1) && !journal.TakeTrigger(At(600), "normal", 2),
            "stale frame from another version triggered");
        foreach (var (mode, min, max) in new[] { ("quiet", 900, 1800), ("normal", 300, 600), ("chatty", 120, 300) })
        {
            journal.Clear();
            Record(0, "quiet", "散步");
            Check(!journal.TakeTrigger(At(0), mode), "ambient trigger too soon");
            Record(min - 1, "quiet", "停下");
            Check(!journal.TakeTrigger(At(min - 1), mode), "ambient minimum ignored");
            Record(max, "quiet", "回城");
            Check(journal.TakeTrigger(At(max), mode) && journal.TriggerKind == "ambient"
                && !journal.TakeTrigger(At(2 * max), mode), "ambient deadline or static suppression");
        }
    }

    static async Task Loading()
    {
        var slow = new Worker("loss") { HoldLoad = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var fresh = new Worker("battle");
        var workers = new Queue<Worker>([slow, fresh]);
        var vision = new LocalVision(workers.Dequeue);
        var stale = vision.EnsureLoaded(At(0));
        try
        {
            await Until(() => slow.Loads == 1, "preload never started");
            var duplicate = vision.EnsureLoaded(At(1));
            Check(!stale.IsCompleted && slow.Loads == 1 && workers.Count == 1 && slow.Calls == 0,
                "concurrent preload created a second worker or sent a frame");
            vision.Reset();
            Check(slow.Disposed, "reset did not immediately cancel an unfinished load");
            await vision.EnsureLoaded(At(2)).WaitAsync(At(3));
            Check(fresh.Loads == 1 && fresh.Calls == 0 && !fresh.Disposed, "replacement was blocked by old load");
            slow.HoldLoad.SetResult();
            await Task.WhenAll(stale, duplicate).WaitAsync(At(3));
            Check(!vision.Failed && await vision.Sample(At(3), 1, Frame(128)) == "focused" &&
                fresh.Calls == 1 && fresh.Loads == 1 && slow.Calls == 0, "stale load replaced the new worker");
        }
        finally { slow.HoldLoad.TrySetResult(); vision.Reset(); }

        var failed = new Worker("other") { HoldLoad = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        failed.HoldLoad.SetException(new IOException("synthetic startup failure"));
        var recovered = new Worker("quiet");
        workers = new([failed, recovered]);
        vision = new LocalVision(workers.Dequeue);
        await vision.EnsureLoaded(At(0));
        Check(vision.Retrying && failed.Disposed && !vision.Loaded, "transient load failure not released");
        await vision.EnsureLoaded(At(9));
        Check(workers.Count == 1 && recovered.Loads == 0, "retry ran before backoff");
        await vision.EnsureLoaded(At(11));
        Check(!vision.Failed && recovered.Loads == 1 && recovered.Calls == 0, "retry did not preload after backoff");
        recovered.IsAlive = false;
        await vision.EnsureLoaded(At(12));
        Check(recovered.Disposed && vision.Retrying && !vision.Loaded, "dead worker still advertised as ready");
        vision.Reset();

        int attempts = 0;
        vision = new LocalVision(() => { attempts++; throw new FileNotFoundException(); });
        await vision.EnsureLoaded(At(0));
        await vision.EnsureLoaded(At(3_600));
        Check(attempts == 1 && vision.Failed && !vision.Retrying, "missing files retried forever");
        vision.Reset();
    }

    static async Task Lifecycle()
    {
        var api = new CompanionApi(null);
        bool foreground = false, sensitive = false;
        int idle = 0;
        var session = new CompanionSession(api, Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, typing) => new LocalTelemetry(typing, idle, foreground, false, sensitive, null));
        var source = new Capture(null) { FirstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var first = new Worker("battle") { HoldLoad = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var returned = new Worker("quiet");
        var resumed = new Worker("quiet");
        var safe = new Worker("quiet");
        var pending = new Worker("loss") { HoldLoad = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var replacement = new Worker("quiet");
        var workers = new Queue<Worker>([first, returned, resumed, safe]);
        session.SetLocalVision(workers.Dequeue);
        Check(session.LocalVisionStatus == "待共享" && workers.Count == 4, "loaded before a sharing grant");
        try
        {
            await session.Start(source, null, 15);
            await Until(() => first.Loads == 1 && session.LocalVisionStatus == "加载中", "preload waited for first frame");
            first.HoldLoad.SetResult();
            await Until(() => session.LocalVisionStatus == "待前台", "background share did not warm up");
            Check(first.Calls == 0 && !first.Disposed && session.CanShareNow, "warmup performed inference");

            foreground = true;
            source.FirstFrame.SetResult(null);
            await Until(() => session.LocalVisionStatus == "等画面", "missing frame did not gate inference");
            int reads = source.Reads;
            source.Frame = Frame(0);
            await Until(() => source.Reads > reads, "blank frame not sampled");
            Check(first.Calls == 0 && !first.Disposed, "blank frame inferred or unloaded");
            foreground = false;
            source.Frame = Frame(150);
            reads = source.Reads;
            await Until(() => source.Reads > reads && session.LocalVisionStatus == "待前台", "background frame not gated");
            Check(first.Calls == 0 && !first.Disposed, "background frame inferred or unloaded");
            foreground = true;
            session.PinTalkFrame();
            Check(session.LocalVisionStatus == "已加载" && first.Calls == 0, "manual question reported active inference");
            session.ClearTalkFrame();
            await Until(() => first.Calls == 1 && session.LocalVisionStatus == "观察中", "valid frame was not observed");
            foreground = false;
            source.Frame = Frame(218);
            reads = source.Reads;
            await Until(() => source.Reads >= reads + 2 && session.LocalVisionStatus == "待前台", "lost focus ignored");
            Check(first.Calls == 1 && !first.Disposed && workers.Count == 3, "short focus loss restarted inference");
            foreground = true;
            await Until(() => first.Calls == 2, "return to foreground did not resume");
            Check(first.Loads == 1 && api.MockObservations == 0, "focus switch reloaded model or uploaded a frame");

            idle = 600;
            source.Frame = null;
            await Until(() => first.Disposed && session.LocalVisionStatus == "空闲暂停", "idle worker retained");
            idle = 0;
            await Until(() => returned.Loads == 1, "return from idle did not preload");
            session.SetPrivacyPaused(true);
            Check(returned.Disposed && session.LocalVisionStatus == "已卸载", "paused worker was retained");
            session.SetLocalVision(null);
            session.SetLocalVision(workers.Dequeue);
            Check(workers.Count == 2 && session.LocalVisionStatus == "已卸载", "toggling during pause loaded weights");
            session.SetPrivacyPaused(false);
            await Until(() => resumed.Loads == 1, "resume waited for a frame to preload");
            sensitive = true;
            Check(!session.CheckTalkPrivacy() && resumed.Disposed && session.LocalVisionStatus == "已卸载",
                "sensitive foreground did not release worker");
            sensitive = false;
            await Until(() => safe.Loads == 1, "safe source did not preload again");
            Check(returned.Calls + resumed.Calls + safe.Calls == 0, "resuming inferred an old frame");

            session.SetLocalVision(null);
            Check(safe.Disposed && session.LocalVisionStatus == "已关闭" && session.CanShareNow,
                "disabling vision retained model or stopped sharing");
            session.SetLocalVision(() => pending);
            await Until(() => pending.Loads == 1, "toggle on did not preload");
            session.SetLocalVision(null);
            Check(pending.Disposed && session.LocalVisionStatus == "已关闭", "toggle off leaked unfinished load");
            session.SetLocalVision(() => replacement);
            await Until(() => replacement.Loads == 1, "new worker blocked by stale load");
            pending.HoldLoad.SetResult();
            await Until(() => session.LocalVisionStatus == "等画面", "old load completion interfered with replacement");
            session.Stop("test");
            Check(replacement.Disposed && replacement.Calls == 0 && session.LocalVisionStatus == "待共享",
                "stop leaked preloaded model");
        }
        finally
        {
            source.FirstFrame.TrySetResult(null);
            first.HoldLoad.TrySetResult();
            pending.HoldLoad.TrySetResult();
            session.Stop("cleanup");
        }
    }

    static async Task Grants()
    {
        using var deadline = new CancellationTokenSource(At(12));
        async Task Until(Func<bool> done)
        {
            while (!done()) await Task.Delay(10, deadline.Token);
        }

        var api = new CompanionApi(null);
        bool sensitive = false;
        var session = new CompanionSession(api, Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, typing) => new LocalTelemetry(typing, 0, true, true, sensitive, null));
        var reactions = new List<string>();
        var first = new Worker("loss") { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var second = new Worker("reward");
        var workers = new Queue<Worker>([first, second]);
        session.SilentReaction += reactions.Add;
        session.SetLocalVision(workers.Dequeue);
        Check(workers.Count == 2, "worker started without sharing");
        try
        {
            await session.Start(new Capture(Frame(124)), null, 15, shareScreen: true);
            await first.Started.Task.WaitAsync(deadline.Token);
            Check(await session.Ask("test") && api.MockQuestions == 1, "local inference blocked question");
            session.SetPrivacyPaused(true);
            Check(first.Disposed && !session.CanShareNow, "privacy pause retained worker");
            first.Hold.SetResult("loss");
            var replacement = new Capture(Frame(224));
            Check(session.SwitchSource(null, replacement, resume: true), "switch failed");
            await Until(() => reactions.Count > 0);
            Check(reactions is ["cheer"] && second.Calls == 1, "reused stale source, or fullscreen blocked");
            sensitive = true;
            Check(!session.CheckTalkPrivacy() && second.Disposed, "sensitive content did not stop worker");
            session.Stop("test");

            sensitive = false;
            int failed = 0;
            session.SetLocalVision(() => { failed++; throw new FileNotFoundException(); });
            var current = new Capture(Frame(100));
            int observations = api.MockObservations;
            await session.Start(current, null, 15);
            current.Frame = Frame(220);
            await Until(() => failed == 1 && session.LocalVisionStatus == "本地观察不可用");
            Check(api.MockObservations == observations, "missing worker fell back to cloud observation");
            Check(failed == 1 && session.CanShareNow && await session.Ask("still here"), "missing worker broke sharing");
            session.SetLocalVision(() => throw new IOException("transient startup failure"));
            Check(session.LocalVisionStatus == "重试中" && session.CanShareNow, "retry state blocked manual sharing");
            var third = new Worker("quiet");
            session.SetLocalVision(() => third);
            await third.Started.Task.WaitAsync(deadline.Token);
            session.SetLocalVision(null);
            Check(third.Disposed && session.CanShareNow, "toggle changed sharing or leaked worker");
            var final = new Worker("battle");
            session.SetLocalVision(() => final);
            await final.Started.Task.WaitAsync(deadline.Token);
            current.Close();
            await Until(() => !session.Active);
            Check(final.Disposed, "closed capture retained model");
        }
        finally { session.Stop("cleanup"); }
    }

    // Optional offline integration check. Uses a tiny synthetic Python subprocess
    // and its sleeping child, never the installed model or a real screen capture.
    static async Task Pipe()
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "ZhaoyueVision-" + Guid.NewGuid().ToString("N")));
        string script = Path.Combine(folder.FullName, "vision-worker.py");
        string pid = Path.Combine(folder.FullName, "test-child.pid");
        string busy = Path.Combine(folder.FullName, "test-busy");
        try
        {
            await File.WriteAllTextAsync(script, """
                import base64, json, pathlib, subprocess, sys, time
                assert sys.argv[1:] == ['--mode', 'vision']
                for line in sys.stdin:
                    msg = json.loads(line)
                    if msg.get('op') == 'load':
                        assert set(msg) == {'id', 'op'} and msg['id'] == 1
                        child = subprocess.Popen([sys.executable, '-c', 'import sys; sys.stdin.readline()'],
                            creationflags=subprocess.CREATE_NO_WINDOW, stdin=subprocess.PIPE)
                        print(json.dumps({'id':msg['id'], 'ready':True, 'pid':child.pid}))
                        continue
                    assert set(msg) == {'id', 'image'}
                    assert base64.b64decode(msg['image']).startswith(bytes([255,216]))
                    if msg['id'] == 1:
                        child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(15)'],
                            creationflags=subprocess.CREATE_NO_WINDOW, stdin=subprocess.DEVNULL)
                        pathlib.Path('test-child.pid').write_text(str(child.pid))
                    if msg['id'] == 2 and child.stdin is not None:
                        child.stdin.close()
                        child.wait(timeout=3)
                    if msg['id'] == 3:
                        pathlib.Path('test-busy').touch()
                        time.sleep(15)
                    print(json.dumps({'id':msg['id'], 'event':'menu'}))
                """);
            var jpeg = CompanionFrames.EncodeLocal(Frame(160));
            using (var warm = new LocalVisionWorker(folder.FullName))
            {
                Check(!warm.IsAlive, "cold process reported ready");
                await Task.Run(warm.Load).WaitAsync(At(6));
                Check(warm.IsAlive, "load handshake did not track the model child");
                Check(await Task.Run(() => warm.Classify(jpeg)).WaitAsync(At(6)) == "menu" && !warm.IsAlive,
                    "surviving Python wrapper hid model exit");
            }
            using var worker = new LocalVisionWorker(folder.FullName);
            for (int n = 0; n < 2; n++)
                Check(await Task.Run(() => worker.Classify(jpeg)).WaitAsync(At(6)) == "menu", "worker protocol");
            using var child = Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(pid)));
            Check(!child.HasExited, "test child never started");
            var reading = Task.Run(() => worker.Classify(jpeg));
            using var cancel = new CancellationTokenSource(At(5));
            while (!File.Exists(busy)) await Task.Delay(20, cancel.Token);
            worker.Dispose();
            await child.WaitForExitAsync().WaitAsync(At(4));
            try
            {
                await reading.WaitAsync(At(3));
                throw new Exception("worker survived disposal");
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            Console.WriteLine("PASS local vision pipe and job cleanup");
        }
        finally
        {
            File.Delete(script);
            File.Delete(pid);
            File.Delete(busy);
            folder.Delete();
        }
    }

    // Explicitly opt in to actual model inference. Render all three scenes into memory.
    static async Task Live()
    {
        var directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "LocalVision"));
        using var worker = new LocalVisionWorker(directory);
        int hits = 0;
        foreach (var (title, subtitle, tag) in new[]
        {
            ("挑战成功", "用时 01:32    返回营地   再次挑战", "win"),
            ("挑战失败", "全队阵亡    立即复活", "loss"),
            ("恭喜获得", "金币 × 3500    星晶 × 20", "reward")
        })
        {
            var art = new DrawingVisual();
            using (var dc = art.RenderOpen())
            {
                dc.DrawRectangle(Brushes.MidnightBlue, null, new Rect(0, 0, 960, 540));
                var typeface = new Typeface("Microsoft YaHei UI");
                void Caption(string text, double y, int size, Brush color)
                {
                    var line = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"),
                        FlowDirection.LeftToRight, typeface, size, color, 1);
                    dc.DrawText(line, new Point((960 - line.Width) / 2, y));
                }
                Caption(title, 132, 58, tag == "loss" ? Brushes.Salmon : Brushes.Gold);
                Caption(subtitle, 310, 30, Brushes.White);
            }
            var frame = new RenderTargetBitmap(960, 540, 96, 96, PixelFormats.Pbgra32);
            frame.Render(art);
            frame.Freeze();
            var watch = Stopwatch.StartNew();
            var result = await Task.Run(() => worker.Classify(CompanionFrames.EncodeLocal(frame))).WaitAsync(At(45));
            if (tag == result) hits++;
            Console.WriteLine($"Local vision live {tag} -> {result} ({watch.ElapsedMilliseconds} ms)");
        }
        Console.WriteLine($"Local vision synthetic UI: {hits}/3");
        Check(hits > 0, "real worker missed all three synthetic screens");
    }
}
