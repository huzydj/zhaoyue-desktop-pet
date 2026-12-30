using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class VisionSettingsChecks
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
            if (!ok) throw new InvalidOperationException("本地观察 " + detail);
        }
        string dir = Directory.CreateTempSubdirectory("local-observer-").FullName;
        try
        {
            Expect(VisionSettings.Factory(VisionSettings.Read(dir, VisionMode.Lite)) == null, "首次安装默认关闭");
            VisionOptions Lite() => VisionSettings.Read(dir, VisionMode.Lite);
            VisionOptions Soul() => VisionSettings.Read(dir, VisionMode.Soul);
            Expect(VisionSettings.Factory(Soul()) == null, "Soul 首次安装不会启用");
            var options = new VisionOptions(true, dir, 5000, 640, 0, true);
            try { VisionSettings.Save(dir, VisionMode.Lite, options); throw new InvalidOperationException("缺少文件时不应启用"); }
            catch (FileNotFoundException) { }
            string runtime = Directory.CreateDirectory(Path.Combine(dir, "runtime", "cpu")).FullName;
            string weights = Directory.CreateDirectory(Path.Combine(dir, "models", "MiniCPM-V")).FullName;
            File.WriteAllBytes(Path.Combine(runtime, "llama-server.exe"), []);
            string model = Path.Combine(weights, VisionSettings.Model);
            File.WriteAllBytes(model, []);
            File.WriteAllBytes(Path.Combine(weights, VisionSettings.Projector), []);
            await VisionSettings.Verify(model, "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", default);
            try { await VisionSettings.Verify(model, "invalid", default); throw new InvalidOperationException("校验失败未拦截"); }
            catch (InvalidDataException) { }
            string oldConfig = System.Text.Json.JsonSerializer.Serialize(options);
            File.WriteAllText(Path.Combine(dir, "lite-vision.json"), oldConfig);
            foreach (string value in new[] { "true", "false", "broken" })
            {
                File.WriteAllText(Path.Combine(dir, "native-local-vision.json"), value);
                Expect(Lite() == options && Soul() == (options with { Enabled = false, Strict = false }),
                    "共享旧组件路径，不转移启用开关或隐私策略");
            }
            VisionSettings.Save(dir, VisionMode.Soul, Soul() with { Enabled = true, IntervalMs = 10000 });
            Expect(Lite() == (options with { IntervalMs = 10000 }) && Soul().Enabled && !Soul().Strict,
                "首次保存保留原 Lite 偏好，双端共享设备参数");
            VisionSettings.Save(dir, VisionMode.Lite, Lite() with { Enabled = false });
            Expect(VisionSettings.Factory(Lite()) == null && Soul().Enabled, "独立开关");
            using (var soul = VisionSettings.Factory(Soul())!())
                Expect(soul is MiniCpmWorker && !soul.IsAlive && soul.IntervalMs == 10000, "Soul 使用公开组件且启动不取帧");
            VisionSettings.Save(dir, VisionMode.Soul, Soul() with { Enabled = false });
            VisionSettings.Save(dir, VisionMode.Lite, options);
            Expect(Lite() == options && !Soul().Enabled, "独立设置持久化");
            Expect(File.ReadAllText(Path.Combine(dir, "lite-vision.json")) == oldConfig, "旧配置保持可回退");
            File.WriteAllText(Path.Combine(dir, "local-vision.json"), "{");
            Expect(!Lite().Enabled && !Soul().Enabled, "损坏的新设置不得恢复旧授权");
            using (var worker = VisionSettings.Factory(options)!())
                Expect(worker is MiniCpmWorker && !worker.IsAlive && worker.LongEdge == 640 && worker.IntervalMs == 5000, "创建工厂不拉起进程");
            Expect(MiniCpmWorker.Clean("quiet", "挑战结果 UID:123456789", false).Fact == "挑战结果", "去除 UID");
            Expect(MiniCpmWorker.Clean("other", "验证码", false).Privacy == "block", "高敏感拒绝");
            Expect(MiniCpmWorker.Clean("battle", "私聊", false).Privacy == "skip", "跳过隐私");
            Expect(MiniCpmWorker.Clean("battle", "私聊", true).Privacy == "block", "严格隐私");
            Expect(MiniCpmWorker.Clean("battle", "空中滑翔，四周有光效", false).Event == "other", "光效不能证明战斗");
            Expect(MiniCpmWorker.Clean("battle", "编译失败", true).Restricted, "降为桌面后严格模式仍拦截");
            Expect(MiniCpmWorker.Clean("battle", "与敌人交战", false).Event == "battle", "战斗证据");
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
            Console.WriteLine("VisionSettings: configuration, verification, privacy, sampling and lifecycle passed.");
        }
        finally { Directory.Delete(dir, true); }
    }
}
