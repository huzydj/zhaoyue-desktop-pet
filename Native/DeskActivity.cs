using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zhaoyue;

// Player's perspective. Stick X points right, Y points up; triggers range from 0 to 1.
internal readonly record struct PadPose(double LX, double LY, double RX, double RY,
    double LT, double RT, bool Left, bool Right, ushort Buttons = 0);

// Sampled on the desktop dispatcher only while opted in.
internal static class DeskActivity
{
    static uint cachedPid;
    internal static uint GamePid => Foreground() == "game" ? cachedPid : 0;
    static string cachedKind = "normal";
    static long refreshAt;

    internal static string Foreground()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow()) return "normal";
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == Environment.ProcessId) return "hold";
        if (pid == 0) return "normal";
        long now = Environment.TickCount64;
        if (pid == cachedPid && now < refreshAt) return cachedKind;
        cachedPid = pid;
        refreshAt = now + 3000;
        return cachedKind = ProcessKind((int)pid, NvidiaGames.Current(now));
    }

    internal static string ProcessKind(int pid, NvidiaGames library)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            string? path = null;
            try { path = process.MainModule?.FileName; }
            catch (Win32Exception) { } // Some protected games expose only their process name.
            return library.Matches(path, process.ProcessName) ? "game" : "normal";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return "normal";
        }
    }

    internal static bool HasGamepadActivity(PadPose pad) =>
        pad.Left || pad.Right || pad.Buttons != 0 ||
        Math.Abs(pad.LX) > 0.15 || Math.Abs(pad.LY) > 0.15 ||
        Math.Abs(pad.RX) > 0.15 || Math.Abs(pad.RY) > 0.15 ||
        pad.LT > 0.10 || pad.RT > 0.10;

    // A game stays on its last device during cutscenes. Never promote a desktop app.
    internal static string AutoForm(string foreground, long lastKeyMs, long lastPadMs) => foreground switch
    {
        "hold" => "hold",
        "game" => lastPadMs > lastKeyMs ? "game" : "desk",
        _ => "normal"
    };

    internal static bool MouseIntent(long now, long lastPad, int dx, int dy) =>
        now - lastPad >= 180 && Math.Abs((long)dx) + Math.Abs((long)dy) >= 3;

    static uint slot;
    static long nextPoll;
    internal static bool WaitingForPad => Environment.TickCount64 < nextPoll;

    internal static PadPose Gamepad()
    {
        long now = Environment.TickCount64;
        if (now < nextPoll) return default;
        try
        {
            if (XInputGetState(slot, out var state) == 0)
                return Pose(state.Buttons, state.LeftTrigger, state.RightTrigger,
                    state.LeftX, state.LeftY, state.RightX, state.RightY);
            // Stagger disconnected slots. A pad connected later is found within two seconds.
            slot = (slot + 1) % 4;
            nextPoll = now + 500;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            nextPoll = long.MaxValue;
        }
        return default;
    }

    internal static PadPose Pose(ushort buttons, byte left, byte right, short lx, short ly, short rx, short ry)
    {
        static double Axis(short raw, int deadZone) => Math.Sign(raw) *
            Math.Clamp((Math.Abs((int)raw) - deadZone) / (double)(short.MaxValue - deadZone), 0, 1);
        // Retain XInput positions for the LEDs: D-pad/L3/LB and ABXY/R3/RB.
        const ushort leftButtons = 0x014f, rightButtons = 0xf280;
        return new(Axis(lx, 7849), Axis(ly, 7849), Axis(rx, 8689), Axis(ry, 8689),
            left > 30 ? left / 255d : 0, right > 30 ? right / 255d : 0,
            left > 30 || (buttons & leftButtons) != 0, right > 30 || (buttons & rightButtons) != 0,
            (ushort)(buttons & (leftButtons | rightButtons)));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PadState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint index, out PadState state);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr GetShellWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
