using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

internal sealed record HotkeyOptions(
    string Chat = "Ctrl+Alt+Z", string Hide = "Ctrl+Alt+H", string Talk = "Ctrl+Alt+V",
    bool ChatEnabled = false, bool HideEnabled = false, bool TalkEnabled = false,
    int TalkMouseButton = 0)
{
    internal bool HasDuplicates =>
        (ChatEnabled && HideEnabled && Chat == Hide) || (ChatEnabled && TalkEnabled && Chat == Talk) ||
        (HideEnabled && TalkEnabled && Hide == Talk);
}

internal sealed class PetHotkeys(Func<int, uint, uint, bool> register, Action<int> release)
{
    internal static readonly Dictionary<string, uint> Modifiers = new()
    {
        ["Ctrl+Alt"] = 3, ["Ctrl+Shift"] = 6, ["Alt+Shift"] = 5, ["Ctrl+Alt+Shift"] = 7,
        ["Ctrl"] = 2, ["Alt"] = 1
    };
    internal static readonly Dictionary<string, uint> Keys = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
        .ToDictionary(c => c.ToString(), c => (uint)c);

    static PetHotkeys()
    {
        for (uint i = 1; i <= 24; i++)
            if (i != 12) Keys.Add($"F{i}", 0x70 + i - 1);
    }

    internal static bool Parse(string? chord, out string modifier, out string key)
    {
        int split = chord?.LastIndexOf('+') ?? -1;
        modifier = split > 0 ? chord![..split] : "";
        key = split > 0 ? chord![(split + 1)..] : "";
        return Modifiers.ContainsKey(modifier) && Keys.ContainsKey(key);
    }

    internal sealed class Slot(int id, string label)
    {
        string? requested;
        uint modifiers;
        internal uint ModifierMask => modifiers;
        internal string? Active { get; private set; }
        internal uint VirtualKey { get; private set; }
        internal string? Conflict => Active == null && requested != null ? $"{label} {requested}" : null;

        // Drop all old bindings first so two actions can exchange shortcuts in one save.
        internal bool Prepare(string? next, bool retry, Action<int> unregister)
        {
            if (next == requested && !(retry && Conflict != null)) return false;
            if (Active != null) unregister(id);
            Active = null;
            requested = next;
            return true;
        }

        internal void Register(Func<int, uint, uint, bool> tryRegister)
        {
            if (!Parse(requested, out var modifier, out var key)) return;
            modifiers = Modifiers[modifier];
            VirtualKey = Keys[key];
            if (tryRegister(id, modifiers | 0x4000, VirtualKey)) Active = requested; // MOD_NOREPEAT
        }

        // Ignore queued WM_HOTKEY messages from before a change or a privacy pause.
        internal bool Matches(IntPtr wParam, IntPtr lParam) => Active != null && wParam == id &&
            (lParam.ToInt64() & 15) == modifiers && ((lParam.ToInt64() >> 16) & 0xffff) == VirtualKey;
    }

    internal readonly Slot Chat = new(11, "聊天"), Hide = new(12, "显示 / 隐藏"), Talk = new(13, "按住说话");
    internal string Conflicts => string.Join("、", new[] { Chat.Conflict, Hide.Conflict, Talk.Conflict }.Where(s => s != null));

    internal bool Sync(HotkeyOptions? options, bool canTalk, bool retry = false)
    {
        bool chat = Chat.Prepare(options?.ChatEnabled == true ? options.Chat : null, retry, release);
        bool hide = Hide.Prepare(options?.HideEnabled == true ? options.Hide : null, retry, release);
        bool talk = Talk.Prepare(canTalk && options?.TalkEnabled == true ? options.Talk : null, retry, release);
        if (chat) Chat.Register(register);
        if (hide) Hide.Register(register);
        if (talk) Talk.Register(register);
        return chat || hide || talk;
    }
}

sealed partial class Desktop
{
    readonly PetHotkeys? hotkeys;
    readonly Forms.ToolStripMenuItem trayChat = new("聊天"), trayHide = new("显示 / 隐藏");
    Window? hotkeySettings;
    System.Windows.Threading.DispatcherTimer? hotkeyRetry;
    Action? refreshHotkeyStatus;

