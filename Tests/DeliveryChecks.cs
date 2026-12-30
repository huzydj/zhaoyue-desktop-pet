using System;
using System.Text.Json;

namespace Zhaoyue;

internal static class DeliveryChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Delivery: " + why);
        }

        var zero = TimeSpan.Zero;
        var legacy = new CompanionDelivery();
        int ticket = legacy.Begin(zero, true);
        var classifier = JsonSerializer.SerializeToElement("gaming");
        var scene = new CompanionObservation(null, classifier);
        Check(legacy.Take(ticket, zero, true, observation: scene) is null, "activity became dialogue");
        var note = scene with { Note = "  同一句  ", Emote = "curious" };
        var say = new CompanionSay("n1", "同一句", "curious");
        Check(legacy.Take(ticket, zero, true, observation: note)?.Text == say.Text, "missing legacy note");
        Check(legacy.Take(ticket, TimeSpan.FromSeconds(4), true, say) is null, "legacy heartbeat duplicate");
        Check(legacy.Take(ticket, TimeSpan.FromSeconds(20), true, say) is null, "seen id replayed");
        Check(legacy.Take(ticket, TimeSpan.FromSeconds(21), true, say with { Id = "n2" })?.Id == "n2",
            "legacy text suppression never expired");
        Check(legacy.Take(ticket, TimeSpan.FromSeconds(22), true, observation: note) is null,
            "out-of-order legacy observation duplicated a heartbeat");

        var modern = new CompanionDelivery { HeartbeatOnly = true };
        ticket = modern.Begin(zero, true);
        Check(modern.Take(ticket, zero, true, observation: note) is null, "v2 accepted observe.note");
        Check(modern.Take(ticket, zero, true, say with { Id = null }) is null, "v2 accepted missing id");
        Check(modern.Take(ticket, zero, true, say) == say, "v2 lost heartbeat delivery");
        Check(modern.Take(ticket, zero, true, say) is null, "v2 repeated a heartbeat id");

        var curious = scene with { Emote = "curious" };
        Check(modern.Take(ticket, TimeSpan.FromSeconds(15), true, observation: curious) is null,
            "silent emote repeated the latest reaction");
        Check(modern.Take(ticket, TimeSpan.FromSeconds(61), true, observation: curious)
            is { Text: null, Emote: "curious" }, "silent emote not delivered");
        Check(modern.Take(ticket, TimeSpan.FromSeconds(65), true, observation: scene with { Emote = "cheer" }) is null,
            "silent emotes too frequent");
        Check(modern.Take(ticket, TimeSpan.FromSeconds(130), true, observation: scene with { Emote = "neutral" }) is null,
            "neutral evoked a reaction");
        var fight = new CompanionDelivery();
        ticket = fight.Begin(zero, true);
        Check(fight.Take(ticket, zero, true, observation: scene with { Emote = "focused" }) != null, "missing focus");
        Check(fight.Take(ticket, TimeSpan.FromSeconds(3), true, observation: scene with { Emote = "worried" })
            is { Text: null, Emote: "worried" }, "lost outcome of short fight");
        Check(fight.Take(ticket, TimeSpan.FromSeconds(6), true, observation: scene with { Emote = "cheer" }) == null,
            "duplicate fight outcome");

        var guarded = new CompanionDelivery { HeartbeatOnly = true };
        ticket = guarded.Begin(zero, true);
        guarded.Invalidate();
        Check(guarded.Take(ticket, zero, true, say) is null, "late say after pause or question");
        ticket = guarded.Begin(zero, true);
        Check(guarded.Take(ticket, zero, true, say) is null, "replayed discarded say after resume");
        Check(guarded.Take(ticket, zero, false, observation: curious) is null, "reaction during pause");
        Check(guarded.Take(guarded.Begin(zero, false), zero, true, observation: curious) is null,
            "reaction from a request started during pause");
        guarded.Snooze(zero, 30);
        Check(guarded.Snoozed(TimeSpan.FromMinutes(29)) && !guarded.Snoozed(TimeSpan.FromMinutes(30)),
            "invalid local snooze deadline");
        Check(guarded.Take(ticket, TimeSpan.FromSeconds(1), true, say with { Id = "n2" }) is null,
            "late heartbeat leaked during local snooze");
        Check(guarded.Take(guarded.Begin(zero, true), TimeSpan.FromMinutes(30), true, observation: curious) is null,
            "reaction from a muted request leaked after snooze");
        var due = TimeSpan.FromMinutes(30);
        Check(guarded.Take(guarded.Begin(due, true), due, true, say with { Id = "n3" })?.Id == "n3",
            "new heartbeat lost after snooze");

        Check(!CompanionTelemetry.RecentlyTyping(500, 0), "typing without keyboard input");
        Check(CompanionTelemetry.RecentlyTyping(2000, 1) && !CompanionTelemetry.RecentlyTyping(2001, 1),
            "keyboard input window");

        var tracked = new CompanionDelivery { HeartbeatOnly = true, DisplayAck = true };
        ticket = tracked.Begin(zero, true);
        var offered = say with { TtlMs = 700 };
        var fast = TimeSpan.FromMilliseconds(200);
        int attempts = 0;
        bool Show(CompanionSay line) { attempts++; return line.Id == "n1"; }
        tracked.Present(ticket, zero, fast, true, offered, Show);
        var inFlight = tracked.Snapshot(heartbeat: true);
        Check(inFlight is [{ Action: "shown", NoteId: "n1" }], "heartbeat lacked display confirmation");
        tracked.Record("n1", "replied", 300);
        tracked.Present(ticket, zero, fast, true, offered, Show);
        Check(attempts == 1 && tracked.Snapshot() is [{ Action: "shown" }, { Action: "replied" }],
            "chat lost in-flight confirmation or duplicate was displayed");
        tracked.Confirm(inFlight);
        tracked.Confirm(inFlight);
        Check(tracked.Snapshot() is [{ Action: "replied" }], "late heartbeat lost subsequent feedback");
        tracked.Confirm(tracked.Snapshot());
        tracked.Present(ticket, zero, fast, true, offered with { Id = "n2" }, Show);
        tracked.Present(ticket, zero, TimeSpan.FromMilliseconds(700), true, offered with { Id = "n3" }, Show);
        tracked.Present(ticket, zero, fast, true, offered with { Id = "n3" }, Show);
        tracked.Present(ticket, zero, fast, true, offered with { Id = "n4", TtlMs = null }, Show);
        tracked.Invalidate();
        tracked.Present(ticket, zero, fast, true, offered with { Id = "n5" }, Show);
        Check(attempts == 2 && tracked.Snapshot() is [
            { NoteId: "n2", Action: "suppressed" }, { NoteId: "n3", Action: "expired" },
            { NoteId: "n4", Action: "expired" }, { NoteId: "n5", Action: "suppressed" }],
            "stale or blocked line displayed, retried or misreported");
        modern.Record("old", "dismissed", 100);
        Check(modern.Snapshot() == null && modern.Snapshot(heartbeat: true) is [{ Action: "dismissed" }],
            "legacy feedback outside heartbeat");
    }
}
