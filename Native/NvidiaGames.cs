using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Zhaoyue;

// Read the installed library only, never the much larger list of supported profiles.
internal sealed class NvidiaGames
{
    internal static readonly string Library = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"NVIDIA Corporation\NVIDIA App\NvBackend\ApplicationStorage.json");
    readonly HashSet<string> images = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    internal int Count => images.Count;

    internal bool Matches(string? path, string processName) =>
        string.IsNullOrEmpty(path) ? names.Contains(processName) : images.Contains(path);

    internal static NvidiaGames Read(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        var result = new NvidiaGames();
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("Applications", out var apps) || apps.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("无法读取 NVIDIA 应用清单。");
        foreach (var item in apps.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("Application", out var app)
                || app.ValueKind != JsonValueKind.Object) continue;
            bool Flag(string name) => app.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            if (Flag("IsCreativeApplication") || !(Flag("IsOpsSupported") || Flag("IsManuallyAdded") ||
                Flag("IsFingerprintDetected")) || !app.TryGetProperty("ImageFiles", out var files)
                || files.ValueKind != JsonValueKind.Array) continue;
            foreach (var file in files.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.String || file.GetString() is not string image ||
                    !image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(image))
                    continue;
                result.images.Add(image);
                result.names.Add(Path.GetFileNameWithoutExtension(image));
            }
        }
        return result;
    }

    static NvidiaGames current = new();
    static long nextRefresh;
    static DateTime modified;
    internal static NvidiaGames Current(long now)
    {
        if (now < nextRefresh) return current;
        nextRefresh = now + 15000;
        try
        {
            var info = new FileInfo(Library);
            if (!info.Exists) { modified = default; return current = new(); }
            if (modified != info.LastWriteTimeUtc)
            {
                using var stream = info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                current = Read(stream);
                modified = info.LastWriteTimeUtc;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            // NVIDIA may be replacing the file during a scan. Keep the last complete snapshot.
        }
        return current;
    }
}
