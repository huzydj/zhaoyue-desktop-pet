using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Zhaoyue;

internal record AgentRoot(AgentApp App, string Path)
{
    internal string Name => App switch { AgentApp.Codex => "Codex", AgentApp.Claude => "Claude Code", _ => "Pi" };

    internal static AgentRoot[] Local()
    {
        string Home(string variable, string fallback) =>
            Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value && System.IO.Path.IsPathFullyQualified(value)
                ? value : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback);
        return [
            new(AgentApp.Codex, System.IO.Path.Combine(Home("CODEX_HOME", ".codex"), "sessions")),
            new(AgentApp.Claude, System.IO.Path.Combine(Home("CLAUDE_CONFIG_DIR", ".claude"), "projects")),
            new(AgentApp.Pi, System.IO.Path.Combine(Home("PI_CODING_AGENT_DIR", @".pi\agent"), "sessions"))
        ];
    }
}

internal sealed record AgentCue(string Name, AgentEvent Kind, Guid Id = default)
{
    internal string? Text => Kind switch
    {
        AgentEvent.Question => $"{Name} 有个问题等你确认。",
        AgentEvent.Finished => $"{Name} 这轮忙完啦。",
        AgentEvent.Stopped => $"{Name} 这轮停下了。",
        _ => null
    };
    internal string Emote => Kind switch
    {
        AgentEvent.Question => "ears", AgentEvent.Finished => "cheer",
        AgentEvent.Stopped => "worried", _ => "focused"
    };
}

internal sealed record AgentSnapshot(string Summary, string[] Details, AgentCue? Cue)
{
    internal HashSet<Guid> Waiting { get; } = new();
}

// Called serially on a worker. Watch appended JSONL records, never machine-wide
// process names, repo contents, hook configs or historical chat transcripts.
internal sealed class AgentWatch(params AgentRoot[] roots)
{
    sealed class Cursor
    {
        internal long Position, Size;
        internal bool Dropping, CheckedHeader, Child;
        internal DateTimeOffset Last, Changed;
        internal AgentEvent State;
        internal bool Pending;
        internal Guid QuestionId;
        bool asyncQuestion;

        internal void Apply(AgentEvent signal, DateTimeOffset now)
        {
            if (signal == AgentEvent.Ignore) return;
            if (signal == AgentEvent.Child) { Child = true; State = AgentEvent.Ignore; Pending = false; return; }
            bool stale = now - Last > TimeSpan.FromMinutes(10);
            Last = now;
            if (asyncQuestion && !stale && signal is AgentEvent.Working or AgentEvent.Thinking) return;
            asyncQuestion = signal == AgentEvent.AsyncQuestion;
            if (asyncQuestion) signal = AgentEvent.Question;
            if (signal == AgentEvent.Answer) signal = AgentEvent.Thinking;
            if (signal == State) return;
            bool busy = State is AgentEvent.Working or AgentEvent.Thinking;
            State = signal;
            if (signal == AgentEvent.Question) QuestionId = Guid.NewGuid();
            Changed = now;
            Pending = Pending || !busy || signal is not (AgentEvent.Working or AgentEvent.Thinking);
        }
    }

    readonly Dictionary<string, Cursor> files = new(StringComparer.OrdinalIgnoreCase);
    readonly byte[] buffer = new byte[128 * 1024];
    bool primed;
    DateTimeOffset lastNotice, lastQuestion, lastGesture;

