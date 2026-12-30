using System;

namespace Zhaoyue;

// A matching WM_HOTKEY authorizes a chord. Raw Input supplies physical down/up
// when a game prevents the asynchronous keyboard state from being queried.
internal sealed class TalkInput(Func<int, bool> isDown)
{
    object? session;
    string? chord;
    int main, side;
    uint modifiers;
    bool wasMain, wasSide, mainConsumed;
    bool? rawMain, rawSide;
    bool helperMain, helperSide;
    bool confirmSideRelease;
    long? pendingUntil;

    internal int Main => main;
    internal int Side => side;
    internal bool Enabled => main != 0 || side != 0;
    internal string? Shortcut => side == 0 ? chord
        : (chord == null ? "" : chord + " 或 ") + (side == 6 ? "侧键 5" : "侧键 4");

    internal bool Sync(PetHotkeys.Slot keyboard, int button, object? sessionKey)
    {
        string? nextChord = sessionKey == null ? null : keyboard.Active;
        int nextSide = sessionKey == null ? 0 : button switch { 4 => 5, 5 => 6, _ => 0 };
        if (ReferenceEquals(session, sessionKey) && nextChord == chord && nextSide == side) return false;
        session = sessionKey;
        chord = nextChord;
        side = nextSide;
        main = chord == null ? 0 : (int)keyboard.VirtualKey;
        modifiers = keyboard.ModifierMask;
        rawMain = rawSide = null;
        helperMain = helperSide = false;
        confirmSideRelease = false;
        pendingUntil = null;
        mainConsumed = wasMain = Held(main);
        wasSide = Held(side);
        return true;
    }

    internal bool Held(int vk) => vk != 0 &&
        (vk == main ? rawMain ?? (helperMain || isDown(vk)) :
            vk == side && (rawSide ?? (helperSide || isDown(vk))));

    // The optional companion reads one selected side button. Only ask for V
    // while resolving a registered hotkey or tracking that hold to its release.
    internal bool CanAssist => side != 0 || main == 0x56;
    internal byte AssistRequest => (byte)((side == 5 ? 1 : side == 6 ? 2 : 0) |
        (main == 0x56 && (pendingUntil != null || helperMain || mainConsumed) ? 4 : 0));
    internal bool Assisted(int vk) => vk != 0 && (vk == side ? helperSide : vk == main && helperMain);

    internal void AssistSample(byte request, byte held, bool first)
    {
        int selected = side == 5 ? 1 : side == 6 ? 2 : 0;
        if ((request & selected) != 0)
        {
            bool down = (held & selected) != 0;
            // Ignore a pre-existing hold until it is released. Never mask a new raw press.
            if (first && down && rawSide == null && !wasSide) rawSide = false;
            // A game can make GetAsyncKeyState briefly return zero. Only count
            // distinct helper samples, not intervening UI polls. A real raw up
            // always wins, even if the helper still sees the previous hold.
            if (helperSide && !down && rawSide != false && !confirmSideRelease)
                confirmSideRelease = true;
            else
            {
                confirmSideRelease = false;
                if (helperSide && !down) rawSide = false;
                helperSide = down;
            }
        }
        if ((request & 4) != 0)
        {
            bool down = (held & 4) != 0;
            if (helperMain && !down) rawMain = false;
            helperMain = down;
        }
    }

    internal void DisconnectAssist() => confirmSideRelease = helperSide = helperMain = false;

    // After a raw down, polls must never make a spurious zero into a release.
    // The real up wins even when a polled high bit has not cleared yet.
    internal void Physical(int vk, bool down)
    {
        if (vk == 0) return;
        if (vk == main)
        {
            rawMain = down;
            if (!down) pendingUntil = null;
        }
        else if (vk == side)
        {
            rawSide = down;
            confirmSideRelease = false;
        }
    }

    internal bool ExpireHotkey(long now)
    {
        if (pendingUntil is not { } deadline || now <= deadline) return false;
        pendingUntil = null;
        return true;
    }

    internal int Press(bool hotkeyMessage = false, long? tick = null)
    {
        long now = tick ?? Environment.TickCount64;
        if (rawMain == false && !helperMain && !isDown(main)) rawMain = null;
        if (rawSide == false && !helperSide && !isDown(side)) rawSide = null;
        bool down = Held(main), mouse = Held(side);
        // WM_HOTKEY may be delivered before or after WM_INPUT. Neither an
        // unmodified V nor a stale shortcut can start a new recording.
        if (hotkeyMessage && main != 0 && !mainConsumed) pendingUntil = now + 250;
        bool keyPress = down && !mainConsumed &&
            (pendingUntil >= now || (!wasMain && ExactModifiers()));
        bool mousePress = mouse && !wasSide;
        if (keyPress) { mainConsumed = true; pendingUntil = null; }
        if (!down) mainConsumed = false;
        wasMain = down;
        wasSide = mouse;
        return keyPress ? main : mousePress ? side : 0;
    }

    // Some games consume WM_HOTKEY. Only fall back when we still own the
    // registration, and the primary key went down with exactly this chord.
    bool ExactModifiers() => isDown(0x12) == ((modifiers & 1) != 0) &&
        isDown(0x11) == ((modifiers & 2) != 0) && isDown(0x10) == ((modifiers & 4) != 0) &&
        !isDown(0x5b) && !isDown(0x5c);
}
