using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class PresenceChecks
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    internal static async Task Run()
    {
        var pet = new PetPresence(new Random(42));
        pet.Reset(0);
        Check(pet.Tick(24_999, 0) == null, "Idle gesture too early");
        Check(pet.Tick(65_000, 0) is "ears" or "curious" or "peek", "Missing idle gesture");
        Check(pet.Tick(67_000, 0) == null, "Duplicate idle gesture");
        Check(pet.SilentReaction(67_000, "cheer") == null, "Back-to-back reactions");
        Check(pet.Tick(409_000, 299) == null && !pet.Sleeping, "Resting user disturbed");
        Check(pet.Tick(410_000, 300) == null && pet.Sleeping, "Missing sleep");
        Check(pet.Tick(500_000, 390) == null && pet.Sleeping, "Sleep interrupted");
        Check(pet.SilentReaction(500_000, "focused") == null, "Silent emote woke pet");
        Check(pet.Tick(502_000, 1) == "ears" && !pet.Sleeping, "Missing wake gesture");
        Check(pet.Tick(504_000, 1) == null, "Wake gesture repeated");

        pet.Tick(900_000, 390);
        pet.Reset(901_000);
        Check(!pet.Sleeping && pet.Tick(903_000, 1) == null, "Stale wake after reset");
        Check(pet.SilentReaction(904_000, null) == null &&
              pet.SilentReaction(904_000, "neutral") == null &&
              pet.SilentReaction(904_000, "lift") == null, "Unknown emote caused animation");
        Check(pet.SilentReaction(904_000, "cheer") == "happy", "Missing cheer");
        pet.Interact(910_000);
        Check(pet.SilentReaction(928_999, "focused") == null, "Interaction shortened cooldown");
        Check(pet.SilentReaction(929_000, "focused") == "thinking", "Cooldown failed to expire");
        Check(pet.SilentReaction(930_000, "cheer") == null, "Victory immediately displaced focus");
        Check(pet.SilentReaction(932_000, "cheer") == "happy", "Missed end of short fight");
        Check(pet.SilentReaction(935_000, "worried") == null, "Second outcome bypassed cooldown");
        pet.Reset(940_000);
        pet.SilentReaction(940_000, "focused");
        pet.Interact(942_000);
        Check(pet.SilentReaction(943_000, "cheer") == null, "Outcome displaced user interaction");
        pet.Tick(1_300_000, 360);
        pet.Interact(1_302_000);
        Check(!pet.Sleeping && pet.Tick(1_304_000, 0) == null, "Interaction woke pet twice");

        pet.Reset(0);
        string? previous = null;
        long lastStretch = -120_000;
        var seen = new HashSet<string>();
        for (long now = 65_000; now <= 2_600_000; now += 65_000)
        {
            Check(pet.Tick(now, 45) == null, "Idle gesture during absence");
            var next = pet.Tick(now, 0) ?? throw new InvalidOperationException("Missing idle gesture");
            Check(next != previous, "Same idle gesture twice");
            if (next == "stretch")
            {
                Check(now - lastStretch >= 240_000, "Stretched too often");
                lastStretch = now;
            }
            seen.Add(next);
            previous = next;
        }
        Check(seen.SetEquals(["ears", "curious", "peek", "stretch"]), "Missing idle variation");

        pet.Reset(0);
        string? Stroke(long now)
        {
            pet.Stroke(now, .2, .18);
            pet.Stroke(now + 150, .6, .18);
            return pet.Stroke(now + 300, .3, .18);
        }
        Check(Stroke(0) == "nuzzle" && Stroke(500) == null && Stroke(2_000) == "happy" &&
              Stroke(4_000) == "nuzzle" && Stroke(6_000) == "happy", "Stroke progression");
        pet.Interact(6_500);
        Check(Stroke(8_000) == "nuzzle" && Stroke(14_000) == "nuzzle", "Stale stroke sequence");

        Check(Q01Sprite.MouthFor(-1) == -1 && Q01Sprite.MouthFor(0) == 0 &&
              Q01Sprite.MouthFor(.159) == 0 && Q01Sprite.MouthFor(.16) == 1 &&
              Q01Sprite.MouthFor(.639) == 1 && Q01Sprite.MouthFor(.64) == 2 &&
              Q01Sprite.MouthFor(1) == 2, "PCM mouth levels");
        if (Q01Sprite.Installed) await CheckSprite();
        else Console.WriteLine("SKIP Q01 atlas gestures and mouth overlays (optional Q01/actions.json not installed).");
    }

    // Read the local atlas into a WPF bitmap only. No window or audio device.
    static async Task CheckSprite()
    {
        string path = PetPaths.Q01;
        var sprite = new Q01Sprite(path);
        int finished = 0;
        bool failed = false;
        sprite.Finished += () => finished++;
        sprite.Failed += () => failed = true;
        async Task WaitFor(string id)
        {
            long end = Environment.TickCount64 + 5_000;
            while (!failed && sprite.Current.Id != id && Environment.TickCount64 < end) await Task.Delay(10);
            Check(!failed && sprite.Current.Id == id, $"Q01 expected {id}, got {sprite.Current.Id}");
        }

        sprite.Play("idle", false, true);
        sprite.Play("peek", true, true);
        sprite.Advance(5);
        Check(sprite.Current.Id == "idle" && sprite.FrameIndex == 5, "Outgoing loop froze on a cold switch");
        foreach (var (clip, fallback) in new[] { ("peek", "curious"), ("stretch", "ears"), ("nuzzle", "shy") })
        {
            sprite.Play(clip, true, true);
            await WaitFor(sprite.Actions.Any(a => a.Id == clip) ? clip : fallback);
            Check(!sprite.Current.Loop, "Unexpected looping gesture");
            sprite.Advance(sprite.Current.Frames);
        }
        Check(finished == 3 && !sprite.IsAnimating, "One-shot completion");
        sprite.Play("ears", true, true);
        await WaitFor("ears");
        sprite.Play("lift", false, true);
        sprite.Advance(144);
        Check(finished == 3, "Obsolete completion escaped a switch");
        sprite.SetSpeechLevel(0);
        sprite.Play("talk", false, true);
        await WaitFor("talk");
        CheckMouths(sprite, path);
        sprite.Play("thinking", false, true);
        sprite.Play("idle", false, false);
        Check(!sprite.IsAnimating && sprite.Current.Id == "idle", "Hidden model kept animating");
    }

    static void CheckMouths(Q01Sprite sprite, string path)
    {
        const int stride = 240 * 4;
        var frame = (BitmapSource)sprite.Source;
        string file = Path.Combine(path, "talk-mouths.png");
        BitmapSource? mouths = null;
        if (sprite.Current.Frames == 48 && File.Exists(file))
        {
            using var stream = File.OpenRead(file);
            var png = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            mouths = new FormatConvertedBitmap(png.Frames[0], PixelFormats.Pbgra32, null, 0);
        }
        byte[] expected = new byte[stride * 320], actual = new byte[expected.Length], patch = new byte[96 * 96 * 4];
        for (int i = 0; i < sprite.Current.Frames; i++)
        {
            sprite.SetSpeechLevel(-1);
            sprite.Advance(i + 1);
            sprite.Advance(i);
            frame.CopyPixels(expected, stride, 0);
            for (int level = 0; level < 3; level++)
            {
                long count = sprite.FrameCount;
                sprite.SetSpeechLevel(level * .5);
                sprite.Play("talk", false, true);
                Check(sprite.FrameCount == count && sprite.FrameIndex == i, "Level restarted talk");
                sprite.Advance(i + 1);
                sprite.Advance(i);
                frame.CopyPixels(actual, stride, 0);
                if (mouths != null)
                {
                    mouths.CopyPixels(new Int32Rect(i % 12 * 96, (level * 4 + i / 12) * 96, 96, 96), patch, 384, 0);
                    for (int y = 0; y < 96; y++)
                        Buffer.BlockCopy(patch, y * 384, expected, (y + 64) * stride + 72 * 4, 384);
                }
                Check(actual.AsSpan().SequenceEqual(expected), $"Talk patch misaligned at frame {i}, mouth {level}");
            }
        }
    }
}
