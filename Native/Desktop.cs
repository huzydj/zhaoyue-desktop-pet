using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Rect = System.Drawing.Rectangle;

namespace Zhaoyue;

sealed partial class Desktop
{
    const int PetWidth = 120;
    const int PetHeight = 160;
    const int Panel = 310;
    const int Gap = 10;

    static Brush Ink => PetTheme.Ink;
    static Brush Line => PetTheme.Line;

    readonly Backend backend;
    readonly PetView sprite;
    readonly Window pet;
    readonly Window inputWindow;
    readonly Window bubble;
    readonly Window expand;
    Window? details;
    CompanionPanel? companionPanel;
    readonly TextBox input;
    readonly TextBlock reply;
    readonly Button mic;
    readonly Button retryTranscription;
    readonly TextBlock micStatus;
    readonly DispatcherTimer recordingLimit;
    readonly DispatcherTimer expiry;
    readonly Forms.NotifyIcon tray;
    readonly System.Drawing.Icon icon;
    readonly Forms.ContextMenuStrip menu = new();
    readonly IntPtr petHandle;
    Point grab;
    Point previousDragPoint;
    Vector dragDelta;
    long dragTick;
    Q01Sprite? swinging;
    DragMotion? dragMotion;
    readonly MatrixTransform dragTransform = new();
    bool dragging;
    bool pressed;
    bool hidden;
    bool composing;
    long lastCompositionEnd = -1000;
    string? expandedAnswer;
    bool hasReply;
    bool quitting;
    readonly bool sampled;
    string status = "idle";

