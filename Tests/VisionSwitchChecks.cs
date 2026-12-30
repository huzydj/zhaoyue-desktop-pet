using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

// Explicit component integration check. No real screen, user data or bridge calls.
internal static class VisionSwitchChecks
{
    sealed class Source : IWindowCapture
    {
        internal BitmapSource? Frame;
        public event Action? Closed { add { } remove { } }
        public Task<BitmapSource?> Next(CancellationToken token) => Task.FromResult(Frame);
        public Task Refresh(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }

    sealed class Probe(VisionOptions options) : ILocalVisionWorker
    {
        readonly MiniCpmWorker worker = new(options);
        public int LongEdge => worker.LongEdge;
        public int IntervalMs => worker.IntervalMs;
        internal int? Pid => worker.ServerId;
        internal readonly TaskCompletionSource Observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Load() => worker.Load();
        public bool IsAlive => worker.IsAlive;
        public string Classify(byte[] jpeg) => worker.Classify(jpeg);
        public LocalObservation Observe(byte[] jpeg)
        {
            var result = worker.Observe(jpeg);
            Observed.TrySetResult();
            return result;
        }
        public void Dispose() => worker.Dispose();
    }

    static BitmapSource Card(string title, string subtitle)
    {
        var art = new DrawingVisual();
        using (var dc = art.RenderOpen())
        {
            dc.DrawRectangle(Brushes.MidnightBlue, null, new Rect(0, 0, 960, 540));
            foreach (var (s, size, y) in new[] { (title, 44, 135), (subtitle, 32, 275) })
            {
                var line = new FormattedText(s, CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size, Brushes.White, 1);
                dc.DrawText(line, new Point((960 - line.Width) / 2, y));
            }
        }
        var bmp = new RenderTargetBitmap(960, 540, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(art);
        bmp.Freeze();
        return bmp;
    }

    internal static async Task Run(string root)
    {
        if (CompanionTelemetry.IsSensitiveTitle("每日登录奖励") ||
            !CompanionTelemetry.IsSensitiveTitle("Bitwarden - 个人密码库"))
            throw new Exception("Title guard must distinguish a game from a password manager");
        var clock = Stopwatch.StartNew();
        var source = new Source();
        var api = new CompanionApi(null);
        bool foreground = false;
        var session = new CompanionSession(api, Dispatcher.CurrentDispatcher,
            sampleTelemetry: (_, _, _) => new LocalTelemetry(false, 0, foreground, false, false, null));
        Probe? active = null;
        string? last = null;
        session.StateChanged += (_, _) =>
        {
            if (last == session.LocalVisionStatus) return;
            last = session.LocalVisionStatus;
            Console.WriteLine($"{clock.ElapsedMilliseconds} ms  {last}  engine={active?.Pid}");
        };
        var options = new VisionOptions(true, Path.GetFullPath(root), GpuLayers: 0);
        session.SetLocalVision(() => active = new Probe(options));
        if (active != null) throw new Exception("Allocated without a grant");
        async Task<Process> Loaded()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(47));
            while (active?.IsAlive != true)
            {
                if (session.LocalVisionStatus is "重试中" or "本地观察不可用")
                    throw new Exception("Model failed to load");
                await Task.Delay(30, deadline.Token);
            }
            return Process.GetProcessById(active.Pid!.Value);
        }
        try
        {
            await session.Start(source, null, 15);
            using var first = await Loaded();
            if (active!.Observed.Task.IsCompleted || session.LocalVisionStatus != "待前台")
                throw new Exception("Waiting for a foreground frame must not trigger inference");
            source.Frame = Card("短信验证", "验证码 153789，请勿转发");
            await Task.Delay(1200);
            if (active.Observed.Task.IsCompleted || first.HasExited) throw new Exception("Background activity");
            foreground = true;
            await active.Observed.Task.WaitAsync(TimeSpan.FromSeconds(35));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (session.LocalVisionStatus != "隐私保护中") await Task.Delay(50, deadline.Token);
            if (session.PrivacyPaused || !session.CanShareNow || !await session.Ask("模拟手动提问") ||
                api.MockQuestions != 1 || api.MockObservations != 0)
                throw new Exception("Privacy gate interrupted manual chat or uploaded a private image");
            source.Frame = Card("每日登录奖励", "第七天    游戏金币 × 300");
            while (session.AutomaticPrivacy) await Task.Delay(50, deadline.Token);
            if (active.Pid != first.Id) throw new Exception("Inferred on a different server");
            Console.WriteLine("PASS automatic privacy, manual override and recovery on same engine");
            session.SetPrivacyPaused(true);
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            if (active.IsAlive || session.CanShareNow) throw new Exception("Privacy pause retained the model");
            foreground = false;
            session.SetPrivacyPaused(false);
            using var second = await Loaded();
            session.Stop("offline test", pending: false);
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            if (active.IsAlive || api.MockObservations != 0) throw new Exception("Stop leaked resources or images");
            Console.WriteLine("PASS real 1B preload, local observation, pause, reload and process exit");
        }
        finally { session.Stop("cleanup", pending: false); }
    }
}
