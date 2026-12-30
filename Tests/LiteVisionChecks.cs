using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class LiteVisionChecks
{
    sealed class Probe : ILocalVisionWorker
    {
        public int LongEdge => 640;
        public int IntervalMs => 5000;
        public int Width, Loads, Releases;
        public bool IsAlive => Loads == 1 && Releases == 0;
        public void Load() => Loads++;
        public string Classify(byte[] jpeg)
        {
            using var stream = new MemoryStream(jpeg);
            Width = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).PixelWidth;
            return "battle";
        }
        public void Dispose() => Releases++;
    }

    internal static async Task Run()
    {
        static void Expect(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Lite 本地观察 " + detail);
        }
        string dir = Directory.CreateTempSubdirectory("lite-observer-").FullName;
        try
        {
            Expect(LiteVision.Factory(LiteVision.Read(dir)) == null, "首次安装默认关闭");
            var options = new LiteVisionOptions(true, dir, 5000, 640, 0, true);
            try { LiteVision.Save(dir, options); throw new InvalidOperationException("缺少文件时不应启用"); }
            catch (FileNotFoundException) { }
            string runtime = Directory.CreateDirectory(Path.Combine(dir, "runtime", "cpu")).FullName;
            string weights = Directory.CreateDirectory(Path.Combine(dir, "models", "MiniCPM-V")).FullName;
            File.WriteAllBytes(Path.Combine(runtime, "llama-server.exe"), []);
            string model = Path.Combine(weights, LiteVision.Model);
            File.WriteAllBytes(model, []);
            File.WriteAllBytes(Path.Combine(weights, LiteVision.Projector), []);
            await LiteVision.Verify(model, "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", default);
            try { await LiteVision.Verify(model, "invalid", default); throw new InvalidOperationException("校验失败未拦截"); }
            catch (InvalidDataException) { }
            LiteVision.Save(dir, options);
            Expect(LiteVision.Read(dir) == options, "独立设置持久化");
            using (var worker = LiteVision.Factory(options)!())
                Expect(!worker.IsAlive && worker.LongEdge == 640 && worker.IntervalMs == 5000, "创建工厂不拉起进程");
            Expect(LiteVisionWorker.Clean("quiet", "挑战结果 UID:123456789", false).Fact == "挑战结果", "去除 UID");
            Expect(LiteVisionWorker.Clean("other", "验证码", false).Privacy == "block", "高敏感拒绝");
            Expect(LiteVisionWorker.Clean("battle", "私聊", false).Privacy == "skip", "跳过隐私");
            Expect(LiteVisionWorker.Clean("battle", "私聊", true).Privacy == "block", "严格隐私");
            Expect(LiteVisionWorker.Clean("battle", "空中滑翔，四周有光效", false).Event == "other", "光效不能证明战斗");
            Expect(LiteVisionWorker.Clean("battle", "与敌人交战", false).Event == "battle", "战斗证据");
            var first = new Probe();
            var second = new Probe();
            int created = 0;
            var vision = new LocalVision(() => ++created == 1 ? first : second);
            await vision.EnsureLoaded(TimeSpan.Zero);
            await vision.EnsureLoaded(TimeSpan.Zero);
            Expect(first.Loads == 1 && vision.Loaded, "共享加载一次");
            var frame = BitmapSource.Create(1280, 540, 96, 96, PixelFormats.Bgr32, null, new byte[1280 * 540 * 4], 1280 * 4);
            frame.Freeze();
            await vision.Sample(TimeSpan.Zero, 1, frame);
            Expect(first.Width == 640 && !vision.Failed, "分辨率");
            Expect(!vision.CanSample(TimeSpan.FromSeconds(4), 2) && vision.CanSample(TimeSpan.FromSeconds(5), 2), "战斗仍遵守最短采样间隔");
            vision.Suspend();
            Expect(first.Releases == 1 && !vision.Loaded, "暂停释放");
            await vision.EnsureLoaded(TimeSpan.FromSeconds(6));
            vision.Reset();
            Expect(created == 2 && second.Loads == 1 && second.Releases == 1 && !vision.Loaded, "恢复和终止");
            Console.WriteLine("LiteVision: configuration, verification, privacy, sampling and lifecycle passed.");
        }
        finally { Directory.Delete(dir, true); }
    }
}
