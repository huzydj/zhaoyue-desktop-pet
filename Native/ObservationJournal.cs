using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// One instance per sharing grant. Text and JPEGs are never written to the outbox.
internal sealed class ObservationJournal
{
    sealed record Entry(TimeSpan At, string Kind, string Text);
    sealed record Photo(Entry Item, byte[] Jpeg);
    sealed record Candidate(TimeSpan At, string Kind, BitmapSource Frame, int Version);

    readonly List<Entry> recent = [];
    readonly List<Entry> highlights = [];
    readonly List<Photo> photos = [];
    Candidate? important, ambient;
    TimeSpan? lastTrigger, nextAmbient;
    string? lastKind;
    const string FocusTitle = "本次共享重点", SummaryTitle = "近30分钟摘要", RecentTitle = "近2分钟画面";
    static readonly TimeSpan Recent = TimeSpan.FromMinutes(2);
    static readonly TimeSpan Summary = TimeSpan.FromMinutes(30);
    static readonly Regex Problem = new(
        @"报错|编译失败|生成失败|运行失败|安装失败|连接失败|测试失败|更新失败|启动失败|下载失败|未响应|程序崩溃|[1-9]\d*\s*(?:个)?错误|\b(?:exception|failed|fatal error)\b",
        RegexOptions.IgnoreCase);
    static readonly Regex Completion = new(
        @"(?:任务|安装|下载|上传|导出|备份|构建|编译|更新|渲染|训练|测试|生成|处理|运行|挑战)(?:已|全部)?(?:成功完成|完成|成功|通过)|(?:全部|所有测试)通过|\bbuild succeeded\b",
        RegexOptions.IgnoreCase);
    static readonly Regex Past = new(
        @"刚才|刚刚|上一(?:张|次|个|局|把|轮|页|步|秒|幕|帧|场)|先前|之前|刚那|前面那|前不久|刚结束|刚显示|(?:秒|分钟|分|小时)前|回看",
        RegexOptions.CultureInvariant);

    internal string? TriggerKind { get; private set; }
    internal byte[]? TriggerJpeg { get; private set; }

    internal void CancelTrigger()
    {
        important = ambient = null;
        TriggerKind = null;
        TriggerJpeg = null;
    }

    internal void ClearImages()
    {
        CancelTrigger();
        photos.Clear();
    }

    internal void Clear()
    {
        ClearImages();
        recent.Clear();
        highlights.Clear();
        lastKind = null;
        lastTrigger = nextAmbient = null;
    }

    internal void Record(TimeSpan now, LocalObservation observation, byte[] jpeg, BitmapSource frame, string? eventKind, int version = 0, bool textOnly = false)
    {
        if (observation.Restricted) { ClearImages(); return; }
        Trim(now);
        var kind = observation.Event;
        if (kind == "other")
        {
            if (Problem.IsMatch(observation.Fact)) kind = "error";
            else if (Completion.IsMatch(observation.Fact)) kind = "complete";
        }
        var label = kind switch
        {
            "win" => "游戏胜利", "loss" => "游戏落败", "reward" => "领取奖励",
            "battle" => "战斗", "menu" => "游戏菜单", "quiet" => "探索或对话", _ => ""
        };
        string text = observation.Fact.Trim();
        if (label.Length != 0) text = text.Length == 0 ? label : label + "，" + text;
        if (text.Length == 0) return;
        var item = new Entry(now, kind, text);
        bool entering = recent.Count == 0 || recent[^1].Kind != kind;
        bool key = eventKind != null || (entering && kind is "win" or "loss" or "reward" or "error" or "complete");
        if (recent.Count != 0 && recent[^1].Text == text)
        {
            // An unchanged interpretation may still correspond to a newer safe picture.
            if (!textOnly && ambient != null) ambient = new(now, "ambient", frame, version);
            return;
        }

        // Preserve small changes in recent detail. Older observations become two-minute buckets.
        recent.Add(item);
        if (key)
        {
            if (highlights.Count == 0 || highlights[^1].Text != text ||
                now - highlights[^1].At >= TimeSpan.FromSeconds(30))
            {
                highlights.Add(item);
                if (highlights.Count > 64) highlights.RemoveAt(0);
                if (!textOnly) important = new(now, kind, frame, version);
            }
        }
        if (textOnly) return;
        ambient = new(now, "ambient", frame, version);
        if (key || entering || photos.Count == 0 || now - photos[^1].Item.At >= TimeSpan.FromSeconds(12))
        {
            photos.Add(new(item, jpeg));
            if (photos.Count > 6)
            {
                int index = photos.FindIndex(0, 5, p => p.Item.Kind is not ("win" or "loss" or "reward" or "error" or "complete"));
                photos.RemoveAt(index < 0 ? 0 : index);
            }
        }
    }

    static TimeSpan Interval(string chattiness) => TimeSpan.FromSeconds(chattiness switch
    {
        "quiet" => Random.Shared.Next(900, 1801),
        "chatty" => Random.Shared.Next(120, 301),
        _ => Random.Shared.Next(300, 601)
    });

