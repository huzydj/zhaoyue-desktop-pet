using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class EventFrameChecks
{
    static TimeSpan At(int tick) => TimeSpan.FromMilliseconds(tick * 900);

    static BitmapSource Image(int tick)
    {
        var pixels = new byte[64 * 36 * 3];
        Array.Fill(pixels, (byte)(32 + 24 * tick));
        var frame = BitmapSource.Create(64, 36, 96, 96, PixelFormats.Bgr24, null, pixels, 64 * 3);
        frame.Freeze();
        return frame;
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Event frames: " + message);
    }

    // Sample the actual encoded JPEG at the center of each tile. No screen captures or files.
    static void CheckJpeg(byte[]? jpeg, params int[] ticks)
    {
        Check(jpeg is { Length: > 0 and <= CompanionFrames.MaxBytes }, "invalid JPEG size");
        using var stream = new MemoryStream(jpeg!);
        var image = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        Check(ticks.Length == 1 ? rgb.PixelWidth == 64 : rgb.PixelWidth == 1200 && rgb.PixelHeight == 732,
            "unexpected layout");
        for (int i = 0; i < ticks.Length; i++)
        {
            var pixel = new byte[3];
            int x = ticks.Length == 1 ? 32 : i % 2 * 600 + 300;
            int y = ticks.Length == 1 ? 18 : i / 2 * 366 + 197;
            rgb.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 3, 0);
            Check(Math.Abs(pixel[0] - (32 + 24 * ticks[i])) < 4, $"wrong image at slot {i}");
        }
    }

    static void Replay(int interval, int length, int expectedBase, int expectedSaved)
    {
        var image = Image(0);
        CompanionFrames.Frame Shot(int i) => new(At(i + 3), image, [], i + 4);
        bool Hit(CompanionFrames.Frame frame) => frame.Version >= 4 && frame.Version < 4 + length;
        int period = (interval * 1000 + 899) / 900;
        int baseline = 0, saved = 0;
        for (int d = 0; d < period; d++)
        for (int s = 0; s < 3; s++)
        {
            var recent = Enumerable.Range(d - 3, 4).Select(Shot).ToArray();
            var key = s < length && s + 1 <= d && At(d - s) <= TimeSpan.FromSeconds(15) ? Shot(s) : null;
            if (CompanionFrames.Select(recent, null).Any(Hit)) baseline++;
            var selected = CompanionFrames.Select(recent, key);
            if (selected.Any(Hit)) saved++;
            Check(selected.Count == 4 && selected[^1] == recent[^1] &&
                selected.Select(f => f.Version).Distinct().Count() == 4 &&
                selected.SequenceEqual(selected.OrderBy(f => f.At)), "order, count, duplicate or newest");
        }
        Console.WriteLine($"Event replay {interval}s, {length} ticks: {baseline}/{period * 3} -> {saved}/{period * 3}");
        Check(baseline == expectedBase && saved == expectedSaved, "coverage changed");
    }

    internal static void Run()
    {
        Replay(12, 1, 12, 22);
        Replay(8, 1, 12, 17);
        Replay(8, 2, 15, 23);
        Replay(8, 3, 18, 27);
        Replay(5, 1, 12, 14);

        var frames = new CompanionFrames();
        var shots = Enumerable.Range(0, 8).Select(Image).ToArray();
        void Add(int tick) => frames.Add(At(tick), shots[tick]);
        bool Keep(int tick, string kind) => frames.KeepEvent(At(tick), tick + 1, shots[tick], kind);
        for (int i = 0; i <= 5; i++) Add(i);
        Check(!Keep(6, "loss") && !Keep(1, "battle"), "accepted invalid version or event type");
        Check(Keep(0, "reward") && !frames.HasOutcome(At(5)), "reward was treated as outcome");
        Check(Keep(1, "loss") && Keep(1, "loss") && !Keep(4, "reward") && frames.HasOutcome(At(5)),
            "lost delayed outcome or replaced it with a reward");
        CheckJpeg(frames.Single(At(5)), 5);
        CheckJpeg(frames.Story(At(5)), 1, 3, 4, 5);
        Check(!frames.HasEvent(At(5)) && frames.Story(At(5)) == null, "event was sent twice");
        Add(6);
        Check(!Keep(5, "win"), "late classification replayed an observed version");
        Check(Keep(6, "win"), "fresh outcome rejected");
        CheckJpeg(frames.Story(At(6)), 3, 4, 5, 6);

        frames.Clear();
        Add(0);
        Check(Keep(0, "win") && frames.Story(At(1)) == null && frames.HasOutcome(At(1)), "premature send");
        CheckJpeg(frames.Story(At(3)), 0);
        Check(!frames.HasEvent(At(3)), "static candidate not released");
        frames.Clear();
        for (int i = 0; i <= 5; i++) Add(i);
        Check(Keep(0, "win") && frames.HasEvent(TimeSpan.FromSeconds(15)), "event expired too early");
        frames.Prune(TimeSpan.FromMilliseconds(15001));
        Check(!frames.HasEvent(At(17)), "event expired too late");
        CheckJpeg(frames.Story(At(17)), 2, 3, 4, 5);
        frames.Clear();
        Add(0);
        Check(Keep(0, "reward"), "fresh reward rejected");
        frames.ClearEvent();
        Check(!frames.HasEvent(At(0)), "cancelled candidate retained");
        Add(1);
        Check(Keep(1, "loss"), "fresh outcome rejected");
        frames.Clear();
        Check(!frames.HasEvent(At(1)) && !Keep(1, "loss") && frames.Story(At(1)) == null,
            "frame survived reset");
    }
}
