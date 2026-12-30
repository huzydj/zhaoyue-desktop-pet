using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Zhaoyue;

internal static class AgentChecks
{
    const string Header = """{"type":"session_meta","payload":{"source":"vscode","originator":"Codex Desktop"}}""";
    const string Start = """{"type":"event_msg","payload":{"type":"task_started"}}""";
    const string Work = """{"type":"response_item","payload":{"type":"function_call","name":"exec_command","arguments":"request_user_input_async"}}""";
    const string Ask = """{"type":"response_item","payload":{"type":"function_call","name":"request_user_input_async"}}""";
    const string Receipt = """{"type":"response_item","payload":{"type":"function_call_output","output":"task_complete"}}""";
    const string Answer = """{"type":"response_item","payload":{"type":"message","role":"user"}}""";
    const string Done = """{"type":"event_msg","payload":{"type":"task_complete","last_agent_message":"private-answer"}}""";

    static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException("Agent watch · " + name);
    }

    internal static Task Run()
    {
        var now = DateTimeOffset.UtcNow;
        var root = Path.GetDirectoryName(typeof(AgentChecks).Assembly.Location)!;
        var temp = Directory.CreateDirectory(Path.Combine(root, "AgentChecks-" + Guid.NewGuid().ToString("N")));
        try
        {
            var codex = temp.CreateSubdirectory("sessions");
            var day = codex.CreateSubdirectory("2026/12/20");
            var claude = temp.CreateSubdirectory("projects");
            var pi = temp.CreateSubdirectory("pi");
            string rollout = Path.Combine(day.FullName, "rollout-start.jsonl");
            string child = Path.Combine(day.FullName, "rollout-subagent.jsonl");
            void Append(params string[] lines) => File.AppendAllLines(rollout, lines);
            Append(Header, Start, Done);
            File.WriteAllLines(child, ["""{"type":"session_meta","payload":{"source":{"subagent":{"other":"review"}}}}"""]);
            var watch = new AgentWatch(new AgentRoot(AgentApp.Codex, codex.FullName),
                new AgentRoot(AgentApp.Claude, claude.FullName), new AgentRoot(AgentApp.Pi, pi.FullName));
            AgentSnapshot Poll(int elapsed) => watch.Poll(now.AddSeconds(elapsed));
            Check(Poll(0) is { Summary: "空闲", Cue: null }, "no startup replay");
            File.AppendAllLines(child, [Start, Ask, Done]);
            File.WriteAllLines(Path.Combine(day.FullName, "rollout-child.jsonl"),
                ["""{"type":"session_meta","payload":{"parent_thread_id":"parent","source":"cli"}}""", Start, Done]);
            Check(Poll(1) is { Summary: "空闲", Cue: null }, "old and new child threads");
            Append(Start, Work, Receipt);
            Check(Poll(2) is { Summary: "1 个运行中", Cue.Kind: AgentEvent.Working }, "tool is not approval");
            Append(Ask, Receipt);
            Check(Poll(3) is { Summary: "1 个待答", Cue: null }, "debounce question");
            Append(Work, Receipt);
            Check(Poll(7) is { Cue.Kind: AgentEvent.Question }, "async receipt does not clear a pending question");
            Check(Poll(10).Cue == null, "stable wait not repeated");
            Append(Answer);
            Check(Poll(11).Summary == "1 个运行中", "user reply clears wait");
            Append("bad JSON", new string('x', 370000));
            File.AppendAllText(rollout, Done[..23]);
            Check(Poll(25).Cue == null, "wait for line boundary");
            File.AppendAllText(rollout, Done[23..] + "\r\n");
            var result = Poll(26);
            Check(result is { Cue.Kind: AgentEvent.Finished } && !result.Cue.Text!.Contains("private-answer"),
                "completion, fixed copy, no message contents");
            Append(Done);
            Check(Poll(48).Cue == null, "duplicate completion");
            Append(Start, Ask, Answer, Done);
            Check(Poll(50).Cue?.Kind == AgentEvent.Finished, "resolved question not replayed");
            Append(Start, Done);
            Check(Poll(51).Cue == null, "completion burst throttled");
            File.WriteAllLines(rollout, [Header, Start, """{"type":"event_msg","payload":{"type":"turn_aborted"}}"""]);
            Check(Poll(68).Cue?.Kind == AgentEvent.Stopped, "truncation, abort separate from success");

            string project = claude.CreateSubdirectory("project").FullName;
            string cc = Path.Combine(project, "main.jsonl");
            const string askClaude = """{"type":"assistant","message":{"stop_reason":"tool_use","content":[{"type":"tool_use","name":"AskUserQuestion"}]}}""";
            File.WriteAllLines(Path.Combine(project, "agent-sub.jsonl"), [askClaude]);
            File.WriteAllLines(Path.Combine(project, "side.jsonl"), ["""{"type":"user","isSidechain":true}""", askClaude]);
            File.WriteAllLines(cc, ["""{"type":"user"}""", askClaude]);
            Check(Poll(80).Summary == "1 个待答", "Claude parent only");
            Check(Poll(84) is { Cue.Name: "Claude Code", Cue.Kind: AgentEvent.Question }, "Claude explicit request");
            File.AppendAllLines(cc, ["""{"type":"user"}""", """{"type":"assistant","message":{"stop_reason":"end_turn"}}"""]);
            Check(Poll(101) is { Cue.Name: "Claude Code", Cue.Kind: AgentEvent.Finished }, "Claude end turn");

            string conversation = Path.Combine(pi.CreateSubdirectory("folder").FullName, "trial.jsonl");
            File.WriteAllLines(conversation, ["""{"type":"message","message":{"role":"assistant","stopReason":"toolUse"}}"""]);
            Check(Poll(108).Summary == "1 个运行中", "Pi tool");
            File.AppendAllLines(conversation, ["""{"type":"message","message":{"role":"assistant","stopReason":"stop"}}"""]);
            Check(Poll(119) is { Cue.Name: "Pi", Cue.Kind: AgentEvent.Finished }, "Pi completion");
            Append(Start, Ask);
            Check(Poll(122).Summary == "1 个待答" && Poll(800) is { Summary: "空闲", Cue: null }, "stale state expires");
            Append("""{"timestamp":"2019-02-01T00:00:00Z","type":"event_msg","payload":{"type":"task_complete"}}""");
            Check(Poll(801).Cue == null, "stale imported event");
            File.WriteAllLines(Path.Combine(day.FullName, "rollout-new.jsonl"),
                ["""{"type":"session_meta","payload":{"parent_thread_id":null,"source":"cli"}}""", Start, Work]);
            Check(Poll(810).Summary == "1 个运行中", "new CLI rollout");
            Append(Start, Ask.Replace("_async", ""), Receipt);
            Check(Poll(812).Summary == "2 个运行中", "sync input resolved by tool receipt");
            Append(new string('x', 2300000), Ask);
            Check(Poll(816).Summary == "1 个待答", "tail retained after very large output");
            Check(Poll(819).Cue?.Kind == AgentEvent.Question, "main thread alert survived large output");
            var restarted = new AgentWatch(new AgentRoot(AgentApp.Codex, codex.FullName));
            Check(restarted.Poll(now.AddSeconds(821)) is { Summary: "空闲", Cue: null }, "no replay after enabling");
            Check(AgentEvents.MainCodexThread(Encoding.UTF8.GetBytes(Header[..10])) == null, "incomplete header");
        }
        finally { temp.Delete(recursive: true); }
        return Task.CompletedTask;
    }
}
