using System;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

sealed partial class Desktop
{
    const string LiteMemoryTitle = "本地记忆与共享待确认…";
    const string LiteVisionTitle = "本地观察 · MiniCPM-V 1B…";

    void FirstSetup()
    {
        string path = Path.Combine(Backend.DirectoryPath, "lite-welcome.seen");
        if (File.Exists(path) || File.Exists(Path.Combine(Backend.DirectoryPath, LiteChat.ConfigFile))) return;
        ShowLiteSettings();
        try { File.WriteAllText(path, "1"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void AddLiteActions(MenuItem more)
    {
        more.Items.Add(MenuAction(LiteMemoryTitle, ManageLiteMemory));
        more.Items.Add(MenuAction(LiteVisionTitle, ConfigureLiteVision));
    }

    void ManageLiteMemory() => backend.Lite?.Memory.ShowManager();

    void ConfigureLiteVision()
    {
        if (LiteVision.Configure(Backend.DirectoryPath) && companionPanel != null)
            WireLocalVision(companionPanel.Session);
    }

    void InstallLite(Forms.ContextMenuStrip menu)
    {
        menu.Items.Add(LiteMemoryTitle, null, (_, _) => ManageLiteMemory());
        menu.Items.Add(LiteVisionTitle, null, (_, _) => ConfigureLiteVision());
        long since = Environment.TickCount64;
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        clock.Tick += (_, _) =>
        {
            if (quitting) { clock.Stop(); return; }
            if (hidden || locked || CompanionTelemetry.GetIdleMilliseconds() >= 600000) since = Environment.TickCount64;
            if (Environment.TickCount64 - since < 45 * 60000L) return;
            since = Environment.TickCount64;
            LiteReminder(DateTime.Now.Hour >= 23 || DateTime.Now.Hour < 6
                ? "现在是深夜，轻声提醒可以休息了。" : "陪伴已过45分钟，可以提醒放松眼睛。");
        };
        clock.Start();
    }

    async void LiteReminder(string reason, bool afterTask = false)
    {
        bool Ready() => !hidden && !locked && !quitting && companionPanel?.Session.Active != true &&
            PetBehaviorController.Decide(PetCue.Agent, BehaviorState()) == PetAction.Bubble;
        if (backend.Lite is not { Config.Proactive: true } lite || !Ready()) return;
        try
        {
            if (afterTask)
            {
                await System.Threading.Tasks.Task.Delay(5300);
                if (!Ready() || !agentOptions.Bubbles) return;
            }
            if (await lite.Cue(reason, default) is { } text && Ready())
            {
                ShowPetCaption(text, requiresShare: false);
                LiteReadLine(text);
            }
        }
        catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or
            OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { }
    }

    async void LiteReadLine(string text, string? mood = null)
    {
        if (talk is { Mic: LiteTalkMic, Holding:false } turn)
        {
            var config=backend.Lite?.Config;
            await turn.Finished.Task;
            if (config!=backend.Lite?.Config || turn.Session!=TalkSession || turn.Key!=TalkSession?.SessionKey) return;
        }
        if (backend.IsLite && preferences.AutoSpeak && !locked && !hidden && !quitting &&
            !TalkBusy && microphone == null && recognition == null && playback == null && !clipPlaying)
            Speak(new Snapshot("completed", Answer: text, Expression: mood == null ? null :
                System.Text.Json.JsonSerializer.SerializeToElement(new { mood, intensity = .75 })), false);
    }
}
