using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Rect = System.Drawing.Rectangle;

namespace Zhaoyue;

sealed partial class Desktop
{
    Window? companionPill;
    Ellipse? companionDot;
    TextBlock? companionPillLabel;
    TextBlock? companionPillVision;
    Button? companionPillPause;
    Button? companionPillChat;
    Button? companionPillTalk;
    readonly DispatcherTimer companionPillGrace = new() { Interval = TimeSpan.FromMilliseconds(450) };

    Window? companionBubble;
    TextBlock? companionBubbleText;
    DispatcherTimer? companionBubbleTimer;
    string? activeSayId;
    long activeSayShownTick;
    readonly Button routeButton;
    bool showingCaption;
    string? respondingTo;
    long respondingAt;

    void UpdateInputRoute()
    {
        bool sharing = drafts.Sharing;
        routeButton.Content = sharing ? companionPanel?.Session.CanShareNow == true ? backend.Lite?.Config.SendImages == false ? "共享中 · 文字 ⇄" : "共享中 · 带画面 ⇄" : "共享中 · 纯文字 ⇄"
            : companionPanel?.Session.Active == true ? "单独私聊 ⇄" : backend.Mock ? "模拟私聊" : "私聊";
        routeButton.IsEnabled = companionPanel?.Session.Active == true;
        routeButton.ToolTip = (sharing ? "切回单独私聊，两边的草稿分别保留。" : "私聊不带画面。共享时可切换，草稿分别保留。")
            + "\n私聊或带画面提问时，可以说「@电脑 帮我查下显存」。";
    }

    void SwitchInputRoute()
    {
        if (composing || microphone != null || recognition != null || drafts.Grant == null) return;
        ClearRecordingRetry();
        drafts.Text = input.Text;
        drafts.Switch();
        ShowDraft();
        UpdateInputRoute();
        Keyboard.Focus(input);
    }

    void ShowPetCaption(string text, bool requiresShare = true)
    {
        if (hidden || locked || quitting || (requiresShare && companionPanel?.Session.Active != true)) return;
        HideCompanionBubble();
        agentBubble = false;
        showingCaption = hasReply = true;
        var runes = text.Trim().EnumerateRunes().Take(91).ToArray();
        expandedAnswer = runes.Length > 90 ? text : null;
        reply.Text = expandedAnswer == null ? text.Trim() : string.Concat(runes.Take(90)) + "…";
        expiry.Stop();
        expiry.Interval = TimeSpan.FromSeconds(expandedAnswer == null ? 15 : 35);
        expiry.Start();
        Layout();
    }

    void ClearCaption()
    {
        if (!showingCaption) return;
        expiry.Stop();
        hasReply = showingCaption = false;
        expandedAnswer = null;
        reply.Text = "";
        bubble.Hide();
        expand.Hide();
    }

    void SyncCompanion()
    {
        var session = companionPanel?.Session;
        sprite.SetSharedThinking(session?.Asking == true);
        if (drafts.Grant != session?.SessionKey)
        {
            respondingTo = null;
            HideCompanionBubble();
            RestoreInputRoute();
        }
        if (session != null && drafts.HasNext) DrainFollowUp(session);
        if (session is { Active: true } && (!session.CanShareNow || session.Snoozed || session.ServerState == "paused"))
            CancelNotices();
        if (session?.CanShareNow != true || session.Snoozed || session.Asking || session.ServerState == "paused" ||
            companionPanel?.IsVisible == true)
        {
            HideCompanionBubble();
            if (session?.CanShareNow != true)
            {
                respondingTo = null;
                ClearCaption();
            }
        }
        UpdateInputRoute();
        SyncHotkeys();
        UpdateCompanionPill();
    }

