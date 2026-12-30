using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Zhaoyue;

// Index data only. Never load plugins, invoke LPS commands, or resolve URIs.
internal sealed class VPetPack
{
    internal readonly record struct Frame(string Path, int Milliseconds);
    internal sealed class Sequence
    {
        internal Frame[] Start = [], Loop = [], End = [];
    }

    readonly Dictionary<(string Graph, string Mode, string Name), Sequence> sequences = new();
    readonly Dictionary<string, Sequence> actions = new();
    readonly string selected, root;
    int entries = 50000, metadata = 4 * 1024 * 1024;

    internal VPetPack(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidDataException("请选择已解压的 VPet 素材目录。");
        selected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Directory.Exists(selected) || Link(selected)) throw new InvalidDataException("请选择实际的 VPet 素材目录。");
        root = ModelFolder();
        Index(root, 0);
        if (sequences.Count == 0) throw new InvalidDataException("此目录没有可用的 VPet PNG 图像。");
        MapActions();
    }

    internal Sequence For(string action) => actions.GetValueOrDefault(action) ?? actions["idle"];
    static bool Link(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    // All paths, including explicit path# fields, stay under the selected model.
    // Re-check before a deferred read in case a directory has been replaced.
    static string Local(string folder, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new InvalidDataException("VPet 仅支持目录内的相对路径。");
        string path = folder;
        foreach (string part in relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Length > 255)
                throw new InvalidDataException("不支持此 VPet 素材路径。");
            path = Path.Combine(path, part);
            if (Link(path)) throw new InvalidDataException("VPet 素材路径不能包含链接。");
        }
        return path;
    }

    internal void CheckFrame(string path)
    {
        if (Link(selected)) throw new InvalidDataException("素材根目录已更改。");
        Local(selected, Path.GetRelativePath(selected, path));
    }

    IEnumerable<FileSystemInfo> Children(string folder)
    {
        foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (--entries < 0) throw new InvalidDataException("目录过大，请直接选择一个 VPet 模型。");
            if ((item.Attributes & FileAttributes.ReparsePoint) == 0) yield return item;
        }
    }

    string ModelFolder()
    {
        string? Child(string folder, string name) => Children(folder).OfType<DirectoryInfo>()
            .FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.FullName;
        string folder = selected;
        if (Child(folder, "mod") is { } mod) folder = mod;
        string? pet = Child(folder, "pet");
        if (pet == null && Path.GetFileName(folder).Equals("mod", StringComparison.OrdinalIgnoreCase))
        {
            var packs = Children(folder).OfType<DirectoryInfo>().Select(d => Child(d.FullName, "pet"))
                .OfType<string>().Take(2).ToArray();
            if (packs.Length > 1) throw new InvalidDataException("请选择一个 VPet 模组中的模型目录。");
            pet = packs.FirstOrDefault();
        }
        folder = pet ?? folder;
        var content = Children(folder).ToArray();
        var models = content.OfType<FileInfo>().Where(x => Is(x, ".lps") && !IsInfo(x))
            .SelectMany(Definitions).Where(d => d.Kind == "pet" && d.Get("path") != "")
            .Select(d => Local(folder, d.Get("path"))).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (models.Length == 1) return models[0];
        if (models.Length > 1) throw new InvalidDataException("包含多个 VPet 模型，请直接选择其中一个。");
        if (pet != null || Path.GetFileName(folder).Equals("pet", StringComparison.OrdinalIgnoreCase))
        {
            var dirs = content.OfType<DirectoryInfo>().ToArray();
            if (dirs.Length == 1 && !dirs[0].Name.Equals("Default", StringComparison.OrdinalIgnoreCase))
                return dirs[0].FullName;
            if (dirs.Length > 1 && !dirs.Any(d => d.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("请直接选择 pet 下的模型目录。");
        }
        return folder;
    }

    static bool Is(FileInfo file, string extension) => file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase);
    static bool IsInfo(FileInfo file) => file.Name.Equals("info.lps", StringComparison.OrdinalIgnoreCase);
    sealed record Definition(string Kind, string Name, Dictionary<string, string> Fields)
    {
        internal string Get(string key) => Fields.GetValueOrDefault(key, "");
    }

    IEnumerable<Definition> Definitions(FileInfo file)
    {
        if (file.Length > 262144 || (metadata -= (int)file.Length) < 0)
            throw new InvalidDataException("VPet 描述文件过大。");
        foreach (string line in File.ReadLines(file.FullName))
        {
            var parts = line.Split(":|", StringSplitOptions.TrimEntries);
            var head = parts[0].Split('#', 2);
            string kind = head[0].ToLowerInvariant();
            if (kind is not ("pet" or "picture" or "pnganimation" or "vupmod")) continue;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string pair in parts.Skip(1))
            {
                int hash = pair.IndexOf('#');
                if (hash > 0) fields[pair[..hash]] = pair[(hash + 1)..].Trim();
            }
            yield return new(kind, head.Length == 2 ? head[1].ToLowerInvariant() : "", fields);
        }
    }

    void Index(string folder, int depth)
    {
        if (depth > 14) throw new InvalidDataException("VPet 目录层级过深。");
        var content = Children(folder).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var info = content.OfType<FileInfo>().FirstOrDefault(IsInfo);
        if (info != null)
        {
            bool specified = false, manifest = false;
            foreach (var def in Definitions(info).Where(d => d.Kind != "pet"))
            {
                if (def.Kind == "vupmod") { manifest = true; continue; }
                specified = true;
                string path = Local(folder, def.Get("path"));
                if (Directory.Exists(path)) Add(path, Children(path).OfType<FileInfo>(), def);
                else if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) Add(path, [new FileInfo(path)], def);
            }
            if (specified) return;
            // ModelFolder already followed pet/ and pet definitions. Do not
            // import a Workshop plugin's icon or walk its private resources.
            if (manifest) throw new InvalidDataException("此 VPet 模组没有角色动作。请选择含 pet 的角色模组或角色图片目录。");
        }
        var dirs = content.OfType<DirectoryInfo>().ToArray();
        if (dirs.Length == 0) Add(folder, content.OfType<FileInfo>(), null);
        else foreach (var dir in dirs) Index(dir.FullName, depth + 1);
    }

    static readonly string[] Types = ["raised_static", "raised_dynamic", "touch_head", "touch_body",
        "switch_up", "switch_down", "default", "think", "say", "sleep", "idel", "startup", "shutdown",
        "stateone", "statetwo", "levelup", "work", "pinch", "idle", "shy", "grumpy",
        "talk", "lift", "land", "bye", "curious", "ears", "peek", "stretch", "nuzzle", "thinking"];

    void Add(string path, IEnumerable<FileInfo> files, Definition? def)
    {
        var png = files.Where(x => Is(x, ".png")).Take(2049).ToArray();
        if (png.Length == 0) return;
        if (png.Length > 2048) throw new InvalidDataException("单段 VPet 动画超过 2048 帧。");
        Array.Sort(png, (x, y) => CultureInfo.InvariantCulture.CompareInfo.Compare(x.Name, y.Name,
            CompareOptions.NumericOrdering | CompareOptions.IgnoreCase));
        string source = Path.GetRelativePath(root, path);
        if (source.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) source = Path.ChangeExtension(source, null);
        if (source == ".") source = "";
        var tokens = source.ToLowerInvariant().Split(['\\', '/', '_'], StringSplitOptions.RemoveEmptyEntries);
        string joined = "_" + string.Join('_', tokens) + "_";
        string? graph = def?.Get("graph").ToLowerInvariant();
        if (string.IsNullOrEmpty(graph) || graph == "common")
            graph = Types.FirstOrDefault(t => joined.Contains("_" + t + "_")) ?? def?.Name;
        // Unrelated art such as BDay, Eat or Gift often sorts before Default.
        // Keep it out of the idle pool even when it has a Nomal subdirectory.
        if (string.IsNullOrEmpty(graph))
            graph = source == "" ? "default" : "other";
        string mode = def?.Get("mode").ToLowerInvariant() ?? "";
        if (mode == "") mode = tokens.FirstOrDefault(t => t is "happy" or "poorcondition" or "ill" or "nomal" or "normal") ?? "nomal";
        if (mode == "normal") mode = "nomal";
        string phase = def?.Get("animat").ToLowerInvariant() ?? "";
        if (phase == "") phase = tokens.FirstOrDefault(t => t is "a" or "b" or "c" or "start" or "loop" or "end") ?? "";
        string name = def?.Name is { Length: > 0 } label ? label :
            tokens.LastOrDefault(t => t is not ("a" or "b" or "c" or "start" or "loop" or "end" or "happy"
                or "nomal" or "normal" or "poorcondition" or "ill" or "single") && !char.IsDigit(t[0]) && t[0] != '~') ?? "";
        // Happy/MOVE/climb.left_B is a mood-specific movement, unlike Happy/B.
        if (graph == "other" && name == "" && tokens.FirstOrDefault() == "happy") graph = "happy";
        var key = (graph, mode, name);
        if (!sequences.TryGetValue(key, out var seq)) sequences[key] = seq = new();
        int.TryParse(def?.Get("length"), out int length);
        Frame[] frames = png.Select(file =>
        {
            string stem = Path.GetFileNameWithoutExtension(file.Name);
            int underscore = stem.LastIndexOf('_');
            int ms = png.Length == 1 && length > 0 ? length :
                underscore >= 0 && int.TryParse(stem[(underscore + 1)..], out int time) && time > 0 ? time :
                png.Length == 1 ? 1000 : 80;
            return new Frame(file.FullName, Math.Clamp(ms, 10, 60000));
        }).ToArray();
        switch (phase)
        {
            case "a" or "start" or "a_start": if (seq.Start.Length == 0) seq.Start = frames; break;
            case "c" or "end" or "c_end": if (seq.End.Length == 0) seq.End = frames; break;
            default: if (seq.Loop.Length == 0) seq.Loop = frames; break;
        }
    }

    void MapActions()
    {
        Sequence? Select(bool happy, params string[] candidates)
        {
            foreach (string candidate in candidates)
            {
                var pair = candidate.Split('/');
                var found = sequences.Where(p => p.Key.Graph == pair[0] && (pair.Length == 1 || p.Key.Name == pair[1]))
                    .OrderBy(p => p.Key.Mode == (happy ? "happy" : "nomal") ? 0 :
                        p.Key.Mode is "nomal" or "happy" ? 1 : 2)
                    .ThenBy(p => p.Value.Loop.Length == 0)
                    .Select(p => p.Value).FirstOrDefault();
                if (found != null) return found;
            }
            return null;
        }

        Sequence idle = actions["idle"] = Select(false, "default", "idle") ?? sequences.Values.First();
        actions["talk"] = Select(false, "say/self", "say", "talk") ?? idle;
        actions["thinking"] = Select(false, "think", "thinking", "work", "stateone") ?? idle;
        actions["sleep"] = Select(false, "sleep", "statetwo") ?? idle;
        actions["lift"] = Select(false, "raised_static", "raised_dynamic", "lift") ?? idle;
        actions["land"] = actions["lift"].End.Length > 0 ? new() { Loop = actions["lift"].End } :
            Select(false, "land") ?? idle;
        actions["curious"] = Select(false, "curious", "idel/meowlook", "idel/humansit", "idel/mao", "idel", "stateone") ?? idle;
        actions["peek"] = Select(false, "peek", "idel/aside", "idel/meowlook") ?? actions["curious"];
        actions["ears"] = Select(false, "ears", "idel/meow", "touch_head", "idel") ?? idle;
        actions["happy"] = Select(true, "happy", "switch_up", "levelup", "touch_head", "default") ?? idle;
        actions["shy"] = Select(true, "shy", "say/shy", "touch_body", "touch_head") ?? idle;
        actions["grumpy"] = Select(false, "grumpy", "switch_down", "pinch", "touch_body") ?? idle;
        actions["bye"] = Select(false, "bye", "shutdown", "startup") ?? idle;
        actions["stretch"] = Select(false, "stretch", "idel/yawning", "startup", "idel") ?? idle;
        actions["nuzzle"] = Select(true, "nuzzle", "touch_head", "touch_body") ?? actions["shy"];
    }
}
