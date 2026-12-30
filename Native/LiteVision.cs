using System;
using System.IO;
using System.Text.Json;

namespace Zhaoyue;

internal sealed record LiteVisionOptions(bool Enabled = false, string Root = "", int IntervalMs = 2500,
    int LongEdge = 1280, int GpuLayers = 99, bool Strict = false);

internal static partial class LiteVision
{
    internal const string Model = "MiniCPM-V-4_7-1B-Q4_K_M.gguf";
    internal const string Projector = "mmproj-model-f16.gguf";
    const string Config = "lite-vision.json";
    internal static LiteVisionOptions Read(string dir)
    {
        try
        {
            var options = JsonSerializer.Deserialize<LiteVisionOptions>(File.ReadAllText(Path.Combine(dir, Config)));
            return options == null ? new() : Normalize(options);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal static LiteVisionOptions Normalize(LiteVisionOptions o) => o with
    {
        Root = o.Root?.Trim() ?? "", IntervalMs = Math.Clamp(o.IntervalMs, 900, 60000),
        LongEdge = Math.Clamp(o.LongEdge, 480, 1920), GpuLayers = Math.Clamp(o.GpuLayers, 0, 99)
    };

    internal static void Save(string dir, LiteVisionOptions o)
    {
        o = Normalize(o);
        if (o.Enabled) Files(o);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Config);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(o));
        File.Move(temp, path, true);
    }

    internal static (string Server, string Model, string Projector) Files(LiteVisionOptions o)
    {
        if (!Path.IsPathFullyQualified(o.Root) || o.Root.StartsWith(@"\\"))
            throw new DirectoryNotFoundException("请选择本地组件目录。");
        var server = Path.Combine(o.Root, "runtime", o.GpuLayers == 0 ? "cpu" : "cuda", "llama-server.exe");
        if (o.GpuLayers == 0 && !File.Exists(server)) server = Path.Combine(o.Root, "runtime", "cuda", "llama-server.exe");
        var weights = Path.Combine(o.Root, "models", "MiniCPM-V");
        var model = Path.Combine(weights, Model);
        var projector = Path.Combine(weights, Projector);
        foreach (var path in new[] { server, model, projector })
            if (!File.Exists(path)) throw new FileNotFoundException($"组件缺少 {Path.GetFileName(path)}。", path);
        return (server, model, projector);
    }

    internal static Func<ILocalVisionWorker>? Factory(LiteVisionOptions settings) =>
        settings.Enabled ? () => new LiteVisionWorker(Normalize(settings)) : null;
}
