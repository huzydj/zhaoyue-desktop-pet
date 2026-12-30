using System;
using System.Collections.Generic;

namespace Zhaoyue;

// One instance per grant. A request loses permission as soon as a user starts
// asking, pauses or mutes, even if they finish before the response arrives.
internal sealed class CompanionDelivery
{
    readonly HashSet<string> seenIds = new(StringComparer.Ordinal);
    readonly Queue<(TimeSpan At, string Text)> recentLegacy = new();
    readonly List<CompanionFeedback> feedback = new();
    int revision;
    TimeSpan snoozedUntil;
    TimeSpan? lastReactionAt;
    string? lastReaction;

    internal bool HeartbeatOnly { get; set; }
    internal bool DisplayAck { get; set; }
    internal bool Snoozed(TimeSpan now) => now < snoozedUntil;
    internal void Invalidate() => revision++;

    internal void Snooze(TimeSpan now, int minutes)
    {
        Invalidate();
        var until = now + TimeSpan.FromMinutes(minutes);
        if (until > snoozedUntil) snoozedUntil = until;
    }

    internal int Begin(TimeSpan now, bool allowed) => allowed && !Snoozed(now) ? revision : -1;

    // UI dispatcher only. Keep a batch until one of the requests carrying
    // it succeeds. A simultaneous stop or question can still report shown.
    internal CompanionFeedback[]? Snapshot(bool heartbeat = false) =>
        (DisplayAck || heartbeat) && feedback.Count > 0 ? feedback.ToArray() : null;

    internal void Confirm(CompanionFeedback[]? sent)
    {
        if (sent is null) return;
        foreach (var item in sent) feedback.Remove(item);
    }

    internal void Record(string? id, string action, int afterMs)
    {
        if (string.IsNullOrWhiteSpace(id) || feedback.Exists(f => f.NoteId == id && f.Action == action)) return;
        if (feedback.Count >= (DisplayAck ? 16 : 5)) feedback.RemoveAt(0);
        feedback.Add(new CompanionFeedback(id, action, Math.Max(0, afterMs)));
    }

    // TTL is measured by the server when offering a line. Charge the entire
    // round trip against it so a delayed dispatcher never revives a stale line.
    internal void Present(int ticket, TimeSpan requestedAt, TimeSpan now, bool allowed, CompanionSay say,
        Func<CompanionSay, bool> present)
    {
        if (!CompanionApi.ValidId(say.Id) || !seenIds.Add(say.Id!)) return;
        var elapsed = now - requestedAt;
        if (say.TtlMs is not int ttl || ttl is <= 0 or > 7000 || elapsed < TimeSpan.Zero || elapsed.TotalMilliseconds >= ttl)
        {
            Record(say.Id, "expired", 0);
            return;
        }
        var line = say with { Text = say.Text?.Trim(), Emote = say.Emote?.Trim() };
        bool shown = ticket >= 0 && ticket == Begin(now, allowed) &&
            !string.IsNullOrEmpty(line.Text) && present(line);
        Record(line.Id, shown ? "shown" : "suppressed", (int)elapsed.TotalMilliseconds);
        if (!shown) return;
        lastReactionAt = now;
        lastReaction = line.Emote;
    }

    internal CompanionSay? Take(int ticket, TimeSpan now, bool allowed,
        CompanionSay? say = null, CompanionObservation? observation = null)
    {
        bool valid = ticket >= 0 && ticket == Begin(now, allowed);
        string? text = (say?.Text ?? observation?.Note)?.Trim();
        string? emote = (say?.Emote ?? observation?.Emote)?.Trim();
        string? id = say?.Id;

        // Remember rejected ids as well. A later retry must not resurrect them.
        if (!string.IsNullOrWhiteSpace(id) && !seenIds.Add(id)) return null;
        if (!string.IsNullOrEmpty(text))
        {
            if (HeartbeatOnly)
            {
                if (say is null || string.IsNullOrWhiteSpace(id)) return null;
            }
            else
            {
                // Legacy observe.note and heartbeat.say can arrive in either order.
                while (recentLegacy.TryPeek(out var item) && now - item.At >= TimeSpan.FromSeconds(15))
                    recentLegacy.Dequeue();
                foreach (var recent in recentLegacy)
                    if (recent.Text == text) return null;
                recentLegacy.Enqueue((now, text));
                if (string.IsNullOrWhiteSpace(id)) id = $"obs-{now.Ticks}";
            }
            if (!valid) return null;
        }
        else
        {
            // activity is a classifier label. It is never dialogue.
            if (!valid || string.IsNullOrWhiteSpace(emote) || emote == "neutral") return null;
            bool outcome = lastReaction == "focused" && emote is "cheer" or "worried";
            if (lastReactionAt is { } at &&
                now - at < TimeSpan.FromSeconds(outcome ? 2.5 : emote == lastReaction ? 60 : 12)) return null;
            text = null;
        }
        lastReactionAt = now;
        lastReaction = emote;
        return new CompanionSay(id, text, emote);
    }
}
