using System;
using System.IO;
using System.Linq;

namespace Zhaoyue;

internal static class LiteMemoryChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Lite 记忆检查失败 · " + reason);
        }
        var dir = Directory.CreateTempSubdirectory("zhaoyue-memory-");
        var now = DateTimeOffset.UtcNow;
        var cfg = new LiteConfig(BaseUrl: "http://localhost:8000/v1", MaxHistoryTurns: 2);
        try
        {
            using (var initial = new LiteMemory(dir.FullName, cfg.BaseUrl, () => now))
            {
                initial.AddTurn("早期一轮", "早期回复", cfg);
                initial.AddTurn("我喜欢茶", "好呀", cfg);
                initial.AddTurn("请记住：我的猫叫 O'Brien 🐱", "记住了", cfg);
            }
            using var memory = new LiteMemory(dir.FullName, cfg.BaseUrl, () => now);
            using var other = new LiteMemory(dir.FullName, "http://localhost:8000/other", () => now);
            Check(!memory.Context("我的猫叫什么", cfg).Contains("O'Brien"), "默认不发送长期记忆");
            cfg = cfg with { LongTermMemory = true };
            string context = memory.Context("我的猫叫什么", cfg);
            Check(context.Contains("早期回复") && !context.Contains("我喜欢茶") && context.Contains("O'Brien 🐱"), "滚动摘要与中文召回");
            Check(memory.ListEntries("turn").Count == 3 && memory.ListEntries("fact").Count == 1, "重启落盘及默认不自动提取");
            Check(memory.ListEntries("turn", "O'Brien").Count == 1, "关键词搜索");
            var id = memory.ListEntries("fact").Single().Id;
            other.Delete(id);
            Check(other.Context("猫叫", cfg) == "" && other.ListEntries("turn").Count == 0, "地址隔离");
            memory.SetLocked(id, true);
            memory.Edit(id, "改了");
            memory.Delete(id);
            Check(memory.Context("天气", cfg).Contains("O'Brien"), "锁定并优先召回");
            Check(!memory.Context("猫叫", cfg with { RecallCount = 0 }).Contains("O'Brien"), "关闭召回");
            memory.SetLocked(id, false);
            memory.Edit(id, "奶酪");
            Check(memory.Context("奶酪", cfg).Contains("奶酪"), "编辑");
            memory.Delete(id);
            Check(memory.ListEntries("fact").Count == 0, "删除");
            memory.AddTurn("我喜欢葡萄", "好", cfg with { LongTermMemory = true });
            memory.AddFact("我喜欢葡萄");
            Check(memory.ListEntries("fact").Single().Body == "我喜欢葡萄", "自动提取与去重");
            memory.AddTurn("长轮次", new string('语', 1800), cfg);
            var small = cfg with { ContextTokens = 1024 };
            Check(memory.RecentCount("你好", small) == 0 && memory.Context("你好", small).Contains("长轮次"), "上下文超预算转为摘要");
            Check(memory.Context(new string('语', 1800), small) == "", "当前问题占满预算");
            memory.SaveShare("鸣潮比赛获胜", true);
            Check(!memory.Context("鸣潮", cfg).Contains("鸣潮"), "待确认不可召回");
            long pending = memory.ListEntries("pending").Single().Id;
            Check(!other.Accept(pending) && memory.Accept(pending) && !memory.Accept(pending), "接受限当前地址且只允许一次");
            Check(!memory.Context("鸣潮", cfg).Contains("比赛获胜"), "未允许共享摘要时不召回");
            cfg = cfg with { ShareObservations = true };
            Check(memory.Context("鸣潮", cfg).Contains("比赛获胜"), "接受后召回");
            memory.SaveShare("丢弃待选", true);
            memory.Delete(memory.ListEntries("pending").Single().Id);
            Check(memory.ListEntries("pending").Count == 0, "主动放弃");
            memory.SaveShare("过期小结", true);
            pending = memory.ListEntries("pending").Single().Id;
            now = now.AddDays(7);
            Check(!memory.Accept(pending) && memory.ListEntries("pending").Count == 0, "满七天自动过期");
            memory.SaveShare("手动保存", false);
            memory.SaveShare("临时", true);
            memory.ClearTurns();
            memory.AddTurn("不应进入数据库", "回答", cfg with { MaxHistoryTurns = 0 });
            Check(memory.ListEntries("turn").Count == 0 && memory.ListEntries("fact").Count == 1
                && memory.ListEntries("share").Count == 2 && memory.ListEntries("pending").Count == 1, "仅清聊天");
            other.AddFact("独立");
            memory.Clear();
            Check(memory.ListEntries("pending").Count == 0 && memory.ListEntries("share").Count == 0
                && memory.ListEntries("fact").Count == 0 && other.ListEntries("fact").Count == 1, "清空限当前地址");
            Console.WriteLine("Lite memory OK · SQLite / 召回 / 滚动摘要 / 编辑锁定 / 7 天待确认 / 地址隔离");
        }
        finally { dir.Delete(recursive: true); }
    }
}
