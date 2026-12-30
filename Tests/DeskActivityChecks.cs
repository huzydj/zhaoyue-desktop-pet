using System;
using System.Buffers.Binary;

namespace Zhaoyue;

internal static class DeskActivityChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Desk activity: " + name);
    }

    // Synthetic packets and an in-memory registration substitute. No actual
    // device, window, process lookup, keyboard subscription or controller poll.
    internal static void Run()
    {
        RawPacketChecks.Run();
        var window = new IntPtr(1);
        IntPtr mouse = default, keyboard = default;
        bool Bind(ushort usage, ref IntPtr owner, IntPtr target)
        {
            if (usage == 2) mouse = target;
            else if (usage == 6) keyboard = target;
            else throw new InvalidOperationException("Unexpected device class");
            owner = target;
            return true;
        }
        var raw = new TalkRawInput(Bind);
        int taps = 0, clicks = 0, moves = 0;
        (int X, int Y) motion = default;
        raw.Beat += pointer => { if (pointer) clicks++; else taps++; };
        raw.Motion += (x, y) => { moves++; motion = (x, y); };
        int header = 8 + 2 * IntPtr.Size;
        byte[] Packet(bool pointer, ushort flags)
        {
            byte[] p = new byte[header + (pointer ? 24 : 16)];
            BinaryPrimitives.WriteUInt32LittleEndian(p, pointer ? 0u : 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), (uint)p.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(header + (pointer ? 4 : 2)), flags);
            return p;
        }
        var down = Packet(false, 0);
        var up = Packet(false, 1);
        var click = Packet(true, 1);
        var move = Packet(true, 0);
        BinaryPrimitives.WriteInt32LittleEndian(move.AsSpan(header + 12), -13);
        BinaryPrimitives.WriteInt32LittleEndian(move.AsSpan(header + 16), 32);
        void BeatOnly(byte[] p, long at) =>
            Check(!raw.ReadPacket(p, at, out int talk, out bool pressed) && talk == 0 && !pressed,
                "animation input escaped as a talk event");

        BeatOnly(down, 0);
        BeatOnly(click, 0);
        BeatOnly(move, 0);
        Check(taps == 0 && clicks == 0 && moves == 0, "opt-in required");
        raw.SetRhythm(window, true);
        Check(mouse == window && keyboard == window && !raw.MouseReady && !raw.KeyboardReady,
            "rhythm registration implied a talk binding");
        BeatOnly(move, 80);
        Check(moves == 1 && motion == (-13, 32), "relative left/down");
        move[header] = 1; // MOUSE_MOVE_ABSOLUTE
        BeatOnly(move, 81);
        move[header] = 8; // MOUSE_MOVE_NOCOALESCE
        BeatOnly(move[..^1], 82);
        BeatOnly(down, 100);
        BeatOnly(click, 101);
        BeatOnly(Packet(true, 0), 105);
        BeatOnly(Packet(true, 2), 106);
        BeatOnly(click, 109);
        BeatOnly(Packet(true, 0x400), 160);
        BeatOnly(down[..^1], 170);
        for (int i = 0; i < 100; i++) BeatOnly(down, 200 + i * 30);
        Check(taps == 1 && clicks == 1 && moves == 1, "invalid motion or extra beats");
        BeatOnly(up, 3300);
        BeatOnly(down, 3310);
        Check(taps == 2, "release did not re-arm rhythm");

        raw.Sync(window, 5, 0x56);
        Check(raw.MouseReady && raw.KeyboardReady, "talk not enabled while rhythm active");
        var combined = Packet(true, 0x40);
        BinaryPrimitives.WriteInt32LittleEndian(combined.AsSpan(header + 12), 37);
        BinaryPrimitives.WriteInt32LittleEndian(combined.AsSpan(header + 16), -14);
        Check(raw.ReadPacket(combined, 3400, out int side, out bool on) && on && side == 5 &&
            moves == 2 && motion == (37, -14) && clicks == 2 &&
            raw.ReadPacket(Packet(true, 0x80), 3401, out side, out on) && !on && side == 5,
            "side button transition lost under throttling");
        BeatOnly(move, 3402);
        Check(moves == 3 && motion == (-13, 32), "pointer delta throttled with click");
        raw.SetRhythm(IntPtr.Zero, false);
        BeatOnly(move, 3403);
        Check(moves == 3, "motion continued after opting out while PTT remained enabled");
        down[header + 6] = up[header + 6] = 0x56; // Synthetic configured talk shortcut.
        Check(raw.ReadPacket(down, 3500, out _, out on) && on && raw.ReadPacket(up, 3501, out _, out on) &&
            !on && taps == 2 && raw.MouseReady && raw.KeyboardReady, "disabling rhythm interrupted talk");

        raw.SetRhythm(window, true);
        raw.Sync(window, 0, 0);
        BeatOnly(down, 3600);
        Check(taps == 3 && mouse == window && keyboard == window, "talk disabled the rhythm subscription");

        CheckSlots();
        var desk = new DeskSprite(false, readPad: () => throw new InvalidOperationException("keyboard polled pad"));
        raw.KeySlot += desk.PressKeySlot;
        raw.MouseButton += desk.PressMouseButton;
        raw.Beat += desk.Beat;
        raw.Motion += desk.MoveMouse;
        desk.Play("idle", false, true);
        desk.EnableInput(true);
        long now = Environment.TickCount64;
        void Key(int code, bool press)
        {
            var packet = Packet(false, press ? (ushort)0 : (ushort)1);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(header + 6), (ushort)code);
            BeatOnly(packet, now);
        }
        void Buttons(ushort flags) => BeatOnly(Packet(true, flags), now);
        static ulong Mask(int code) => 1UL << DeskKeyMap.SlotOf(code);
        // V went down before the desk sprite subscribed, as it does on a form change.
        int first = DeskKeyMap.SlotOf('V');
        Check(raw.IsHeld(first), "initial switching press lost");
        desk.LatchKey(first, raw.IsHeld(first));
        desk.Tick(now += 41);
        Check(desk.Pose.HeldSlots == Mask('V'), "first switching press not drawn");
        BeatOnly(up, now);
        desk.Tick(now += 41);
        Check(!raw.IsHeld(first) && desk.Pose.HeldSlots == 0, "first switching press stuck");
        desk.LatchKey(first, false);
        desk.Tick(now += 41);
        Check(desk.Pose.HeldSlots == Mask('V'), "released switching tap missed");
        desk.Tick(now += 41);
        Check(desk.Pose.HeldSlots == 0, "released switching tap stuck");
        Key('W', true); Key('D', true); Key('W', true);
        Buttons(0x155); // all five mouse buttons in one packet
        BeatOnly(move, now);
        desk.Tick(now += 41);
        Check(taps == 5 && desk.Pose.HeldSlots == (Mask('W') | Mask('D')) &&
            desk.Pose.KeySlot == DeskKeyMap.SlotOf('D') && desk.Pose is { Left: 1, Right: 1, MouseButtons: 31,
            MouseX: > 0, MouseY: < 0 } && desk.Pose.Pad == default, "simultaneous inputs or autorepeat");
        Key('D', false); Buttons(0x28A); Buttons(0x400);
        desk.Tick(now += 1200);
        Check(desk.Pose.HeldSlots == Mask('W') && desk.Pose.KeySlot == DeskKeyMap.SlotOf('W') &&
            desk.Pose.MouseButtons == 4, "releasing another input lost an existing hold");
        desk.Tick(now += 41);
        Check(desk.Pose.MouseButtons == 4, "wheel released a held middle button");
        Key('W', false); Buttons(0x20);
        Key(0x11, true); Key(0x20, true); Key(0x20, false);
        Buttons(1); Buttons(2); Buttons(0x800);
        desk.Tick(now += 41);
        Check(desk.Pose.HeldSlots == (Mask(0x11) | Mask(0x20)) && desk.Pose.MouseButtons == 5,
            "fast space, click or wheel between frames was lost");
        desk.Tick(now += 41);
        Check(desk.Pose.HeldSlots == Mask(0x11) && desk.Pose is { MouseButtons: 0, MouseBtn: 0, Left: 0 },
            "tap persisted as hold");
        Key(0x11, false);
        desk.Tick(now += 41);
        Check(desk.Pose is { HeldSlots: 0, KeySlot: -1, Right: 0 }, "release left a highlighted key");
        Key('D', true); Buttons(4);
        desk.EnableInput(false);
        Check(desk.Pose is { HeldSlots: 0, MouseButtons: 0, MouseX: 0, MouseY: 0, KeySlot: -1, Left: 0, Right: 0 },
            "disable retained input");
        raw.SetRhythm(window, true, reset: true);
        desk.EnableInput(true);
        Key('D', true);
        desk.Tick(now += 41);
        Check(desk.Pose.HeldSlots == Mask('D') && desk.Pose.MouseButtons == 0, "skin change inherited a hold");
        desk.Play("idle", false, false);
        raw.SetRhythm(window, false);
        Check(mouse == IntPtr.Zero && keyboard == IntPtr.Zero, "disable left a registration");
        raw.SetRhythm(window, true);
        raw.Sync(window, 6, 0);
        raw.Dispose();
        Check(mouse == IntPtr.Zero && keyboard == IntPtr.Zero && !raw.MouseReady && !raw.KeyboardReady,
            "shutdown left a registration");

        CheckLibrary();
        var actions = new GameInputs();
        int presses = 0, releases = 0, beats = 0;
        void Edge(int index,bool down) { if (down) presses++; else releases++; }
        void Update(int mask) => actions.Update(mask,Edge,Edge,_=>beats++);
        Update(1 | 256 | 2048);
        Update(1 | 256);
        Check(presses == 2 && beats == 2 && actions.IsHeld(DeskKeyMap.SlotOf('W')), "game movement and mouse, no voice beat");
        Update(0);
        Check(releases == 2 && !actions.IsHeld(DeskKeyMap.SlotOf('W')), "game assistant releases on focus loss");
        Check(DeskActivity.Pose(0, 0, 0, 7849, -7849, 8689, -8689) == default, "stick dead zones");
        var both = DeskActivity.Pose(0, 30, 255, short.MinValue, short.MaxValue, short.MaxValue, short.MinValue);
        Check(both == new PadPose(-1, 1, 1, -1, 0, 1, false, true), "stick axes or trigger endpoints");
        Check(DeskActivity.Pose(0, 1, 30, 0, 0, 0, 0) == default, "trigger drift should not wake the pet");
        var partial = DeskActivity.Pose(0, 128, 0, 8400, 0, 8400, -20000);
        Check(partial is { LX: > 0 and < 1, LY: 0, RX: 0, RY: > -1 and < 0, LT: > .5 and < .51,
            RT: 0, Left: true, Right: false }, "sticks or triggers coupled");
        foreach (ushort button in new ushort[] { 1, 2, 4, 8, 0x40, 0x100 })
            Check(DeskActivity.Pose(button, 0, 0, 0, 0, 0, 0) == new PadPose(0, 0, 0, 0, 0, 0, true, false, button),
                "D-pad, L3 or LB light");
        foreach (ushort button in new ushort[] { 0x1000, 0x2000, 0x4000, 0x8000, 0x80, 0x200 })
            Check(DeskActivity.Pose(button, 0, 0, 0, 0, 0, 0) == new PadPose(0, 0, 0, 0, 0, 0, false, true, button),
                "ABXY, R3 or RB light");
        Check(DeskActivity.Pose(0x0c30, 0, 0, 0, 0, 0, 0) == default, "system buttons lit the pad");
        Check(DeskActivity.Pose(0x1312, 30, 255, short.MinValue, short.MaxValue, short.MaxValue, short.MinValue) ==
            (both with { Left = true, Buttons = 0x1302 }), "simultaneous lights changed analog controls");

        int polls = 0;
        PadPose state = default;
        var game = new DeskSprite(true, readPad: () => { polls++; return state; });
        game.Play("idle", false, true);
        Check(polls == 0, "pad polled without opt-in");
        game.EnableInput(true);
        game.PressKeySlot(1); game.PressMouseButton(1); game.MoveMouse(110, 90); game.Beat(false); game.Beat(true);
        game.Tick(Environment.TickCount64 + 41);
        Check(polls == 1 && game.Pose is { Game: true, HeldSlots: 0, MouseButtons: 0, KeySlot: -1, Left: 0,
            Right: 0, MouseX: 0, MouseY: 0, Turn: 0 }, "keyboard or mouse moved the pad");
        state = both;
        game.Tick(Environment.TickCount64 + 82);
        Check(polls == 2 && game.Pose.Pad == both && game.Pose.Right == 0 && game.Pose.Left == 1,
            "gamepad controls or hand orientation lost");
        game.EnableInput(false);
        game.Play("idle", false, false);
        Check(polls == 2 && game.Pose.Pad == default && game.Pose.Turn == 0, "pad polled or retained after disable");
    }

    static void CheckSlots()
    {
        ulong used = 0;
        void Unique(int code)
        {
            int slot = DeskKeyMap.SlotOf(code);
            Check((uint)slot < 64 && (used & (1UL << slot)) == 0, "missing or duplicate visual slot");
            used |= 1UL << slot;
        }
        foreach (char ch in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789") Unique(ch);
        foreach (int code in new[] { 0x10, 0x11, 0x12, 0x20, 0x0D, 0x09, 0x14, 0x1B, 0x5B, 0x5D, 0x25,
            0x26, 0x27, 0x28, 0xC0, 0xBD, 0xBB, 0xDB, 0xDD, 0xDC, 0xBF, 0xBA, 0xDE, 0xBC, 0xBE, 0x08 })
            Unique(code);
        static System.Windows.Point Center(int code) => DeskKeyMap.CapCenter(DeskKeyMap.SlotOf(code));
        Check(Center('A').X > Center('D').X && Center('W').Y < Center('2').Y &&
            Center('W').Y > Center('S').Y && Center(' ').Y < Center('Z').Y, "keyboard orientation");
        CheckAutoForm();
    }

    static void CheckLibrary()
    {
        const string json = """
        {"Applications":[
          {"Application":{"IsOpsSupported":true,"ImageFiles":["D:\\Games\\One.exe","D:\\Games\\Bin\\Client.exe"],"DetectedFiles":["D:\\Cleanup.exe"]}},
          {"Application":{"IsCreativeApplication":true,"IsOpsSupported":true,"ImageFiles":["C:\\Code.exe"]}},
          {"Application":{"IsManuallyAdded":true,"ImageFiles":["C:\\Sim.exe"]}},
          {"Application":{"IsFingerprintDetected":true,"ImageFiles":["C:\\Race.exe"]}},
          {"Application":{"IsOpsSupported":false,"ImageFiles":["C:\\Meeting.exe"]}}
        ]}
        """;
        using var stream = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var games = NvidiaGames.Read(stream);
        Check(games.Count == 4 && games.Matches(@"d:\games\BIN\client.exe","Client") &&
            games.Matches(null,"one") && games.Matches(null,"RACE") && games.Matches(null,"Sim"), "game paths and protected games");
        Check(!games.Matches(@"D:\elsewhere\Client.exe","Client") && !games.Matches(null,"Code") &&
            !games.Matches(null,"Meeting") && !games.Matches(null,"Cleanup"), "non-game or duplicate basename");
    }

    static void CheckAutoForm()
    {
        long now = Environment.TickCount64;
        var auto = new DeskSprite(true, readPad: () => default);
        auto.EnableInput(true);
        auto.Play("idle", false, true);
        var tap = DeskActivity.Pose(0x1000, 0, 0, 0, 0, 0, 0);
        auto.LatchPad(tap);
        auto.Tick(now += 41);
        Check(auto.Pose.Pad == tap, "between-frame pad tap lost");
        auto.Tick(now += 41);
        Check(auto.Pose.Pad == default, "tap became a sticky button");
        auto.LatchPad(tap);
        auto.EnableInput(false);
        Check(auto.Pose.Pad == default, "disabled pad retained tap");
        auto.Play("idle", false, false);
        Check(DeskActivity.AutoForm("hold", 100, 200) == "hold", "own menu holds form");
        Check(DeskActivity.AutoForm("normal", 200, 100) == "normal" &&
              DeskActivity.AutoForm("normal", 0, 300) == "normal", "desktop never follows input");
        Check(DeskActivity.AutoForm("game", 0, 0) == "desk", "game starts on keyboard");
        Check(DeskActivity.AutoForm("game", 100, 101) == "game", "pad takes over");
        Check(DeskActivity.AutoForm("game", 102, 101) == "desk", "key takes over immediately");
        Check(!DeskActivity.MouseIntent(105,101,8,2) && !DeskActivity.MouseIntent(600,101,1,1) &&
            DeskActivity.MouseIntent(600,101,3,-1), "ignore incidental motion");
        Check(DeskActivity.HasGamepadActivity(new PadPose(0.5, 0, 0, 0, 0, 0, false, false)), "pad stick activity");
        Check(!DeskActivity.HasGamepadActivity(default), "pad idle activity");
    }
}
