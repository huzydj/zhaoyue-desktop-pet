using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Zhaoyue;

sealed partial class Desktop
{
    DispatcherTimer? talkTimer;
    readonly TalkInput talkInput = new(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);
    readonly TalkRawInput talkRaw = new();
    HwndSource? talkWindow;
    const int PillButton = -1;
    bool pillHeld;
    int talkVersion;
    bool talkDiagnostics;
    bool rawSideSeen;
    string talkStage = "waiting", talkSource = "";
    int talkAttempts, audioMs;
    bool statusQueued;

    // Explicit repair run only. Replace a single status snapshot, never keep
    // key events, window titles, audio, transcripts or assistant replies.
    void TalkBindingsChanged() => TalkStatus(talkInput.Enabled ? "ready" : "waiting");

    void TalkAttempt(int trigger)
    {
        talkAttempts++;
        talkSource = trigger switch { PillButton => "button", 5 or 6 => "mouse", _ => "keyboard" };
        TalkStatus("pressed", 0);
    }

    void TalkStatus(string stage, int? duration = null)
    {
        if (!talkDiagnostics) return;
        talkStage = stage;
        if (duration is int ms) audioMs = ms;
        if (statusQueued) return;
        statusQueued = true;
        pet.Dispatcher.InvokeAsync(() =>
        {
            statusQueued = false;
            try
            {
                Backend.Save("native-talk-status.json", new {
                    pid = Environment.ProcessId, shared = TalkSession != null, side = talkInput.Side == 0 ? 0 : talkInput.Side - 1,
                    rawSideSeen, assistReady, assistSeen,
                    gameConnected, gameFocused, gameActionSeen, gameMotionSeen, gameSideSeen,
                    mouseReady = talkRaw.MouseReady, keyboardReady = talkRaw.KeyboardReady,
                    stage = talkStage, source = talkSource, attempts = talkAttempts, audioMs
                });
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
        }, DispatcherPriority.Background);
    }
    TalkTurn? talk;
    Task talkCancellation = Task.CompletedTask;
    bool TalkBusy => talk != null;

    sealed class TalkTurn(CompanionSession session, object key, int trigger, ITalkMic mic)
    {
        internal readonly CompanionSession Session = session;
        internal readonly object Key = key;
        internal readonly int Trigger = trigger;
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ITalkMic Mic = mic;
        internal bool Holding => Mic.Holding;
        internal readonly long Started = Environment.TickCount64;
        internal int DisplayedSeconds;
        internal string DisplayedPartial="";
    }

    readonly LiteCapture localInput = new();
    string MicName => backend.IsLite ? "本机麦" : "房间麦";
    string MicHint => backend.Lite?.Config is { } cfg
        ? (localInput.Error!=null ? "麦克风不可用" : localInput.Warm ? "麦克风预热中 · 回溯 320 ms" : "本机麦") +
            (cfg.CloudStt ? " · 松开上传转写" : " · 本地识别")
        : "房间麦 · 回溯约 300 ms";

    void SyncLocalInput()
    {
        if (backend.Lite?.Config is not { } cfg) return;
        if (TalkSession?.SessionKey is not { } key || microphone!=null || openingMic)
        {
            localInput.Reset();
            return;
        }
        if (talk==null)
            localInput.Configure(key,cfg.PreheatMic && (cfg.CloudStt || StreamingAsr.Installed),cfg.MicDevice,cfg);
        companionPanel?.SetMicHint(MicHint);
    }

    // Lite never calls the room API. A failed room request never activates local capture.
    CompanionSession? TalkSession => !backend.Mock && !hidden && !locked && !quitting &&
        companionPanel?.Session is { CanShareNow: true, SessionKey: not null } session ? session : null;

    bool OwnsTalk(TalkTurn turn) => talk == turn && TalkSession == turn.Session &&
        ReferenceEquals(turn.Session.SessionKey, turn.Key);

    // Resample at both network boundaries. A privacy transition may synchronously cancel this turn.
    bool MaySendTalk(TalkTurn turn) => talk == turn && turn.Session.CheckTalkPrivacy() &&
        OwnsTalk(turn) && turn.Session.Ready;

    void SyncTalkTimer()
    {
        talkVersion++;
        rawSideSeen = false;
        SyncTalkAssist();
        if (talkInput.Enabled) EnsureTalkWindow();
        talkRaw.Sync(talkWindow?.Handle ?? IntPtr.Zero, talkInput.Side, talkInput.Main);
        TalkBindingsChanged();
        if (!talkInput.Enabled && !pillHeld) { talkTimer?.Stop(); return; }
        StartTalkTimer();
    }

    void EnsureTalkWindow()
    {
        if (talkWindow == null)
        {
            // Receive background events on the same kind of message-only HWND
            // as the side-button probe, independent of the transparent sprite.
            talkWindow = new HwndSource(new HwndSourceParameters("Zhaoyue.Talk")
                { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
            talkWindow.AddHook(TalkMessage);
        }
    }

    IntPtr TalkMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lp, ref bool handled)
    {
        if (msg == 0xff && !quitting && talkRaw.TryRead(lp, out int vk, out bool down))
        {
            int version = talkVersion;
            // Copy only the selected event. Opening the microphone or capturing
            // a frame inside the system message callback blocks further input.
            pet.Dispatcher.InvokeAsync(() =>
            {
                if (version != talkVersion || quitting) return;
                if (down && vk == talkInput.Side && !rawSideSeen)
                {
                    rawSideSeen = true;
                    TalkStatus(talkStage);
                }
                talkInput.Physical(vk, down);
                PollTalk();
            }, DispatcherPriority.Normal);
        }
        return IntPtr.Zero;
    }

    void StartTalkTimer()
    {
        if (talkTimer == null)
        {
            talkTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(32) };
            talkTimer.Tick += (_, _) => PollTalk();
        }
        talkTimer.Start();
    }

    void PollTalk(bool hotkeyMessage = false)
    {
        if (!talkInput.Enabled && !pillHeld) return;
        long now = Environment.TickCount64;
        bool missing = talkInput.ExpireHotkey(now);
        int trigger = talkInput.Press(hotkeyMessage, now);
        if (talk is { } turn)
        {
            if (turn.Holding) PollTalkRelease(turn);
            else if (trigger != 0)
                ShowPetCaption(turn.Session.Asking ? "正在回答上一句，稍等一下。" : "上一句还在转写，稍等一下。");
            return;
        }
        if (trigger != 0) BeginTalk(trigger);
        else if (missing && TalkSession != null)
        {
            TalkStatus("missing-hold");
            ShowPetCaption("已收到快捷键，但未检测到持续按下。请试试鼠标侧键或聊天框的语音按钮。");
        }
    }

    bool TriggerHeld(int trigger) => trigger == PillButton ? pillHeld : talkInput.Held(trigger);

    void HoldTalkButton(bool pressed, bool cancel = false)
    {
        if (pressed)
        {
            if (pillHeld || TalkSession == null) return;
            if (TalkBusy) { ShowPetCaption("上一句还在处理，请稍等。"); return; }
            pillHeld = true;
            BeginTalk(PillButton);
            if (talk is { Trigger: PillButton, Holding: true }) StartTalkTimer();
            else pillHeld = false;
            return;
        }
        pillHeld = false;
        if (!talkInput.Enabled) talkTimer?.Stop();
        if (talk is not { Trigger: PillButton, Holding: true } turn) return;
        if (cancel) { CancelTalk(); ClearCaption(); }
        else PollTalkRelease(turn);
    }

    void BeginTalk(int trigger)
    {
        if (TalkBusy || TalkSession is not { SessionKey: { } key } session) return;
        TalkAttempt(trigger);
        if (!TriggerHeld(trigger)) { TalkStatus("short-press"); return; }
        if (!session.Ready || openingMic || microphone != null || recognition != null)
        {
            TalkStatus("busy");
            ShowPetCaption("上一句还没处理完，稍等一下。");
            return;
        }

        if (!session.CheckTalkPrivacy() || session.SessionKey != key || !TriggerHeld(trigger)) return;
        SyncLocalInput();
        ITalkMic capture;
        if (backend.Lite?.Config is { } cfg)
        {
            try { Microphone.SelectDevice(cfg); }
            catch (VoiceUnavailable e) { ShowPetCaption(e.Message); return; }
            capture = new LiteTalkMic(localInput,cfg);
        }
        else capture = backend.RoomMic();
        var turn = talk = new TalkTurn(session,key,trigger,capture);
        try
        {
            StopSpeaking();
            // Dispatch start before encoding the screenshot. Keep accepting key-up
            // during the handshake, even if the bridge has not acknowledged yet.
            StartTalkMic(turn);
            if (talk != turn) return;
            session.PinTalkFrame();
            if (!OwnsTalk(turn)) { CancelTalk(); TalkStatus("source-changed"); return; }
            PollTalkRelease(turn);
        }
        catch (Exception error) when (VoiceError(error) || error is ArgumentException)
        {
            CancelTalk();
            TalkStatus("open-failed");
            ShowPetCaption(VoiceMessage(error));
        }
    }

    async void StartTalkMic(TalkTurn turn)
    {
        TalkStatus("connecting");
        sprite.SetListening(true);
        try
        {
            await turn.Mic.Start();
            await Task.Yield();
            if (talk != turn || !turn.Holding) return;
            if (!MaySendTalk(turn)) { CancelTalk(); return; }
            TalkStatus("recording");
            turn.DisplayedSeconds = 0;
            PollTalkRelease(turn);
        }
        catch (OperationCanceledException) { if (talk == turn && turn.Holding) CancelTalk(); }
        catch (Exception error) when (VoiceError(error) || error is ArgumentException)
        {
            if (talk != turn || !turn.Holding) return;
            CancelTalk();
            TalkStatus("open-failed");
            ShowPetCaption(VoiceMessage(error));
        }
    }

    void ShowRecording(TalkTurn turn, int seconds)
    {
        var draft=(turn.Mic as LiteTalkMic)?.Partial ?? "";
        if (seconds == turn.DisplayedSeconds && draft==turn.DisplayedPartial) return;
        turn.DisplayedPartial=draft;
        turn.DisplayedSeconds = seconds;
        turn.Session.NotifyPanelTyping();
        var button = turn.Trigger switch { PillButton => "鼠标", 5 or 6 => $"侧键 {turn.Trigger - 1}", _ => "主键" };
        string prefix=draft.Length>0 ? draft : MicName+"录音";
        if (prefix.Length>32) prefix="…"+prefix[^32..];
        ShowPetCaption(turn.Mic.Ready ? $"{prefix} · 松开{button}发送 · {seconds} 秒" : $"正在连接{MicName}…");
        UpdateCompanionPill();
    }

    async void PollTalkRelease(TalkTurn turn)
    {
        if (!turn.Holding) return;
        if (!OwnsTalk(turn) || !turn.Session.Ready) { CancelTalk(); return; }
        long elapsed = Environment.TickCount64 - turn.Started;
        if (TalkRequest.KeepRecording(TriggerHeld(turn.Trigger), elapsed))
        {
            ShowRecording(turn, TalkRequest.MaxSeconds - (int)(elapsed / 1000));
            if (!turn.Mic.PingDue(elapsed)) return;
            if (!MaySendTalk(turn)) { CancelTalk(); return; }
            try { await turn.Mic.Ping(elapsed); }
            catch (Exception error) when (VoiceError(error) || error is OperationCanceledException)
            {
                if (talk != turn || !turn.Holding) return;
                CancelTalk();
                TalkStatus("ping-failed");
                ShowPetCaption(backend.IsLite ? VoiceMessage(error) : "房间麦连接中断，这次录音已取消。");
            }
            return;
        }

        try
        {
            sprite.SetListening(false);
            TalkStatus(elapsed < TalkRequest.MinMs ? "short-audio" : "transcribing", (int)elapsed);
            await TalkRequest.Send(elapsed, async () =>
                {
                    var stopping = turn.Mic.Stop();
                    UpdateCompanionPill();
                    var sentence = await stopping;
                    if (OwnsTalk(turn)) TalkStatus(string.IsNullOrWhiteSpace(sentence) ? "silent" : "transcribed");
                    return sentence;
                }, () => MaySendTalk(turn),
                async text =>
                {
                    TalkStatus("asking");
                    bool ok = await turn.Session.Ask(text, useTalkFrame: true, talkFinished: turn.Finished.Task);
                    if (OwnsTalk(turn)) TalkStatus(ok ? "answered" : "question-failed");
                    return ok;
                },
                message => ShowPetCaption(message), turn.Mic.Token, MicName);
        }
        catch (OperationCanceledException) { if (OwnsTalk(turn)) TalkStatus("cancelled"); }
        catch (Exception error) when (VoiceError(error) || error is ArgumentException)
        {
            if (OwnsTalk(turn)) { TalkStatus("voice-failed"); ShowPetCaption(VoiceMessage(error)); }
        }
        finally
        {
            if (talk == turn) CancelTalk();
        }
    }

    void CancelTalk()
    {
        if (talk is not { } turn) return;
        talk = null;
        sprite.SetListening(false);
        if (turn.Trigger == PillButton) pillHeld = false;
        if (!talkInput.Enabled) talkTimer?.Stop();
        if (turn.Holding && talkStage != "short-audio") TalkStatus("cancelled");
        var cancelling = turn.Mic.Cancel();
        if (!cancelling.IsCompleted)
            talkCancellation = talkCancellation.IsCompleted ? cancelling : Task.WhenAll(talkCancellation, cancelling);
        if (ReferenceEquals(turn.Session.SessionKey, turn.Key)) turn.Session.ClearTalkFrame();
        turn.Finished.TrySetResult();
        SyncLocalInput();
        UpdateCompanionPill();
    }

    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
}

internal static class TalkRequest
{
    internal const int MaxSeconds = 30, MinMs = 250;
    internal static bool KeepRecording(bool held, long elapsedMs) =>
        held && elapsedMs < MaxSeconds * 1000;

    internal static async Task Send(long elapsedMs, Func<Task<string>> stop,
        Func<bool> allowed, Func<string, Task<bool>> ask, Action<string> caption, CancellationToken token, string micName = "房间麦")
    {
        if (token.IsCancellationRequested || !allowed()) return;
        if (elapsedMs < MinMs)
        {
            caption($"按得太短，已取消{micName}录音。请按住再说话。");
            return;
        }
        var transcript = stop();
        caption($"正在转写{micName}语音…");
        string text = (await transcript).Trim();

        // The shared window may have closed or changed while the transcription was in flight.
        if (token.IsCancellationRequested || !allowed()) return;
        if (text.Length == 0) { caption("没听清，再说一遍好吗？"); return; }
        if (text.Length > 4000) { caption("这句话太长了，试试分开问。"); return; }
        caption("正在看你刚才的画面…");
        if (!await ask(text) && !token.IsCancellationRequested && allowed())
            caption("这次没能回答，打开共享面板可以查看详情。");
    }
}
