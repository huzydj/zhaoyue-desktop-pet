using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Zhaoyue;

internal static class HotkeyChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Hotkeys: " + message);
        }

        int calls = 0;
        var occupied = new Dictionary<int, (uint, uint)>();
        bool Register(int id, uint modifiers, uint key)
        {
            calls++;
            Check((modifiers & 0x4000) != 0, "missing MOD_NOREPEAT");
            if (occupied.ContainsValue((modifiers, key))) return false;
            occupied.Add(id, (modifiers, key));
            return true;
        }
        var keys = new PetHotkeys(Register, id => Check(occupied.Remove(id), "released an unregistered key"));
        var old = JsonSerializer.Deserialize<Desktop.Preferences>("""{"scale":125,"autoSpeak":true}""", JsonSerializerOptions.Web)!;
        keys.Sync(old.GlobalHotkeys, false);
        keys.Sync(old.GlobalHotkeys, true);
        keys.Sync(new(), true);
        Check(calls == 0 && old.Scale == 125 && old.AutoSpeak, "old preferences or new install registered a key");

        var opts = new HotkeyOptions(ChatEnabled: true);
        keys.Sync(opts, true);
        Check(occupied.Count == 1 && occupied[11] == (0x4003u, 0x5Au), "chat should enable independently");
        keys.Sync(new(HideEnabled: true), true);
        Check(occupied.Count == 1 && occupied[12] == (0x4003u, 0x48u), "hide should enable independently");
        keys.Sync(new(TalkEnabled: true), false);
        Check(occupied.Count == 0, "talk key registered outside sharing");
        keys.Sync(new(TalkEnabled: true), true);
        Check(occupied.Count == 1 && occupied[13] == (0x4003u, 0x56u), "talk should enable independently");

        var legacy = JsonSerializer.Deserialize<HotkeyOptions>("""{"talkEnabled":true,"talk":"Ctrl+Alt+V"}""", JsonSerializerOptions.Web)!;
        Check(legacy.TalkMouseButton == 0 && legacy.TalkEnabled, "upgrade enabled an unrequested mouse button");
        opts = opts with { HideEnabled = true, TalkEnabled = true, Talk = "Ctrl+Shift+F8", TalkMouseButton = 5 };
        var json = JsonSerializer.Serialize(old with { GlobalHotkeys = opts }, JsonSerializerOptions.Web);
        var loaded = JsonSerializer.Deserialize<Desktop.Preferences>(json, JsonSerializerOptions.Web)!;
        Check(loaded.GlobalHotkeys == opts && loaded.AutoSpeak && loaded.Scale == 125, "preferences did not round-trip");
        keys.Sync(loaded.GlobalHotkeys, true);
        Check(occupied.Count == 3 && occupied[13] == (0x4006u, 0x77u) && keys.Talk.VirtualKey == 0x77, "custom PTT");
        Check(keys.Talk.Matches(13, 0x770006) && !keys.Talk.Matches(13, 0x560003) && !keys.Talk.Matches(12, 0x770006),
            "wrong key message accepted");
        opts = opts with { Chat = opts.Hide, Hide = opts.Chat };
        keys.Sync(opts, true);
        Check(keys.Chat.Active == opts.Chat && keys.Hide.Active == opts.Hide, "swapping two keys failed");
        keys.Sync(opts, false);
        Check(occupied.Count == 2 && !keys.Talk.Matches(13, 0x770006), "privacy pause retained talk key");

        occupied.Add(99, (0x4006u, 0x77u));
        keys.Sync(opts, true);
        Check(keys.Conflicts.Contains(opts.Talk) && keys.Talk.Active == null, "conflict was not reported");
        int conflicts = calls;
        keys.Sync(opts, true);
        Check(calls == conflicts, "retried on an unrelated update");
        occupied.Remove(99);
        keys.Sync(opts, true, retry: true);
        Check(keys.Conflicts == "" && keys.Talk.Active == opts.Talk, "explicit retry failed");
        Check((opts with { Talk = opts.Hide }).HasDuplicates && !(opts with { Talk = opts.Hide, TalkEnabled = false }).HasDuplicates,
            "duplicate detection");
        keys.Sync(opts with { Talk = "V" }, true);
        Check(occupied.Count == 2 && keys.Talk.Active == null, "invalid setting registered a bare letter");
        keys.Sync(null, false);
        Check(occupied.Count == 0 && keys.Conflicts == "", "bindings retained on shutdown");

        // Replay physical states without registering any Windows keys or opening the mic.
        const int back = 0x05, forward = 0x06, ctrl = 0x11, alt = 0x12, shift = 0x10, v = 0x56;
        var down = new HashSet<int>();
        var input = new TalkInput(down.Contains);
        var session = new object();
        int Sample(params int[] held)
        {
            down.Clear();
            down.UnionWith(held);
            return input.Press();
        }

        keys.Sync(legacy, true);
        Check(input.Sync(keys.Talk, 5, session) && input.Enabled, "dual input was not armed");
        Check(Sample(v) == 0 && Sample() == 0 && Sample(ctrl, alt, shift, v) == 0, "wrong chord triggered speech");
        Sample();
        Check(Sample(ctrl, alt, v) == v && input.Press(true) == 0, "poll fallback or late WM_HOTKEY duplicated a press");
        Check(Sample(v) == 0 && input.Held(v), "releasing modifiers stopped the held main key");
        Sample(ctrl, alt);
        down.Add(v);
        Check(input.Press(true) == v && input.Press() == 0, "WM_HOTKEY was missed or counted twice");
        Sample();
        Check(Sample(back) == 0 && Sample(forward) == forward, "side button 5 mapping");
        Check(!input.Sync(keys.Talk, 5, session) && input.Press() == 0, "unchanged sync repeated a held side key");
        Sample(ctrl, alt, v, forward);
        Sample(ctrl, alt, v);
        Check(!input.Held(forward) && input.Held(v), "another input prolonged side-key recording");
        Sample(forward);
        Check(!input.Held(v) && input.Held(forward), "another input prolonged keyboard recording");

        input.Sync(keys.Talk, 5, null);
        Check(!input.Enabled && Sample(forward, ctrl, alt, v) == 0, "pause left talk input enabled");
        input.Sync(keys.Talk, 5, session);
        Check(input.Press() == 0, "resume started speech from keys already down");
        Sample();
        Check(Sample(forward) == forward, "fresh press after resume was lost");
        session = new object();
        Check(input.Sync(keys.Talk, 5, session) && input.Press() == 0, "held button crossed a session boundary");

        keys.Sync(new(TalkMouseButton: 4), true);
        down.Add(back);
        input.Sync(keys.Talk, 4, session);
        Check(occupied.Count == 0 && input.Enabled && input.Press() == 0, "rebinding to a held button started speech");
        Check(Sample(forward) == 0 && Sample(back) == back, "mouse-only side button 4 mapping");
        Sample();
        occupied.Add(99, (0x4003u, v));
        keys.Sync(legacy, true);
        input.Sync(keys.Talk, 5, session);
        Check(keys.Talk.Conflict != null && Sample(ctrl, alt, v) == 0 && Sample(forward) == forward,
            "keyboard conflict disabled the side button or allowed a stolen keyboard chord");
        input.Sync(keys.Talk, 0, session);
        Check(!input.Enabled && Sample(back) == 0 && Sample(forward) == 0, "disabled mouse binding still triggered");
        input.Sync(keys.Talk, 1, session);
        Check(!input.Enabled && Sample(1, back, forward) == 0, "invalid mouse setting armed a button");
        occupied.Remove(99);
        keys.Sync(null, false);

        // In the game the global shortcut arrived but GetAsyncKeyState never
        // reported a high bit. Reproduce both possible delivery orders.
        keys.Sync(legacy, true);
        var game = new TalkInput(_ => false);
        game.Sync(keys.Talk, 5, session);
        Check(game.Press(true, 100) == 0, "shortcut alone started recording");
        game.Physical(v, true);
        Check(game.Press(false, 135) == v && game.Held(v), "missing WM_HOTKEY followed by raw down");
        for (int i=0; i<64; i++)
        {
            game.Physical(v, true);
            Check(game.Press(false, 150+i*32) == 0 && game.Held(v), "autorepeat restarted or dropped recording");
        }
        game.Physical(v, false);
        Check(!game.Held(v) && game.Press(false, 2300) == 0, "V release was lost");
        game.Physical(v, true);
        Check(game.Press(false, 2500) == 0 && game.Press(true, 2501) == v, "raw V must wait for the chord");
        game.Physical(v, false);
        game.Press(false, 2650);
        Check(game.Press(true, 3000)==0 && game.ExpireHotkey(3300), "late WM_HOTKEY stayed live");
        game.Physical(v, true);
        Check(game.Press(false, 3301)==0, "stale chord authorized a bare V");
        game.Physical(v, false);
        game.Press(false, 3400);
        game.Physical(forward, true);
        Check(game.Press()==forward && game.Held(forward), "side press with empty async state");
        for (int i=0;i<64;i++) Check(game.Press()==0 && game.Held(forward), "false side release");
        game.Physical(forward, false);
        Check(!game.Held(forward) && game.Press()==0, "side release was lost");
        game.Physical(forward, true);
        game.Press();
        game.Sync(keys.Talk, 5, null);
        Check(!game.Held(forward) && !game.Enabled, "pause retained a raw hold");
        game.Sync(keys.Talk, 5, new object());
        Check(game.Press()==0, "old side hold resumed with the new source");
        game.Physical(back, true);
        Check(game.Press()==0, "wrong button activated talk");
        // Both local input paths are blind while the elevated game is focused.
        game.Sync(keys.Talk, 4, new object());
        Check(game.CanAssist && game.AssistRequest == 1, "assistant should only ask for the selected button");
        game.AssistSample(1, 1, true);
        Check(game.Press() == 0, "already-held side button crossed into sharing");
        game.AssistSample(1, 0, false);
        game.Press();
        game.AssistSample(1, 1, false);
        Check(game.Press() == back && game.Assisted(back) && game.Held(back), "missing assisted side press");
        game.Physical(back, true);
        Check(game.Press() == 0, "duplicate local press during assisted hold");
        game.AssistSample(1, 0, false);
        for (int i=0; i<4; i++)
            Check(game.Held(back) && game.Press() == 0, "one helper zero interrupted the raw side hold");
        game.AssistSample(1, 1, false);
        Check(game.Held(back) && game.Press() == 0, "helper recovery duplicated the side press");
        game.AssistSample(1, 0, false);
        Check(game.Held(back) && game.Press() == 0, "helper recovery did not reset release confirmation");
        game.AssistSample(1, 0, false);
        Check(!game.Held(back) && game.Press() == 0, "assisted release lost after focus changed");
        game.AssistSample(1, 1, false);
        Check(game.Press() == back, "fresh helper press after confirmed release was lost");
        game.AssistSample(1, 0, false);
        Check(game.Held(back) && game.Press() == 0, "single helper-only glitch stopped speech");
        game.Physical(back, false);
        Check(!game.Held(back) && game.Press() == 0, "raw up waited for helper confirmation");
        game.AssistSample(1, 1, false);
        Check(!game.Held(back) && game.Press() == 0, "stale helper high resurrected raw up");
        game.AssistSample(1, 0, false);
        game.Press();
        game.AssistSample(1, 1, false);
        Check(game.Press() == back, "next side press after raw up was lost");
        game.AssistSample(1, 0, false);
        game.Sync(keys.Talk, 4, null);
        game.AssistSample(1, 1, false);
        Check(!game.Enabled && !game.Held(back) && game.Press() == 0, "pending release survived pause");
        game.Sync(keys.Talk, 4, new object());
        game.AssistSample(1, 0, true);
        game.AssistSample(1, 1, false);
        Check(game.Press() == back, "first fresh side hold in resumed session missing");
        game.AssistSample(1, 0, false);
        Check(game.Held(back), "release confirmation leaked across sessions");
        game.AssistSample(1, 0, false);
        Check(!game.Held(back) && game.Press() == 0, "helper-only hold never released");
        Check(game.Press(true, 5000) == 0 && game.AssistRequest == 5, "registered chord must enable V query");
        game.AssistSample(5, 4, false);
        Check(game.Press(false, 5020) == v && game.Held(v), "assisted V did not complete chord");
        Check(game.Press(false, 5360) == 0 && game.AssistRequest == 5, "assisted V lost during hold");
        game.AssistSample(5, 0, false);
        Check(!game.Held(v) && game.Press() == 0 && game.AssistRequest == 1, "V query continued after release");
        game.AssistSample(1, 1, false);
        Check(game.Press() == back, "second assisted press not recognized");
        game.DisconnectAssist();
        Check(!game.Held(back), "disconnected assistant retained hold");
        game.Sync(keys.Talk, 5, new object());
        Check(game.AssistRequest == 2, "wrong assisted side after rebind");
        game.Sync(keys.Talk, 5, null);
        Check(!game.CanAssist && game.AssistRequest == 0, "paused assistant still sampling");
        keys.Sync(null, false);
    }
}
