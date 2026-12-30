using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;
using Rectangle = System.Drawing.Rectangle;

namespace Zhaoyue;

sealed partial class CompanionPanel
{
    readonly WrapPanel displays = new() { Margin = new Thickness(0, 0, 0, 8) };
    readonly StackPanel pickSettings = new();
    readonly StackPanel windowList = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    readonly StackPanel windowItems = new();
    readonly Button changeSource;
    readonly Button cancelSwitch = new() { Content = "返回原画面", Margin = new Thickness(0, 10, 0, 0), MinHeight = 32 };
    Screen? selectedScreen;
    RegionPicker? picker;
    bool switching, resumeAfterSwitch, closing, previewExcluded;
    internal string SourceLabel => target;
    internal event Action<string>? CollapsedNotice;

    void BuildSources()
    {
        pick.Children.Add(displays);
        RefreshDisplays();
        var choices = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 0) };
        choices.Children.Add(SourceButton("共享整屏", "\uE7F4", "包含通知", () => BeginDisplay(false), true));
        choices.Children.Add(SourceButton("框选区域", "\uE7A8", "拖出范围", () => BeginDisplay(true)));
        choices.Children.Add(SourceButton("单个窗口", "\uE737", "仅所选窗口", () =>
        {
            if (windowList.IsVisible) windowList.Visibility = Visibility.Collapsed;
            else RefreshWindows();
        }));
        pick.Children.Add(choices);
        var header = new DockPanel();
        var refresh = ButtonFor("刷新", RefreshWindows, compact: true);
        PetTheme.StyleButton(refresh, subtle: true);
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        header.Children.Add(new TextBlock { Text = "点一个窗口开始共享", Foreground = PetTheme.Muted, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center });
        windowList.Children.Add(header);
        windowList.Children.Add(new ScrollViewer { Content = windowItems, MaxHeight = 215,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        pick.Children.Add(windowList);
        PetTheme.StyleButton(cancelSwitch);
        cancelSwitch.Click += (_, _) => CancelSwitch();
        pick.Children.Add(cancelSwitch);
    }

    static string ScreenName(Screen screen)
    {
        if (screen.Primary) return "主屏";
        if (Screen.AllScreens.Length == 2) return "副屏";
        string number = new(screen.DeviceName.Where(char.IsDigit).ToArray());
        return "屏幕 " + number;
    }

    void RefreshDisplays()
    {
        var screens = Screen.AllScreens.OrderByDescending(s => s.Primary).ToArray();
        selectedScreen = screens.FirstOrDefault(s => s.DeviceName == selectedScreen?.DeviceName) ?? screens.FirstOrDefault();
        displays.Children.Clear();
        foreach (var screen in screens)
        {
            bool selected = screen == selectedScreen;
            var size = screen.Bounds.Size;
            string caption = $"{ScreenName(screen)}   {size.Width} × {size.Height}";
            var button = ButtonFor(caption, () => { selectedScreen = screen; RefreshDisplays(); }, compact: true);
            PetTheme.StyleButton(button, subtle: !selected);
            button.Content = (selected ? "✓  " : "") + caption;
            button.FontSize = 12;
            button.Margin = new Thickness(0, 0, 4, 2);
            button.ToolTip = "整屏共享和框选使用这块屏幕";
            displays.Children.Add(button);
        }
    }

    void RefreshWindows()
    {
        windowItems.Children.Clear();
        windowList.Visibility = Visibility.Visible;
        foreach (var window in ShareWindow.Enumerate())
        {
            var row = ButtonFor(window.Title, () => Choose(window, null, window.Title, false), compact: true);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Content = new TextBlock { Text = window.Title, TextTrimming = TextTrimming.CharacterEllipsis };
            row.ToolTip = window.Title;
            row.Margin = new Thickness(0, 2, 4, 2);
            windowItems.Children.Add(row);
        }
        if (windowItems.Children.Count == 0)
            windowItems.Children.Add(new TextBlock { Text = "没有可用窗口，先还原窗口再刷新。", Foreground = PetTheme.Muted });
    }

    internal void QuickShare(Screen screen, bool region)
    {
        if (session.Active || pendingBrowser != null || pendingEdge != null || picker != null)
        {
            RestoreFromPet();
            return;
        }
        new WindowInteropHelper(this).EnsureHandle();
        selectedScreen = screen;
        RefreshDisplays();
        if (!registered) { RestoreFromPet(); return; }
        BeginDisplay(region, quick: true);
    }

    void BeginDisplay(bool region, bool quick = false)
    {
        if (!registered || closing || picker != null || selectedScreen is not { } screen) return;
        if (!Screen.AllScreens.Any(s => s.DeviceName == screen.DeviceName && s.Bounds == screen.Bounds))
        {
            RestoreFromPet();
            RefreshDisplays();
            RenderState("显示器已变化，请重新选择。");
            return;
        }
        Rectangle? area = null;
        if (region)
        {
            bool wasVisible = IsVisible;
            object? original = session.SessionKey;
            if (wasVisible) Hide();
            var overlay = picker = new RegionPicker(screen.Bounds);
            try { overlay.ShowDialog(); }
            finally { picker = null; }
            if (closing) return;
            if (wasVisible) Show();
            if (original != session.SessionKey) return;
            area = overlay.Selection;
            if (area == null) return;
        }
        string label = ScreenName(screen) + (area == null ? "" : "选区");
        Choose(null, new LocalScreenCapture(screen, area), label, quick);
    }

    internal async void Choose(ShareWindow? window, IWindowCapture? screen, string label, bool quick)
    {
        if (!registered || closing || session.Active != switching)
        {
            screen?.Dispose();
            return;
        }
        if (window is { Available: false })
        {
            RenderState("窗口已不可用，请重新选择。");
            RefreshWindows();
            return;
        }
        if (switching)
        {
            if (!session.SwitchSource(window, screen, resumeAfterSwitch))
            {
                RenderState("目前无法切换，请重新选择。");
                return;
            }
            switching = false;
            target = label;
            ExcludePreview(screen != null);
            RenderState("");
            return;
        }

        target = label;
        ExcludePreview(screen != null);
        output.Document = MarkdownFlow.CreateDocument();
        replyCard.Visibility = Visibility.Collapsed;
        string? text = quick || string.IsNullOrWhiteSpace(goal.Text) ? null : goal.Text.Trim();
        var starting = window != null ? session.Start(window, text, SelectedMinutes, SelectedChattiness)
            : session.Start(screen!, text, SelectedMinutes, SelectedChattiness, shareScreen: true);
        if (quick && session.Active) CollapseToPet();
        object? grant = session.SessionKey;
        await starting;
        if (text != null && session.Active && grant == session.SessionKey && goal.Text.Trim() == text) goal.Clear();
    }

    void StartSwitch()
    {
        if (!session.Ready || switching) return;
        switching = true;
        resumeAfterSwitch = !session.PrivacyPaused;
        session.SetPrivacyPaused(true);
        windowList.Visibility = Visibility.Collapsed;
        RefreshDisplays();
        RenderState("");
    }

    void CancelSwitch()
    {
        if (!switching) return;
        switching = false;
        if (resumeAfterSwitch) session.SetPrivacyPaused(false);
        RenderState("");
    }

    // Keep our live preview out of its own capture where the compositor supports it.
    void ExcludePreview(bool exclude)
    {
        if (handle == IntPtr.Zero || exclude == previewExcluded) return;
        if (SetWindowDisplayAffinity(handle, exclude ? 0x11u : 0u)) previewExcluded = exclude;
    }

    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
