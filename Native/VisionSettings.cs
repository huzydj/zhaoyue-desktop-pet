using System;
using System.IO;
using System.Text.Json;

namespace Zhaoyue;

internal enum VisionMode { Lite, Soul }

internal sealed record VisionOptions(bool Enabled = false, string Root = "", int IntervalMs = 2500,
    int LongEdge = 1280, int GpuLayers = 99, bool Strict = false);

internal static partial class VisionSettings
{
    internal const string Model = "MiniCPM-V-4_7-1B-Q4_K_M.gguf";
    internal const string Projector = "mmproj-model-f16.gguf";
    const string Config = "local-vision.json";

    // The executable and performance settings are shared. Enabling a different
    // destination or relaxing its content filter always needs its own choice.
    sealed record Settings(string Root = "", int IntervalMs = 2500, int LongEdge = 1280, int GpuLayers = 99,
        bool LiteEnabled = false, bool SoulEnabled = false, bool LiteStrict = false, bool SoulStrict = false);

    static Settings Load(string dir)
    {
        try
        {
            string path = Path.Combine(dir, Config);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new();

            // The previous Soul switch targeted a Python installation. It did not
            // authorize running an executable selected by Lite. Ask once in Soul.
            var old = JsonSerializer.Deserialize<VisionOptions>(File.ReadAllText(Path.Combine(dir, "lite-vision.json")));
            return old == null ? new() : new(old.Root, old.IntervalMs, old.LongEdge, old.GpuLayers,
                LiteEnabled: old.Enabled, LiteStrict: old.Strict);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal static VisionOptions Read(string dir, VisionMode mode)
    {
        var s = Load(dir);
        bool lite = mode == VisionMode.Lite;
        return Normalize(new(lite ? s.LiteEnabled : s.SoulEnabled, s.Root, s.IntervalMs,
            s.LongEdge, s.GpuLayers, lite ? s.LiteStrict : s.SoulStrict));
    }

    internal static VisionOptions Normalize(VisionOptions o) => o with
    {
        Root = o.Root?.Trim() ?? "", IntervalMs = Math.Clamp(o.IntervalMs, 900, 60000),
        LongEdge = Math.Clamp(o.LongEdge, 480, 1920), GpuLayers = Math.Clamp(o.GpuLayers, 0, 99)
    };

    internal static void Save(string dir, VisionMode mode, VisionOptions o)
    {
        o = Normalize(o);
        var old = Load(dir);
        var s = old with { Root = o.Root, IntervalMs = o.IntervalMs, LongEdge = o.LongEdge, GpuLayers = o.GpuLayers };
        s = mode == VisionMode.Lite ? s with { LiteEnabled = o.Enabled, LiteStrict = o.Strict }
            : s with { SoulEnabled = o.Enabled, SoulStrict = o.Strict };
        if (o.Enabled || ((s.SoulEnabled || s.LiteEnabled) && (s.Root != old.Root || s.GpuLayers != old.GpuLayers)))
            Files(o);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Config);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(s));
        File.Move(temp, path, true);
    }

    internal static (string Server, string Model, string Projector) Files(VisionOptions o)
    {
        if (!Path.IsPathFullyQualified(o.Root) || o.Root[0] is '\\' or '/')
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

    internal static Func<ILocalVisionWorker>? Factory(VisionOptions settings) =>
        settings.Enabled ? () => new MiniCpmWorker(Normalize(settings)) : null;
}