    void SyncHotkeys(bool retry = false)
    {
        if (hotkeys == null) return;
        string previous = hotkeys.Conflicts;
        var settings = quitting ? null : preferences.GlobalHotkeys;
        var session = TalkSession;
        bool changed = hotkeys.Sync(settings, session != null, retry);
        bool talkChanged = talkInput.Sync(hotkeys.Talk, settings?.TalkMouseButton ?? 0, session?.SessionKey);
        if (talk is { } turn && (talkChanged || !OwnsTalk(turn)))
        {
            CancelTalk();
            ClearCaption();
        }
        SyncLocalInput();
        if (talkChanged) SyncTalkTimer();
        if ((!changed && !talkChanged) || quitting) return;
        trayChat.ShortcutKeyDisplayString = hotkeys.Chat.Active ?? "";
        trayHide.ShortcutKeyDisplayString = hotkeys.Hide.Active ?? "";
        companionPanel?.SetTalkShortcut(talkInput.Shortcut, hotkeys.Talk.Conflict != null);
        string conflicts = hotkeys.Conflicts;
        if (conflicts.Length == 0) hotkeyRetry?.Stop();
        else
        {
            if (hotkeyRetry == null)
            {
                hotkeyRetry = new() { Interval = TimeSpan.FromSeconds(8) };
                hotkeyRetry.Tick += (_, _) => SyncHotkeys(retry: true);
            }
            hotkeyRetry.Start();
        }
        refreshHotkeyStatus?.Invoke();
        tray.Text = conflicts.Length == 0 ? "昭玥" : "昭玥 · 快捷键冲突，右键查看设置";
        if (conflicts.Length > 0 && previous != conflicts)
            ShowNotice($"{conflicts} 已被占用或不可用。释放后自动重试，也可在「全局快捷键」中更换组合。");
    }

    void ShowHotkeySettings()
    {
        if (hotkeys == null || quitting) return;
        if (hotkeySettings != null) { hotkeySettings.Activate(); return; }
        var options = preferences.GlobalHotkeys ?? new();
        var defaults = new HotkeyOptions();
        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Width = 368 };
        var window = hotkeySettings = new Window
        {
            Title = "昭玥 · 全局快捷键", Content = body, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, SizeToContent = SizeToContent.WidthAndHeight,
            Background = Brushes.White, Foreground = PetTheme.Ink, UseLayoutRounding = true,
            ResizeMode = ResizeMode.NoResize, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 13
        };

        static TextBlock Heading(string text) => new()
        {
            Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center
        };