    void WireCompanionPanel(CompanionPanel panel)
    {
        panel.MiniStateChanged += SyncCompanion;
        panel.Session.SpeechEnabled = () => panel == companionPanel && preferences.AutoSpeak &&
            !locked && !hidden && !quitting && !TalkBusy && microphone == null && recognition == null &&
            playback == null && !clipPlaying;
        panel.Session.PlaySpeech = PlaySharedSpeech;
        panel.Session.SpeechFailed += () =>
        {
            if (panel == companionPanel && !locked && !hidden && !quitting)
                ShowNotice("这条共享回复暂时无法朗读，文字仍可查看。");
        };
        panel.PresentLine = say =>
        {
            if (panel != companionPanel) return PetAction.Skip;
            var action = PetBehaviorController.Decide(PetCue.ScreenLine, BehaviorState());
            if (action == PetAction.Bubble && !ShowCompanionBubble(say)) return PetAction.Skip;
            if (action is PetAction.Bubble or PetAction.Panel)
            {
                sprite.SetExpression(null, say.Emote);
                sprite.PlayReply(say.Emote);
            }
            if (action is PetAction.Bubble or PetAction.Panel && say.Text is { } line && backend.Lite is { } lite)
            {
                lite.Presented(line);
                LiteReadLine(line, sprite.ReplyMood);
            }
            return action;
        };
        panel.Session.SilentReaction += emote =>
        {
            if (panel == companionPanel &&
                PetBehaviorController.Decide(PetCue.ScreenReaction, BehaviorState()) == PetAction.Gesture)
                sprite.ReactSilently(emote);
        };
        panel.Session.ChatExchange += (_, answer, emote) =>
        {
            if (panel != companionPanel) return;
            if (respondingTo is { } id && Environment.TickCount64 - respondingAt < 90_000)
                panel.Session.RecordFeedback(id, "replied", (int)(Environment.TickCount64 - respondingAt));
            respondingTo = null;
            if (!locked)
            {
                sprite.SetExpression(panel.Session.ReplyExpression, emote);
                sprite.PlayReply(emote);
            }
            if (panel.Session.CanShareNow) { ShowPetCaption(answer); LiteReadLine(answer, sprite.ReplyMood); }
            else if (panel.IsCollapsedToPet && panel.Session.PrivacyPaused && !quitting && !hidden)
                panel.RestoreFromPet();
        };
        panel.Closed += (_, _) =>
        {
            HideCompanionOverlays();
            companionPanel = null;
            SyncCompanion();
        };
    }

