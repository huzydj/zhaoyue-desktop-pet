using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

sealed class CompanionFrames
{
    internal const int MaxBytes = 600_000;
    static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);
    static readonly Typeface Caption = new("Segoe UI");
    readonly List<Frame> changed = new(4);
    Frame? latest;
    (Frame Shot, bool Outcome)? saved;
    int version;
    int observed;

    internal int Version => version;
    internal static byte[] EncodeLocal(BitmapSource frame, int longEdge = 960) => Encode(Fit(frame, longEdge));

    internal sealed record Frame(TimeSpan At, BitmapSource Image, byte[] Signature, int Version);

    internal void Add(TimeSpan time, BitmapSource bitmap)
    {
        var scaled = Fit(bitmap, 1600);
        var signature = Signature(scaled);
        var previous = latest;
        Trim(time);
        bool duplicate = changed.Count > 0 && !HasChanged(changed[^1].Signature, signature);
        // Refreshing the 15-second history with an unchanged screen is not a new scene.
        if (!duplicate && (changed.Count > 0 || previous == null || HasChanged(previous.Signature, signature))) version++;
        latest = new Frame(time, scaled, signature, version);
        if (duplicate) return;
        changed.Add(latest);
        if (changed.Count > 4) changed.RemoveAt(0);
    }

    internal bool KeepEvent(TimeSpan at, int version, BitmapSource image, string kind)
    {
        if (kind is not ("win" or "loss" or "reward") || version <= observed || version > this.version ||
            latest is null || at < TimeSpan.Zero || at > latest.At || latest.At - at > Lifetime) return false;
        bool outcome = kind is "win" or "loss";
        if (saved is { } old)
        {
            if (old.Shot.Version == version) return true;
            if (old.Outcome && !outcome || old.Outcome == outcome && old.Shot.Version > version) return false;
        }

        // The classifier can finish after the original capture has rolled out of the four slots.
        var shot = changed.Find(f => f.Version == version && f.At == at);
        if (shot == null)
        {
            var scaled = Fit(image, 1600);
            shot = new Frame(at, scaled, Signature(scaled), version);
        }
        saved = (shot, outcome);
        return true;
    }

    internal void ClearEvent() => saved = null;
    internal bool HasEvent(TimeSpan now) => saved is { } item && now - item.Shot.At <= Lifetime;
    internal bool HasOutcome(TimeSpan now) => HasEvent(now) && saved is { Outcome: true };

    // Only a displaced frame needs a slot. Keep the rolling history intact for the next observation.
    internal static IReadOnlyList<Frame> Select(IReadOnlyList<Frame> recent, Frame? key)
    {
        if (key == null) return recent;
        foreach (var frame in recent)
            if (frame.Version == key.Version) return recent;
        var result = new List<Frame>(4) { key };
        for (int i = Math.Max(0, recent.Count - 3); i < recent.Count; i++) result.Add(recent[i]);
        result.Sort((a, b) => a.At.CompareTo(b.At));
        return result;
    }

    internal byte[]? Story(TimeSpan time, bool newScene = false)
    {
        Trim(time);
        if (changed.Count == 0 || observed == version) return null;
        var frames = Select(changed, saved?.Shot);
        if (frames.Count == 1)
        {
            // A static document may never provide a second distinct frame.
            if ((observed != 0 && !newScene && saved == null) || time - frames[0].At < TimeSpan.FromSeconds(2)) return null;
            var single = Encode(frames[0].Image);
            observed = version;
            ClearEvent();
            return single;
        }
        const int width = 600, height = 338, label = 28;
        int rows = (frames.Count + 1) / 2;
        var surface = new DrawingVisual();
        using (var draw = surface.RenderOpen())
        {
            draw.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width * 2, (height + label) * rows));
            for (int i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                int x = i % 2 * width, y = i / 2 * (height + label);
                TimeSpan offset = frame.At - frames[0].At;
                var caption = new FormattedText($"T+{offset.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s",
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Caption, 16, Brushes.White, 1);
                draw.DrawText(caption, new Point(x + 10, y + 4));
                double scale = Math.Min((double)width / frame.Image.PixelWidth, (double)height / frame.Image.PixelHeight);
                double w = frame.Image.PixelWidth * scale, h = frame.Image.PixelHeight * scale;
                draw.DrawImage(frame.Image, new Rect(x + (width - w) / 2, y + label + (height - h) / 2, w, h));
            }
        }
        var sheet = new RenderTargetBitmap(width * 2, (height + label) * rows, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(surface);
        var jpeg = Encode(sheet);
        observed = version;
        ClearEvent();
        return jpeg;
    }

    internal byte[]? Single(TimeSpan time)
    {
        Trim(time);
        return latest is { } frame ? Encode(frame.Image) : null;
    }

    internal void Clear()
    {
        changed.Clear();
        latest = null;
        ClearEvent();
        observed = version = 0;
    }

    internal void Prune(TimeSpan time) => Trim(time);

    void Trim(TimeSpan time)
    {
        changed.RemoveAll(frame => time - frame.At > Lifetime);
        if (latest is { } frame && time - frame.At > Lifetime) latest = null;
        if (!HasEvent(time)) ClearEvent();
    }

    static BitmapSource Fit(BitmapSource bitmap, int maximum)
    {
        int edge = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        if (edge <= maximum) return bitmap;
        double factor = (double)maximum / edge;
        var scaled = new TransformedBitmap(bitmap, new ScaleTransform(factor, factor));
        // Materialize the resized image so a buffered frame cannot keep a full-resolution capture alive.
        int stride = (scaled.PixelWidth * scaled.Format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * scaled.PixelHeight];
        scaled.CopyPixels(pixels, stride, 0);
        var result = BitmapSource.Create(scaled.PixelWidth, scaled.PixelHeight, 96, 96, scaled.Format, scaled.Palette, pixels, stride);
        result.Freeze();
        return result;
    }

    static byte[] Signature(BitmapSource source)
    {
        const int width = 64, height = 36;
        var reduced = new TransformedBitmap(source, new ScaleTransform(
            (double)width / source.PixelWidth, (double)height / source.PixelHeight));
        var rgb = new FormatConvertedBitmap(reduced, PixelFormats.Bgr24, null, 0);
        var pixels = new byte[rgb.PixelWidth * rgb.PixelHeight * 3];
        rgb.CopyPixels(pixels, rgb.PixelWidth * 3, 0);
        return pixels;
    }

    static bool HasChanged(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return true;
        int different = 0;
        for (int i = 0; i < a.Length; i += 3)
        {
            int delta = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
            if (delta >= 42 && ++different >= 8) return true;
        }
        return false;
    }

    internal static bool IsBlank(BitmapSource source)
    {
        if (source.PixelWidth < 2 || source.PixelHeight < 2) return true;
        var rgb = Signature(source);
        byte low = 255, high = 0;
        foreach (byte channel in rgb)
        {
            low = Math.Min(low, channel);
            high = Math.Max(high, channel);
            if (high > 20 || high - low > 8) return false;
        }
        return true;
    }

    internal static byte[] Encode(BitmapSource bitmap)
    {
        for (int edge = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight); ; edge = Math.Max(128, edge * 3 / 4))
        {
            var sized = Fit(bitmap, edge);
            foreach (int quality in new[] { 88, 75, 61, 49 })
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(sized));
                using var buffer = new MemoryStream();
                encoder.Save(buffer);
                if (buffer.Length <= MaxBytes) return buffer.ToArray();
            }
            if (edge <= 128) break;
        }
        throw new InvalidOperationException("无法生成符合大小限制的窗口画面。");
    }
}
