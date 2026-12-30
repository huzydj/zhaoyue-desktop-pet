using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

readonly record struct LocalTelemetry(
    bool Typing,
    int IdleSec,
    bool SharedFg,
    bool Fullscreen,
    bool TitleSensitive,
    string? AuthorizedTitle);

static class CompanionTelemetry
{
    static readonly Regex SensitivePattern = new(
        @"密码管理器|密码保险库|1Password|Bitwarden|KeePass|LastPass|Authenticator|Password Manager",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // GetLastInputInfo also advances on mouse movement. Only this app's input
    // notifications can make typing true. No system-wide key hook or key data.
    internal static bool RecentlyTyping(long now, long lastTypingTick) =>
        lastTypingTick > 0 && now - lastTypingTick is >= 0 and < 2000;

    internal static LocalTelemetry Sample(ShareWindow? target, bool shareScreen, bool panelTyping)
    {
        int idleSec = GetIdleMilliseconds() / 1000;
        IntPtr fg = GetForegroundWindow();
        string fgTitle = ReadWindowTitle(fg);
        bool titleSensitive = IsSensitiveTitle(fgTitle);
        bool fullscreen = IsFullscreenWindow(fg);

        if (target is not null)
        {
            bool sharedFg = fg == target.Handle;
            // The title can change after the user selected this window.
            string title = sharedFg ? fgTitle : ReadWindowTitle(target.Handle);
            bool sensitive = titleSensitive || IsSensitiveTitle(title);
            return new LocalTelemetry(
                panelTyping,
                idleSec,
                sharedFg,
                fullscreen,
                sensitive,
                sensitive || title.Length == 0 ? null : title);
        }

        // The captured monitor or region need not contain the active window. Keep the title local.
        return new LocalTelemetry(
            panelTyping,
            idleSec,
            SharedFg: true,
            fullscreen,
            titleSensitive,
            AuthorizedTitle: null);
    }

    internal static bool IsSensitiveTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && SensitivePattern.IsMatch(title);

    internal static int GetIdleMilliseconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        uint elapsed = unchecked((uint)Environment.TickCount - info.dwTime);
        return elapsed > int.MaxValue ? int.MaxValue : (int)elapsed;
    }

    static string ReadWindowTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        var sb = new StringBuilder(512);
        int n = GetWindowText(hwnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString(0, n).Trim() : "";
    }

    static bool IsFullscreenWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow()) return false;
        if (!GetWindowRect(hwnd, out var rect)) return false;
        var screen = Forms.Screen.FromHandle(hwnd).Bounds;
        return rect.Left <= screen.Left && rect.Top <= screen.Top &&
               rect.Right >= screen.Right && rect.Bottom >= screen.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr GetShellWindow();
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int limit);
}
