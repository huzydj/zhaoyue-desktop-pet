using System;

namespace Zhaoyue;

// All times are monotonic milliseconds. The view owns visibility and action priority.
internal sealed class PetPresence(Random random)
{
    static readonly string[] IdleClips = ["ears", "curious", "peek", "stretch"];
    long nextGesture, nextEmote, nextStretch;
    int lastIdle = -1, strokes;
    long? focusedSince;
    long startStroke, lastStroke = -10_000, lastTap = -10_000;
    double? anchor;
    double edge;
    internal bool Sleeping { get; private set; }

    internal void Reset(long now)
    {
        Sleeping = false;
        nextGesture = now + random.Next(25, 66) * 1000;
        nextEmote = now;
        lastIdle = -1;
        nextStretch = now + 120_000;
        strokes = 0;
        focusedSince = null;
        lastStroke = lastTap = now - 10_000;
        LeaveHead();
    }

    internal void Interact(long now)
    {
        LeaveHead();
        strokes = 0;
        focusedSince = null;
        Sleeping = false;
        nextGesture = now + random.Next(25, 66) * 1000;
        nextEmote = Math.Max(nextEmote, now + 8_000);
    }

    internal void LeaveHead() => anchor = null;

    // Normalized sprite coordinates. One pass across the pet or tiny jitter
    // doesn't count; wait for a deliberate sweep back over the ears.
    internal string? Stroke(long now, double x, double y)
    {
        if (x is < .14 or > .79 || y is < .02 or > .38 || now - lastStroke < 1_250)
        {
            LeaveHead();
            return null;
        }
        if (anchor == null || now - startStroke > 1_000)
        {
            startStroke = now;
            anchor = edge = x;
            return null;
        }
        if (Math.Abs(edge - anchor.Value) < .14 || (x - edge) * (edge - anchor.Value) > 0)
        {
            edge = x;
            return null;
        }
        if (Math.Abs(x - edge) < .13) return null;
        int count = now - lastStroke < 5_000 ? strokes + 1 : 1;
        lastStroke = now;
        Interact(now);
        strokes = count;
        return count % 2 == 0 ? "happy" : "nuzzle";
    }

    internal string Tap(long now, double x, double y)
    {
        bool again = now - lastTap < 900;
        lastTap = now;
        Interact(now);
        if (again) return "grumpy";
        if (y < .19) return "ears";
        if (y < .36) return "shy";
        return x > .7 && y < .74 ? "curious" : "happy";
    }

    // Sleep is a sustained pose. Only returning from it produces a one-shot gesture.
    internal string? Tick(long now, int idleSeconds)
    {
        if (idleSeconds >= 300)
        {
            Sleeping = true;
            return null;
        }
        if (Sleeping)
        {
            Interact(now);
            lastIdle = 0;
            return "ears";
        }
        if (now < nextGesture || idleSeconds >= 45) return null;
        Interact(now);
        // The longer stretch is rarer. Skip the preceding choice without a
        // retry loop so two consecutive idle gestures never look identical.
        int choices = now < nextStretch ? 3 : 4;
        int pick = random.Next(lastIdle >= 0 && lastIdle < choices ? choices - 1 : choices);
        if (lastIdle >= 0 && pick >= lastIdle) pick++;
        lastIdle = pick;
        if (IdleClips[pick] == "stretch") nextStretch = now + 240_000;
        return IdleClips[pick];
    }

    internal string? SilentReaction(long now, string? emote)
    {
        // The fight may end seconds after we noticed it. Allow one outcome
        // reaction unless a user gesture or another animation took precedence.
        bool outcome = focusedSince is { } start && now - start >= 2500 && emote is "cheer" or "worried";
        if (Sleeping || (now < nextEmote && !outcome)) return null;
        string? clip = ClipFor(emote);
        if (clip is null) return null;
        Interact(now);
        if (emote == "focused") focusedSince = now;
        nextEmote = now + 25_000;
        return clip;
    }

    internal static string? ClipFor(string? emote) => emote switch
    {
        "cheer" or "amused" or "happy" => "happy",
        "curious" or "worried" => "curious",
        "sleepy" => "sleep",
        "focused" => "thinking",
        "shy" or "grumpy" or "bye" or "ears" => emote,
        _ => null
    };
}
