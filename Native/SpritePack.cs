using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// PNG-only data. Count the actual referenced files, never trust budget_audit.
internal sealed class SpritePack
{
    internal static readonly string[] Moods =
        ["happy","playful","warm","shy","surprised","sad","angry","sleepy","focused"];
    static readonly string[] States =
        ["idle","talk","blink","talk-blink","listening","thinking","retry"];
    readonly Dictionary<string,string> frames = new();
    readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,BitmapSource> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly string root;
    readonly int width, height;
    internal int ImageCount => files.Count;
    internal Int32Rect? Viewport { get; }
    internal BitmapSource Idle { get; }

    internal SpritePack(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
            !path.EndsWith(".sprite.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本机的 .sprite.json 文件。");
        var file = new FileInfo(path);
        root = file.DirectoryName!;
        if (new DriveInfo(root).DriveType == DriveType.Network)
            throw new InvalidDataException("请先把皮肤保存到本地磁盘。");
        for (var dir = file.Directory; dir != null; dir = dir.Parent) AvatarPack.RequireLocal(dir);
        AvatarPack.RequireLocal(file);
        if (file.Length is < 2 or > 262144 || JsonNode.Parse(File.ReadAllText(file.FullName)) is not JsonObject data ||
            data["schema"]?.GetValue<string>() != "crescentcat-sprite-v1" ||
            data["canvas"] is not JsonObject canvas || data["base_states"] is not JsonObject basic)
            throw new InvalidDataException("无法识别 PNG 对话清单。");
        static int Number(JsonObject obj, string key) => obj[key]?.GetValue<int>() ??
            throw new InvalidDataException($"缺少尺寸参数 {key}。");
        width = Number(canvas,"width");
        height = Number(canvas,"height");
        if (width is < 1 or > 4096 || height is < 1 or > 4096)
            throw new InvalidDataException("PNG 画布单边须为 1–4096 像素。");
        if (data["closeup_viewport"] is JsonObject crop)
        {
            int x = Number(crop,"x"), y = Number(crop,"y"), w = Number(crop,"width"), h = Number(crop,"height");
            if (x < 0 || y < 0 || w < 1 || h < 1 || x > width-w || y > height-h)
                throw new InvalidDataException("近景取景框超出画布。");
            Viewport = new(x,y,w,h);
        }
        void Add(JsonObject states, string prefix)
        {
            foreach (var (key, value) in states)
            {
                string state = key switch { "talk_blink" => "talk-blink", "speaking" => "talk", _ => key };
                if (!States.Contains(state) || value is not JsonValue v || !v.TryGetValue<string>(out var name) ||
                    !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !frames.TryAdd(prefix + state, name))
                    throw new InvalidDataException($"无效的 PNG 帧 {prefix}{key}，请使用清单同目录的 PNG 文件名。");
                if (!files.Add(name)) continue;
                if ((long)width * height * files.Count > 64_000_000)
                    throw new InvalidDataException("去重后图像总量超过 6400 万像素。");
                using var check = Open(name);
            }
        }
        Add(basic,"");
        if (!frames.ContainsKey("idle")) throw new InvalidDataException("缺少待机图 idle。");
        if (data["emotions"] is JsonObject emotions)
            foreach (var (mood, entry) in emotions)
            {
                if (!Moods.Contains(mood) || entry is not JsonObject states)
                    throw new InvalidDataException($"无效的情绪映射 {mood}。");
                Add(states,mood+"/");
            }
        Idle = Decode(frames["idle"]);
    }

    FileStream Open(string name)
    {
        var file = new FileInfo(Path.Combine(root,name));
        AvatarPack.RequireLocal(file);
        var stream = file.OpenRead();
        try
        {
            Span<byte> header = stackalloc byte[24];
            stream.ReadExactly(header);
            if (stream.Length > 16 * 1024 * 1024 ||
                BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504E470D0A1A0AUL ||
                BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != 13 || !header[12..16].SequenceEqual("IHDR"u8) ||
                BinaryPrimitives.ReadInt32BigEndian(header[16..]) != width ||
                BinaryPrimitives.ReadInt32BigEndian(header[20..]) != height)
                throw new InvalidDataException($"请检查 {name} 的 PNG 格式、画布尺寸或 16 MiB 限制。");
            stream.Position = 0;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal string Select(string? mood, string phase, bool mouth, bool blink)
    {
        string state = phase == "speaking" ? mouth ? "talk" : "idle" : phase;
        string? Find(string key) => frames.GetValueOrDefault((mood == null ? "" : mood+"/") + key);
        if (blink && Find(state == "talk" ? "talk-blink" : "blink") is { } closed) return closed;
        return Find(state) ?? Find("idle") ?? frames.GetValueOrDefault(state) ?? frames["idle"];
    }

    BitmapSource Decode(string name)
    {
        using var stream = Open(name);
        var png = new BitmapImage();
        png.BeginInit();
        png.CacheOption = BitmapCacheOption.OnLoad;
        png.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        png.StreamSource = stream;
        double scale = Math.Min(1, Math.Min(384.0/width,512.0/height));
        png.DecodePixelWidth = Math.Max(1,(int)Math.Round(width*scale));
        png.DecodePixelHeight = Math.Max(1,(int)Math.Round(height*scale));
        png.EndInit();
        png.Freeze();
        var image = new FormatConvertedBitmap(png,PixelFormats.Pbgra32,null,0);
        image.Freeze();
        return image;
    }

    internal BitmapSource Get(string name)
    {
        if (name == frames["idle"]) return Idle;
        if (cache.TryGetValue(name, out var ready)) return ready;
        if (!files.Contains(name)) throw new InvalidDataException("未登记的图片。");
        var image = Decode(name);
        if (cache.Count >= 10) cache.Remove(cache.Keys.First());
        return cache[name] = image;
    }

    internal BitmapSource Crop(BitmapSource image)
    {
        if (Viewport is not { } v) return image;
        double sx = (double)image.PixelWidth/width, sy = (double)image.PixelHeight/height;
        int x = (int)(v.X*sx), y = (int)(v.Y*sy);
        var crop = new CroppedBitmap(image,new Int32Rect(x,y,
            Math.Min(image.PixelWidth,(int)Math.Ceiling((v.X+v.Width)*sx))-x,
            Math.Min(image.PixelHeight,(int)Math.Ceiling((v.Y+v.Height)*sy))-y));
        crop.Freeze();
        return crop;
    }
}