    internal bool TakeTrigger(TimeSpan now, string chattiness, int version = 0)
    {
        Trim(now);
        TriggerKind = null;
        TriggerJpeg = null;
        nextAmbient ??= now + Interval(chattiness);
        if (important != null && now - important.At > TimeSpan.FromSeconds(10)) important = null;
        if (ambient != null && (version <= 0 || version != ambient.Version) &&
            now - ambient.At > TimeSpan.FromSeconds(12)) ambient = null;
        var selected = important ?? (now >= nextAmbient ? ambient : null);
        if (selected == null) return false;
        if (lastTrigger is { } last && now - last < TimeSpan.FromSeconds(
            chattiness switch { "quiet" => 300, "chatty" => 45, _ => 120 })) return false;
        if (lastKind == selected.Kind && selected.Kind != "ambient" && lastTrigger is { } same &&
            now - same < TimeSpan.FromMinutes(3)) return false;

        lastTrigger = now;
        nextAmbient = now + Interval(chattiness);
        lastKind = TriggerKind = selected.Kind;
        TriggerJpeg = CompanionFrames.Encode(selected.Frame);
        important = ambient = null;
        return true;
    }

    internal byte[]? HistoryJpeg(string question, TimeSpan now)
    {
        if (!Past.IsMatch(question) || Regex.IsMatch(question, "(?:不(?:要|用|许)|别|禁止|无需|不必).{0,6}(?:图|画面|截图|回看)|只(?:用|要)文字")) return null;
        Trim(now);
        string? kind = question switch
        {
            _ when Regex.IsMatch(question, "奖励|抽到|获得|掉落") => "reward",
            _ when Regex.IsMatch(question, "报错|错误|异常|崩溃") => "error",
            _ when Regex.IsMatch(question, "下载|完成|备份") => "complete",
            _ when Regex.IsMatch(question, "输了|战败|落败|失败") => "loss",
            _ when Regex.IsMatch(question, "赢了|胜利|过关") => "win",
            _ when Regex.IsMatch(question, "背包|设置|菜单") => "menu",
            _ => null
        };
        return photos.LastOrDefault(p => now - p.Item.At >= TimeSpan.FromSeconds(2) &&
            (kind == null || p.Item.Kind == kind))?.Jpeg;
    }

    void Trim(TimeSpan now)
    {
        recent.RemoveAll(item => now - item.At > Summary);
        photos.RemoveAll(photo => now - photo.Item.At > Summary);
    }

    static string Line(Entry item) => $"[{item.At:hh\\:mm\\:ss}] {item.Text}";

    // When Lite has a smaller context budget, keep the newest entries of
    // each section rather than truncating the entire snapshot from the end.
    internal static string Fit(string snapshot, int limit)
    {
        if (snapshot.Length <= limit) return snapshot;
        var sections = new List<(string Title, List<string> Rows)>();
        foreach (string line in snapshot.Split('\n'))
        {
            if (line is FocusTitle or SummaryTitle or RecentTitle) sections.Add((line, []));
            else if (sections.Count > 0) sections[^1].Rows.Add(line);
        }
        static string Tail(string text, int count)
        {
            int start = Math.Max(0, text.Length - count);
            if (start < text.Length && char.IsLowSurrogate(text[start])) start++;
            return text[start..];
        }
        if (sections.Count == 0) return Tail(snapshot, limit);
        var result = new List<string>();
        int available = limit - sections.Sum(s => s.Title.Length + 2);
        foreach (var (title, rows) in sections)
        {
            if (rows.Count == 0 || available < sections.Count) continue;
            int budget = available / sections.Count;
            var kept = new Stack<string>();
            foreach (string row in rows.AsEnumerable().Reverse())
            {
                if (row.Length > budget) break;
                kept.Push(row);
                budget -= row.Length + 1;
            }
            result.Add(title);
            if (kept.Count == 0) result.Add(Tail(rows[^1], budget));
            else result.AddRange(kept);
        }
        return string.Join('\n', result);
    }

    // Stable elapsed timestamps let the receiver replace this snapshot without prolonging old facts.
    static string Section(string title, IEnumerable<Entry> rows, int budget)
    {
        var lines = new Stack<string>();
        foreach (var row in rows.Reverse())
        {
            string line = Line(row);
            budget -= line.Length + 1;
            if (budget < 0) break;
            lines.Push(line);
        }
        return lines.Count == 0 ? "" : title + "\n" + string.Join('\n', lines) + "\n";
    }

    internal string Context(TimeSpan now)
    {
        Trim(now);
        var start = now - Recent;
        // Reserve room for key events even when a busy last minute has filled the detail budget.
        var focus = highlights.AsEnumerable().Reverse().DistinctBy(e => e.Text).Reverse();
        var minutes = recent.Where(e => e.At < start && !highlights.Contains(e))
            .GroupBy(e => (int)e.At.TotalMinutes / 2).Select(g => g.Last());
        var detail = recent.Where(e => e.At >= start && !highlights.Contains(e));
        var result = Section(FocusTitle, focus, 470)
            + Section(SummaryTitle, minutes, 550)
            + Section(RecentTitle, detail, 900);
        return result.TrimEnd();
    }
}