        (CheckBox Enabled, Func<string> Value) Row(string name, bool enabled, string chord, string fallback)
        {
            if (!PetHotkeys.Parse(chord, out var modifier, out var key))
                PetHotkeys.Parse(fallback, out modifier, out key);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            var toggle = new CheckBox { Content = name, IsChecked = enabled, Width = 138, VerticalAlignment = VerticalAlignment.Center };
            var mods = new ComboBox { ItemsSource = PetHotkeys.Modifiers.Keys, SelectedItem = modifier, Width = 140, Padding = new Thickness(6, 4, 6, 4) };
            var main = new ComboBox { ItemsSource = PetHotkeys.Keys.Keys, SelectedItem = key, Width = 68, Padding = mods.Padding };
            foreach (var box in new[] { mods, main })
                box.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = toggle });
            row.Children.Add(toggle);
            row.Children.Add(mods);
            row.Children.Add(new TextBlock { Text = "+", Width = 22, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(main);
            body.Children.Add(row);
            return (toggle, () => $"{mods.SelectedItem}+{main.SelectedItem}");
        }

        body.Children.Add(Heading("全局键盘快捷键"));
        var chat = Row("聊天", options.ChatEnabled, options.Chat, defaults.Chat);
        var hide = Row("显示 / 隐藏", options.HideEnabled, options.Hide, defaults.Hide);
        body.Children.Add(new Border { Height = 1, Background = PetTheme.Line, Margin = new Thickness(0, 12, 0, 14) });
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var state = new TextBlock { FontSize = 12 };
        var badge = new Border { Child = state, Background = PetTheme.Tint, Padding = new Thickness(9, 3, 9, 3), CornerRadius = new CornerRadius(10) };
        DockPanel.SetDock(badge, Dock.Right);
        heading.Children.Add(badge);
        heading.Children.Add(Heading("按住说话 · "+MicName));
        body.Children.Add(heading);
        var voice = Row("键盘组合", options.TalkEnabled, options.Talk, defaults.Talk);
        var mouse = new ComboBox
        {
            ItemsSource = new Dictionary<int, string> { [0] = "关闭", [4] = "侧键 4（通常是后退）", [5] = "侧键 5（通常是前进）" },
            DisplayMemberPath = "Value", SelectedValuePath = "Key",
            SelectedValue = options.TalkMouseButton is 4 or 5 ? options.TalkMouseButton : 0,
            Padding = new Thickness(6, 4, 6, 4)
        };
        var mouseRow = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        mouseRow.Children.Add(new Label { Content = "鼠标侧键", Target = mouse, Width = 138, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
        mouseRow.Children.Add(mouse);
        body.Children.Add(mouseRow);
        body.Children.Add(new TextBlock
        {
            Text = backend.IsLite ? "仅在共享时生效。按住使用本机麦克风，松开发送，短于 250 毫秒取消，最长 30 秒。预热和转写方式在 Lite → 语音里设置。侧键原有操作仍会响应。" : "空闲时可唤醒房间，录音和播放时暂停唤醒。按住用房间麦录音，包含按下前约 300 毫秒的声音。松开发送，最长 30 秒，短于 250 毫秒取消。键盘和侧键可同时启用，侧键原有操作仍会响应。",
            TextWrapping = TextWrapping.Wrap, Foreground = PetTheme.Muted, LineHeight = 20, Margin = new Thickness(0, 4, 0, 0)
        });
        var conflicts = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        body.Children.Add(conflicts);
        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
        body.Children.Add(error);
        void RefreshStatus()
        {
            bool ready = TalkSession != null;
            state.Text = ready ? "正在共享" : companionPanel?.Session.Active == true ? "画面不可用" : "等待共享";
            state.Foreground = ready ? PetTheme.Accent : PetTheme.Muted;
            string unavailable = hotkeys.Conflicts;
            conflicts.Text = unavailable.Length == 0 ? "" : $"{unavailable} 已被占用或不可用。每 8 秒自动重试，也可更换组合。";
            conflicts.Visibility = unavailable.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        refreshHotkeyStatus = RefreshStatus;
        window.Activated += (_, _) => RefreshStatus();
        window.Closed += (_, _) =>
        {
            refreshHotkeyStatus = null;
            hotkeySettings = null;
        };
        RefreshStatus();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var close = Action("关闭", window.Close);
        close.IsCancel = true;
        PetTheme.StyleButton(close, subtle: true);
        var save = Action("保存", () =>
        {
            var proposed = new HotkeyOptions(chat.Value(), hide.Value(), voice.Value(),
                chat.Enabled.IsChecked == true, hide.Enabled.IsChecked == true, voice.Enabled.IsChecked == true,
                TalkMouseButton: mouse.SelectedValue is int side ? side : 0);
            if (proposed.HasDuplicates) { error.Text = "启用的快捷键不能重复，请选择不同的组合。"; return; }
            if (!SavePreferences(preferences with { GlobalHotkeys = proposed })) { error.Text = "无法保存设置。"; return; }
            SyncHotkeys(retry: true);
            error.Text = "";
            RefreshStatus();
            if (hotkeys.Conflicts.Length == 0) window.Close();
        });
        save.IsDefault = true;
        save.MinWidth = 78;
        PetTheme.StyleButton(save, primary: true);
        actions.Children.Add(close);
        actions.Children.Add(save);
        body.Children.Add(actions);
        window.Show();
    }
}
