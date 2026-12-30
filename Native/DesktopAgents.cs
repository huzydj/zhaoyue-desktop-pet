using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

sealed partial class Desktop
{
    const string AgentPreferencesFile = "native-agents.json";
    sealed record AgentOptions(bool Enabled = true, bool Bubbles = true);
    AgentOptions agentOptions = new();
    AgentWatch? agentWatch;
    AgentSnapshot? agentSnapshot;
    Forms.ToolStripMenuItem? agentTray;
    readonly DispatcherTimer agentTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    bool pollingAgents;

    string AgentTitle => "Agent 动态 · " + (agentOptions.Enabled ? agentSnapshot?.Summary ?? "初始化" : "已关闭");
    const string WatchLabel = "感知本机任务状态";
    const string CueLabel = "待答和结束时显示气泡";

    void InstallAgentWatch(Forms.ContextMenuStrip menu, bool initial = true)
    {
        agentOptions = new(Enabled: initial);
        try { agentOptions = Backend.Read<AgentOptions>(AgentPreferencesFile) ?? agentOptions; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        agentTray = new(AgentTitle);
        var enabled = new Forms.ToolStripMenuItem(WatchLabel);
        var bubbles = new Forms.ToolStripMenuItem(CueLabel);
        enabled.Click += (_, _) => ToggleAgents();
        bubbles.Click += (_, _) => ToggleAgentBubbles();
        agentTray.DropDownItems.Add(enabled);
        agentTray.DropDownItems.Add(bubbles);
        agentTray.DropDownItems.Add(new Forms.ToolStripSeparator());
        agentTray.DropDownOpening += (_, _) =>
        {
            enabled.Checked = agentOptions.Enabled;
            bubbles.Checked = agentOptions.Bubbles;
            bubbles.Enabled = agentOptions.Enabled;
            var items = agentTray.DropDownItems;
            while (items.Count > 3)
            {
                var row = items[3];
                items.RemoveAt(3);
                row.Dispose();
            }
            items[2].Visible = agentSnapshot != null;
            if (agentSnapshot != null)
                foreach (string row in agentSnapshot.Details) items.Add(row).Enabled = false;
        };
        menu.Items.Add(agentTray);
        agentTimer.Tick += (_, _) => PollAgents();
        if (agentOptions.Enabled) StartAgentWatch();
    }

    MenuItem? AgentPetMenu()
    {
        if (agentTray == null) return null;
        var item = new MenuItem { Header = AgentTitle };
        item.Items.Add(MenuAction(WatchLabel, ToggleAgents, agentOptions.Enabled));
        var bubbles = MenuAction(CueLabel, ToggleAgentBubbles, agentOptions.Bubbles);
        bubbles.IsEnabled = agentOptions.Enabled;
        item.Items.Add(bubbles);
        if (agentSnapshot != null)
        {
            item.Items.Add(new Separator());
            foreach (string row in agentSnapshot.Details) item.Items.Add(new MenuItem { Header = row, IsEnabled = false });
        }
        return item;
    }

    bool SaveAgentOptions(AgentOptions next)
    {
        try { Backend.Save(AgentPreferencesFile, next); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowNotice("没能保存 Agent 提醒设置，原来的设置仍然有效。");
            return false;
        }
        agentOptions = next;
        return true;
    }

    void ToggleAgents()
    {
        if (!SaveAgentOptions(agentOptions with { Enabled = !agentOptions.Enabled })) return;
        if (agentOptions.Enabled) StartAgentWatch();
        else StopAgentWatch();
        if (agentTray != null) agentTray.Text = AgentTitle;
    }

    void ToggleAgentBubbles() => SaveAgentOptions(agentOptions with { Bubbles = !agentOptions.Bubbles });

    void StartAgentWatch()
    {
        agentWatch = new AgentWatch(AgentRoot.Local());
        agentTimer.Start();
        PollAgents();
    }

    void StopAgentWatch()
    {
        agentTimer.Stop();
        agentWatch = null;
        agentSnapshot = null;
        behavior.CancelPending();
    }

    async void PollAgents()
    {
        if (agentWatch is not { } source || quitting || pollingAgents) return;
        pollingAgents = true;
        try
        {
            var next = await Task.Run(() => source.Poll(DateTimeOffset.UtcNow));
            if (source != agentWatch || quitting) return;
            agentSnapshot = next;
            if (agentTray != null && agentTray.Text != AgentTitle) agentTray.Text = AgentTitle;
            if (behavior.PollAgent(next, BehaviorState(), Environment.TickCount64) is { } cue) ReactToAgent(cue);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        finally { pollingAgents = false; }
    }

    // Reuse the non-activating, click-through bubble. Do not claim a chat turn,
    // affect speech/feedback, or displace a reply or screen-sharing notification.
    void ReactToAgent(AgentCue cue)
    {
        sprite.ReactToTask(cue);
        if (agentOptions.Bubbles && cue.Kind == AgentEvent.Finished)
            LiteReminder("一个本机任务刚刚完成。只说一句鼓励，不猜任务内容。", afterTask: true);
        if (!agentOptions.Bubbles || cue.Text is not { } text) return;
        showingCaption = false;
        expandedAnswer = null;
        reply.Text = text;
        agentBubble = hasReply = true;
        expiry.Stop();
        expiry.Interval = TimeSpan.FromSeconds(5);
        expiry.Start();
        Layout();
    }
}
