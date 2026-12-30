using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace Zhaoyue;

internal static class RawPacketChecks
{
    const int Back = 5, Forward = 6, V = 0x56;
    static readonly int Header = 8 + 2 * IntPtr.Size;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Raw input: " + message);
    }

    static byte[] Packet(uint type, int length)
    {
        var packet = new byte[Header + length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, type);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
        return packet;
    }

    internal static void Run()
    {
        static void Expect(byte[] packet, int mouse, int key, bool down)
        {
            Check(TalkRawInput.Decode(packet, mouse, V, out int vk, out bool pressed) &&
                vk == key && pressed == down, $"wrong transition for VK {key} down={down}");
        }

        static bool Ignored(ReadOnlySpan<byte> packet, int mouse = Forward, int key = V) =>
            !TalkRawInput.Decode(packet, mouse, key, out _, out _);

        var pointer = Packet(0, 24);
        foreach (int button in new[] { Back, Forward })
        {
            int other = button == Back ? Forward : Back;
            foreach (bool press in new[] { true, false })
            {
                int flag = button == Back ? 0x40 : 0x100;
                BinaryPrimitives.WriteUInt16LittleEndian(pointer.AsSpan(Header + 4), (ushort)(press ? flag : flag << 1));
                Expect(pointer, button, button, press);
                Check(Ignored(pointer, other) && Ignored(pointer, 0), "unbound side button triggered");
            }
        }
        for (int i = 0; i < pointer.Length; i++)
            Check(Ignored(pointer.AsSpan(0, i)), "truncated mouse packet accepted");
        BinaryPrimitives.WriteUInt16LittleEndian(pointer.AsSpan(Header + 4), 0x401);
        Check(Ignored(pointer), "wheel or left click triggered");
        BinaryPrimitives.WriteUInt16LittleEndian(pointer.AsSpan(Header + 4), 0x300);
        Expect(pointer, Forward, Forward, false);
        BinaryPrimitives.WriteUInt32LittleEndian(pointer.AsSpan(4), (uint)(Header + 4));
        Check(Ignored(pointer), "button beyond declared size was read");
        BinaryPrimitives.WriteUInt32LittleEndian(pointer.AsSpan(4), uint.MaxValue);
        Check(Ignored(pointer), "oversized declaration accepted");

        var keyboard = Packet(1, 16);
        keyboard[Header] = 0x2f;
        keyboard[Header + 6] = V;
        Expect(keyboard, Forward, V, true);
        keyboard[Header + 2] = 3; // RI_KEY_E0 | RI_KEY_BREAK
        Expect(keyboard, Forward, V, false);
        Check(Ignored(keyboard, key: 0) && Ignored(keyboard, key: 0x5a), "unbound keyboard event triggered");
        for (int i = 0; i < keyboard.Length; i++)
            Check(Ignored(keyboard.AsSpan(0, i)), "truncated keyboard packet accepted");
        keyboard[Header] = 0xff;
        Check(Ignored(keyboard), "keyboard overrun triggered");
        keyboard[Header] = 0x2f;
        keyboard[0] = 2;
        Check(Ignored(keyboard), "unrelated HID packet triggered");
    }

    [DllImport("user32")] static extern short GetAsyncKeyState(int key);

    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint id);

    // Only aggregate activity counts while the specified game is focused.
    internal static async Task ProbeGame(int pid)
    {
        var games = NvidiaGames.Current(Environment.TickCount64);
        string kind = DeskActivity.ProcessKind(pid, games);
        Console.WriteLine($"NVIDIA images={games.Count} matched={kind}");
        Check(kind == "game", "unrecognized game");
        bool Focused() { GetWindowThreadProcessId(GetForegroundWindow(),out uint active); return active == pid; }
        using var window = new HwndSource(new HwndSourceParameters("Zhaoyue.GameInputCheck")
            { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        using var owner = new TalkRawInput();
        owner.SetRhythm(window.Handle,true);
        owner.Sync(window.Handle,Back,0);
        Check(owner.MouseReady,"mouse registration");
        int taps=0, moves=0, clicks=0, downs=0, ups=0, high=0, ticks=0;
        owner.Beat += mouse => { if (mouse) clicks++; else taps++; };
        owner.Motion += (_,_) => moves++;
        IntPtr Receive(IntPtr hwnd,int message,IntPtr w,IntPtr lp,ref bool handled)
        {
            if (message == 0xff && Focused() && owner.TryRead(lp,out int vk,out bool down) && vk == Back)
            {
                if (down) downs++; else ups++;
            }
            return IntPtr.Zero;
        }
        window.AddHook(Receive);
        long end = Environment.TickCount64 + 120000;
        while (Environment.TickCount64 < end)
        {
            if (Focused())
            {
                if (GetAsyncKeyState(Back) < 0) high++;
                ticks++;
            }
            else if (ticks >= 300) break;
            if (ticks >= 1250) break;
            await Task.Delay(20);
        }
        window.RemoveHook(Receive);
        Console.WriteLine($"focused polls={ticks} mouseMotion={moves} mouseClicks={clicks} keyBeats={taps} side4={downs}/{ups} sidePollHigh={high}");
    }

    // Explicit, time-limited diagnostic for comparing the two side buttons.
    // No keyboard, microphone, desktop capture, files or network.
    internal static async Task ProbeButtons()
    {
        using var window = new HwndSource(new HwndSourceParameters("Zhaoyue.SideButtons")
        {
            ParentWindow = new IntPtr(-3), WindowStyle = 0
        });
        using var owner = new TalkRawInput();
        owner.Sync(window.Handle, Forward, 0);
        Check(owner.MouseReady && !owner.KeyboardReady, "cannot read side buttons");
        int[] downs = new int[7], ups = new int[7], high = new int[7];
        long[] start = new long[7], held = new long[7];
        IntPtr OnInput(IntPtr hwnd, int msg, IntPtr w, IntPtr lp, ref bool handled)
        {
            if (msg != 0xff) return IntPtr.Zero;
            if (!owner.TryRead(lp, out int vk, out bool down))
            {
                // Same mouse subscription and HWND, only the parsed button changes.
                owner.Sync(hwnd, Back, 0);
                bool back = owner.TryRead(lp, out vk, out down);
                owner.Sync(hwnd, Forward, 0);
                if (!back) return IntPtr.Zero;
            }
            if (down) { downs[vk]++; start[vk] = Environment.TickCount64; }
            else
            {
                ups[vk]++;
                if (start[vk] != 0) held[vk] = Math.Max(held[vk], Environment.TickCount64 - start[vk]);
                start[vk] = 0;
            }
            return IntPtr.Zero;
        }
        window.AddHook(OnInput);
        Console.WriteLine("Listening for side buttons only.");
        long end = Environment.TickCount64 + 60_000;
        while (Environment.TickCount64 < end)
        {
            for (int k = Back; k <= Forward; k++)
                if ((GetAsyncKeyState(k) & 0x8000) != 0) high[k]++;
            if (held[Forward] >= 1800 || held[Back] >= 1800) break;
            await Task.Delay(24);
        }
        window.RemoveHook(OnInput);
        for (int k = Back; k <= Forward; k++)
            Console.WriteLine($"Side {k-1}: downs={downs[k]} ups={ups[k]} held_ms={held[k]} polls_high={high[k]}");
    }

    // Explicit registration smoke test only. No visible window, input hook or message pump.
    internal static void Registration()
    {
        using var window = new HwndSource(new HwndSourceParameters("Zhaoyue.RawInputChecks")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            WindowStyle = 0
        });
        using var probe = new TalkRawInput();
        using (var owner = new TalkRawInput())
        {
            owner.Sync(window.Handle, Forward, V);
            owner.Sync(window.Handle, Forward, V);
            Check(owner.MouseReady && owner.KeyboardReady, "registration or repeated sync failed");
            probe.Sync(window.Handle, Back, V);
            Check(!probe.MouseReady && !probe.KeyboardReady, "second subscriber displaced active bindings");
            owner.Sync(window.Handle, 0, V);
            probe.Sync(window.Handle, Back, V);
            Check(!owner.MouseReady && owner.KeyboardReady && probe.MouseReady && !probe.KeyboardReady,
                "independent mouse release failed");
            probe.Sync(window.Handle, 0, 0);
            owner.Sync(window.Handle, Forward, 0);
            owner.SetRhythm(window.Handle, true);
            probe.Sync(window.Handle, Back, V);
            Check(owner.MouseReady && !probe.MouseReady && !probe.KeyboardReady,
                "animation did not subscribe to both devices alongside side-button talk");
            owner.SetRhythm(IntPtr.Zero, false);
            probe.Sync(window.Handle, Back, V);
            Check(owner.MouseReady && !probe.MouseReady && probe.KeyboardReady,
                "controller switch retained animation keyboard input or released push-to-talk");
            probe.Sync(window.Handle, 0, 0);
            owner.Sync(window.Handle, Forward, V);
            Check(owner.MouseReady && owner.KeyboardReady, "registration after release failed");
        }
        probe.Sync(window.Handle, Forward, V);
        Check(probe.MouseReady && probe.KeyboardReady, "dispose left a registration behind");
        probe.Sync(window.Handle, 0, 0);
        Check(!probe.MouseReady && !probe.KeyboardReady, "disable did not release both devices");
    }
}
