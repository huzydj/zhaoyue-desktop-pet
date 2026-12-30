using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class VPetChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("VPet: " + message);
    }

    // Synthetic masks only. No installed mods, visible windows, or real input.
    static void Png(string file, bool right = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        byte[] pixels = new byte[8 * 8 * 4];
        for (int i = 0; i < 64; i++)
            pixels[i * 4 + 3] = (i % 8 >= 4) == right ? (byte)255 : (byte)0;
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgra32, null, pixels, 32)));
        using var stream = File.Create(file);
        png.Save(stream);
    }

    static void Until(Func<bool> condition, string message)
    {
        var clock = Stopwatch.StartNew();
        var pump = new DispatcherFrame();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        bool met = false;
        tick.Tick += (_, _) =>
        {
            met = condition();
            if (met || clock.ElapsedMilliseconds > 3000) pump.Continue = false;
        };
        tick.Start();
        try { Dispatcher.PushFrame(pump); }
        finally { tick.Stop(); }
        Check(met, message);
    }

    static void Reject(string path)
    {
        try { _ = new VPetSprite(path); }
        catch (Exception e) when (e is InvalidDataException or IOException) { return; }
        throw new InvalidOperationException("VPet accepted invalid input");
    }

    internal static void Run()
    {
        var scratch = Directory.CreateTempSubdirectory("ZhaoyueVPet-");
        try
        {
            string model = Path.Combine(scratch.FullName, "mod", "pet", "demo");
            string FileAt(string relative) => Path.Combine(model, relative);
            Png(FileAt("BDay/Nomal/0_20.png"), true);
            Png(FileAt("Default/Nomal/1/default_1_60.png"));
            Png(FileAt("Default/Happy/1/default_1_40.png"), true);
            Png(FileAt("Say/Self/A/start_0_40.png"), true);
            Png(FileAt("Say/Self/B_1/frame_10_38.png"));
            Png(FileAt("Say/Self/B_1/frame_2_41.png"), true);
            Png(FileAt("Say/Self/B_2/frame_1_80.png"));
            Png(FileAt("Say/Self/C/end_1_64.png"));
            Png(FileAt("Sleep/B_Nomal/0_32.png"), true);
            Png(FileAt("Raise/Raised_Static/A_Start/0_51.png"));
            Png(FileAt("Raise/Raised_Static/B_Loop/0_52.png"));
            Png(FileAt("Raise/Raised_Static/C_End/0_53.png"), true);
            Png(FileAt("Touch_Head/Happy/A/0_44.png"));
            Png(FileAt("Touch_Head/Happy/B/0_45.png"));
            Png(FileAt("Touch_Head/Happy/C/0_46.png"));
            Png(FileAt("Touch_Head/B_Nomal/0_49.png"));
            Png(FileAt("custom/plain.png"));
            Png(FileAt("custom/motion/2_26.png"));
            Png(FileAt("custom/motion/1_27.png"));
            Directory.CreateDirectory(FileAt("IDEL/yawning"));
            File.WriteAllText(FileAt("IDEL/yawning/broken_60.png"), "damaged");
            File.WriteAllText(FileAt("custom/info.lps"),
                "picture#one:|graph#Think:|mode#Nomal:|length#235:|path#plain.png:|\n" +
                "pnganimation#wave:|graph#Shutdown:|animat#B_Loop:|path#motion:|\n" +
                "script#ignored:|path#../outside.exe:|\n");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(model)!, "sample.lps"),
                "pet#demo:|petname#sample:|path#demo:|");
            var pack = new VPetPack(scratch.FullName);
            var say = pack.For("talk");
            Check(say.Start.Single().Milliseconds == 40 && say.End.Single().Milliseconds == 64 &&
                say.Loop.Select(f => f.Milliseconds).SequenceEqual([41, 38]), "Say A/B/C numeric order or timing");
            Check(pack.For("idle").Loop.Single().Milliseconds == 60, "Nomal preferred for Default");
            Check(pack.For("nuzzle").Loop.Single().Milliseconds == 45, "Happy preferred on head touch");
            Check(pack.For("lift").Loop.Single().Milliseconds == 52 && pack.For("land").Loop.Single().Milliseconds == 53,
                "Raised_Static phases");
            Check(pack.For("thinking").Loop.Single().Milliseconds == 235 &&
                pack.For("bye").Loop.Select(f => f.Milliseconds).SequenceEqual([27, 26]), "info.lps overrides");
            Check(pack.For("grumpy") == pack.For("idle"), "missing action fallback");

            var sprite = new VPetSprite(model);
            sprite.Measure(new Size(120, 160));
            sprite.Arrange(new Rect(0, 0, 120, 160));
            bool Left() => sprite.Opaque(.25, .6) && !sprite.Opaque(.75, .6);
            Check(Left() && !sprite.Opaque(.25, .1) && !sprite.Opaque(-.1, .9), "alpha and bottom anchor");
            int finished = 0;
            sprite.Finished += () => finished++;
            sprite.Play("idle", false, true);
            Check(!sprite.IsAnimating, "a static image must not need a timer");
            sprite.Play("talk", false, true);
            Until(() => sprite.FrameCount >= 6, "loop did not progress");
            Check(finished == 0, "loop completed prematurely");
            long before = sprite.FrameCount;
            sprite.Play("idle", false, true);
            Until(() => !sprite.IsAnimating && Left(), "exit pose or return to idle");
            Check(sprite.FrameCount == before + 2, "C_End must play once before idle");
            sprite.Play("nuzzle", true, true);
            Until(() => { sprite.Play("nuzzle", true, true); return finished > 0; }, "repeated Play restarted gesture");
            Check(sprite.FrameCount == before + 5 && finished == 1 && !sprite.IsAnimating, "once A/B/C completion");
            sprite.Play("grumpy", true, true);
            Until(() => finished == 2, "fallback did not finish");
            sprite.Play("grumpy", true, true);
            Check(!sprite.IsAnimating, "completed clip restarted");
            sprite.Play("sleep", true, true);
            sprite.Play("thinking", true, true);
            sprite.Play("land", true, true);
            Until(() => finished == 3, "newest request did not finish");
            Check(!Left() && sprite.Opaque(.75, .6), "stale frame replaced landing");
            sprite.Play("stretch", true, true);
            Until(() => finished == 4, "a corrupt optional frame blocked completion");
            Check(Left(), "a corrupt optional frame did not use the idle pose");
            sprite.Play("talk", true, true);
            sprite.Play("idle", false, false);
            var clock = Stopwatch.StartNew();
            Until(() => clock.ElapsedMilliseconds >= 220, "inactive check");
            Check(Left() && !sprite.IsAnimating && finished == 4, "inactive or interrupted completion");

            string flat = Path.Combine(scratch.FullName, "flat");
            Png(Path.Combine(flat, "portrait.png"));
            Check(new VPetSprite(flat).Opaque(.1, .9), "plain PNG");
            File.WriteAllText(Path.Combine(flat, "info.lps"), "Picture#one:|path#../mod/pet/demo/custom/plain.png:|");
            Reject(flat);
            File.WriteAllText(Path.Combine(flat, "info.lps"), "Picture#one:|path#" + FileAt("custom/plain.png") + ":|");
            Reject(flat);
            string plain = Path.Combine(scratch.FullName, "untimed");
            Png(Path.Combine(plain, "002.png"));
            Png(Path.Combine(plain, "001.png"));
            Check(new VPetPack(plain).For("idle").Loop.All(f => f.Milliseconds == 80), "plain sequence pacing");
            var clocked = new VPetSprite(plain);
            clocked.Play("unknown", true, true);
            int completions = 0;
            clocked.Finished += () => completions++;
            Until(() => completions == 1, "sequence fallback did not complete");
            Check(clocked.FrameCount == 2 && !clocked.IsAnimating, "sequence fallback must play once");
            string plainModel = Path.Combine(scratch.FullName, "pack", "pet", "test");
            Png(Path.Combine(plainModel, "Default", "single_123.png"));
            Check(new VPetPack(Path.Combine(scratch.FullName, "pack")).For("idle").Loop.Single().Milliseconds == 123,
                "pet folder without a manifest");
            Png(Path.Combine(scratch.FullName, "pack", "pet", "another", "Default", "frame.png"));
            Reject(Path.Combine(scratch.FullName, "pack"));

            // Steam PCat places mood before the action. A plugin-only mod has
            // an info.lps too, but the only images can be icons or button art.
            string workshop = Path.Combine(scratch.FullName, "workshop");
            Png(Path.Combine(workshop, "icon.png"));
            File.WriteAllText(Path.Combine(workshop, "info.lps"), "vupmod#demo:|ver#11000:|");
            Reject(workshop);
            Png(Path.Combine(workshop, "plugin", "images", "button.png"));
            Reject(workshop);
            string cat = Path.Combine(workshop, "pet", "cat");
            Png(Path.Combine(cat, "Nomal", "Default", "1", "frame_168.png"));
            Png(Path.Combine(cat, "Happy", "MOVE", "climb.left_B", "frame_210.png"));
            Png(Path.Combine(cat, "Nomal", "Switch_UP", "frame_84.png"));
            Png(Path.Combine(cat, "2", "IDEL_Doze", "Nomal", "B", "frame_100.png"));
            Png(Path.Combine(cat, "Nomal", "IDEL_HumanSit", "B", "frame_126.png"));
            var moodFirst = new VPetPack(workshop);
            Check(moodFirst.For("happy").Loop.Single().Milliseconds == 84, "Happy movement masked Switch_UP");
            Check(moodFirst.For("curious").Loop.Single().Milliseconds == 126, "Doze masked HumanSit");
            Png(Path.Combine(cat, "Happy", "B", "frame_72.png"));
            Check(new VPetPack(cat).For("happy").Loop.Single().Milliseconds == 72, "explicit Happy action");
            string bad = Path.Combine(scratch.FullName, "bad");
            Directory.CreateDirectory(bad);
            File.WriteAllText(Path.Combine(bad, "fake.png"), new string('x', 100));
            Reject(bad);
            string oversized = Path.Combine(bad, "fake.png");
            Png(oversized);
            var header = File.ReadAllBytes(oversized);
            header[18] = 0x20;
            File.WriteAllBytes(oversized, header);
            Reject(bad);
        }
        finally { scratch.Delete(recursive: true); }
    }
}