    [STAThread]
    static void Main(string[] args)
    {
        bool companionDev = args.Contains("--companion-dev");
        try
        {
            bool studio = args.Contains("--studio");
            using var launch = new LaunchSignal(studio ? "ZhaoyueDesktopPet.Studio" : Backend.LitePreview ? "ZhaoyueDesktopPet.LitePreview" : LaunchSignal.NameFor(companionDev));
            if (!launch.IsFirst) return;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            using var backend = new Backend(companionDev || studio || args.Contains("--mock"));
            var desktop = new Desktop(backend, args.Contains("--metrics"), companionDev, studio)
            {
                talkDiagnostics = args.Contains("--talk-diagnostics")
            };
            desktop.TalkBindingsChanged();
            launch.Listen(app.Dispatcher, desktop.Reveal);
            if (!companionDev && args.Contains("--reveal"))
                app.Dispatcher.InvokeAsync(desktop.Reveal, DispatcherPriority.Loaded);
            if (companionDev)
            {
                desktop.ShowCompanion();
                if (args.Contains("--software-capture") && desktop.companionPanel is { } panel)
                {
                    panel.Title = "昭玥 · 软件选窗诊断";
                    panel.BeginBrowser();
                }
            }
            if (backend.Mock && !companionDev && !studio && !args.Contains("--mock") && !args.Contains("--metrics"))
                app.Dispatcher.InvokeAsync(desktop.FirstSetup, DispatcherPriority.ApplicationIdle);
            if (args.Contains("--game-assist") && !studio && !companionDev && !backend.Mock && !backend.IsLite)
                app.Dispatcher.InvokeAsync(desktop.ToggleGameAssist, DispatcherPriority.ApplicationIdle);
            app.Run();
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "昭玥启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    Desktop(Backend backend, bool sampled, bool companionDev = false, bool studio = false)
    {
        this.backend = backend;
        this.sampled = sampled;
        localInput.Failed += message =>
        {
            if (talk?.Mic is LiteTalkMic) CancelTalk();
            companionPanel?.SetMicHint(MicHint);
            ShowPetCaption(message);
            UpdateCompanionPill();
        };
        preferences = LoadPreferences();
        sprite = new PetView(PetWidth, PetHeight, null, preferences.Animate);
        var saved = preferences;
        string? warning = LoadInitialForm(studio);
        sprite.SetPresenceEnabled(preferences.Presence);
        pet = Surface(PetWidth, new Viewbox { Child = sprite });
        pet.Width = sprite.Width * preferences.Scale / 100;
        pet.Height = sprite.Height * preferences.Scale / 100;
        pet.SizeToContent = SizeToContent.Manual;
        sprite.MouseLeftButtonDown += (_, e) =>
        {
            DismissLocator();
            previousDragPoint = grab = Pointer();
            var rect = Bounds(pet);
            grip = RelativeGrip(grab, rect);
            pressed = sprite.CaptureMouse();
            dragging = false;
            e.Handled = true;
        };
        sprite.MouseMove += (_, _) =>
        {
            if (!pressed) return;
            var point = Pointer();
            var delta = point - grab;
            if (!dragging)
            {
                if (delta.Length < 5) return;
                dragging = true;
                HideCompanionBubble();
                sprite.SetDragging(true);
            }
            bubble?.Hide();
            expand?.Hide();
            CloseInput();
            details?.Close();
            MoveDrag(point);
            TrackDrag(point);
        };
        sprite.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            sprite.ReleaseMouseCapture();
            if (dragging) FinishDrag();
            else ToggleInput();
            e.Handled = true;
        };
        sprite.LostMouseCapture += (_, _) =>
        {
            if (!pressed) return;
            pressed = false;
            if (dragging) FinishDrag();
        };
        pet.IsVisibleChanged += (_, _) => { if (!pet.IsVisible) StopDragMotion(); };

        reply = new TextBlock();
        bubble = Surface(Panel, ReplyCard(reply));
        Configure(bubble, clickThrough: true);
        var more = Action("展开", ShowAnswer);
        PetTheme.StyleButton(more);
        more.Padding = new Thickness(5, 3, 5, 3);
        more.ToolTip = "查看完整回复";
        expand = Surface(55, Card(more, 2));
        Configure(expand);

        input = new TextBox { MaxLength = 4000 };
        input.PreviewKeyDown += InputKey;
        TextCompositionManager.AddPreviewTextInputStartHandler(input, (_, _) => composing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(input, (_, _) => composing = true);
        TextCompositionManager.AddPreviewTextInputHandler(input, (_, _) => EndComposition());
        mic = Action("语音", ToggleVoice);
        mic.ToolTip = backend.Lite?.Config.CloudStt == true ? "录音后上传给已选择的 Lite 语音服务" : backend.Mock || backend.IsLite ? "使用所选麦克风录音，在本机转写" : "使用默认麦克风录音，结束后交给网关转写";
        retryTranscription = Action("重试转写", () =>
        {
            if (pendingRecording is not null) TranscribeRecording(pendingRecording);
        });
        routeButton = Action("私聊", SwitchInputRoute);
        input.TextChanged += (_, _) => companionPanel?.Session.NotifyPanelTyping();
        input.SizeChanged += ReflowComposer;
        micStatus = new TextBlock();
        recordingLimit = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Microphone.MaxSeconds) };
        recordingLimit.Tick += (_, _) => ToggleVoice();
        inputWindow = Surface(Panel, Composer(input, routeButton, mic, retryTranscription, micStatus, Send, ShowCompanion, CloseInput));
        inputWindow.ShowActivated = true;
        inputWindow.Deactivated += (_, _) => CloseInput();
        inputWindow.IsVisibleChanged += (_, _) =>
        {
            if (inputWindow.IsVisible) return;
            composing = false;
            CancelVoiceInput();
        };

        petHandle = new WindowInteropHelper(pet).EnsureHandle();
        Configure(pet);
        if (!companionDev && !studio)
        {
            hotkeys = new((id, modifiers, key) => RegisterHotKey(petHandle, id, modifiers, key),
                id => UnregisterHotKey(petHandle, id));
            HwndSource.FromHwnd(petHandle).AddHook(Hotkey);
        }
        icon = PetTheme.TrayIcon();
        tray = new Forms.NotifyIcon { Icon = icon, Text = studio ? "昭玥 · 形态试用版" : companionDev ? "昭玥 · 陪伴模拟" : Backend.LitePreview ? "昭玥 · Lite 试用" : "昭玥", Visible = true };
        trayChat.Click += (_, _) => ToggleInput();
        menu.Items.Add(trayChat);
        InstallFormMenu();
        menu.Items.Add("共享屏幕、区域或窗口", null, (_, _) => ShowCompanion());
        trayHide.Click += (_, _) => ToggleHidden();
        menu.Items.Add(trayHide);
        if (hotkeys != null) menu.Items.Add("全局快捷键…", null, (_, _) => ShowHotkeySettings());
        if (!companionDev && !studio && (backend.Mock || backend.IsLite))
            menu.Items.Add("轻量对话设置 (Lite)…", null, (_, _) => ShowLiteSettings());
        if (!backend.Mock) InstallLocalVision(menu);
        if (backend.IsLite) InstallLite(menu);
        if (!companionDev && !backend.Mock && !backend.IsLite)
        {
            InstallGameAssistMenu(menu);
            InstallAgentWatch(menu);
        }
        else if (studio || backend.IsLite) InstallAgentWatch(menu, false);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Exit());
        tray.ContextMenuStrip = menu;
        SyncHotkeys();
        sprite.AvatarFailed += message =>
        {
            SavePreferences(preferences with { Form = sprite.Form, Classic = sprite.Form == "classic", PassThrough = false });
            ResizeForm();
            ShowNotice(message);
        };
        sprite.ModelFailed += () => ShowNotice("Q01 动作图集无法读取，已切回经典外观。");
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ToggleHidden(); };
        var settingsMenu = new ContextMenu { Placement = PlacementMode.MousePoint };
        settingsMenu.Opened += (_, _) => PopulatePetMenu(settingsMenu);
        sprite.ContextMenu = settingsMenu;
        // WPF can hit the Viewbox across the whole window. Restrict context clicks to artwork.
        pet.ContextMenuOpening += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject target || !sprite.IsAncestorOf(target) && target != sprite)
                e.Handled = true;
        };

        expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
        expiry.Tick += (_, _) =>
        {
            expiry.Stop();
            agentBubble = hasReply = false;
            showingCaption = false;
            bubble.Hide();
            expand.Hide();
        };
        sprite.AllowIdle = () => PetBehaviorController.Decide(PetCue.Idle, BehaviorState()) == PetAction.Gesture;
        Microsoft.Win32.SystemEvents.SessionSwitch += SessionChanged;
        backend.Changed += UpdateStatus;
        backend.FollowReply = FollowReply;
        backend.Audio.Warning += AudioNotice;
        backend.TunnelLost += AudioTunnelLost;
        var area = Forms.Screen.PrimaryScreen!.WorkingArea;
        var position = Backend.Read<SavedPosition>("native-position.json");
        double initialDpi = VisualTreeHelper.GetDpi(pet).DpiScaleX;
        Move(pet, position?.X ?? area.Right - (int)Math.Round(pet.Width * initialDpi) - 40,
            position?.Y ?? area.Bottom - (int)Math.Round(pet.Height * initialDpi) - 40);
        pet.Show();
        PrepareDeskTextures();
        if (saved != preferences) SavePreferences(preferences);
        InitForms();
        KeepVisible();
        if (warning != null) ShowNotice(warning);
        pet.DpiChanged += (_, _) => pet.Dispatcher.InvokeAsync(() =>
        {
            PrepareDeskTextures();
            if (dragging && pressed) MoveDrag(Pointer());
            else if (!hidden) { KeepVisible(); Layout(); }
        }, DispatcherPriority.Loaded);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        _ = backend.Run();
        Sample();
    }

    static Window Surface(int width, UIElement body) => new()
    {
        Title = "昭玥", Width = width, WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
        Topmost = true, ShowActivated = false, ShowInTaskbar = false, Content = body,
        SizeToContent = SizeToContent.Height, FontFamily = new FontFamily("Microsoft YaHei UI")
    };

    static Border Card(UIElement body, int pad = 9) => new()
    {
        CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = Line,
        Background = Brushes.White, Padding = new Thickness(pad), Child = body
    };

    static Button Action(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Return or Key.Escape)) return;
        if (e.Key == Key.Return && Keyboard.Modifiers == ModifierKeys.Shift) return;
        if (composing || (e.Key == Key.Return && Environment.TickCount64 - lastCompositionEnd < 100)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) CloseInput();
        else Send();
    }

    void EndComposition()
    {
        if (!composing) return;
        composing = false;
        lastCompositionEnd = Environment.TickCount64;
    }


    void ToggleInput()
    {
        if (inputWindow.IsVisible && inputWindow.IsActive) { CloseInput(); return; }
        if (hidden) ToggleHidden();
        RestoreInputRoute();
        UpdateInputRoute();
        HideCompanionBubble();
        Layout(openInput: true);
        inputWindow.Activate();
        Keyboard.Focus(input);
        Sample();
    }

    void CloseInput()
    {
        if (inputWindow.IsVisible) inputWindow.Hide();
        if (!hidden && !quitting) Layout();
    }

    void ToggleHidden()
    {
        hidden = !hidden;
        SyncRhythm();
        if (hidden)
        {
            DismissLocator();
            SyncHotkeys();
            CancelNotices();
            HideCompanionOverlays();
            companionPanel?.Close();
            StopSpeaking();
            inputWindow.Hide();
            details?.Close();
            bubble.Hide();
            expand.Hide();
            pet.Hide();
        }
        else
        {
            pet.Show();
            KeepVisible();
            Layout();
        }
        Sample();
    }

    CompanionPanel GetCompanion()
    {
        if (hidden) ToggleHidden();
        if (companionPanel is not null) return companionPanel;
        var panel = new CompanionPanel(backend);
        WireCompanionPanel(panel);
        WireLocalVision(panel.Session);
        panel.CollapsedNotice += ShowNotice;
        companionPanel = panel;
        return panel;
    }

    void ShowCompanion()
    {
        if (quitting) return;
        var panel = GetCompanion();
        panel.RestoreFromPet(focusQuestion: panel.Session.Active);
    }

    void QuickShare(bool region)
    {
        if (quitting) return;
        var screen = Forms.Screen.FromHandle(petHandle);
        var panel = GetCompanion();
        panel.QuickShare(screen, region);
    }

    void ShowAnswer()
    {
        if (showingCaption) { companionPanel?.RestoreFromPet(focusQuestion: true); return; }
        if (expandedAnswer is null || details is not null) return;
        var panel = new DockPanel();
        var close = Action("关闭", () => details?.Close());
        PetTheme.StyleButton(close);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(close, Dock.Bottom);
        panel.Children.Add(close);
        panel.Children.Add(new ScrollViewer
        {
            Height = 245, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = expandedAnswer, TextWrapping = TextWrapping.Wrap, Foreground = Ink, FontSize = 14, LineHeight = 21,
                Margin = new Thickness(0, 0, 8, 10) }
        });
        var window = Surface(Panel, Card(panel));
        window.Closed += (_, _) => details = null;
        Configure(window);
        details = window;
        var avatar = Bounds(pet);
        var area = Forms.Screen.FromRectangle(avatar).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(pet).DpiScaleX;
        int width = (int)Math.Ceiling(Panel * scale);
        int gap = (int)Math.Round(Gap * scale);
        int left = avatar.Right + width + gap <= area.Right ? avatar.Right + gap : avatar.Left - gap - width;
        ShowPanel(window, Math.Max(area.Left, left), avatar.Top, area, scale);
    }

    static string ToolLabel(string tool) => tool switch
    {
        "mcp__openterminal__desktop_screenshot" => "Open Terminal · 桌面截图",
        "mcp__openterminal__info" => "Open Terminal · 设备信息",
        _ => tool
    };

    void UpdateStatus(Snapshot state)
    {
        showingCaption = false;
        HideCompanionBubble();
        DismissLocator();
        agentBubble = false;
        bool play = behavior.TakeReply(state, out var clip);
        if (!locked && (state.Status == "streaming" || play))
            sprite.SetExpression(state.Expression);
        sprite.SetStatus(state.Status, play && !locked ? clip : null);
        status = state.Status + (string.IsNullOrWhiteSpace(state.LastTool) ? "" : "+tool-receipt");
        expiry.Stop();
        string answer = state.Answer ?? "";
        if (state.Status == "completed" && !string.IsNullOrWhiteSpace(answer))
        {
            latestSpokenReply = state;
            if (!hidden && !locked && !TalkBusy && preferences.AutoSpeak && microphone is null && recognition is null && state.RequestId != handledAudio)
                Speak(state, reportError: false);
        }
        var characters = answer.EnumerateRunes().Take(81).ToArray();
        bool longAnswer = state.Status is "completed" or "streaming" && characters.Length > 80;
        expandedAnswer = longAnswer ? answer : null;
        reply.Text = state.Status switch
        {
            "queued" => "排队中…",
            "waiting" => "昭玥正在想…",
            "tool" => "正在使用 " + ToolLabel(state.Tool ?? "工具") + "…",
            "offline" => state.Error ?? "连接暂时中断，正在恢复…",
            "failed" => state.Error ?? "这轮没有完成。",
            _ => longAnswer ? string.Concat(characters.Take(80)) + "…" :
                string.IsNullOrWhiteSpace(answer) ? "这轮没有文字回复。" : answer
        };
        if (state.Status is "completed" or "failed" && !string.IsNullOrWhiteSpace(state.LastTool))
            reply.Text += "\n已调用 " + ToolLabel(state.LastTool);
        hasReply = true;
        if (state.Status is "completed" or "failed")
        {
            expiry.Interval = TimeSpan.FromSeconds(longAnswer ? 60 : 16);
            expiry.Start();
        }
        Layout();
        Sample();
    }

    void Layout(bool openInput = false)
    {
        if (hidden || dragging || quitting) return;
        Rect avatar = Bounds(pet);
        Rect area = Forms.Screen.FromRectangle(avatar).WorkingArea;
        double scale = VisualTreeHelper.GetDpi(pet).DpiScaleX;
        int pxGap = (int)Math.Round(Gap * scale);
        bool left = avatar.Right + pxGap + Panel * scale > area.Right;
        int panelX = left ? avatar.Left - pxGap - (int)Math.Round(Panel * scale) : avatar.Right + pxGap;
        panelX = Math.Clamp(panelX, area.Left, Math.Max(area.Left, area.Right - (int)Math.Ceiling(Panel * scale)));
        int y = avatar.Top;

        if (openInput || inputWindow.IsVisible)
        {
            ShowPanel(inputWindow, panelX, y, area, scale);
            y = Bounds(inputWindow).Bottom + pxGap;
        }
        if (!hasReply)
        {
            bubble.Hide();
            expand.Hide();
            LayoutCompanionOverlays();
            return;
        }
        ShowPanel(bubble, panelX, y, area, scale, inputWindow.IsVisible ? Bounds(inputWindow).Top - pxGap : null);
        if (expandedAnswer is null) { expand.Hide(); LayoutCompanionOverlays(); return; }
        Rect text = Bounds(bubble);
        int expandX = text.Right - (int)Math.Round(55 * scale);
        int expandY = text.Bottom + pxGap / 2;
        ShowPanel(expand, expandX, expandY, area, scale, text.Top - pxGap / 2);
        LayoutCompanionOverlays();
    }

    static void ShowPanel(Window window, int x, int y, Rect area, double scale, int? upperEdge = null)
    {
        var content = (UIElement)window.Content;
        content.Measure(new Size(window.Width, double.PositiveInfinity));
        int height = (int)Math.Ceiling(content.DesiredSize.Height * scale);
        if (y + height > area.Bottom && upperEdge.HasValue) y = upperEdge.Value - height;
        Move(window, x, Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height)));
        if (!window.IsVisible) window.Show();
    }

    void TrackDrag(Point point)
    {
        var delta = point - previousDragPoint;
        previousDragPoint = point;
        if (delta.LengthSquared == 0 || !preferences.Animate || sprite.Model is not { } model) return;
        if (swinging != model)
        {
            StopDragMotion();
            swinging = model;
            dragMotion = new DragMotion();
            dragTick = Stopwatch.GetTimestamp();
            model.RenderTransform = dragTransform;
            CompositionTarget.Rendering += RenderDrag;
        }
        // Pointer() reports physical pixels. The Viewbox renders the same artwork
        // at every pet scale, including when the drag crosses to another monitor.
        var dpi = VisualTreeHelper.GetDpi(pet);
        dragDelta.X += delta.X * PetWidth / (pet.Width * dpi.DpiScaleX);
        dragDelta.Y += delta.Y * PetHeight / (pet.Height * dpi.DpiScaleY);
    }

    void RenderDrag(object? sender, EventArgs args)
    {
        if (quitting || hidden || !preferences.Animate || swinging != sprite.Model || dragMotion == null)
        {
            StopDragMotion();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(dragTick, now).TotalSeconds;
        if (dt < 1.0 / 120) return;
        dragTick = now;
        // A short flick can start and end between two compositions. Consume its
        // motion once before going into the more strongly damped landing phase.
        var pose = dragMotion.Step(dt, dragDelta.X, dragDelta.Y, dragging || dragDelta.LengthSquared != 0);
        dragDelta = default;
        if (dragMotion.Settled)
        {
            StopDragMotion();
            return;
        }
        var matrix = Matrix.Identity;
        matrix.ScaleAt(pose.Scale, pose.Scale, DragPose.PivotX, DragPose.PivotY);
        matrix.RotateAt(pose.Degrees, DragPose.PivotX, DragPose.PivotY);
        matrix.Translate(pose.X, pose.Y);
        dragTransform.Matrix = matrix;
    }

    void StopDragMotion()
    {
        if (swinging == null) return;
        CompositionTarget.Rendering -= RenderDrag;
        swinging.ClearValue(UIElement.RenderTransformProperty);
        dragTransform.Matrix = Matrix.Identity;
        swinging = null;
        dragMotion = null;
        dragDelta = default;
    }

    void FinishDrag()
    {
        dragging = false;
        sprite.SetDragging(false);
        KeepVisible();
        SavePosition();
        Layout();
        Sample();
    }

    void KeepVisible()
    {
        var position = Bounds(pet);
        var area = Forms.Screen.FromRectangle(position).WorkingArea;
        Move(pet,
            Math.Clamp(position.Left, area.Left, Math.Max(area.Left, area.Right - position.Width)),
            Math.Clamp(position.Top, area.Top, Math.Max(area.Top, area.Bottom - position.Height)));
    }

    void DisplaysChanged(object? sender, EventArgs e) => pet.Dispatcher.InvokeAsync(() =>
    {
        if (!dragging && !quitting) { KeepVisible(); Layout(); }
    });

    IntPtr Hotkey(IntPtr hwnd, int msg, IntPtr key, IntPtr lp, ref bool handled)
    {
        if (msg == 0x0312 && hotkeys != null && !quitting)
        {
            if (hotkeys.Chat.Matches(key, lp)) ToggleInput();
            else if (hotkeys.Hide.Matches(key, lp)) ToggleHidden();
            else if (hotkeys.Talk.Matches(key, lp))
            {
                int version = talkVersion;
                pet.Dispatcher.InvokeAsync(() =>
                {
                    if (version == talkVersion && !quitting) PollTalk(hotkeyMessage: true);
                }, DispatcherPriority.Normal);
            }
            else return IntPtr.Zero;
            handled = true;
        }
        return IntPtr.Zero;
    }

    void Sample()
    {
        if (!sampled) return;
        using var process = Process.GetCurrentProcess();
        var rect = Bounds(pet);
        System.IO.File.AppendAllText(System.IO.Path.Combine(Backend.DirectoryPath, "native-diagnostics.tsv"),
            $"{DateTimeOffset.Now:O}\t{process.Id}\t{hidden}\t{process.TotalProcessorTime.TotalMilliseconds:F0}\t{process.WorkingSet64}" +
            $"\t{status}\t{inputWindow.IsVisible}\t{rect.X},{rect.Y},{rect.Width},{rect.Height}" +
            $"\t{sprite.IsAnimating}\t{sprite.FrameCount}\t{sprite.BlinkCount}\t{sprite.ReplyCount}\n");
    }

    async void Exit()
    {
        if (quitting) return;
        quitting = true;
        formTimer.Stop();
        SyncRhythm();
        StopDragMotion();
        Microsoft.Win32.SystemEvents.SessionSwitch -= SessionChanged;
        StopAgentWatch();
        StopLocalVision();
        DismissLocator();
        hotkeyRetry?.Stop();
        SyncHotkeys();
        gameAssist?.Cancel();
        talkAssist?.Cancel();
        talkRaw.Dispose();
        talkWindow?.Dispose();
        hotkeySettings?.Close();
        HideCompanionOverlays();
        var ending = companionPanel?.Session;
        companionPanel?.Close();
        backend.Audio.Warning -= AudioNotice;
        backend.TunnelLost -= AudioTunnelLost;
        CancelVoiceInput();
        StopSpeaking();
        replyVoice.Dispose();
        replyAudio.Dispose();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        sprite.Avatar?.Dispose();
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
        // Send both the microphone cancellation and the final observation text before closing the tunnel.
        var stopping = Task.WhenAll(talkCancellation, backend.Audio.Released, ending?.StopCompletion ?? Task.CompletedTask);
        if (!stopping.IsCompleted) await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromSeconds(2)));
        if (dictationTask is not null)
        {
            try { await dictationTask; }
            catch (Exception error) when (VoiceError(error) || error is OperationCanceledException) { }
        }
        Application.Current.Shutdown();
    }

    static void Configure(Window window, bool clickThrough = false)
    {
        var h = new WindowInteropHelper(window).EnsureHandle();
        int flags = GetWindowLong(h, -20) | 0x08000080; // NOACTIVATE | TOOLWINDOW
        SetWindowLong(h, -20, clickThrough ? flags | 0x20 : flags);
    }

    static Point Pointer() { GetCursorPos(out var p); return new Point(p.X, p.Y); }
    static Rect Bounds(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
        return Rect.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    static void Move(Window window, int x, int y) =>
        SetWindowPos(new WindowInteropHelper(window).EnsureHandle(), IntPtr.Zero, x, y, 0, 0, 0x0015);

    record SavedPosition(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
