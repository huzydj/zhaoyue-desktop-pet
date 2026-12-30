using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frame = Zhaoyue.VPetPack.Frame;

namespace Zhaoyue;

internal sealed class VPetSprite : FrameworkElement
{
    readonly VPetPack pack;
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    readonly Dictionary<string, (BitmapSource Image, long Stamp)> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly BitmapSource idle;
    readonly string idlePath;
    readonly byte[] sample = new byte[4];
    BitmapSource image;
    Frame[] frames = [];
    int index, repeat;
    long stamp, bytes;
    string action = "idle";
    bool once, active, loading, waiting;
    string? wanted;
    internal event Action? Finished;
    internal bool IsAnimating => timer.IsEnabled || waiting;
    internal long FrameCount { get; private set; }

    internal VPetSprite(string directory)
    {
        pack = new(directory);
        var first = pack.For("idle");
        var frame = first.Start.Concat(first.Loop).Concat(first.End).First();
        idlePath = frame.Path;
        idle = image = Decode(idlePath);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (++index == frames.Length)
            {
                if (once) { Finished?.Invoke(); return; }
                index = repeat;
            }
            Show();
        };
        Unloaded += (_, _) => Play("idle", false, false);
    }

    internal void Play(string clip, bool once, bool active)
    {
        if (this.active == active && this.once == once && action == clip) return;
        timer.Stop();
        wanted = null;
        waiting = false;
        // Only a natural return to idle plays the closing pose. A new action
        // has priority, and landing already maps to Raised_Static/C_End.
        var close = this.active && !this.once && pack.For(action) != pack.For("idle") && clip == "idle" && !once
            ? pack.For(action).End : Array.Empty<Frame>();
        this.active = active;
        this.once = once;
        action = clip;
        if (!active)
        {
            cache.Clear();
            bytes = 0;
            image = idle;
            InvalidateVisual();
            return;
        }

        var sequence = pack.For(clip);
        frames = [.. close, .. sequence.Start, .. sequence.Loop];
        if (once || frames.Length == close.Length) frames = [.. frames, .. sequence.End];
        repeat = sequence.Loop.Length != 0 ? close.Length + sequence.Start.Length : close.Length;
        index = 0;
        Show();
    }

    void Show()
    {
        string path = frames[index].Path;
        if (path == idlePath) Present(idle);
        else if (cache.TryGetValue(path, out var hit))
        {
            cache[path] = (hit.Image, ++stamp);
            Present(hit.Image);
        }
        else
        {
            waiting = true;
            Request(path);
        }
    }

    void Present(BitmapSource ready)
    {
        waiting = false;
        image = ready;
        FrameCount++;
        InvalidateVisual();
        int next = index + 1 < frames.Length ? index + 1 : once ? -1 : repeat;
        if (next == index) return; // A single still image does not require a timer.
        timer.Interval = TimeSpan.FromMilliseconds(frames[index].Milliseconds);
        timer.Start();
        if (next >= 0 && frames[next].Path != idlePath && !cache.ContainsKey(frames[next].Path)) Request(frames[next].Path);
    }

    // One background decode and one replaceable request, including lookahead.
    // A stale completion may warm the cache but must not advance the new clip.
    async void Request(string path)
    {
        wanted = path;
        if (loading) return;
        loading = true;
        try
        {
            while (wanted is { } file)
            {
                wanted = null;
                BitmapSource ready;
                try { ready = await Task.Run(() => Decode(file)); }
                catch (Exception e) when (Q01Sprite.AssetError(e) || e is OverflowException) { ready = idle; }
                if (!active) break;
                Remember(file, ready);
                if (wanted == file) wanted = null;
                if (waiting && frames[index].Path == file) Present(ready);
            }
        }
        finally { loading = false; }
    }

    void Remember(string path, BitmapSource bitmap)
    {
        static long Size(BitmapSource b) => (long)b.PixelWidth * b.PixelHeight * 4;
        if (cache.Remove(path, out var previous)) bytes -= Size(previous.Image);
        cache[path] = (bitmap, ++stamp);
        bytes += Size(bitmap);
        while (bytes > 24 * 1024 * 1024 || cache.Count > 96)
        {
            var oldest = cache.MinBy(p => p.Value.Stamp);
            cache.Remove(oldest.Key);
            bytes -= Size(oldest.Value.Image);
        }
    }

    BitmapSource Decode(string path)
    {
        pack.CheckFrame(path);
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        int w = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int h = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if (stream.Length > 16 * 1024 * 1024 || w is <= 0 or > 4096 || h is <= 0 or > 4096 ||
            BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504E470D0A1A0AUL ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != 13 || !header[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("VPet PNG 格式或尺寸不受支持。");
        stream.Position = 0;
        var png = new BitmapImage();
        png.BeginInit();
        png.CacheOption = BitmapCacheOption.OnLoad;
        png.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        png.StreamSource = stream;
        double scale = Math.Min(1, Math.Min(360.0 / w, 480.0 / h));
        png.DecodePixelWidth = Math.Max(1, (int)Math.Round(w * scale));
        png.DecodePixelHeight = Math.Max(1, (int)Math.Round(h * scale));
        png.EndInit();
        png.Freeze();
        if (png.Format == PixelFormats.Pbgra32) return png;
        var pixels = new FormatConvertedBitmap(png, PixelFormats.Pbgra32, null, 0);
        pixels.Freeze();
        return pixels;
    }

    Rect ContentRect()
    {
        double width = ActualWidth > 0 ? ActualWidth : 120;
        double height = ActualHeight > 0 ? ActualHeight : 160;
        double scale = Math.Min(width / image.PixelWidth, height / image.PixelHeight);
        double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
        return new Rect((width - w) / 2, height - h, w, h);
    }

    protected override void OnRender(DrawingContext dc) => dc.DrawImage(image, ContentRect());

    internal bool Opaque(double x, double y)
    {
        if (!(x >= 0 && x < 1 && y >= 0 && y < 1)) return false;
        Rect area = ContentRect();
        double u = (x * (ActualWidth > 0 ? ActualWidth : 120) - area.Left) / area.Width;
        double v = (y * (ActualHeight > 0 ? ActualHeight : 160) - area.Top) / area.Height;
        if (u < 0 || u >= 1 || v < 0 || v >= 1) return false;
        image.CopyPixels(new Int32Rect((int)(u * image.PixelWidth), (int)(v * image.PixelHeight), 1, 1), sample, 4, 0);
        return sample[3] >= 16;
    }
}
