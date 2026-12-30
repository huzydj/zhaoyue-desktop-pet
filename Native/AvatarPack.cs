using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Zhaoyue;

// The selected folder supplies data. Only the built-in viewer and the three
// separately installed runtime files can supply scripts. No HTTP listener.
internal sealed class AvatarPack
{
    internal const string Origin = "https://avatar.invalid/";
    readonly Dictionary<string, (string File, string Type)> files = new(StringComparer.Ordinal);
    readonly string root;
    readonly byte[] manifest;

    internal AvatarPack(string directory, string? runtime = null)
    {
        if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("请选择本地模型文件夹。");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (new DriveInfo(root).DriveType == DriveType.Network)
            throw new InvalidDataException("请先将模型复制到本地磁盘。");
        for (var parent = new DirectoryInfo(root); parent != null; parent = parent.Parent)
            RequireLocal(parent);
        var candidates = Directory.GetFiles(root, "*.model3.json");
        if (candidates.Length != 1) throw new InvalidDataException("目录中应有一个 .model3.json。");
        var model = candidates[0];
        Add("model/avatar.model3.json", model, "application/json");
        // Some exporters write a UTF-8 signature and blank optional references.
        // Hand the viewer the same manifest we checked. Leave the original alone.
        if (JsonNode.Parse(File.ReadAllText(model)) is not JsonObject json ||
            json["FileReferences"] is not JsonObject refs ||
            refs["Moc"] is not JsonValue moc || refs["Textures"] is not JsonArray { Count: > 0 } textures)
            throw new InvalidDataException("模型缺少 Moc 或纹理清单。");
        Include(moc);
        foreach (var entry in textures) Include(entry);
        foreach (string key in new[] { "Physics", "Pose", "UserData", "DisplayInfo", "Expressions", "Motions" })
            if (Blank(refs[key])) refs.Remove(key);
        foreach (string key in new[] { "Physics", "Pose", "UserData" })
            if (refs[key] is { } reference) Include(reference);
        if (refs["Expressions"] is { } expressions) Clips(expressions);
        if (refs["Motions"] is { } motions)
        {
            if (motions is not JsonObject groups) throw new InvalidDataException("模型动作应按组列出。");
            foreach (var group in groups.ToArray())
            {
                if (Blank(group.Value)) groups.Remove(group.Key);
                else Clips(group.Value!);
            }
        }
        manifest = JsonSerializer.SerializeToUtf8Bytes(json);
        if (File.Exists(Path.Combine(root, "avatar.json")))
            Add("profile.json", Path.Combine(root, "avatar.json"), "application/json");
        runtime ??= Path.Combine(Backend.DirectoryPath, "live2d-runtime");
        foreach (string script in new[] { "live2dcubismcore.min.js", "pixi.min.js", "cubism4.min.js" })
        {
            var file = Path.Combine(runtime, script);
            if (!File.Exists(file)) throw new InvalidDataException("请先按 Live2D 说明在 data/live2d-runtime 安装运行库。");
            Add(script, file, "text/javascript");
        }
    }

    static bool Blank(JsonNode? node) => node == null ||
        (node is JsonValue value && value.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text));

    void Clips(JsonNode clips)
    {
        if (clips is not JsonArray entries) throw new InvalidDataException("动作和表情应列为数组。");
        foreach (var clip in entries)
        {
            if (clip is not JsonObject item) throw new InvalidDataException("缺少动作或表情文件。");
            Include(item["File"]);
        }
    }

    internal static void RequireLocal(FileSystemInfo info)
    {
        // Compression and hydrated cloud files can also be reparse points.
        const FileAttributes remote = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
        var attributes = File.GetAttributes(info.FullName);
        if ((attributes & remote) != 0)
            throw new InvalidDataException("模型文件尚未离线保存。请先将模型完整下载到本机。");
        if (attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget != null)
            throw new InvalidDataException("请使用本地文件，不要使用目录联接或符号链接。");
    }

    void Include(JsonNode? element)
    {
        if (element is not JsonValue reference || !reference.TryGetValue<string>(out var text))
            throw new InvalidDataException("模型引用需要填写相对文件名。");
        string path = text.Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (path.Length == 0 || Path.IsPathRooted(path) || path.IndexOfAny([':', '#', '?', '%']) >= 0 ||
            path.Split('/').Any(x => x is "" or "." or ".." || x.EndsWith('.') || x.EndsWith(' ')))
            throw new InvalidDataException("模型引用必须位于所选文件夹。");
        string type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".moc3" => "application/octet-stream", ".json" => "application/json",
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp",
            _ => throw new InvalidDataException("模型引用了不支持的资源类型。")
        };
        string file = root;
        foreach (string segment in path.Split('/'))
        {
            file = Path.Combine(file, segment);
            RequireLocal(new FileInfo(file));
        }
        Add("model/" + path, file, type);
    }

    void Add(string key, string file, string type)
    {
        var info = new FileInfo(file);
        RequireLocal(info);
        if (info.Length is < 1 or > 128 * 1024 * 1024)
            throw new InvalidDataException("请检查模型文件的格式和大小。");
        files[key] = (file, type);
    }

    internal (Stream Data, string Type)? Resource(string url)
    {
        if (!url.StartsWith(Origin, StringComparison.Ordinal) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        string key = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
        if (key is "index.html" or "viewer.js" or "performance.js")
        {
            var stream = typeof(AvatarPack).Assembly.GetManifestResourceStream("Avatar." + key);
            return stream == null ? null : (stream, key == "index.html" ? "text/html; charset=utf-8" : "text/javascript");
        }
        if (key == "model/avatar.model3.json")
            return (new MemoryStream(manifest, writable: false), "application/json");
        if (files.TryGetValue(key, out var item))
            return (new MemoryStream(File.ReadAllBytes(item.File), writable: false), item.Type);
        if (key == "profile.json") return (new MemoryStream("{}"u8.ToArray()), "application/json");
        return null;
    }
}
