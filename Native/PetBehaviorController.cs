using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Zhaoyue;

internal enum PetCue { Idle, Agent, AgentQuestion, ScreenReaction, ScreenLine }
internal enum PetAction { Skip, Defer, Gesture, Bubble, Panel }

// Capture once on the WPF dispatcher, right before showing a cue. No activity
// data, input contents or Agent identifiers leave the machine.
internal readonly record struct PetContext(
    bool Unavailable = false, bool Busy = false, bool Reply = false,
    bool ScreenBlocked = false, bool PanelVisible = false,
    bool ActiveLine = false, bool AgentBubble = false);

internal sealed class PetBehaviorController
{
    readonly HashSet<Guid> replies = new();
    readonly Queue<Guid> recent = new();
    AgentCue? pending;
    long expires;

    internal static PetAction Decide(PetCue cue, PetContext context)
    {
        if (context.Unavailable || context.ScreenBlocked) return PetAction.Skip;
        if (context.Busy || context.Reply || context.ActiveLine || context.AgentBubble)
            return cue == PetCue.AgentQuestion ? PetAction.Defer : PetAction.Skip;
        return cue switch
        {
            PetCue.ScreenLine => context.PanelVisible ? PetAction.Panel : PetAction.Bubble,
            PetCue.AgentQuestion or PetCue.Agent => PetAction.Bubble,
            _ => PetAction.Gesture
        };
    }

    // Only a still-pending question can wait. Never replay an old "done" notice.
    internal AgentCue? PollAgent(AgentSnapshot next, PetContext context, long now)
    {
        if (pending != null && (now >= expires || !next.Waiting.Contains(pending.Id))) pending = null;
        var cue = next.Cue;
        if (cue?.Kind == AgentEvent.Question)
        {
            pending = cue;
            expires = now + 12_000;
        }
        if (pending != null)
        {
            var action = Decide(PetCue.AgentQuestion, context);
            if (action == PetAction.Defer) return null;
            var current = pending;
            pending = null;
            return action == PetAction.Bubble ? current : null;
        }
        return cue != null && Decide(PetCue.Agent, context) == PetAction.Bubble ? cue : null;
    }

    internal void CancelPending() => pending = null;

    // The receipt is authoritative. Unknown fields/clips, malformed intensities
    // and older servers all use the original ears animation.
    internal bool TakeReply(Snapshot state, out string clip)
    {
        clip = "ears";
        if (state.Status != "completed") return false;
        if (state.RequestId is Guid id)
        {
            if (!replies.Add(id)) return false;
            recent.Enqueue(id);
            if (recent.Count > 128) replies.Remove(recent.Dequeue());
        }
        if (state.Expression is not { ValueKind: JsonValueKind.Object } expression ||
            !expression.TryGetProperty("emotion", out var mood) || mood.ValueKind != JsonValueKind.String ||
            PetPresence.ClipFor(mood.GetString()) is not { } mapped ||
            !expression.TryGetProperty("intensity", out var strength) || strength.ValueKind != JsonValueKind.Number ||
            !strength.TryGetDouble(out var value) || !(value >= 0 && value <= 1)) return true;
        if (value < .35) return true;
        clip = mapped;
        if (expression.TryGetProperty("gesture", out var hint) && hint.ValueKind == JsonValueKind.String &&
            hint.GetString() is "happy" or "curious" or "sleep" or "thinking" or "ears" or "shy" or "grumpy")
            clip = hint.GetString()!;
        return true;
    }

    // Resolve the current state on every transition. A stale snapshot cannot
    // interrupt a drag, the landing animation, live speech or a newer request.
    internal static (string Clip, bool Once) Animation(bool dragging, bool landing, bool speaking,
        bool thinking, string? reply, string? gesture, bool sleeping)
    {
        if (dragging) return ("lift", false);
        if (landing) return ("land", true);
        if (speaking) return ("talk", false);
        if (thinking) return ("thinking", false);
        if ((reply ?? gesture) is { } clip) return (clip, true);
        return (sleeping ? "sleep" : "idle", false);
    }
}

sealed partial class Desktop
{
    readonly PetBehaviorController behavior = new();
    bool agentBubble;
    bool locked;

    PetContext BehaviorState()
    {
        var s = companionPanel?.Session;
        return new(
            Unavailable: hidden || locked || quitting || !pet.IsVisible,
            Busy: pressed || dragging || inputWindow.IsVisible || details != null || TalkBusy ||
                  microphone != null || recognition != null || playback != null || drafts.Sending ||
                  locator?.IsOpen == true || s?.Asking == true,
            Reply: hasReply && !agentBubble,
            ScreenBlocked: s is { Active: true } && (!s.CanShareNow || s.Snoozed || s.ServerState == "paused"),
            PanelVisible: companionPanel is { IsVisible: true, IsCollapsedToPet: false, WindowState: System.Windows.WindowState.Normal },
            ActiveLine: activeSayId != null, AgentBubble: agentBubble);
    }

    void CancelNotices()
    {
        behavior.CancelPending();
        HideCompanionBubble();
        if (!agentBubble) return;
        expiry.Stop();
        agentBubble = hasReply = false;
        bubble.Hide();
    }

    void SessionChanged(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is not (Microsoft.Win32.SessionSwitchReason.SessionLock or
            Microsoft.Win32.SessionSwitchReason.SessionUnlock)) return;
        pet.Dispatcher.InvokeAsync(() =>
        {
            locked = e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock;
            SyncRhythm();
            SyncHotkeys();
            if (locked) { visionDialog?.Cancel(); CancelNotices(); CancelVoiceInput(); StopSpeaking(); }
        });
    }
}