    internal AgentSnapshot Poll(DateTimeOffset now)
    {
        List<string> details = new();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int waiting = 0, working = 0;
        AgentCue? cue = null;
        var questions = new HashSet<Guid>();
        foreach (var root in roots)
        {
            var states = new List<AgentEvent>();
            var directory = new DirectoryInfo(root.Path);
            bool available = !root.Path.StartsWith(@"\\") && directory.Exists &&
                !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
            if (available)
            {
                try
                {
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true, IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                        MaxRecursionDepth = root.App == AgentApp.Codex ? 3 : 1
                    };
                    foreach (var file in directory.EnumerateFiles(root.App == AgentApp.Codex ? "rollout-*.jsonl" : "*.jsonl", options))
                    {
                        if (file.Name.StartsWith("agent-", StringComparison.OrdinalIgnoreCase)) continue;
                        present.Add(file.FullName);
                        try
                        {
                            var state = Track(root.App, file, now);
                            if (state.Child || state.State == AgentEvent.Ignore) continue;
                            var age = now - state.Last;
                            if (age.TotalSeconds > (state.State is AgentEvent.Finished or AgentEvent.Stopped ? 45 : 600))
                            {
                                state.Pending = false;
                                continue;
                            }
                            states.Add(state.State);
                            if (state.State == AgentEvent.Question) questions.Add(state.QuestionId);
                            if (!state.Pending || state.State == AgentEvent.Question &&
                                (now - state.Changed).TotalSeconds < 3) continue;
                            state.Pending = false;
                            if (Priority(state.State) > Priority(cue?.Kind ?? AgentEvent.Ignore))
                                cue = new(root.Name, state.State, state.QuestionId);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            int asks = states.Count(x => x == AgentEvent.Question);
            int active = states.Count(x => x is AgentEvent.Working or AgentEvent.Thinking);
            waiting += asks;
            working += active;
            string status = asks > 0 ? $"{asks} 个待答" : active > 1 ? $"{active} 个运行中" :
                states.Contains(AgentEvent.Working) ? "执行中" : active == 1 ? "思考中" :
                states.Contains(AgentEvent.Stopped) ? "刚刚停下" :
                states.Contains(AgentEvent.Finished) ? "刚刚完成" :
                available ? "空闲" : "暂无会话目录";
            details.Add(root.Name + " · " + status);
        }
        foreach (var missing in files.Keys.Where(f => !present.Contains(f)).ToArray()) files.Remove(missing);
        primed = true;
        string summary = waiting > 0 ? $"{waiting} 个待答" : working > 0 ? $"{working} 个运行中" : "空闲";
        if (cue != null)
        {
            if (cue.Kind == AgentEvent.Question)
            {
                if ((now - lastQuestion).TotalSeconds < 12) cue = null;
                else lastQuestion = lastNotice = now;
            }
            else if (cue.Text != null)
            {
                if (waiting > 0 || (now - lastNotice).TotalSeconds < 15) cue = null;
                else lastNotice = now;
            }
            else if ((now - lastGesture).TotalSeconds < 25) cue = null;
            else lastGesture = now;
        }
        var snapshot = new AgentSnapshot(summary, details.ToArray(), cue);
        snapshot.Waiting.UnionWith(questions);
        return snapshot;
    }

    static int Priority(AgentEvent e) => e switch
    {
        AgentEvent.Question => 3,
        AgentEvent.Finished or AgentEvent.Stopped => 2,
        AgentEvent.Working or AgentEvent.Thinking => 1,
        _ => 0
    };

    Cursor Track(AgentApp app, FileInfo file, DateTimeOffset now)
    {
        long length = file.Length;
        if (!files.TryGetValue(file.FullName, out var cursor) || length < cursor.Size)
        {
            files[file.FullName] = cursor = new();
            if (!primed) cursor.Position = cursor.Size = length; // no startup replay
        }
        if (cursor.Child || length == cursor.Size) return cursor;
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            if (app == AgentApp.Codex && !cursor.CheckedHeader)
            {
                int read = stream.Read(buffer, 0, 4096);
                int end = buffer.AsSpan(0, read).IndexOf((byte)'\n');
                var main = AgentEvents.MainCodexThread(buffer.AsSpan(0, end < 0 ? read : end));
                if (main == null && end < 0 && read < 4096) return cursor;
                cursor.CheckedHeader = true;
                if (main != true) { cursor.Child = true; return cursor; }
            }
            // Bound time spent on a large image dump or an imported transcript.
            const int maxTail = 2 * 1024 * 1024;
            if (length - cursor.Position > maxTail)
            {
                cursor.Position = length - maxTail;
                cursor.Dropping = true;
            }
            while (cursor.Position < length && !cursor.Child)
            {
                stream.Position = cursor.Position;
                int read = stream.Read(buffer, 0, (int)Math.Min(length - cursor.Position, buffer.Length));
                int start = 0;
                while (start < read)
                {
                    int span = buffer.AsSpan(start, read - start).IndexOf((byte)'\n');
                    if (span < 0) break;
                    if (!cursor.Dropping && span > 0)
                        cursor.Apply(AgentEvents.Parse(app, buffer.AsMemory(start, span), now), now);
                    start += span + 1;
                    cursor.Dropping = false;
                    if (cursor.Child) break;
                }
                if (start == 0)
                {
                    if (read < buffer.Length) break; // incomplete line, re-read after the next append
                    cursor.Dropping = true;
                    start = read;
                }
                cursor.Position += start;
            }
            cursor.Size = length;
        }
        finally { Array.Clear(buffer); }
        return cursor;
    }
}
