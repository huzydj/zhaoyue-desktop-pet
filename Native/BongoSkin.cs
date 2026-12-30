using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// Fixed asset names only. An imported Mver layout binds visual slots to artwork,
// never to actions on the OS. No plugin, script or external path is evaluated.
internal sealed partial class BongoSkin
{
    const int W = 160, H = 120;
    readonly Rect canvas;
    readonly Layer body;
    readonly Layer? pawL, pawR, eyes;
    readonly Layer[]? poses;
    readonly Layer?[]? mania;
    readonly double lift;
    readonly List<(Layer image, Rect rect)> visible = new(5);
    int width, height;

    internal BongoSkin(string directory)
    {
        var folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(directory));
        if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new DirectoryNotFoundException("请选择实际的 Bongo 皮肤文件夹。");
        var game = FindMania(folder);
        if (game != null)
        {
            body = Read(game.FullName, "bg.png");
            var hands = game.Parent!.FullName;
            var seven = game.Name.Equals("7K", StringComparison.OrdinalIgnoreCase);
            // One representative key on each side. Never mirror physical keystrokes.
            mania = [
                Read(hands, "leftup.png"), Read(hands, "rightup.png"),
                Read(hands, seven ? "left1.png" : "left2.png"), Read(hands, seven ? "right1.png" : "right0.png"),
                Maybe(game.FullName, "1.png"), Maybe(game.FullName, seven ? "5.png" : "2.png")
            ];
        }
        else
        {
            if (!File.Exists(Path.Combine(directory, "skin.json")))
                throw new InvalidDataException("请选择含 skin.json 的 Bongo 皮肤、mania 素材或转换后的姿势目录。Live2D 请先用 BongoImport 转换。");
            using var stream = Open(directory, "skin.json", 65536);
            using var json = JsonDocument.Parse(stream);
            var skin = json.RootElement;
            if (skin.ValueKind != JsonValueKind.Object) throw new InvalidDataException("skin.json 需要是一个对象。");
            if (skin.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String &&
                format.GetString() is "bongo-poses-v1" or "bongo-mver-v1")
            {
                bool mver = format.GetString() == "bongo-mver-v1";
                bool blink = skin.TryGetProperty("blink", out var flag) && flag.ValueKind == JsonValueKind.True;
                poses = new Layer[blink ? 8 : 4];
                for (int i = 0; i < poses.Length; i++) poses[i] = Read(directory, $"pose-{i}.png");
                body = poses[0];
                if (mver) motion = ReadMver(directory, skin);
            }
            else
            {
                body = Read(directory, "bg.png");
                skin.TryGetProperty("paw_boxes", out var paws);
                pawL = Read(directory, "paw_l.png", Bounds(paws, "l"));
                pawR = Read(directory, "paw_r.png", Bounds(paws, "r"));
                if (File.Exists(Path.Combine(directory, "eyes_closed.png")))
                    eyes = Read(directory, "eyes_closed.png", Bounds(skin, "eye_box"));
                double px = 30;
                if (skin.TryGetProperty("lift", out var value) &&
                    (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out px) || !double.IsFinite(px)))
                    throw new InvalidDataException("手部抬升高度 lift 必须是数值。");
                lift = Math.Clamp(px / height, 0, .35);
            }
        }
        double scale = Math.Min(W / (double)width, H / (double)height);
        canvas = new Rect((W - width * scale) / 2, H - height * scale, width * scale, height * scale);
    }

    static DirectoryInfo? FindMania(DirectoryInfo root)
    {
        if (File.Exists(Path.Combine(root.FullName, "skin.json"))) return null;
        if (root.Name.Equals("4K", StringComparison.OrdinalIgnoreCase) ||
            root.Name.Equals("7K", StringComparison.OrdinalIgnoreCase)) return root;
        foreach (string prefix in new[] { "", "mania", "img/mania" })
            foreach (string layout in new[] { "4K", "7K" })
            {
                var child = new DirectoryInfo(Path.Combine(root.FullName, prefix, layout));
                if (!child.Exists || !File.Exists(Path.Combine(child.FullName, "bg.png"))) continue;
                for (var cur = child; cur != null && cur.FullName != root.FullName; cur = cur.Parent)
                    if ((cur.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("皮肤子目录不支持链接。");
                return child;
            }
        return null;
    }

    static FileStream Open(string root, string name, long limit)
    {
        var file = new FileInfo(Path.Combine(root, name));
        if (!file.Exists || file.Length > limit || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"皮肤缺少 {name}、文件过大或使用了文件链接。");
        return file.OpenRead();
    }

    sealed record Layer(BitmapSource Pixels, byte[] Alpha, Rect? Part = null);
    Layer? Maybe(string folder, string name) => File.Exists(Path.Combine(folder, name)) ? Read(folder, name) : null;

    Rect? Bounds(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var box) ||
            box.ValueKind == JsonValueKind.Null) return null;
        if (box.Deserialize<int[]>() is [int x, int y, int r, int b] &&
            x >= 0 && y >= 0 && r > x && b > y && r <= width && b <= height)
            return new Rect(x, y, r - x, b - y);
        throw new InvalidDataException($"skin.json 中 {name} 需要画布内的 [左, 上, 右, 下]。");
    }

    Layer Read(string folder, string name, Rect? bounds = null, bool trim = false)
    {
        using var input = Open(folder, name, 32 * 1024 * 1024);
        Span<byte> header = stackalloc byte[24];
        input.ReadExactly(header);
        int w = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int h = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if (!header[..8].SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }) ||
            !header[12..16].SequenceEqual("IHDR"u8) || w is < 1 or > 4096 || h is < 1 or > 4096)
            throw new InvalidDataException($"{name} 应为边长不超过 4096 的 PNG。");
        if (width != 0 && (w != width || h != height))
            throw new InvalidDataException($"{name} 应与背景的 {width}×{height} 画布对齐。");
        (width, height) = (w, h);
        input.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = input;
        if (w > 640 || h > 480)
        {
            if (w * 3 > h * 4) image.DecodePixelWidth = 640;
            else image.DecodePixelHeight = 480;
        }
        image.EndInit();
        var rgba = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        var stride = rgba.PixelWidth * 4;
        var bytes = new byte[stride * rgba.PixelHeight];
        rgba.CopyPixels(bytes, stride, 0);
        if (bounds is { } box)
        {
            int l = (int)(box.Left * rgba.PixelWidth / width), r = (int)Math.Ceiling(box.Right * rgba.PixelWidth / width);
            int t = (int)(box.Top * rgba.PixelHeight / height), b = (int)Math.Ceiling(box.Bottom * rgba.PixelHeight / height);
            for (int j = 0; j < rgba.PixelHeight; j++)
            {
                var row = bytes.AsSpan(j * stride, stride);
                if (j < t || j >= b) row.Clear();
                else { row[..(4 * l)].Clear(); row[(4 * r)..].Clear(); }
            }
        }
        var alpha = new byte[bytes.Length / 4];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = bytes[4 * i + 3];
        if (trim) return TrimLayer(bytes, alpha, rgba.PixelWidth, rgba.PixelHeight);
        // Keep only the scaled pixels, not WIC's full source/decoder graph.
        var source = BitmapSource.Create(rgba.PixelWidth, rgba.PixelHeight, 96, 96,
            PixelFormats.Pbgra32, null, bytes, stride);
        source.Freeze();
        return new Layer(source, alpha);
    }

    void Paint(DrawingContext dc, Layer? layer, Rect rect)
    {
        if (layer == null) return;
        if (layer.Part is { } p)
            rect = new Rect(rect.X + rect.Width * p.X, rect.Y + rect.Height * p.Y,
                rect.Width * p.Width, rect.Height * p.Height);
        dc.DrawImage(layer.Pixels, rect);
        visible.Add((layer, rect));
    }

    internal bool UsesGamepad => motion?.Mode == "gamepad";

    internal void Draw(DrawingContext dc, DeskPose pose)
    {
        bool blink = pose.Blink || pose.Amount("sleep") > .65;
        if (motion == null) Draw(dc, pose.Left, pose.Right, pose.Turn, blink);
        else DrawMver(dc, pose, blink);
    }

    internal void Draw(DrawingContext dc, double left, double right, double turn, bool blink)
    {
        visible.Clear();
        void Put(Layer? layer, Rect rect) => Paint(dc, layer, rect);
        bool l = left >= .5, r = right >= .5;
        if (poses != null)
        {
            Put(poses[(l ? 1 : 0) + (r ? 2 : 0) + (blink && poses.Length == 8 ? 4 : 0)], canvas);
            return;
        }
        Put(body, canvas);
        if (mania != null)
        {
            if (l) Put(mania[4], canvas);
            if (r) Put(mania[5], canvas);
            Put(mania[l ? 2 : 0], canvas);
            Put(mania[r ? 3 : 1], canvas);
            return;
        }
        // Moon PNG hands and eyelids are registered to the full-size scene.
        Rect Hand(double down) => new(canvas.X + Math.Clamp(turn, -1, 1) * canvas.Width * .025,
            canvas.Y - (1 - Math.Clamp(down, 0, 1)) * canvas.Height * lift, canvas.Width, canvas.Height);
        Put(pawL, Hand(left));
        Put(pawR, Hand(right));
        if (blink) Put(eyes, canvas);
    }

    internal bool Opaque(double x, double y)
    {
        if (!(x >= 0 && x < 1 && y >= 0 && y < 1)) return false;
        x *= W;
        y *= H;
        foreach (var (layer, box) in visible)
        {
            if (!box.Contains(x, y)) continue;
            int w = layer.Pixels.PixelWidth, h = layer.Pixels.PixelHeight;
            int i = (int)((x - box.Left) * w / box.Width), j = (int)((y - box.Top) * h / box.Height);
            if (i < w && j < h && layer.Alpha[j * w + i] >= 16) return true;
        }
        return false;
    }
}
