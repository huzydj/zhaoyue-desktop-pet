using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

sealed partial class CompanionPanel : Window
{
    sealed record DurationOption(string Label, int Minutes) { public override string ToString() => Label; }
    sealed record ChattinessOption(string Label, string Value) { public override string ToString() => Label; }

    static readonly Brush Ink = PetTheme.Ink, Accent = PetTheme.Accent, Outline = PetTheme.Line, Tint = PetTheme.Tint;
    const double CompactWidth = 420;
    readonly TextBlock heading = new() { FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Ink };
    readonly TextBlock visionStatus = new() { FontSize = 11, Foreground = Accent,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 3, 0, 0) };
    readonly TextBlock subheading = new() { FontSize = 12, Foreground = PetTheme.Muted, Margin = new Thickness(0, 3, 0, 0),
        TextWrapping = TextWrapping.Wrap };
    readonly TextBlock pointerHint = new() { FontSize = 12, Foreground = PetTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly Button unmark;
    readonly StackPanel chatFooter = new();
    readonly TextBlock hotkeyHint = new() { FontSize = 12, Foreground = PetTheme.Muted, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 9, 0, 0) };
    string talkHint;
    string micHint = "本机麦";
    internal void SetMicHint(string hint)
    {
        if (hint==micHint) return;
        micHint=hint;
        UpdatePauseButton();
    }
    readonly TextBlock settingsLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    bool marked;

    readonly Backend backend;
    readonly CompanionSession session;
    readonly TextBox goal = new() { MaxLength = 240 };
    readonly ComboBox duration = new()
    {
        ItemsSource = new[]
        {
            new DurationOption("最长 4 小时", 0),
            new DurationOption("15 分钟", 15),
            new DurationOption("30 分钟", 30),
            new DurationOption("60 分钟", 60),
            new DurationOption("120 分钟", 120)
        },
        SelectedIndex = 0,
        Width = 106
    };
    readonly ComboBox chattiness = new()
    {
        ItemsSource = new[]
        {
            new ChattinessOption("安静", "quiet"),
            new ChattinessOption("正常", "normal"),
            new ChattinessOption("健谈", "chatty")
        },
        SelectedIndex = 1,
        Width = 72
    };
    readonly TextBox question = new()
    {
        MaxLength = 4000,
        TextWrapping = TextWrapping.Wrap,
        MaxHeight = 84,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Ink };
    readonly RichTextBox output = new()
    {
        IsReadOnly = true,
        IsDocumentEnabled = true,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        MaxHeight = 260,
        Padding = new Thickness(0),
        Document = MarkdownFlow.CreateDocument()
    };
    string target = "";
    readonly TextBlock remaining = new() { Foreground = Accent, FontSize = 12 };
    readonly Image preview = new() { Height = 130, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    readonly TextBlock previewStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = Accent, FontSize = 12 };
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Border replyCard;
    readonly StackPanel pick = new();
    readonly StackPanel sharing = new();
    readonly DockPanel browserChooser = new();
    readonly Grid browserSlot = new();
    readonly Button send;
    readonly Button detailSend;
    readonly Button pauseBtn;
    readonly Button headerAction;
    readonly Button discardBtn;
    readonly Button keepSharing;
    readonly Border discardPrompt = new()
    {
        Background = new SolidColorBrush(Color.FromRgb(255, 244, 246)), CornerRadius = new CornerRadius(9),
        Padding = new Thickness(12), Visibility = Visibility.Collapsed
    };
    readonly Button cancelPicker;
    BrowserWindowCapture? pendingBrowser;
    EdgeWindowCapture? pendingEdge;
    IntPtr handle;
    bool registered;
    bool composing;
    long lastCompositionEnd = -1000;

    internal CompanionSession Session => session;
    internal const string ConversationStarter = "你刚才注意到什么有意思的了？跟我聊聊呗。";
    readonly TextBlock routeStatus = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
        Visibility = Visibility.Collapsed };
    internal bool IsCollapsedToPet { get; private set; }
    internal event Action? MiniStateChanged;
    internal Func<CompanionSay, PetAction>? PresentLine { get; set; }

    internal CompanionPanel(Backend backend, Func<ShareWindow, IWindowCapture>? createCapture = null,
        Func<ShareWindow?, bool, bool, LocalTelemetry>? sampleTelemetry = null, bool showDiagnostics = true)
    {
        this.backend = backend;
        session = new CompanionSession(backend.Companion, Dispatcher, createCapture, sampleTelemetry);
        session.Status += RenderState;
        session.StateChanged += (_, _) =>
        {
            UpdatePauseButton();
            MiniStateChanged?.Invoke();
        };
        session.PresentSay = say =>
        {
            if (closing || switching || !session.CanShareNow || string.IsNullOrWhiteSpace(say.Text)) return false;
            var target = PresentLine?.Invoke(say) ?? PetAction.Skip;
            if (target is not (PetAction.Bubble or PetAction.Panel)) return false;
            if (target == PetAction.Panel && (!IsVisible || WindowState != WindowState.Normal || !sharing.IsVisible))
                return false;
            AppendLog("昭玥（主动）", say.Text, isUser: false, isNotice: false);
            if (target == PetAction.Bubble) return true;
            scroller.ScrollToEnd();
            return replyCard?.IsVisible == true;
        };
        session.ChatExchange += (q, a, _) =>
        {
            AppendLog("你", q, isUser: true, isNotice: false);
            AppendLog("昭玥", a, isUser: false, isNotice: false);
        };
        session.Activity += text =>
        {
            AppendLog("提示", text, isUser: false, isNotice: true);
        };

        Title = backend.Mock ? "昭玥 · 共享屏幕与窗口（模拟）" : "昭玥 · 共享屏幕与窗口";
        Width = CompactWidth;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Background = Brushes.White;
        Foreground = Ink;
        FontSize = 14;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        var shell = new DockPanel();
        var content = new StackPanel { Margin = new Thickness(20, 0, 20, 13) };
        var header = new DockPanel { Margin = new Thickness(20, 18, 20, 16), Background = Brushes.Transparent };
        headerAction = ButtonFor("×", () =>
        {
            if (switching) CancelSwitch();
            else if (session.Active) CollapseToPet();
            else Close();
        }, compact: true);
        PetTheme.StyleButton(headerAction, subtle: true);
        headerAction.Padding = new Thickness(9, 2, 9, 2);
        headerAction.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(headerAction, Dock.Right);
        header.Children.Add(headerAction);
        header.Children.Add(PetTheme.Avatar(46));
        var names = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        // Keep model state visible above the scroller. Let it move to its own
        // line if the system font needs more space than the title row offers.
        var titleRow = new WrapPanel();
        titleRow.Children.Add(heading);
        titleRow.Children.Add(visionStatus);
        names.Children.Add(titleRow);
        names.Children.Add(subheading);
        names.Children.Add(routeStatus);
        header.Children.Add(names);
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && !headerAction.IsMouseOver) DragMove(); };
        DockPanel.SetDock(header, Dock.Top);
        shell.Children.Add(header);
        status.FontSize = 12;
        status.Foreground = Accent;
        status.LineHeight = 19;
        status.Margin = new Thickness(0, 0, 0, 10);
        content.Children.Add(status);
        content.Children.Add(pick);
        content.Children.Add(sharing);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || composing || duration.IsDropDownOpen || chattiness.IsDropDownOpen) return;
            if (discardPrompt.Visibility == Visibility.Visible) ConfirmDiscard(false);
            else if (switching) CancelSwitch();
            else if (marked) ClearMarker();
            else if (session.Active) CollapseToPet();
            else Close();
            e.Handled = true;
        };

        cancelPicker = ButtonFor("取消选择", () => Revoke("已取消系统选择器。"));
        cancelPicker.HorizontalAlignment = HorizontalAlignment.Right;
        cancelPicker.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(cancelPicker, Dock.Bottom);
        browserChooser.Children.Add(cancelPicker);
        browserChooser.Children.Add(browserSlot);
        content.Children.Add(browserChooser);

        replyCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = Outline,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 9, 9, 9),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = output
        };
        content.Children.Add(replyCard);
        chatFooter.Margin = new Thickness(20, 0, 20, 16);
        DockPanel.SetDock(chatFooter, Dock.Bottom);
        shell.Children.Add(chatFooter);
        scroller.Content = content;
        shell.Children.Add(scroller);
        Content = new Border { Background = Brushes.White, BorderBrush = Outline, BorderThickness = new Thickness(1), Child = shell };
        MaxHeight = Math.Max(260, SystemParameters.WorkArea.Height - 36);
        output.MaxHeight = 182;
        PetTheme.StyleInput(goal, "比如，陪我看这段比赛");
        PetTheme.StyleInput(question, "跟昭玥说点什么…");
        foreach (var box in new[] { goal, question })
        {
            box.MinHeight = 37;
            box.VerticalContentAlignment = VerticalAlignment.Center;
        }

        BuildSources();
        var settings = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var optionsRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        foreach (var (caption, box) in new[] { ("时长", duration), ("话量", chattiness) })
        {
            box.MinHeight = 30;
            box.Margin = new Thickness(0, 0, 14, 0);
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.SelectionChanged += (_, _) => { if (settings.Visibility == Visibility.Collapsed) UpdateSettingsLabel(); };
            optionsRow.Children.Add(new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center,
                Foreground = PetTheme.Muted, Margin = new Thickness(0, 0, 8, 0), FontSize = 13 });
            optionsRow.Children.Add(box);
        }
        settings.Children.Add(optionsRow);
        settings.Children.Add(goal);
        UpdateSettingsLabel();
        var disclosure = new Button { MinHeight = 30 };
        PetTheme.StyleButton(disclosure, subtle: true);
        settings.Visibility = Visibility.Collapsed;
        disclosure.Content = settingsLabel;
        disclosure.Margin = new Thickness(0, 9, 0, 0);
        disclosure.HorizontalAlignment = HorizontalAlignment.Left;
        disclosure.Padding = new Thickness(1, 5, 1, 3);
        disclosure.Click += (_, _) =>
        {
            settings.Visibility = settings.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            settingsLabel.Text = settings.Visibility == Visibility.Visible ? "收起设置  ⌃" : SettingsText();
        };
        pickSettings.Children.Add(disclosure);
        pickSettings.Children.Add(settings);
        if (backend.Mock && showDiagnostics)
        {
            var diagnostics = new WrapPanel();
            diagnostics.Children.Add(ButtonFor("内嵌选窗", BeginBrowser));
            diagnostics.Children.Add(ButtonFor("Edge 选窗", () => BeginEdge(false)));
            diagnostics.Children.Add(ButtonFor("Edge 选屏", () => BeginEdge(true)));
            pickSettings.Children.Add(new Expander { Header = "浏览器采集诊断", Content = diagnostics });
        }
        pick.Children.Add(pickSettings);
        System.Windows.Automation.AutomationProperties.SetName(goal, "陪伴目标");
        System.Windows.Automation.AutomationProperties.SetName(duration, "共享时长");

        var actions = new DockPanel { LastChildFill = false, Margin = new Thickness(15, 0, 20, 12) };
        pauseBtn = ButtonFor("暂停", TogglePrivacyPause, compact: true);
        changeSource = ButtonFor("换画面", StartSwitch, compact: true);
        changeSource.ToolTip = "先暂停画面，保留对话，选择新来源";
        actions.Children.Add(pauseBtn);
        actions.Children.Add(changeSource);
        var stopBtn = RememberButton(() => StopSharing(remember: true));
        DockPanel.SetDock(stopBtn, Dock.Right);
        actions.Children.Add(stopBtn);
        actions.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = sharing });
        DockPanel.SetDock(actions, Dock.Top);
        shell.Children.Insert(1, actions);
        var previewHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        unmark = ButtonFor("取消标记", ClearMarker, compact: true);
        unmark.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(unmark, Dock.Right);
        previewHeader.Children.Add(unmark);
        pointerHint.Text = "点画面标记位置，再从下方提问";
        previewHeader.Children.Add(pointerHint);
        sharing.Children.Add(previewHeader);
        preview.Cursor = Cursors.Cross;
        preview.Height = 163;
        preview.ToolTip = "单击定格并标记这一帧，发送时才会带上标记";
        preview.MouseLeftButtonDown += MarkPreview;
        var previewBody = new Grid();
        previewBody.Children.Add(preview);
        previewBody.Children.Add(previewStatus);
        sharing.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(246, 244, 251)), Child = previewBody,
            Padding = new Thickness(6), CornerRadius = new CornerRadius(11)
        });
        session.Preview += (frame, message) =>
        {
            if (frame == null) ClearMarker();
            if (marked) return;
            preview.Source = frame;
            preview.Visibility = frame == null ? Visibility.Collapsed : Visibility.Visible;
            previewStatus.Text = message;
            previewStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        };
        var meta = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var snoozeBtn = ButtonFor("安静 30 分钟", () => session.Snooze(30), compact: true);
        PetTheme.StyleButton(snoozeBtn, subtle: true);
        snoozeBtn.ToolTip = "暂停主动搭话，仍能提问";
        DockPanel.SetDock(snoozeBtn, Dock.Right);
        meta.Children.Add(snoozeBtn);
        remaining.VerticalAlignment = VerticalAlignment.Center;
        meta.Children.Add(remaining);
        sharing.Children.Add(meta);

        var retention = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        discardBtn = ButtonFor("丢弃…", () => ConfirmDiscard(true), compact: true);
        PetTheme.StyleButton(discardBtn, subtle: true);
        AutomationProperties.SetName(discardBtn, "停止共享并丢弃共享小结，需要确认");
        discardBtn.ToolTip = "丢弃共享小结，主会话中的问答仍保留";
        DockPanel.SetDock(discardBtn, Dock.Right);
        retention.Children.Add(discardBtn);
        retention.Children.Add(new TextBlock { Text = "「停并记下」会另存共享小结。主动问答保留在主会话。",
            Foreground = PetTheme.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        sharing.Children.Add(retention);

        // Keep the destructive action away from the opening click, including on a double click.
        var confirm = ButtonFor("确认丢弃", () => StopSharing(remember: false), compact: true);
        confirm.Background = new SolidColorBrush(Color.FromRgb(166, 47, 75));
        confirm.Foreground = Brushes.White;
        confirm.Margin = new Thickness(0);
        keepSharing = ButtonFor("继续共享", () => ConfirmDiscard(false), compact: true);
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        choices.Children.Add(confirm);
        choices.Children.Add(keepSharing);
        var warning = new StackPanel();
        warning.Children.Add(new TextBlock { Text = "停止共享并丢弃小结？主会话中的问答仍会保留。", FontSize = 13,
            Foreground = Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        warning.Children.Add(choices);
        discardPrompt.Child = warning;
        sharing.Children.Add(discardPrompt);

        var policy = new TextBlock
        {
            Text = backend.IsLite ? "到时、锁屏或断线后，文字小结暂存 7 天。\n在「更多 → 本地记忆与共享待确认」选择保留或放弃。" : "空闲时可唤醒房间。按住说话使用房间麦，最多回溯 300 毫秒。\n到时、锁屏或断线后，共享小结暂存 7 天。\n在「记忆与待办 → 共享待确认」接受后才记下小结。",
            TextWrapping = TextWrapping.Wrap, Foreground = PetTheme.Muted, FontSize = 12, LineHeight = 18,
            Margin = new Thickness(0, 8, 0, 0)
        };
        content.Children.Add(policy);

        var chat = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        detailSend = ButtonFor("细看", () => Ask(detail: true), compact: true);
        detailSend.ToolTip = "仔细分析画面";
        send = ButtonFor("发送", () => Ask(detail: false), primary: true, compact: true);
        foreach (var button in new[] { send, detailSend })
        {
            DockPanel.SetDock(button, Dock.Right);
            button.VerticalAlignment = VerticalAlignment.Bottom;
            button.MinHeight = 37;
            chat.Children.Add(button);
        }
        chat.Children.Add(question);
        chatFooter.Children.Add(chat);
        talkHint = backend.Mock && showDiagnostics ? "模拟模式 · 只测试文字与画面" : "Enter 发送  ·  Shift+Enter 换行  ·  Esc 收起";
        chatFooter.Children.Add(hotkeyHint);

        question.ToolTip = "Enter 发送，Shift+Enter 换行";
        question.TextChanged += (_, _) =>
        {
            session.NotifyPanelTyping();
            UpdateSend();
        };
        question.PreviewKeyDown += QuestionKeyDown;
        TextCompositionManager.AddPreviewTextInputStartHandler(question, (_, _) => composing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(question, (_, _) => composing = true);
        TextCompositionManager.AddPreviewTextInputHandler(question, (_, _) =>
        {
            if (!composing) return;
            composing = false;
            lastCompositionEnd = Environment.TickCount64;
        });
        System.Windows.Automation.AutomationProperties.SetName(question, "针对共享画面提问");
        if (backend.Mock && showDiagnostics)
            sharing.Children.Add(ButtonFor("模拟断线", backend.Companion.SimulateDisconnect));
        clock.Tick += (_, _) => UpdateRemaining();
        SizeChanged += (_, _) => KeepOnScreen();

        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(Guard);
            registered = WTSRegisterSessionNotification(handle, 0);
            pick.IsEnabled = registered;
            RenderState(registered ? "" : "无法监听锁屏，共享不可用。");
        };
        Closing += (_, _) =>
        {
            closing = true;
            IsCollapsedToPet = false;
            Revoke("已关闭共享面板。");
            MiniStateChanged?.Invoke();
        };
        Closed += (_, _) =>
        {
            backend.TunnelLost -= TunnelLost;
            session.Status -= RenderState;
            clock.Stop();
            if (registered) WTSUnRegisterSessionNotification(handle);
            registered = false;
        };
        backend.TunnelLost += TunnelLost;
        RenderState("");
    }

    void KeepOnScreen()
    {
        if (!IsVisible || handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return;
        var bounds = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        MaxHeight = Math.Max(260, bounds.Height / dpi.DpiScaleY - 22);
        MaxWidth = Math.Max(300, bounds.Width / dpi.DpiScaleX - 16);
        int x = Math.Clamp(rect.Left, bounds.Left, Math.Max(bounds.Left, bounds.Right - (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX)));
        int y = Math.Clamp(rect.Top, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY)));
        if (x != rect.Left || y != rect.Top) SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32")]
    static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

    string SettingsText() => $"陪伴设置   ·   {duration.SelectedItem}   ·   {chattiness.SelectedItem}   ⌄";
    void UpdateSettingsLabel() => settingsLabel.Text = SettingsText();

    static Button SourceButton(string label, string glyph, string hint, Action action, bool primary = false)
    {
        var button = ButtonFor(label, action, primary);
        var body = new StackPanel();
        var icon = PetTheme.Icon(glyph, 23);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(icon);
        body.Children.Add(new TextBlock { Text = label, FontSize = 15, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 3), HorizontalAlignment = HorizontalAlignment.Center });
        body.Children.Add(new TextBlock { Text = hint, FontSize = 12, Opacity = .9, HorizontalAlignment = HorizontalAlignment.Center });
        button.Content = body;
        button.Margin = new Thickness(4, 0, 4, 0);
        button.Padding = new Thickness(4, 16, 4, 16);
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    void MarkPreview(object sender, MouseButtonEventArgs args)
    {
        if (backend.Lite?.Config.SendImages == false) return;
        if (marked || !session.Ready || preview.Source is not BitmapSource frame) return;
        if (CompanionPointer.Locate(args.GetPosition(preview), preview.RenderSize, frame.PixelWidth, frame.PixelHeight)
            is not { } point) return;
        try
        {
            if (session.MarkFrame(point) is not { } jpeg) return;
            using var buffer = new MemoryStream(jpeg, writable: false);
            preview.Source = new JpegBitmapDecoder(buffer, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            marked = true;
            unmark.Visibility = Visibility.Visible;
            pointerHint.Text = "已定格 · 仅下方这次提问带标记";
            question.Tag = "这里是什么？";
            UpdateSend();
            Keyboard.Focus(question);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or FormatException or COMException)
        {
            ClearMarker();
            AppendLog("提示", "这次标记没成功，请再点一次预览。", false, true);
        }
    }

    void ClearMarker()
    {
        session.ClearMarker();
        if (!marked) return;
        marked = false;
        preview.Source = null;
        preview.Visibility = Visibility.Collapsed;
        unmark.Visibility = Visibility.Collapsed;
        pointerHint.Text = "点画面标记位置，再从下方提问";
        question.Tag = "跟昭玥说点什么…";
        UpdateSend();
    }

    int SelectedMinutes => (duration.SelectedItem as DurationOption)?.Minutes ?? 0;
    string SelectedChattiness => (chattiness.SelectedItem as ChattinessOption)?.Value ?? "normal";

    internal void CollapseToPet()
    {
        if (!session.Active || switching) return;
        discardPrompt.Visibility = Visibility.Collapsed;
        ClearMarker();
        IsCollapsedToPet = true;
        Hide();
        MiniStateChanged?.Invoke();
    }

    internal void RestoreFromPet(bool focusQuestion = false)
    {
        IsCollapsedToPet = false;
        if (picker != null) { picker.Activate(); return; }
        if (!session.Active) RefreshDisplays();
        if (!IsVisible) Show();
        Activate();
        if (focusQuestion && session.Active) Keyboard.Focus(question);
        MiniStateChanged?.Invoke();
    }

    internal void TogglePrivacyPause() => session.SetPrivacyPaused(!session.PrivacyPaused);

    void ConfirmDiscard(bool show)
    {
        discardPrompt.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        var focus = show ? keepSharing : discardBtn;
        focus.BringIntoView();
        focus.Focus();
    }

    internal void StopSharing(bool remember)
    {
        if (!session.Active || (!remember && discardPrompt.Visibility != Visibility.Visible)) return;
        bool restore = IsCollapsedToPet;
        IsCollapsedToPet = false;
        session.Stop(remember ? "已停止共享，正在整理观察和对话…" : "已停止共享，正在丢弃共享小结…",
            showSummary: true, remember: remember, pending: false);
        if (restore) RestoreFromPet();
        MiniStateChanged?.Invoke();
    }

    internal static Button RememberButton(Action action, bool mini = false)
    {
        var button = ButtonFor("停并记下", action, primary: true, compact: true);
        button.FontSize = mini ? 12 : 13;
        button.FontWeight = FontWeights.SemiBold;
        button.MinHeight = mini ? 28 : 34;
        button.Padding = mini ? new Thickness(11, 4, 11, 4) : new Thickness(17, 6, 17, 6);
        button.ToolTip = "停止共享，把本次观察和对话整理成文字小结并记下";
        AutomationProperties.SetHelpText(button, (string)button.ToolTip);
        return button;
    }

    void AppendLog(string role, string text, bool isUser, bool isNotice)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        MarkdownFlow.AppendTurn(output.Document, role, text, isUser, isNotice);
        replyCard.Visibility = Visibility.Visible;
        output.ScrollToEnd();
    }

    static Button ButtonFor(string label, Action action, bool primary = false, bool compact = false)
    {
        var button = new Button
        {
            Content = label,
            Padding = compact ? new Thickness(9, 5, 9, 5) : new Thickness(13, 6, 13, 6),
            MinHeight = compact ? 30 : 35,
            FontSize = compact ? 12.5 : 14,
            Background = primary ? Accent : Tint,
            Foreground = primary ? Brushes.White : Ink,
            BorderBrush = primary ? Accent : Outline,
            Margin = new Thickness(5, 0, 0, 0)
        };
        PetTheme.StyleButton(button, primary);
        button.Click += (_, _) => action();
        return button;
    }


    internal async void BeginBrowser()
    {
        if (!registered || session.Active || pendingBrowser is not null || pendingEdge is not null) return;
        int minutes = SelectedMinutes;
        string level = SelectedChattiness;
        var screen = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double height = Math.Clamp(screen.Height / dpi.DpiScaleY - 175, 240, 560);
        Width = Math.Clamp(screen.Width / dpi.DpiScaleX - 24, 320, 860);
        var capture = new BrowserWindowCapture(browserSlot, height);
        pendingBrowser = capture;
        capture.Granted += () => Dispatcher.InvokeAsync(async () =>
        {
            if (pendingBrowser != capture) return;
            pendingBrowser = null;
            target = "单个窗口";
            string text = goal.Text.Trim();
            await session.Start(capture, text.Length == 0 ? null : text, minutes, level, shareScreen: false);
        });
        capture.Denied += () => Dispatcher.InvokeAsync(() =>
        {
            if (pendingBrowser != capture) return;
            ClosePendingBrowser();
            RenderState("共享未获得授权。请选择单个窗口。");
        });
        capture.Closed += () => Dispatcher.InvokeAsync(() =>
        {
            if (pendingBrowser != capture) return;
            ClosePendingBrowser();
            RenderState("系统共享流已关闭。");
        });
        RenderState("打开系统共享选择器，然后选择一个窗口。");
        UpdateLayout();
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int pixels = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        SetWindowPos(handle, IntPtr.Zero, screen.Left + Math.Max(0, (screen.Width - width) / 2),
            screen.Top + Math.Max(0, (screen.Height - pixels) / 2), 0, 0, 0x0015);
        try { await capture.Load(); }
        catch (Exception error) when (error is COMException or InvalidOperationException or IOException or TimeoutException
            or UnauthorizedAccessException or ArgumentException or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            if (pendingBrowser != capture) return;
            ClosePendingBrowser();
            RenderState("无法打开系统共享选择器。");
        }
    }

    async void BeginEdge(bool shareScreen)
    {
        if (!registered || session.Active || pendingBrowser is not null || pendingEdge is not null) return;
        int minutes = SelectedMinutes;
        string level = SelectedChattiness;
        var capture = new EdgeWindowCapture(shareScreen);
        pendingEdge = capture;
        capture.Granted += () => Dispatcher.InvokeAsync(async () =>
        {
            if (pendingEdge != capture) return;
            pendingEdge = null;
            target = shareScreen ? "整块屏幕" : "单个窗口";
            output.Document = MarkdownFlow.CreateDocument();
            replyCard.Visibility = Visibility.Collapsed;
            string text = goal.Text.Trim();
            await session.Start(capture, text.Length == 0 ? null : text, minutes, level, shareScreen);
        });
        capture.Closed += () => Dispatcher.InvokeAsync(() =>
        {
            if (pendingEdge == capture) Revoke("已退出 Edge 选择器。");
        });
        try
        {
            RenderState("正在打开独立 Edge 选择器…");
            await capture.Open();
            if (pendingEdge != capture) return;
            RenderState(shareScreen
                ? "请在打开的 Edge 面板点击「选一块屏幕」并授权。"
                : "请在打开的 Edge 面板点击「选窗口」并授权。");
        }
        catch (Exception error) when (error is IOException or TimeoutException or System.ComponentModel.Win32Exception or
            System.Net.Sockets.SocketException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (pendingEdge != capture) return;
            ClosePendingBrowser();
            RenderState(string.IsNullOrWhiteSpace(error.Message) ? "无法启动本机选窗或打开 Edge。" : error.Message);
        }
    }

    void ClosePendingBrowser()
    {
        var capture = pendingBrowser;
        pendingBrowser = null;
        capture?.Dispose();
        var edge = pendingEdge;
        pendingEdge = null;
        edge?.Dispose();
    }

    void Revoke(string reason, string pendingReason = "closed")
    {
        picker?.Cancel();
        if (session.Active)
        {
            pointerHint.Visibility = session.CanShareNow ? Visibility.Visible : Visibility.Collapsed;
            detailSend.Visibility = session.CanShareNow ? Visibility.Visible : Visibility.Collapsed;
            output.Document = MarkdownFlow.CreateDocument();
            replyCard.Visibility = Visibility.Collapsed;
        }
        ClosePendingBrowser();
        if (session.Active) session.Stop(reason, pending: true, pendingReason: pendingReason);
        else RenderState(reason);
    }

    void QuestionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Return) return;
        if (composing || Environment.TickCount64 - lastCompositionEnd < 100) return;
        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            int pos = question.SelectionStart;
            question.SelectedText = "\n";
            question.CaretIndex = pos + 1;
            return;
        }
        if (marked || !string.IsNullOrWhiteSpace(question.Text)) Ask(detail: false);
    }

    async void Ask(bool detail)
    {
        string draft = question.Text;
        string text = draft.Trim();
        if (text.Length == 0 && session.CanShareNow)
            text = marked ? "这里是什么？" : detail ? "仔细看看现在这幅画面，有哪些容易错过的细节？" :
                ConversationStarter;
        if (!session.Ready || text.Length == 0) return;
        var grant = session.SessionKey;
        bool usedMarker = marked;
        question.Clear();
        if (IsActive) Keyboard.Focus(question);
        bool sent = await session.Ask(text, detail, useMarker: usedMarker, fromPreset: string.IsNullOrWhiteSpace(draft));
        if (session.SessionKey != grant) return;
        if (sent && usedMarker) ClearMarker();
        if (!sent && !string.IsNullOrWhiteSpace(draft))
        {
            question.Text = question.Text.Length == 0 ? draft : draft + Environment.NewLine + question.Text;
            question.CaretIndex = question.Text.Length;
        }
    }

    internal void SetTalkShortcut(string? shortcut, bool conflict)
    {
        talkHint = shortcut != null ? $"按住 {shortcut} 说话，松开发送  ·  Esc 收起"
            : conflict ? "按住说话快捷键不可用，可在托盘设置中更换  ·  Esc 收起"
            : "Enter 发送  ·  Shift+Enter 换行  ·  Esc 收起";
        UpdatePauseButton();
    }

    void UpdateSend()
    {
        bool empty = string.IsNullOrWhiteSpace(question.Text);
        send.Content = session.Asking ? "发送中…" : !empty || !session.CanShareNow ? "发送" : marked ? "问这里" : "聊两句";
        send.IsEnabled = session.Ready && (!empty || session.CanShareNow);
        detailSend.IsEnabled = session.Ready && session.CanShareNow;
    }

    internal static string VisionHelp(string state)
    {
        string note = state switch
        {
            "待共享" => "开始共享后自动加载。",
            "已关闭" => "本地观察已关闭，手动提问仍可带画面。",
            "延迟记录" => "本地识别较慢，本次只记下文字。可在「更多 → 本地观察」降低识别长边。",
            "待前台" => "模型已加载。共享窗口回到前台后继续观察。",
            "等画面" => "模型已加载，正在等待可用画面。",
            "跳过私密画面" => "疑似私聊或个人信息，本帧不自动上传、不记入观察。手动提问仍会发图。",
            "隐私保护中" => "疑似登录、验证码、密钥或支付画面。仅在本地复查，安全后自动恢复。手动提问仍会发图。",
            "本地观察不可用" => "仍可手动提问。请结束共享后在「更多 → 本地观察」中测试加载组件。",
            _ => ""
        };
        return $"MiniCPM-V 1B · {state}" + (note.Length == 0 ? "" : "\n" + note);
    }

    void UpdatePauseButton()
    {
        string vision = session.LocalVisionStatus;
        routeStatus.Text = session.RouteLabel;
        routeStatus.ToolTip = routeStatus.Text;
        routeStatus.Visibility = routeStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        visionStatus.Text = $"MiniCPM-V 1B · {vision}";
        visionStatus.ToolTip = VisionHelp(vision);
        AutomationProperties.SetHelpText(visionStatus, (string)visionStatus.ToolTip);
        changeSource.IsEnabled = session.Ready;
        UpdateSend();
        pointerHint.Visibility = detailSend.Visibility = session.CanShareNow ? Visibility.Visible : Visibility.Collapsed;
        if (session.Active)
        {
            hotkeyHint.Text = !session.CanShareNow ? "现在只发文字，不附带画面  ·  Esc 收起" :
                session.AutomaticPrivacy ? "已停止自动记录和发图 · 手动提问仍会发图给共享模型" : talkHint;
            heading.Text = session.Asking ? "昭玥在想…" : !session.CanShareNow ? "画面未就绪" : "正在共享";
            if (session.PrivacyPaused) heading.Text = "已暂停共享";
            subheading.Text = (target.Length > 0 ? target : "共享画面") + (!session.CanShareNow ? "  ·  未上传画面" :
                session.Snoozed ? "  ·  暂停主动搭话" : "  ·  " + chattiness.SelectedItem);
            subheading.TextWrapping = TextWrapping.NoWrap;
            subheading.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        else
        {
            subheading.Text = pendingBrowser != null || pendingEdge != null ? "在系统选择器中确认后才开始共享" :
                vision == "已关闭" ? "只在手动提问时发送所选画面。" : "自动观察先在本机判断隐私，手动提问直接发图给共享模型。";
        }
        if (backend.Lite?.Config is { } cfg)
        {
            string mode = cfg.ScreenHint;
            preview.Cursor = cfg.SendImages ? Cursors.Cross : Cursors.Arrow;
            if (cfg.SendImages) preview.ToolTip = "单击定格并标记这一帧，发送时才会带上标记";
            if (!cfg.SendImages)
            {
                pointerHint.Visibility = detailSend.Visibility = Visibility.Collapsed;
                preview.ToolTip = "Lite 已关闭附图。可在看屏与搭话设置中开启。";
            }
            if (session.Active && session.CanShareNow) hotkeyHint.Text = mode+" · "+micHint+"\n"+talkHint;
            if (!session.Active) subheading.Text = mode;
            string hint = vision is "本地观察不可用" or "延迟记录" ? VisionHelp(vision) + "\n" + mode : mode;
            visionStatus.ToolTip = hint;
            AutomationProperties.SetHelpText(visionStatus, hint);
        }
        if (switching)
        {
            heading.Text = "换个画面";
            subheading.Text = "已暂停取帧，换画面后继续这段对话";
        }
        pauseBtn.Content = session.PrivacyPaused ? "恢复" : "暂停";
        pauseBtn.ToolTip = session.PrivacyPaused ? "恢复取帧和共享" : "停止取帧和上传，保留本次授权";
    }

    void RenderState(string text)
    {
        status.Text = text;
        status.Visibility = string.IsNullOrWhiteSpace(text) || text.StartsWith("正在陪伴") ||
            text == "正在共享所选画面。" || text == "已恢复画面共享。" || text == "已开启隐私暂停。"
            ? Visibility.Collapsed : Visibility.Visible;
        bool choosing = pendingBrowser is not null || pendingEdge is not null;
        if (switching || !session.Active) discardPrompt.Visibility = Visibility.Collapsed;
        headerAction.Content = switching ? "返回" : session.Active ? "收起" : "×";
        headerAction.FontSize = session.Active ? 13 : 19;
        headerAction.ToolTip = switching ? "返回原画面" : session.Active ? "收起到昭玥旁边，继续共享" : "关闭面板";
        AutomationProperties.SetName(headerAction, (string)headerAction.ToolTip);
        if (!session.Active)
        {
            if (switching) picker?.Cancel();
            switching = false;
            ExcludePreview(false);
            if (!IsVisible && !closing && !string.IsNullOrWhiteSpace(text))
                CollapsedNotice?.Invoke(text);
            heading.Text = choosing ? "选择共享内容" : "和昭玥一起看";
            subheading.TextWrapping = TextWrapping.Wrap;
            subheading.TextTrimming = TextTrimming.None;
        }
        pick.Visibility = (session.Active && !switching) || choosing ? Visibility.Collapsed : Visibility.Visible;
        pickSettings.Visibility = switching ? Visibility.Collapsed : Visibility.Visible;
        cancelSwitch.Visibility = switching ? Visibility.Visible : Visibility.Collapsed;
        sharing.Visibility = session.Active && !switching ? Visibility.Visible : Visibility.Collapsed;
        chatFooter.Visibility = sharing.Visibility;
        browserChooser.Visibility = choosing || browserSlot.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        cancelPicker.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
        if (!choosing) Width = CompactWidth;
        if (session.Active) clock.Start();
        else clock.Stop();
        if (!session.Active || text == "正在建立画面共享…")
        {
            preview.Source = null;
            preview.Visibility = Visibility.Collapsed;
            previewStatus.Text = "等待第一张可用画面…";
            previewStatus.Visibility = Visibility.Visible;
        }
        UpdateRemaining();
        UpdatePauseButton();
        question.IsEnabled = session.Active;
        if (!session.Active)
        {
            if (IsCollapsedToPet) IsCollapsedToPet = false;
            windowList.Visibility = Visibility.Collapsed;
            windowItems.Children.Clear();
            composing = false;
            question.Clear();
            output.Document = MarkdownFlow.CreateDocument();
            replyCard.Visibility = Visibility.Collapsed;
            target = "";
            ClearMarker();
        }
        MiniStateChanged?.Invoke();
    }

    void UpdateRemaining()
    {
        if (session.Indefinite)
        {
            remaining.Text = session.PrivacyPaused ? "已暂停取帧" : "最长 4 小时";
            return;
        }
        var left = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(session.Remaining.TotalSeconds)));
        remaining.Text = $"剩余 {(int)left.TotalMinutes:00}:{left.Seconds:00}";
    }

    void TunnelLost() => Dispatcher.InvokeAsync(() => Revoke("SSH 连接已断开，共享已停止。", "disconnected"),
        DispatcherPriority.Send);

    IntPtr Guard(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x02B1 && wParam.ToInt64() is 2 or 4 or 6 or 7 or 11)
            Revoke("Windows 已锁定或断开，共享已停止。", "locked");
        if (msg == 0x0218 && wParam.ToInt64() == 4)
            Revoke("Windows 正在休眠，共享已停止。", "locked");
        return IntPtr.Zero;
    }

    [DllImport("wtsapi32", SetLastError = true)]
    static extern bool WTSRegisterSessionNotification(IntPtr window, uint flags);

    [DllImport("wtsapi32", SetLastError = true)]
    static extern bool WTSUnRegisterSessionNotification(IntPtr window);

    [DllImport("user32")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