    Button PillTalkButton()
    {
        var button = new Button
        {
            Width = 28, Padding = new Thickness(0, 2, 0, 2), Margin = new Thickness(4, 0, 0, 0),
            Focusable = false, ToolTip = "按住说话，松开发送。"+MicHint
        };
        PetTheme.StyleButton(button);
        SetButtonLabel(button, "\uE720", "", "按住"+MicName+"说话");
        bool held = false;
        void Finish(bool cancel)
        {
            if (!held) return;
            held = false; // ReleaseMouseCapture also raises LostMouseCapture.
            if (button.IsMouseCaptured) button.ReleaseMouseCapture();
            HoldTalkButton(false, cancel);
        }
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (held || TalkBusy || TalkSession is not { Ready: true }) return;
            if (!button.CaptureMouse())
            {
                ShowPetCaption("没能按住麦克风，请先松开鼠标再试。");
                return;
            }
            held = true;
            HoldTalkButton(true);
            if (talk?.Holding != true) Finish(cancel: true);
        };
        button.PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Finish(cancel: false);
        };
        button.LostMouseCapture += (_, _) => Finish(cancel: true);
        button.IsVisibleChanged += (_, _) => { if (!button.IsVisible) Finish(cancel: true); };
        button.IsEnabledChanged += (_, _) => { if (!button.IsEnabled) Finish(cancel: true); };
        return button;
    }

    Border BuildCompanionPill()
    {
        companionDot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = new SolidColorBrush(Color.FromRgb(46, 174, 112)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        companionPillLabel = new TextBlock
        {
            Text = "共享中",
            FontSize = 12,
            Foreground = Ink,
            LineHeight = 14, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        companionPillVision = new TextBlock
        {
            FontSize = 11, Foreground = PetTheme.Accent,
            LineHeight = 14, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        companionPillPause = MiniButton("暂停", () => companionPanel?.TogglePrivacyPause());
        companionPillChat = MiniButton("聊两句", async () =>
        {
            if (TalkBusy || companionPanel is not { IsCollapsedToPet: true } panel ||
                panel.Session is not { Ready: true, CanShareNow: true } session) return;
            var key = session.SessionKey;
            if (!await session.Ask(CompanionPanel.ConversationStarter, fromPreset: true) && key == session.SessionKey && session.CanShareNow)
                ShowNotice("这次没能聊起来，展开共享面板可以查看原因。");
        });
        companionPillChat.ToolTip = "让昭玥聊聊现在的画面";
        companionPillTalk = PillTalkButton();
        var expandBtn = MiniButton("展开", () => companionPanel?.RestoreFromPet(focusQuestion: true));
        expandBtn.ToolTip = "展开共享面板，查看对话、换画面或丢弃共享小结";
        var stopBtn = CompanionPanel.RememberButton(() => companionPanel?.StopSharing(remember: true), mini: true);
        stopBtn.Margin = new Thickness(0);

        // Reserve the buttons' natural width. Only the shared window title may trim.
        var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(companionDot);
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(companionPillTalk);
        controls.Children.Add(companionPillChat);
        controls.Children.Add(companionPillPause);
        controls.Children.Add(expandBtn);
        controls.Children.Add(new Border { Width = 1, Height = 18, Background = PetTheme.Line, Margin = new Thickness(8, 0, 8, 0) });
        controls.Children.Add(stopBtn);
        DockPanel.SetDock(controls, Dock.Right);
        row.Children.Add(controls);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(companionPillLabel);
        labels.Children.Add(companionPillVision);
        row.Children.Add(labels);

        return Card(row, pad: 6);
    }

    void EnsureCompanionPill()
    {
        if (companionPill is not null) return;
        companionPill = Surface(370, BuildCompanionPill());
        companionPill.UseLayoutRounding = true;
        companionPill.SnapsToDevicePixels = true;
        Configure(companionPill);

        // The pet and the controls are separate windows with a small gap between them.
        sprite.MouseEnter += (_, _) => CompanionHoverChanged();
        sprite.MouseLeave += (_, _) => CompanionHoverChanged();
        sprite.GotMouseCapture += (_, _) => HideCompanionPill();
        companionPill.MouseEnter += (_, _) => CompanionHoverChanged();
        companionPill.MouseLeave += (_, _) => CompanionHoverChanged();
        companionPill.IsMouseCaptureWithinChanged += (_, _) => CompanionHoverChanged();
        companionPillGrace.Tick += (_, _) =>
        {
            companionPillGrace.Stop();
            if (!CompanionHovered) HideCompanionPill();
        };
    }

    bool CompanionHovered => sprite.IsMouseOver ||
        companionPill is { IsMouseOver: true } or { IsMouseCaptureWithin: true };

    void CompanionHoverChanged()
    {
        if (CompanionHovered)
        {
            companionPillGrace.Stop();
            if (companionPill?.IsVisible == false) LayoutCompanionOverlays();
        }
        else if (companionPill?.IsVisible == true && !companionPillGrace.IsEnabled)
            companionPillGrace.Start();
    }

    void HideCompanionPill()
    {
        companionPill?.Hide();
        companionPillGrace.Stop();
    }

    void EnsureCompanionBubble()
    {
        if (companionBubble is not null) return;
        companionBubbleText = new TextBlock
        {
            Foreground = Ink,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13.5,
            LineHeight = 20,
            Cursor = Cursors.Hand,
            ToolTip = "单击直接回复昭玥"
        };
        companionBubbleText.MouseLeftButtonUp += (_, _) =>
        {
            respondingTo = activeSayId;
            respondingAt = activeSayShownTick;
            HideCompanionBubble();
            if (!inputWindow.IsVisible) ToggleInput();
            if (!drafts.Sharing) SwitchInputRoute();
        };

        var snoozeBtn = MiniButton("嘘 30分", () =>
        {
            int afterMs = (int)Math.Max(0, Environment.TickCount64 - activeSayShownTick);
            companionPanel?.Session.RecordFeedback(activeSayId, "dismissed", afterMs);
            companionPanel?.Session.Snooze(30);
            HideCompanionBubble();
        });
        var dismissBtn = MiniButton("×", () =>
        {
            int afterMs = (int)Math.Max(0, Environment.TickCount64 - activeSayShownTick);
            companionPanel?.Session.RecordFeedback(activeSayId, "dismissed", afterMs);
            HideCompanionBubble();
        });
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0)
        };
        footer.Children.Add(new TextBlock
        {
            Text = "点文字可回复",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(138, 108, 160)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        footer.Children.Add(snoozeBtn);
        footer.Children.Add(dismissBtn);

        var body = new StackPanel();
        body.Children.Add(companionBubbleText);
        body.Children.Add(footer);

        companionBubble = Surface(290, Card(body, pad: 10));
        Configure(companionBubble);
        companionBubbleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        companionBubbleTimer.Tick += (_, _) => HideCompanionBubble();
    }

    static Button MiniButton(string label, Action action)
    {
        var b = new Button
        {
            Content = label,
            FontSize = 11,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(4, 0, 0, 0),
            Foreground = Ink,
            Background = new SolidColorBrush(Color.FromRgb(244, 234, 250)),
            BorderBrush = Line,
            Cursor = Cursors.Hand
        };
        PetTheme.StyleButton(b);
        b.Click += (_, _) => action();
        return b;
    }

    void UpdateCompanionPill()
    {
        if (hidden || quitting || companionPanel is not { IsCollapsedToPet: true } panel || !panel.Session.Active)
        {
            HideCompanionPill();
            return;
        }
        EnsureCompanionPill();
        var s = panel.Session;
        string stateText;
        Color dotColor;
        if (!s.Ready && !s.Asking && !s.PrivacyPaused)
        {
            stateText = "连接中";
            dotColor = Color.FromRgb(126, 84, 186);
        }
        else if (!s.CanShareNow)
        {
            stateText = "暂停";
            dotColor = Color.FromRgb(218, 152, 42);
        }
        else if (s.Asking)
        {
            stateText = "思考";
            dotColor = Color.FromRgb(126, 84, 186);
        }
        else if (talk is { } currentTalk)
        {
            stateText = !currentTalk.Holding ? "转写中" : currentTalk.Mic.Ready ? MicName+"录音" : "连接"+MicName;
            dotColor = Color.FromRgb(200, 65, 95);
        }
        else if (s.AutomaticPrivacy)
        {
            stateText = backend.Lite?.Config.SendImages == false ? "隐私保护" : "手动发图";
            dotColor = Color.FromRgb(218, 152, 42);
        }
        else if (s.ServerState == "degraded")
        {
            stateText = "降级";
            dotColor = Color.FromRgb(218, 114, 54);
        }
        else if (s.ServerState == "paused")
        {
            stateText = "静默";
            dotColor = Color.FromRgb(150, 136, 166);
        }
        else
        {
            stateText = "共享中";
            dotColor = Color.FromRgb(46, 174, 112);
        }

        string source = string.IsNullOrWhiteSpace(s.CurrentTitle) ? panel.SourceLabel : s.CurrentTitle;
        string title = !s.CanShareNow || s.AutomaticPrivacy || string.IsNullOrWhiteSpace(source) ? "" : " · " + source;
        companionDot!.Fill = new SolidColorBrush(dotColor);
        companionPillLabel!.Text = stateText + title;
        string vision = s.LocalVisionStatus;
        companionPillVision!.Text = localInput.Warm ? "麦克风预热中" : localInput.Error!=null ? "麦克风异常" : vision == "本地观察不可用" ? "1B 不可用" : "1B " + vision;
        string help = s.RouteLabel + "\n" + (backend.Lite?.Config is { } lite ? lite.ScreenHint : CompanionPanel.VisionHelp(vision));
        System.Windows.Automation.AutomationProperties.SetHelpText(companionPillVision, help);
        companionPillVision.ToolTip = companionPillLabel.ToolTip = stateText + title + "\n" + help + (talkInput.Shortcut is { } shortcut
            ? $"\n按住 {shortcut} 说话，松开发送。{MicHint}" : "");
        companionPillPause!.Content = s.PrivacyPaused ? "恢复" : "暂停";
        companionPillPause.ToolTip = s.PrivacyPaused ? "恢复画面共享" : "暂停取帧和上传";
        companionPillChat!.IsEnabled = s.Ready && s.CanShareNow && !TalkBusy;
        var micButton = companionPillTalk!;
        micButton.ToolTip="按住说话，松开发送。"+MicHint;
        micButton.IsEnabled = TalkSession != null && (micButton.IsMouseCaptured || (s.Ready && !TalkBusy));
        bool recording = talk?.Holding == true;
        micButton.Background = recording ? companionDot.Fill : PetTheme.Tint;
        micButton.Foreground = recording ? Brushes.White : PetTheme.Accent;
        LayoutCompanionOverlays();
    }

    bool ShowCompanionBubble(CompanionSay say)
    {
        if (string.IsNullOrWhiteSpace(say.Id) || string.IsNullOrWhiteSpace(say.Text)) return false;
        EnsureCompanionBubble();
        activeSayId = say.Id;
        activeSayShownTick = Environment.TickCount64;
        string prefix = say.Emote switch
        {
            "cheer" => "✨ ",
            "amused" => "😄 ",
            "curious" => "👀 ",
            "worried" => "💭 ",
            "sleepy" => "🌙 ",
            "focused" => "🎯 ",
            _ => ""
        };
        companionBubbleText!.Text = prefix + say.Text.Trim();
        companionBubbleTimer!.Stop();
        companionBubbleTimer.Start();
        LayoutCompanionOverlays();
        if (companionBubble?.IsVisible == true) return true;
        HideCompanionBubble();
        return false;
    }

    void HideCompanionBubble()
    {
        companionBubbleTimer?.Stop();
        companionBubble?.Hide();
        activeSayId = null;
    }

    void HideCompanionOverlays()
    {
        HideCompanionPill();
        HideCompanionBubble();
    }

    void LayoutCompanionOverlays()
    {
        if (hidden || dragging || quitting) return;
        Rect avatar = Bounds(pet);
        Rect area = Forms.Screen.FromRectangle(avatar).WorkingArea;
        double scale = VisualTreeHelper.GetDpi(pet).DpiScaleX;
        int pxGap = (int)Math.Round(Gap * scale);

        if (companionPill is not null && companionPanel is { IsCollapsedToPet: true } p && p.Session.Active &&
            !pressed && !sprite.IsMouseCaptured && !locked && (CompanionHovered || companionPillGrace.IsEnabled))
        {
            int pillW = (int)Math.Ceiling(companionPill.Width * scale);
            int pillX = Math.Clamp(avatar.Right - pillW, area.Left, Math.Max(area.Left, area.Right - pillW));
            int pillY = avatar.Bottom + pxGap / 2;
            ShowPanel(companionPill, pillX, pillY, area, scale, avatar.Top - pxGap / 2);
        }

        if (companionBubble is not null && !string.IsNullOrEmpty(activeSayId))
        {
            int bWidth = (int)Math.Ceiling(companionBubble.Width * scale);
            bool left = avatar.Right + pxGap + bWidth > area.Right;
            int bx = left ? avatar.Left - pxGap - bWidth : avatar.Right + pxGap;
            bx = Math.Clamp(bx, area.Left, Math.Max(area.Left, area.Right - bWidth));
            int by = avatar.Top;
            ShowPanel(companionBubble, bx, by, area, scale, avatar.Top - pxGap);
        }
    }
}
