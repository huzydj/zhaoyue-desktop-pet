using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Stage = Zhaoyue.Q01Sprite.SleepStage;

namespace Zhaoyue;

internal static class SleepChecks
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Q01 sleep: " + why);
    }

    static byte[] Pixels(Q01Sprite sprite)
    {
        byte[] data = new byte[240 * 320 * 4];
        ((BitmapSource)sprite.Source).CopyPixels(data, 240 * 4, 0);
        return data;
    }

    static bool Matches(byte[] a, byte[] b)
    {
        long delta = 0;
        for (int i = 0; i < a.Length; i++) delta += Math.Abs(a[i] - b[i]);
        return delta < 1024; // Small rasterizer rounding differences are expected.
    }

    static async Task WaitFor(Q01Sprite sprite, string clip)
    {
        long until = Environment.TickCount64 + 8000;
        while (sprite.Current.Id != clip && Environment.TickCount64 < until) await Task.Delay(10);
        Check(sprite.Current.Id == clip, "did not switch to " + clip);
    }

    internal static async Task Run()
    {
        string path = PetPaths.Q01;
        var sprite = new Q01Sprite(path);
        bool failed = false;
        int finished = 0;
        sprite.Failed += () => failed = true;
        sprite.Finished += () => finished++;
        var idle = Pixels(sprite);
        sprite.Play("idle", false, true);
        sprite.Play("sleep", false, true);
        await WaitFor(sprite, "sleep");
        if (!File.Exists(Path.Combine(path, "doze.png")))
        {
            Check(sprite.SleepPhase == Stage.None, "unavailable transition should be optional");
            sprite.Play("idle", false, false);
            return;
        }
        sprite.Advance(0);
        Check(sprite.SleepPhase == Stage.Falling && Matches(Pixels(sprite), idle), "start from idle");
        sprite.Advance(17);
        var middle = Pixels(sprite);
        sprite.Play("sleep", false, true);
        Check(sprite.FrameIndex == 17 && !Matches(idle, middle), "repeated request restarted descent");
        sprite.Advance(35);
        var closed = Pixels(sprite);
        sprite.Advance(36);
        Check(sprite.SleepPhase == Stage.Resting && Matches(closed, Pixels(sprite)) &&
            !Matches(closed, middle), "enter resting pose");
        sprite.Advance(245);
        Check(sprite.FrameIndex == 5 && finished == 0, "rest must loop");
        sprite.Play("idle", false, true);
        Check(sprite.SleepPhase == Stage.Waking && Matches(closed, Pixels(sprite)), "natural wake");
        sprite.Advance(23);
        Check(Matches(Pixels(sprite), idle), "last wake pose should match idle");
        sprite.Advance(24);
        Check(sprite.Current.Id == "idle" && finished == 0, "automatic return to idle");

        sprite.Play("sleep", true, true);
        await WaitFor(sprite, "sleep");
        sprite.Advance(36);
        sprite.Advance(120);
        Check(sprite.SleepPhase == Stage.Waking && finished == 0, "preview ended before wake");
        sprite.Advance(24);
        sprite.Advance(25);
        Check(finished == 1 && !sprite.IsAnimating, "preview should finish exactly once");

        sprite.Play("sleep", false, true);
        sprite.Advance(9);
        var partial = Pixels(sprite);
        sprite.Play("ears", true, true);
        Check(sprite.SleepPhase == Stage.Returning && Matches(partial, Pixels(sprite)), "early wake jumped");
        sprite.Advance(10);
        await WaitFor(sprite, "ears");
        sprite.Advance(sprite.Current.Frames);
        Check(finished == 2, "ear response lost after early wake");
        sprite.Play("sleep", false, true);
        await WaitFor(sprite, "sleep");
        sprite.Advance(36);
        sprite.Play("ears", true, true);
        sprite.Advance(6);
        sprite.Play("talk", false, true);
        Check(sprite.SleepPhase == Stage.None, "speech waited for the wake animation");
        await WaitFor(sprite, "talk");
        sprite.Play("sleep", false, true);
        await WaitFor(sprite, "sleep");
        sprite.Play("lift", false, true);
        Check(sprite.SleepPhase == Stage.None, "drag waited for the sleep animation");
        await WaitFor(sprite, "lift");
        sprite.Play("sleep", false, true);
        await WaitFor(sprite, "sleep");
        sprite.Play("idle", false, false);
        Check(sprite.Current.Id == "idle" && !sprite.IsAnimating && !failed && finished == 2, "hide or stale completion");

        // Simulate a legacy install. Only idle and sleep will actually be decoded.
        var folder = Directory.CreateTempSubdirectory("ZhaoyueLegacySleep-");
        try
        {
            File.Copy(Path.Combine(path, "actions.json"), Path.Combine(folder.FullName, "actions.json"));
            foreach (var action in sprite.Actions)
            {
                string dst = Path.Combine(folder.FullName, action.File);
                if (action.Id is "idle" or "sleep") File.Copy(Path.Combine(path, action.File), dst);
                else File.WriteAllBytes(dst, []);
            }
            var old = new Q01Sprite(folder.FullName);
            old.Play("sleep", true, true);
            await WaitFor(old, "sleep");
            Check(old.SleepPhase == Stage.None, "legacy package did not start directly in sleep");
            old.Advance(old.Current.Frames);
            Check(!old.IsAnimating, "legacy one-shot did not finish");
            old.Play("idle", false, false);
        }
        finally { folder.Delete(recursive: true); }
    }
}
