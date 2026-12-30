using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

sealed class CompanionSession(CompanionApi api, Dispatcher dispatcher,
    Func<ShareWindow, IWindowCapture>? createCapture = null,
    Func<ShareWindow?, bool, bool, LocalTelemetry>? sampleTelemetry = null)
{
    long lastPanelTypingTick;
    Run? current;
    int generation;
    Func<ILocalVisionWorker>? visionFactory;

    internal string LocalVisionStatus => current switch
    {
        _ when visionFactory == null => "已关闭",
        null or { Id: null } => "待共享",
        { Paused: true } => "已卸载",
        { Idle: true } => "空闲暂停",
        { Vision.Retrying: true } => "重试中",
        { Vision.Failed: true } => "本地观察不可用",
        { Vision.Loading: true } => "加载中",
        { Vision.Loaded: not true } => "已卸载",
        { Vision.PrivacyStatus: string state } => state,
        { Background: true } => "待前台",
        { LastFrameAt: var at } when at == TimeSpan.Zero => "等画面",
        { Vision.TextOnly: true } => "延迟记录",
        { Vision.Observing: true } => "观察中",
        _ => "已加载"
    };

    void PublishVision(Run run)
    {
        if (current != run || run.VisionLabel == LocalVisionStatus) return;
        run.VisionLabel = LocalVisionStatus;
        StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
    }

    async Task LoadVision(Run run, LocalVision vision)
    {
        var loading = vision.EnsureLoaded(run.Clock.Elapsed);
        PublishVision(run);
        await loading;
        if (run.Vision == vision) PublishVision(run);
    }

    internal void SetLocalVision(Func<ILocalVisionWorker>? create)
    {
        visionFactory = create;
        if (current is not { } run)
        {
            StateChanged?.Invoke("idle", false);
            return;
        }
        // The gateway keeps the latest snapshot until the source epoch changes.
        // Discard in-flight pixels and live clues, preserving only the optional recap.
        ClearFrames(run);
        Preview?.Invoke(null, "本地观察设置已更新。");
        run.Vision = create == null ? null : new LocalVision(create);
        if (CanShareNow && run.Vision != null) RefreshTelemetry(run);
        PublishVision(run);
    }

    internal object? SessionKey => current;
    internal bool Active => current is not null;
    internal Task StopCompletion { get; private set; } = Task.CompletedTask;
    internal bool Ready => current is { Id: not null, Capture: not null, Asking: false };
    internal bool CanShareNow => current is { Id: not null, Capture: not null, CaptureClosed: false, Paused: false } run &&
        DateTimeOffset.UtcNow < run.Ends && run.Target is not { Available: false };
    internal bool Snoozed => current is { } run && run.Delivery.Snoozed(run.Clock.Elapsed);
    internal bool Asking => current?.Asking == true;
    internal bool PrivacyPaused => current?.PrivacyPaused == true;
    internal bool AutomaticPrivacy => current?.Vision?.Sensitive == true;
    internal bool Indefinite => current?.Indefinite == true;
    internal string ServerState => current?.ServerState ?? "idle";
    internal string RouteLabel => current?.RouteLabel ?? "";
    internal string CurrentTitle => current is { Paused: false } run ? run.LastAuthorizedTitle ?? "" : "";
    internal TimeSpan Remaining => current is { } run ? run.Ends - DateTimeOffset.UtcNow : TimeSpan.Zero;

    internal event Action<string>? Status;
    internal event Action<string>? Activity;
    internal System.Text.Json.JsonElement? ReplyExpression { get; private set; }
    internal event Action<string, string, string?>? ChatExchange;
    internal Func<CompanionSay, bool>? PresentSay { get; set; }
    internal event Action<CompanionSay>? Spoken;
    internal Func<bool>? SpeechEnabled { get; set; }
    internal Func<byte[], CancellationToken, Task>? PlaySpeech { get; set; }
    internal event Action? SpeechFailed;
    internal event Action<string>? SilentReaction;
    internal event Action<string, bool>? StateChanged;
    internal event Action<BitmapSource?, string>? Preview;

    sealed class Run(ShareWindow? target, TimeSpan duration, bool indefinite, bool shareScreen, string chattiness)
    {
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal readonly DateTimeOffset Ends = DateTimeOffset.UtcNow + duration;
        internal readonly CancellationTokenSource Cancel = new();
        internal readonly CompanionFrames Frames = new();
        internal readonly CompanionDelivery Delivery = new();
        internal int PendingSnoozeMinutes;
        internal LocalVision? Vision;
        internal string? VisionLabel;
        internal string? RouteLabel;
        internal bool Background, Idle;
        internal ShareWindow? Target = target;
        internal bool Indefinite { get; } = indefinite;
        internal bool ShareScreen = shareScreen;
        internal IWindowCapture? Capture;
        internal volatile IWindowCapture? ClosedSource;
        internal bool CaptureClosed => ClosedSource != null && ClosedSource == Capture;
        internal CancellationTokenSource? ObserveCancel;
        internal CancellationTokenSource? ImageAskCancel;
        internal bool Voice;
        internal int SpeechRevision;
        internal string? SpeakingNoteId;
        internal CancellationTokenSource? SpeechCancel;
        internal byte[]? TalkFrame;
        internal byte[]? MarkedFrame;
        internal bool TalkPending;
        internal bool DiscardBufferedFrame;
        internal int FrameGeneration;
        internal string? Id;
        internal bool Observing;
        internal bool Asking;
        internal bool PrivacyPaused;
        internal bool ServerObservePaused;
        internal bool SensitivePaused;
        internal bool ServerSensitive;
        internal int SensitiveVersion;
        internal bool Paused => PrivacyPaused || SensitivePaused || ServerSensitive;
        internal bool ObservePaused => Paused || ServerObservePaused || ServerState == "paused";
        internal string Chattiness { get; } = chattiness;
        internal string ServerState = "active";
        internal string? LastAuthorizedTitle;
        internal readonly ObservationSchedule Schedule = new();
        internal int RoundId;
        internal TimeSpan LastFrameAt;
    }

    bool Typing => CompanionTelemetry.RecentlyTyping(Environment.TickCount64, Volatile.Read(ref lastPanelTypingTick));

    internal void NotifyPanelTyping()
    {
        Volatile.Write(ref lastPanelTypingTick, Environment.TickCount64);
        if (current is { } run)
        {
            Interrupt(run);
        }
    }

    void OnAppInput(object sender, PreProcessInputEventArgs e)
    {
        // WPF input on this dispatcher's own windows only, never a global keyboard listener.
        if (e.StagingItem.Input is KeyEventArgs key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent) NotifyPanelTyping();
    }

    internal bool CheckTalkPrivacy()
    {
        if (current is not { } run || !Check(run) || !CanShareNow) return false;
        RefreshTelemetry(run);
        return current == run && CanShareNow;
    }

    internal void PinTalkFrame()
    {
        ClearTalkFrame();
        if (!CheckTalkPrivacy() || current is not { } run) return;
        // Leave the floor to the speaker through recording and transcription,
        // including when no fresh pin is available yet.
        Interrupt(run);
        run.TalkPending = true;
        run.TalkFrame = RecentFrame(run);
    }

    internal byte[]? MarkFrame(System.Windows.Point point)
    {
        if (!CheckTalkPrivacy() || current is not { } run || RecentFrame(run) is not { } frame) return null;
        return run.MarkedFrame = CompanionPointer.Mark(frame, point);
    }

    internal void ClearMarker()
    {
        if (current is { } run) run.MarkedFrame = null;
    }

    internal void ClearTalkFrame()
    {
        if (current is not { } run) return;
        run.TalkFrame = null;
        run.TalkPending = false;
    }

    static byte[]? RecentFrame(Run run)
    {
        var now = run.Clock.Elapsed;
        return run.LastFrameAt != TimeSpan.Zero && now - run.LastFrameAt < TimeSpan.FromSeconds(2.5)
            ? run.Frames.Single(now) : null;
    }

    static void Interrupt(Run run)
    {
        run.Delivery.Invalidate();
        run.ObserveCancel?.Cancel();
        run.Vision?.Interrupt();
    }

    static void ResetVision(Run run)
    {
        run.Schedule.PreserveText();
        run.Vision?.Reset();
    }

    static void ClearFrames(Run run)
    {
        StopSpeech(run);
        run.FrameGeneration++;
        ResetVision(run);
        run.MarkedFrame = null;
        run.Frames.Clear();
        run.LastFrameAt = TimeSpan.Zero;
        run.TalkFrame = null;
        run.TalkPending = false;
        // Only streaming sources can retain a frame across a pause.
        run.DiscardBufferedFrame = run.Capture is not (LocalScreenCapture or DirectWindowCapture);
        run.Delivery.Invalidate();
        run.ObserveCancel?.Cancel();
        run.ImageAskCancel?.Cancel();
    }

    LocalTelemetry RefreshTelemetry(Run run)
    {
        var sample = (sampleTelemetry ?? CompanionTelemetry.Sample)(run.Target, run.ShareScreen, Typing);
        if (run.SpeakingNoteId != null && (!sample.SharedFg || sample.IdleSec >= 600)) StopSpeech(run);
        run.LastAuthorizedTitle = sample.AuthorizedTitle;
        if (run.SensitivePaused != sample.TitleSensitive)
        {
            run.SensitivePaused = sample.TitleSensitive;
            if (run.SensitivePaused)
            {
                ClearFrames(run);
                Preview?.Invoke(null, "检测到敏感内容，已暂停取帧与观察。");
            }
            StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
        }
        if (current == run && run.Vision is { } vision && CanShareNow)
        {
            run.Background = !sample.SharedFg;
            run.Idle = sample.IdleSec >= 600;
            if (run.Idle)
            {
                vision.Suspend();
                PublishVision(run);
            }
            else
            {
                // A window can lose focus simply because its owner opened the panel.
                // Keep weights warm but do not classify it or deliver late reactions.
                if (run.Background) vision.Interrupt();
                _ = LoadVision(run, vision);
            }
        }
        return sample;
    }

    bool CanInterrupt(Run run) => current == run && CanShareNow && !run.Asking && !run.TalkPending &&
        !run.ObservePaused && run.Vision is not { Sensitive: true } && !Typing;

    internal void StopSpeech()
    {
        if (current is { } run) StopSpeech(run);
    }

    static void StopSpeech(Run run)
    {
        run.SpeechRevision++;
        var pending = run.SpeechCancel;
        run.SpeechCancel = null;
        run.SpeakingNoteId = null;
        pending?.Cancel();
    }

    async Task Speak(Run run, string? voiceId, bool automatic, Task? talkFinished = null)
    {
        if (!run.Voice || !CompanionApi.ValidId(voiceId) || current != run || run.SpeechCancel != null ||
            PlaySpeech is not { } play) return;
        using var pending = new CancellationTokenSource();
        run.SpeechCancel = pending;
        run.SpeakingNoteId = automatic ? voiceId : null;
        int epoch = run.FrameGeneration;
        // Typing a question can move focus from the game into our own panel.
        // Only unsolicited speech requires the shared window to remain foreground.
        bool Allowed() => current == run && epoch == run.FrameGeneration &&
            !run.Asking && !run.TalkPending && !Snoozed && SpeechEnabled?.Invoke() == true &&
            CheckTalkPrivacy() && run.SpeechCancel == pending && (!automatic || CanInterrupt(run));
        try
        {
            // A dispatcher turn alone doesn't guarantee the transcription owner has
            // completed its asynchronous cleanup. Keep any waiting speech cancellable.
            if (talkFinished != null) await talkFinished.WaitAsync(pending.Token);
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (pending.IsCancellationRequested) return;
            if (!Allowed()) return;
            var pcm = await api.Voice(run.Id!, voiceId!, epoch, pending.Token);
            if (Allowed()) await play(pcm, pending.Token);
        }
        catch (Exception error) when (Expected(error) || error is CompanionBusy or VoiceUnavailable)
        {
            if (!pending.IsCancellationRequested && current == run &&
                error is not CompanionRequestFailure { Code: "companion_voice_cancelled" or "companion_voice_unavailable" })
                SpeechFailed?.Invoke();
        }
        finally
        {
            if (run.SpeechCancel == pending)
            {
                run.SpeechCancel = null;
                run.SpeakingNoteId = null;
            }
        }
    }

    void Deliver(Run run, int ticket, CompanionSay? say = null, CompanionObservation? observation = null,
        TimeSpan requestedAt = default)
    {
        if (current != run || (say is null && observation is null)) return;
        var sample = RefreshTelemetry(run);
        bool allowed = CanInterrupt(run) && sample.SharedFg && !sample.Typing && sample.IdleSec < 600;
        if (run.Delivery.DisplayAck && say != null)
        {
            // Only the component actually displaying the line can confirm it.
            run.Delivery.Present(ticket, requestedAt, run.Clock.Elapsed, allowed, say, line =>
            {
                if (PresentSay?.Invoke(line) != true) return false;
                _ = Speak(run, line.Id, automatic: true);
                return true;
            });
            return;
        }
        var accepted = run.Delivery.Take(ticket, run.Clock.Elapsed, allowed, say, observation);
        if (accepted?.Text is not null)
        {
            if (PresentSay is { } present)
            {
                if (present(accepted)) _ = Speak(run, accepted.Id, automatic: true);
            }
            else Spoken?.Invoke(accepted);
        }
        else if (accepted?.Emote is { } emote) SilentReaction?.Invoke(emote);
    }

    internal void SetPrivacyPaused(bool paused)
    {
        if (current is not { } run || run.PrivacyPaused == paused) return;
        run.PrivacyPaused = paused;
        if (paused)
        {
            ClearFrames(run);
            Preview?.Invoke(null, "已暂停取帧和上传，恢复后可以继续看。");
            Status?.Invoke("已开启隐私暂停。");
        }
        else
        {
            RefreshTelemetry(run);
            Preview?.Invoke(null, "正在恢复画面预览…");
            Status?.Invoke("已恢复画面共享。");
        }
        StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
    }

    internal void Snooze(int minutes)
    {
        if (minutes <= 0 || current is not { } run) return;
        run.Delivery.Snooze(run.Clock.Elapsed, minutes);
        StopSpeech(run);
        run.Vision?.Interrupt();
        run.ObserveCancel?.Cancel();
        run.PendingSnoozeMinutes = Math.Max(run.PendingSnoozeMinutes, minutes);
        Status?.Invoke($"已静音主动搭话 {minutes} 分钟。");
        StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
    }

    internal void RecordFeedback(string? noteId, string action, int afterMs)
    {
        if (action == "dismissed" && noteId != null && current?.SpeakingNoteId == noteId) StopSpeech();
        if (action is "dismissed" or "replied") current?.Delivery.Record(noteId, action, afterMs);
    }

    internal Task Start(ShareWindow window, string? goal, int minutes, string chattiness = "normal") =>
        Start(window, null, goal, minutes, chattiness, shareScreen: false);

    internal Task Start(IWindowCapture granted, string? goal, int minutes, string chattiness = "normal", bool shareScreen = false) =>
        Start(null, granted, goal, minutes, chattiness, shareScreen);

    async Task Start(ShareWindow? window, IWindowCapture? granted, string? goal, int minutes, string chattiness, bool shareScreen)
    {
        if (current is not null || window is { Available: false } || minutes is not (0 or 15 or 30 or 60 or 120))
        {
            granted?.Dispose();
            return;
        }
        bool indefinite = minutes == 0;
        var run = new Run(window, TimeSpan.FromMinutes(indefinite ? 240 : minutes), indefinite, shareScreen, chattiness);
        if (visionFactory != null) run.Vision = new LocalVision(visionFactory);
        current = run;
        InputManager.Current.PreProcessInput += OnAppInput;
        generation++;
        if (granted is not null) Attach(run, granted);
        Status?.Invoke("正在建立画面共享…");
        StateChanged?.Invoke("starting", false);
        try
        {
            var opened = await api.Start(goal, minutes, chattiness, run.Cancel.Token);
            if (!CompanionApi.ValidId(opened?.Id)) throw new InvalidDataException("陪伴服务没有返回会话编号。");
            string id = opened!.Id!;
            if (current != run)
            {
                await StopRemote(id, -1, remember: false);
                return;
            }
            run.Id = id;
            run.RouteLabel = api.Mock ? "模拟共享" : opened.RouteLabel;
            run.Voice = opened.Voice;
            run.Delivery.HeartbeatOnly = opened.DeliveryVersion >= 2;
            run.Delivery.DisplayAck = run.Delivery.HeartbeatOnly && opened.DisplayAck;
            if (!string.IsNullOrWhiteSpace(opened.State)) run.ServerState = opened.State;
            if (!Check(run)) return;
            if (window is not null)
                Attach(run, CreateWindowCapture(window));
            RefreshTelemetry(run);
            Status?.Invoke(indefinite ? "正在陪伴（直到手动关闭）。" : "正在共享所选画面。");
            StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
            _ = Expire(run, run.Cancel.Token);
            _ = Heartbeat(run, run.Cancel.Token);
            _ = Sample(run, run.Cancel.Token);
        }
        catch (VoiceUnavailable error)
        {
            if (current == run) Stop(error.Message, remember: false);
        }
        catch (CompanionBusy)
        {
            if (current == run) Stop("陪伴服务正忙，请稍后重新选择。", remember: false);
        }
        catch (UnauthorizedAccessException)
        {
            if (current == run) Stop("Windows 拒绝此窗口的图形采集权限，共享已停止。", remember: false);
        }
        catch (Exception error) when (Expected(error))
        {
            if (current == run) Stop("无法开始共享，请检查窗口和陪伴服务。", remember: false);
        }
    }

    IWindowCapture CreateWindowCapture(ShareWindow window) =>
        createCapture is null ? new DirectWindowCapture(window) : createCapture(window);

    internal bool SwitchSource(ShareWindow? window, IWindowCapture? screen, bool resume)
    {
        if (!Ready || current is not { PrivacyPaused: true } run || !Check(run) ||
            (window is null) == (screen is null) || window is { Available: false })
        {
            screen?.Dispose();
            return false;
        }
        var replacement = screen ?? CreateWindowCapture(window!);
        var previous = run.Capture!;
        ClearFrames(run);
        run.Target = window;
        run.ShareScreen = screen != null;
        run.LastAuthorizedTitle = null;
        run.DiscardBufferedFrame = false;
        Attach(run, replacement);
        previous.Dispose();
        RefreshTelemetry(run);
        if (resume) SetPrivacyPaused(false);
        else StateChanged?.Invoke(run.ServerState, true);
        return true;
    }

    void Attach(Run run, IWindowCapture capture)
    {
        run.Capture = capture;
        capture.Closed += () =>
        {
            if (run.Capture != capture) return;
            run.ClosedSource = capture;
            dispatcher.InvokeAsync(() =>
            {
                if (current == run && run.Capture == capture) Stop("共享来源已关闭或显示器已变更。");
            }, DispatcherPriority.Send);
        };
    }

    // Unexpected stops may enter the temporary inbox, never long-term memory.
    internal void Stop(string reason, bool showSummary = false, bool remember = false,
        bool pending = true, string pendingReason = "disconnected")
    {
        if (current is not { } run) return;
        pending &= !remember;
        current = null;
        InputManager.Current.PreProcessInput -= OnAppInput;
        ClearFrames(run);
        run.Cancel.Cancel();
        try { run.Capture?.Dispose(); }
        catch (COMException) { }
        run.Capture = null;
        Status?.Invoke(reason);
        StateChanged?.Invoke("idle", false);
        Preview?.Invoke(null, "");
        if (run.Id is string id)
            StopCompletion = StopRemote(id, showSummary || pending ? generation : -1, remember,
                run.Delivery.Snapshot(), pending, run.Schedule.ForStop, pendingReason, reason);
        run.Cancel.Dispose();
    }

    async Task StopRemote(string id, int summaryGeneration, bool remember, CompanionFeedback[]? feedback = null,
        bool pending = false, string? observations = null, string? pendingReason = null, string? stopMessage = null)
    {
        CompanionStopped? ended = null;
        try
        {
            ended = await api.Stop(id, remember, feedback, pending, observations, pendingReason);
        }
        catch (Exception error) when (error is CompanionBusy || Expected(error)) { }
        if (current != null || summaryGeneration != generation) return;
        string result = ended switch
        {
            { Remembered: true } => "已记下这次共享的小结。",
            { Pending: true } => "小结暂存 7 天，可在「记忆与待办 → 共享待确认」接受。",
            { Pending: false, Remembered: false } when pending => "本次没有可暂存的内容。",
            { Pending: false, Remembered: false } when remember => "本次没有保存小结。",
            { Pending: false, Remembered: false } => "已丢弃共享小结，主会话问答仍保留。",
            _ => "未收到服务端确认，可到「记忆与待办 → 共享待确认」查看。"
        };
        if (api.Lite)
            result = ended == null ? "本机保存失败，请检查数据目录。" :
                ended.Pending == true ? "文字暂存 7 天，在「更多 → 本地记忆与共享待确认」中处理。" :
                !pending && !remember ? "已丢弃本次共享记录。" : result;
        Status?.Invoke(pending ? stopMessage + result : result);
        if (ended?.Remembered == true && !string.IsNullOrWhiteSpace(ended.Summary))
            Activity?.Invoke(ended.Summary);
    }

    bool Check(Run run)
    {
        if (current != run) return false;
        if (run.CaptureClosed)
        {
            Stop("共享窗口或共享流已关闭。");
            return false;
        }
        if (DateTimeOffset.UtcNow >= run.Ends)
        {
            Stop(run.Indefinite ? "本次陪伴已达 4 小时上限，已自动停止。" : "共享时间已到。", pendingReason: "expired");
            return false;
        }
        if (run.Target is not { Available: false }) return true;
        Stop("所选窗口已关闭、隐藏或最小化。");
        return false;
    }

    async Task Expire(Run run, CancellationToken token)
    {
        try
        {
            var remaining = run.Ends - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
            if (current == run) Stop(run.Indefinite ? "本次陪伴已达 4 小时上限，已自动停止。" : "共享时间已到。", pendingReason: "expired");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    async Task Heartbeat(Run run, CancellationToken token)
    {
        int consecutiveFailures = 0;
        try
        {
            while (Check(run))
            {
                var telemetry = RefreshTelemetry(run);

                var feedbackBatch = run.Delivery.Snapshot(heartbeat: true);
                int snooze = run.PendingSnoozeMinutes;

                var req = new CompanionHeartbeatRequest(
                    telemetry.Typing,
                    telemetry.IdleSec,
                    telemetry.SharedFg,
                    telemetry.Fullscreen,
                    telemetry.TitleSensitive || run.PrivacyPaused,
                    snooze,
                    feedbackBatch,
                    run.FrameGeneration,
                    run.Paused || run.Vision?.Sensitive == true ? null : run.Schedule.ForHeartbeat);

                try
                {
                    var requestedAt = run.Clock.Elapsed;
                    int ticket = run.Delivery.Begin(requestedAt, CanInterrupt(run));
                    int sensitiveVersion = run.SensitiveVersion;
                    var reply = await api.Heartbeat(run.Id!, req, token);
                    if (req.SourceEpoch == run.FrameGeneration) run.Schedule.Confirm(req.Observations);
                    run.Delivery.Confirm(feedbackBatch);
                    if (snooze == run.PendingSnoozeMinutes) run.PendingSnoozeMinutes = 0;
                    consecutiveFailures = 0;
                    if (reply is not null && Check(run))
                    {
                        string nextState = string.IsNullOrWhiteSpace(reply.State) ? "active" : reply.State;
                        bool changed = nextState != run.ServerState || run.ServerSensitive != reply.Sensitive;
                        bool wasPaused = run.ObservePaused;
                        run.ServerState = nextState;
                        run.ServerObservePaused = reply.ObserveHint?.Paused == true;
                        if (reply.Sensitive && !run.ServerSensitive)
                        {
                            run.ServerSensitive = true;
                            run.Schedule.DropSource();
                            ClearFrames(run);
                            Preview?.Invoke(null, "画面可能含敏感内容，已暂停画面共享。");
                        }
                        else if (!reply.Sensitive && run.SensitiveVersion == sensitiveVersion) run.ServerSensitive = false;
                        if (!wasPaused && run.ObservePaused)
                        {
                            if (run.SpeakingNoteId != null) StopSpeech(run);
                            // A cloud speech pause (including snooze) is not a privacy pause.
                            run.Delivery.Invalidate();
                            run.ObserveCancel?.Cancel();
                        }
                        if (changed) StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
                        Deliver(run, ticket, say: reply.Say, requestedAt: requestedAt);
                    }
                }
                catch (CompanionBusy)
                {
                    consecutiveFailures = 0;
                }
                catch (CompanionRequestFailure error) when (error.IsClosed)
                {
                    if (current == run) Stop("陪伴会话已关闭，共享已停止。", remember: false);
                    return;
                }
                catch (Exception error) when (!token.IsCancellationRequested && Expected(error))
                {
                    // A 502 on the heartbeat also means the server lease was not renewed.
                    if (++consecutiveFailures >= 4)
                    {
                        if (current == run) Stop("陪伴连接已断开，共享已停止。", remember: false);
                        return;
                    }
                    if (run.ServerState != "degraded")
                    {
                        run.ServerState = "degraded";
                        StateChanged?.Invoke("degraded", run.PrivacyPaused);
                    }
                }

                await Task.Delay(3500, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    async Task Sample(Run run, CancellationToken token)
    {
        try
        {
            while (Check(run))
            {
                if (run.Paused)
                {
                    RefreshTelemetry(run);
                    if (run.Paused)
                    {
                        await Task.Delay(900, token);
                        continue;
                    }
                }
                int frameGeneration = run.FrameGeneration;
                var source = run.Capture!;
                BitmapSource? frame;
                try { frame = await source.Next(token); }
                catch (Exception error) when (source != run.Capture && Expected(error)) { continue; }
                if (source != run.Capture) continue;
                if (!Check(run)) return;
                var telemetry = RefreshTelemetry(run);
                TimeSpan now = run.Clock.Elapsed;

                if (run.Paused || frameGeneration != run.FrameGeneration || run.DiscardBufferedFrame)
                {
                    if (!run.Paused && frameGeneration == run.FrameGeneration) run.DiscardBufferedFrame = false;
                    await Task.Delay(900, token);
                    continue;
                }

                if (frame is not null && CompanionFrames.IsBlank(frame))
                {
                    run.Frames.Clear();
                    run.LastFrameAt = TimeSpan.Zero;
                    Preview?.Invoke(null, "当前窗口只提供了黑帧。可先恢复窗口，或重新选择画面。");
                }
                else if (frame is not null)
                {
                    run.Frames.Add(now, frame);
                    run.LastFrameAt = now;
                    Preview?.Invoke(frame, "");
                }
                else if (now - run.LastFrameAt > TimeSpan.FromSeconds(3) && run.LastFrameAt != TimeSpan.Zero)
                {
                    run.Frames.Clear();
                    run.LastFrameAt = TimeSpan.Zero;
                    Preview?.Invoke(null, "暂时收不到新画面，请检查所选窗口或屏幕。");
                }

                run.Frames.Prune(now);
                if (run.Vision is { } vision)
                {
                    if (run.LastFrameAt == TimeSpan.Zero) vision.FrameLost();
                    else if (vision.Loaded && telemetry.SharedFg && telemetry.IdleSec < 600 &&
                        frame != null && CanShareNow && !run.Asking && !run.TalkPending && !Typing)
                    {
                        // Muting only suppresses speech and proactive cloud requests.
                        if (vision.CanSample(now, run.Frames.Version))
                            _ = Classify(run, vision, now, frame);
                        if (!run.Observing && run.ServerState == "active" && CanInterrupt(run) &&
                            !run.Delivery.Snoozed(now) && !vision.Failed && !vision.Sensitive &&
                            vision.TakeTrigger(now, run.Chattiness, run.Frames.Version) && vision.TriggerJpeg is { } jpeg)
                            _ = Observe(run, jpeg, vision.TriggerKind is "win" or "loss", token);
                    }
                    PublishVision(run);
                }

                await Task.Delay(900, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (DirectWindowCapture.CaptureFailure error)
        {
            if (current == run) Stop(error.Message);
        }
        catch (Exception error) when (Expected(error))
        {
            if (current == run) Stop("读取画面失败，共享已停止。可重新选择屏幕或框选区域。");
        }
    }

    async Task Classify(Run run, LocalVision vision, TimeSpan now, BitmapSource frame)
    {
        int generation = run.FrameGeneration;
        int ticket = run.Delivery.Begin(now, CanInterrupt(run));
        int version = run.Frames.Version;
        var (emote, _) = await vision.SampleWithEvent(now, version, frame);
        if (current != run || run.Vision != vision || generation != run.FrameGeneration || !Check(run)) return;
        if (vision.Sensitive)
        {
            // Only stop automatic delivery. A manual request owns its selected
            // frame and cancellation token, independent of local classification.
            run.Delivery.Invalidate();
            run.ObserveCancel?.Cancel();
            if (run.SpeakingNoteId != null) StopSpeech(run);
            PublishVision(run);
            return;
        }
        if (vision.Failed)
        {
            PublishVision(run);
            if (!vision.Retrying) Activity?.Invoke("本地视觉不可用，自动观察已停，仍可手动提问。");
            return;
        }
        var sample = RefreshTelemetry(run);
        var elapsed = run.Clock.Elapsed;
        if (generation != run.FrameGeneration || !sample.SharedFg || sample.IdleSec >= 600) return;
        run.Schedule.Update(vision.Context(elapsed));
        PublishVision(run);
        if (emote != null && !sample.Typing && ticket >= 0 && ticket == run.Delivery.Begin(elapsed, CanInterrupt(run)))
            Deliver(run, ticket, observation: new CompanionObservation(null, null, emote));
    }

    async Task Observe(Run run, byte[] jpeg, bool outcome, CancellationToken token)
    {
        run.Observing = true;
        using var observeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        run.ObserveCancel = observeCts;
        try
        {
            if (!Check(run)) return;
            var telemetry = RefreshTelemetry(run);
            if (!telemetry.SharedFg || telemetry.Typing || telemetry.IdleSec >= 600 || !CanInterrupt(run) ||
                run.Delivery.Snoozed(run.Clock.Elapsed) || observeCts.IsCancellationRequested) return;
            int ticket = run.Delivery.Begin(run.Clock.Elapsed, CanInterrupt(run));
            // Keep native window names on the desktop, as with the previous screen picker.
            var response = await api.Observe(run.Id!, jpeg, null, observeCts.Token,
                run.FrameGeneration, outcome ? ++run.RoundId : null, run.Schedule.Snapshot);
            if (!Check(run) || observeCts.IsCancellationRequested) return;
            if (response?.Sensitive == true)
            {
                run.ServerSensitive = true;
                run.SensitiveVersion++;
                run.ServerState = "paused";
                run.Schedule.DropSource();
                ClearFrames(run);
                Preview?.Invoke(null, "画面可能含敏感内容，已暂停画面共享。");
                StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
                return;
            }
            if (!string.IsNullOrWhiteSpace(response?.State) && response.State != run.ServerState)
            {
                run.ServerState = response.State;
                if (run.ObservePaused)
                {
                    if (run.SpeakingNoteId != null) StopSpeech(run);
                }
                StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
            }
            Deliver(run, ticket, observation: response);
        }
        catch (OperationCanceledException) when (observeCts.IsCancellationRequested && !token.IsCancellationRequested) { }
        catch (CompanionBusy) { }
        catch (CompanionRequestFailure error) when (error.IsClosed)
        {
            if (current == run) Stop("陪伴会话已关闭，共享已停止。", remember: false);
        }
        catch (CompanionRequestFailure error) when (error.Retryable)
        {
            // Keep sharing alive on 504/502/429/etc.
            if (current == run && !observeCts.IsCancellationRequested && run.ServerState != "degraded")
            {
                run.ServerState = "degraded";
                StateChanged?.Invoke("degraded", run.PrivacyPaused);
            }
        }
        catch (Exception error) when (Expected(error))
        {
            // Transient observe errors should not kill an active share session.
        }
        finally
        {
            if (ReferenceEquals(run.ObserveCancel, observeCts)) run.ObserveCancel = null;
            run.Observing = false;
        }
    }

    internal async Task<bool> Ask(string text, bool detail = false, bool useTalkFrame = false,
        bool useMarker = false, Task? talkFinished = null, bool fromPreset = false)
    {
        if (!Ready || current is not { } run || !Check(run)) return false;
        RefreshTelemetry(run);
        if (current != run || (useTalkFrame && !CanShareNow)) return false;
        if (useMarker && (!CanShareNow || run.MarkedFrame is null || useTalkFrame)) return false;
        var token = run.Cancel.Token;
        int frameGeneration = run.FrameGeneration;
        StopSpeech(run);
        int speechRevision = run.SpeechRevision;
        run.Asking = true;
        Interrupt(run);
        Status?.Invoke(detail ? "正在截取高清画面并仔细分析…" : "正在发送问题…");
        StateChanged?.Invoke("thinking", run.PrivacyPaused);
        try
        {
            byte[]? jpeg = useMarker ? run.MarkedFrame : null;
            if (CanShareNow)
            {
                if (useTalkFrame)
                {
                    jpeg = run.TalkFrame;
                    ClearTalkFrame();
                }
                jpeg ??= RecentFrame(run);
                if (jpeg is null)
                {
                    Status?.Invoke("等待画面更新…");
                    jpeg = await FreshFrame(run, frameGeneration, token);
                }
            }
            if (!Check(run)) return false;
            RefreshTelemetry(run);
            if (current != run || frameGeneration != run.FrameGeneration ||
                ((useTalkFrame || jpeg is not null) && !CanShareNow)) return false;
            if (jpeg is null && CanShareNow)
            {
                Activity?.Invoke("这次未取到可用画面，请在画面恢复后再问一次。");
                return false;
            }
            using var imageCts = jpeg is null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
            run.ImageAskCancel = imageCts;
            var feedback = run.Delivery.Snapshot();
            var history = jpeg == null ? null : run.Vision?.HistoryJpeg(text, run.Clock.Elapsed);
            var reply = await api.Chat(run.Id!, text, jpeg, detail, imageCts?.Token ?? token, feedback, frameGeneration,
                jpeg == null ? null : run.Schedule.Snapshot, history, fromPreset);
            run.Delivery.Confirm(feedback);
            if (!Check(run) || imageCts?.IsCancellationRequested == true) return false;
            string answer = reply?.Answer ?? reply?.Text ?? "陪伴服务没有返回文字。";
            if (useMarker) run.MarkedFrame = null;
            ReplyExpression = reply?.Expression;
            ChatExchange?.Invoke(detail ? $"[看仔细点] {text}" : text, answer, reply?.Emote);
            if (speechRevision == run.SpeechRevision && frameGeneration == run.FrameGeneration)
                _ = Speak(run, reply?.VoiceId, automatic: false, talkFinished);
            return true;
        }
        catch (CompanionBusy)
        {
            if (current == run) Activity?.Invoke("陪伴服务正在处理上一项，本次问题尚未发送，请稍后重试。");
            return false;
        }
        catch (CompanionRequestFailure error) when (error.IsClosed)
        {
            if (current == run) Stop("陪伴会话已关闭，共享已停止。", remember: false);
            return false;
        }
        catch (CompanionRequestFailure error) when (error.Retryable)
        {
            if (current == run) Activity?.Invoke(OperationFailure(error, "本次问答超时或暂不可用，请稍后重试。"));
            return false;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            if (frameGeneration != run.FrameGeneration) return false;
            if (current == run) Activity?.Invoke("本次问答等待超时，请稍后重试。");
            return false;
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            if (current == run) Stop("陪伴鉴权失败，共享已停止。", remember: false);
            return false;
        }
        catch (Exception error) when (Expected(error))
        {
            if (current == run) Activity?.Invoke(OperationFailure(error, "本次问答未完成，画面仍在共享，可直接重试。"));
            return false;
        }
        finally
        {
            run.ImageAskCancel = null;
            ReadyAgain(run);
        }
    }

    async Task<byte[]?> FreshFrame(Run run, int frameGeneration, CancellationToken token)
    {
        if (!Check(run) || !CanShareNow) return null;
        var now = run.Clock.Elapsed;
        await run.Capture!.Refresh(token);
        for (int attempt = 0; attempt < 8 && Check(run); attempt++)
        {
            await Task.Delay(150, token);
            if (frameGeneration != run.FrameGeneration || !CanShareNow) return null;
            if (run.LastFrameAt >= now && Check(run)) return run.Frames.Single(run.Clock.Elapsed);
        }
        return null;
    }

    void ReadyAgain(Run run)
    {
        run.Asking = false;
        if (current == run)
        {
            Status?.Invoke(run.PrivacyPaused ? "已开启隐私暂停。" : (run.Indefinite ? "正在陪伴（直到手动关闭）。" : "正在共享所选画面。"));
            StateChanged?.Invoke(run.ServerState, run.PrivacyPaused);
        }
    }

    static bool Expected(Exception error) => error is IOException or HttpRequestException or OperationCanceledException
        or JsonException or COMException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException
        or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception;

    static string OperationFailure(Exception error, string fallback) => error switch
    {
        CompanionRequestFailure { Code: "companion_timeout" } or CompanionRequestFailure { StatusCode: HttpStatusCode.GatewayTimeout } =>
            "本轮分析超时（504），请稍后重试。",
        CompanionRequestFailure { StatusCode: HttpStatusCode.BadGateway } =>
            "视觉服务暂时不可用（502），请稍后重试。",
        CompanionRequestFailure { Code: "companion_model_failed" } =>
            "视觉模型未返回完整回复，可再问一次。",
        CompanionRequestFailure { Code: "invalid_image" or "request_too_large" } =>
            "服务端拒绝了本次画面，可再问一次。",
        CompanionRequestFailure { StatusCode: HttpStatusCode.TooManyRequests } =>
            "陪伴请求太频繁，请稍后再发。",
        CompanionRequestFailure { StatusCode: { } status } => $"{fallback}（HTTP {(int)status}）",
        OperationCanceledException => "等待回复超时，请稍后重试。",
        _ => fallback
    };
}
