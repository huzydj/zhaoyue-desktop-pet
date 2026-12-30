using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Zhaoyue;

sealed partial class Desktop
{
    const string PreferencesFile = "native-settings.json";
    static readonly int[] Scales = [75, 100, 125, 150, 175, 200];
    static readonly (string Label, int Value)[] SpeechRates = [("慢", -2), ("正常", 0), ("快", 2)];
    internal record Preferences(int Scale = 100, bool Animate = true, bool AutoSpeak = false, int SpeechRate = 0,
        bool Classic = false, bool Presence = true, HotkeyOptions? GlobalHotkeys = null,
        string Form = "normal", string? VPetPath = null, string? BongoPath = null,
        bool Rhythm = false, bool PassThrough = false, bool PixelHit = true, string? Live2DPath = null,
        bool Live2DCloseUp = false, string? SpritePath = null, bool SpriteCloseUp = false);

    readonly ReplyVoice replyVoice = new();
    readonly ReplyAudio replyAudio = new();
    Preferences preferences;
    Microphone? microphone;
    byte[]? pendingRecording;
    CancellationTokenSource? recognition;
    bool openingMic;
    CancellationTokenSource? playback;
    PcmOutput? pcmOutput;
    Guid? handledAudio;
    Guid? pendingClip;
    bool clipPlaying, localSpeaking;
    double SpeechSpeed => preferences.SpeechRate switch { -2 => .85, 2 => 1.18, _ => 1 };
    Task<string>? dictationTask;
    Snapshot? latestSpokenReply;

    static Preferences LoadPreferences()
    {
        Preferences settings;
        try { settings = Backend.Read<Preferences>(PreferencesFile) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            settings = new();
        }
        return settings with
        {
            Scale = Scales.Contains(settings.Scale) ? settings.Scale : 100,
            SpeechRate = SpeechRates.Any(rate => rate.Value == settings.SpeechRate) ? settings.SpeechRate : 0
        };
    }

    void PopulatePetMenu(ContextMenu popup)
    {
        popup.Items.Clear();
        popup.FontFamily = new FontFamily("Microsoft YaHei UI");
        popup.FontSize = 13;
        popup.Foreground = PetTheme.Ink;
        popup.Background = Brushes.White;
        popup.BorderBrush = PetTheme.Line;
        var chat = MenuAction("聊天", ToggleInput);
        chat.Icon = Symbol("\uE8BD");
        chat.InputGestureText = hotkeys?.Chat.Active ?? "";
        popup.Items.Add(chat);
        popup.Items.Add(FormMenu());
        if (companionPanel?.Session.Active != true)
        {
            var here = MenuAction("共享本屏", () => QuickShare(false));
            here.Icon = Symbol("\uE7F4");
            here.ToolTip = "立即共享昭玥所在的整块屏幕，包括通知";
            popup.Items.Add(here);
            var region = MenuAction("框选区域", () => QuickShare(true));
            region.Icon = Symbol("\uE7A8");
            popup.Items.Add(region);
        }
        var share = MenuAction(companionPanel?.Session.Active == true ? "打开共享面板" : "选窗口或其他屏幕…", ShowCompanion);
        share.Icon = Symbol("\uE737");
        popup.Items.Add(share);
        var more = new MenuItem { Header = "更多", Icon = Symbol("\uE712") };
        if (!backend.Mock) more.Items.Add(MenuAction(VisionTitle, ConfigureLocalVision));
        if (backend.IsLite) AddLiteActions(more);
        if (backend.Mock || backend.IsLite) more.Items.Add(MenuAction("轻量对话设置 (Lite)…", ShowLiteSettings));
        if (AgentPetMenu() is { } agents) more.Items.Add(agents);
        if (hotkeys != null) more.Items.Add(MenuAction("全局快捷键…", ShowHotkeySettings));
        var size = new MenuItem { Header = "昭玥大小" };
        foreach (int percent in Scales)
            size.Items.Add(MenuAction($"{percent}%", () => SetSize(percent), preferences.Scale == percent));
        more.Items.Add(size);
        if (sprite.Model is { } q01)
        {
            var preview = new MenuItem { Header = "动作预览", IsEnabled = sprite.CanPreview };
            foreach (var clip in q01.Actions)
                preview.Items.Add(MenuAction(clip.Name, () => sprite.Preview(clip.Id)));
            more.Items.Add(preview);
        }
        else if (sprite.CanPreview)
        {
            var preview = new MenuItem { Header = "动作预览" };
            foreach (var (name, clip) in StageActions)
                preview.Items.Add(MenuAction(name, () => sprite.Preview(clip)));
            more.Items.Add(preview);
        }
        if (sprite.Png != null)
        {
            var moods = new MenuItem { Header = "对话表情预览", IsEnabled = sprite.CanPreview };
            string[] labels = ["开心","调皮","温柔","害羞","惊讶","难过","生气","困倦","专注"];
            for (int i=0; i<SpritePack.Moods.Length; i++)
            {
                string mood = SpritePack.Moods[i];
                moods.Items.Add(MenuAction(labels[i],() => sprite.Preview(mood,mood)));
            }
            more.Items.Add(moods);
        }
        more.Items.Add(MenuAction("待机动画", () =>
        {
            if (SavePreferences(preferences with { Animate = !preferences.Animate }))
            {
                sprite.SetAnimationEnabled(preferences.Animate);
                SyncRhythm();
            }
        }, preferences.Animate));
        more.Items.Add(MenuAction("日常小动作和无声回应", () =>
        {
            if (SavePreferences(preferences with { Presence = !preferences.Presence }))
                sprite.SetPresenceEnabled(preferences.Presence);
        }, preferences.Presence));

        var voice = new MenuItem { Header = "回复语音" };
        voice.Items.Add(MenuAction("自动朗读回复和共享搭话", () =>
        {
            if (SavePreferences(preferences with { AutoSpeak = !preferences.AutoSpeak }) && !preferences.AutoSpeak)
                StopSpeaking();
        }, preferences.AutoSpeak));
        var rate = new MenuItem { Header = "语速" };
        foreach (var option in SpeechRates)
            rate.Items.Add(MenuAction(option.Label, () => SavePreferences(preferences with { SpeechRate = option.Value }),
                preferences.SpeechRate == option.Value));
        voice.Items.Add(rate);
        voice.Items.Add(new Separator());
        var repeat = MenuAction("朗读上一条私聊回复", () => Speak(latestSpokenReply));
        repeat.IsEnabled = latestSpokenReply is not null;
        voice.Items.Add(repeat);
        voice.Items.Add(MenuAction("试听", () => Speak(null)));
        voice.Items.Add(MenuAction("停止朗读", StopSpeaking));
        more.Items.Add(voice);
        popup.Items.Add(more);
        popup.Items.Add(new Separator());
        var hide = MenuAction("隐藏", ToggleHidden);
        hide.Icon = Symbol("\uED1A");
        hide.InputGestureText = hotkeys?.Hide.Active ?? "";
        popup.Items.Add(hide);
        var exit = MenuAction("退出", Exit);
        exit.Icon = Symbol("\uE7E8");
        popup.Items.Add(exit);
    }

    static MenuItem MenuAction(string name, Action action, bool? checkedState = null)
    {
        var item = new MenuItem { Header = name, IsCheckable = checkedState.HasValue, IsChecked = checkedState == true };
        item.Click += (_, _) => action();
        return item;
    }

    void ShowLiteSettings()
    {
        try
        {
            // The first-run dialog uses exactly the same address and history rules as live Lite.
            using var setup = backend.Lite == null ? new LiteChatHandler(Backend.DirectoryPath) : null;
            var lite = backend.Lite ?? setup!;
            var dlg = new LiteSettingsDialog(lite.Config, lite.ClearHistory,
                !File.Exists(Path.Combine(Backend.DirectoryPath, LiteChat.ConfigFile)));
            if (dlg.ShowDialog() != true) return;

            if (backend.IsLite)
            {
                CancelTalk();
                CancelVoiceInput();
                StopSpeaking();
            }
            if (backend.IsLite && companionPanel?.Session.Active == true &&
                (dlg.ResultConfig.BaseUrl != lite.Config.BaseUrl || !dlg.ResultConfig.Enabled ||
                 dlg.ResultConfig.SendImages != lite.Config.SendImages || dlg.ResultConfig.ShareObservations != lite.Config.ShareObservations))
            {
                ShowNotice("请先停止共享，再更改接口或画面发送权限。此次设置未保存。");
                return;
            }
            lite.UpdateConfig(dlg.ResultConfig, dlg.NewPlainApiKey);
            if (backend.IsLite)
            {
                latestSpokenReply = null;
                // Never carry microphone history across voice provider or consent changes.
                localInput.Reset();
                SyncLocalInput();
                UpdateCompanionPill();
                ResetMicButton();
            }
            ShowNotice((backend.IsLite, dlg.ResultConfig.Enabled) switch
            {
                (true, true) => $"轻量对话已更新：{dlg.ResultConfig.Model}",
                (true, false) => "已关闭轻量对话模式，重启桌宠后生效。",
                (false, true) => "设置已保存，重启桌宠后启用轻量对话。",
                _ => "已保存轻量对话设置（当前未启用）。"
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception or InvalidOperationException)
        {
            ShowNotice("无法更新 Lite 设置，请检查本机数据文件和权限。");
        }
    }

    bool SavePreferences(Preferences settings)
    {
        try { Backend.Save(PreferencesFile, settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowNotice("无法保存桌宠设置。");
            return false;
        }
        preferences = settings;
        return true;
    }

    void SavePosition()
    {
        var rect = Bounds(pet);
        try { Backend.Save("native-position.json", new SavedPosition(rect.Left, rect.Top)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowNotice("无法保存桌宠位置。");
        }
    }

    void SetSize(int percent)
    {
        if (preferences.Scale == percent || !SavePreferences(preferences with { Scale = percent })) return;
        ResizeForm();
        details?.Close();
        SavePosition();
        Sample();
    }

    void PrepareDeskTextures()
    {
        if (sprite.Desk is { } desk)
            _ = desk.PrepareTexturesAsync((int)Math.Round(pet.Width * VisualTreeHelper.GetDpi(pet).DpiScaleX));
    }

    void ResizeForm()
    {
        var old = Bounds(pet);
        var area = System.Windows.Forms.Screen.FromRectangle(old).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(pet);
        pet.Width = sprite.Width * preferences.Scale / 100;
        pet.Height = sprite.Height * preferences.Scale / 100;
        PrepareDeskTextures();
        int width = (int)Math.Round(pet.Width * dpi.DpiScaleX);
        int height = (int)Math.Round(pet.Height * dpi.DpiScaleY);
        int x = Math.Clamp(old.Right - width, area.Left, Math.Max(area.Left, area.Right - width));
        int y = Math.Clamp(old.Bottom - height, area.Top, Math.Max(area.Top, area.Bottom - height));
        SetWindowPos(petHandle, IntPtr.Zero, x, y, width, height, 0x0014);
        pet.UpdateLayout();
        Layout();
    }

    async Task FollowReply(Guid id, CancellationToken stop)
    {
        bool audio = !backend.IsLite && preferences.AutoSpeak && !locked && !hidden && !quitting && !TalkBusy && microphone is null && recognition is null;
        if (audio) StopSpeaking();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop);
        handledAudio = backend.IsLite ? null : id;
        if (audio) playback = cancellation;
        try
        {
            await ReadReply(id, audio, UpdateStatus, cancellation.Token);
        }
        catch (StreamUnsupported)
        {
            if (audio && !cancellation.IsCancellationRequested)
            {
                pendingClip = id;
                handledAudio = null;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (VoiceError(error))
        {
            // The outbox fetches the original receipt and retains the final text.
            if (audio && !hidden && !quitting && !cancellation.IsCancellationRequested)
                ShowNotice(error is VoiceUnavailable ? error.Message : "流式朗读中断，可在「回复语音」中重播。");
        }
        finally
        {
            if (ReferenceEquals(playback, cancellation)) playback = null;
        }
    }

    async Task ReadReply(Guid id, bool audio, Action<Snapshot>? update, CancellationToken token, bool unattended = true)
    {
        if (!audio)
        {
            await backend.StreamReply(id, false, update, null, token);
            return;
        }
        await PlayPcm(play => backend.StreamReply(id, true, update, play, token), token,
            privateReply: true, unattended: unattended);
    }

    async Task PlaySharedSpeech(byte[] pcm, CancellationToken token)
    {
        using var playing = CancellationTokenSource.CreateLinkedTokenSource(token);
        playback = playing;
        try { await PlayPcm(play => play(pcm, playing.Token), playing.Token); }
        finally
        {
            if (ReferenceEquals(playback, playing)) playback = null;
        }
    }

    async Task PlayPcm(Func<Func<byte[], CancellationToken, Task>, Task> read, CancellationToken token,
        bool privateReply = false, bool unattended = true)
    {
        PcmOutput? output = null;
        DispatcherTimer? mouth = null;
        DesktopAudio.Lease? lease = null;
        bool received = false, drained = false;
        async Task Play(byte[] bytes, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (output is null)
            {
                received = true;
                lease = await backend.Audio.Acquire(false, unattended, StopSpeaking, ct);
                ct.ThrowIfCancellationRequested();
                output = new PcmOutput(SpeechSpeed);
                pcmOutput = output;
                sprite.SetSpeechLevel(0);
                sprite.SetSpeaking(true);
                mouth = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                mouth.Tick += (_, _) =>
                {
                    if (token.IsCancellationRequested || !ReferenceEquals(pcmOutput, output)) mouth.Stop();
                    else sprite.SetSpeechLevel(output.SpeechLevel());
                };
                mouth.Start();
            }
            await output.Write(bytes, ct);
        }

        try
        {
            await read(Play);
            token.ThrowIfCancellationRequested();
            if (output is null) throw new VoiceUnavailable("语音流没有返回音频。");
            await output.Drain(token);
            drained = true;
        }
        catch (Exception error) when (privateReply && !token.IsCancellationRequested && !received && VoiceError(error))
        {
            // A busy room or a lost lease must never trigger an MP3 retry.
            throw new StreamUnsupported();
        }
        finally
        {
            mouth?.Stop();
            try { if (output != null) EndPcm(output); }
            finally { lease?.End(drained); }
        }
    }

    void EndPcm(PcmOutput output)
    {
        // A cancelled stream must not reset the current speaker or its mouth.
        if (ReferenceEquals(pcmOutput, output))
        {
            pcmOutput = null;
            sprite.SetSpeaking(false);
            sprite.SetSpeechLevel(-1);
        }
        output.Dispose();
    }

    async void Speak(Snapshot? message, bool reportError = true)
    {
        if (quitting || hidden || locked || TalkBusy || microphone is not null || recognition is not null) return;
        bool clipOnly = message?.RequestId != null && message.RequestId == pendingClip;
        StopSpeaking();
        sprite.SetExpression(message?.Expression);
        using var cancellation = new CancellationTokenSource();
        playback = cancellation;
        try
        {
            var liteSpeech = backend.Lite?.Config;
            if ((backend.Mock || backend.IsLite) && liteSpeech is not { Enabled: true, CloudTts: true })
            {
                replyVoice.Speak(message?.Answer ?? $"你好，我是{liteSpeech?.CharacterName ?? "昭玥"}。", preferences.SpeechRate);
                if (sprite.Png != null)
                {
                    localSpeaking = true;
                    sprite.SetSpeaking(true);
                    try
                    {
                        while (!replyVoice.Done) await Task.Delay(95, cancellation.Token);
                    }
                    finally
                    {
                        if (ReferenceEquals(playback,cancellation))
                        {
                            localSpeaking = false;
                            sprite.SetSpeaking(false);
                        }
                    }
                }
                return;
            }
            if (!backend.IsLite && message is { RequestId: null }) return;
            if (!backend.IsLite && !clipOnly && message?.RequestId is Guid id)
            {
                try { await ReadReply(id, true, null, cancellation.Token, unattended: !reportError); return; }
                catch (StreamUnsupported) { cancellation.Token.ThrowIfCancellationRequested(); }
            }
            var clip = liteSpeech is { Enabled: true, CloudTts: true }
                ? await LiteVoice.Synthesize(liteSpeech, message?.Answer ?? $"你好，我是{liteSpeech.CharacterName}。", cancellation.Token)
                : await backend.GetVoice(message?.RequestId, cancellation.Token);
            if (cancellation.IsCancellationRequested || quitting) return;
            var lease = await backend.Audio.Acquire(false, !reportError, StopSpeaking, cancellation.Token);
            bool ended = false;
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                clipPlaying = true;
                ended = await replyAudio.Play(clip, SpeechSpeed, sprite.SetSpeaking)
                    .WaitAsync(TimeSpan.FromMinutes(5), cancellation.Token);
                if (!ended && !cancellation.IsCancellationRequested)
                    throw new VoiceUnavailable("语音下载成功，但 Windows 没能播放。");
            }
            catch (TimeoutException) { throw new VoiceUnavailable("语音播放超时，已停止。"); }
            finally
            {
                if (ReferenceEquals(playback, cancellation))
                {
                    replyAudio.Stop();
                    clipPlaying = false;
                }
                lease.End(ended);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (VoiceError(error))
        {
            if (!cancellation.IsCancellationRequested)
            {
                clipPlaying = false;
                if (reportError || clipOnly) ShowNotice(VoiceMessage(error));
            }
        }
        finally
        {
            if (ReferenceEquals(playback, cancellation)) playback = null;
        }
    }

    void StopSpeaking()
    {
        companionPanel?.Session.StopSpeech();
        if (pendingClip is { } id) handledAudio = id;
        pendingClip = null;
        playback?.Cancel();
        if (pcmOutput is { } output) EndPcm(output);
        replyVoice.Stop();
        if (localSpeaking) { localSpeaking = false; sprite.SetSpeaking(false); }
        replyAudio.Stop();
        clipPlaying = false;
        backend.Audio.CancelPlayback();
    }

    void AudioNotice(string message)
    {
        if (!quitting && !locked && !hidden) ShowNotice(message);
    }

    void AudioTunnelLost()
    {
        if (quitting) return;
        bool recording = openingMic || microphone != null;
        if (recording) CancelVoiceInput();
        if (recording || playback != null) AudioNotice("连接中断，已停止本机录音和朗读。");
        StopSpeaking();
    }

    static bool VoiceError(Exception error) =>
        error is Win32Exception or COMException or IOException or UnauthorizedAccessException
            or InvalidOperationException or JsonException or VoiceUnavailable
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    static string VoiceMessage(Exception error) => error switch
    {
        UnauthorizedAccessException or IOException => "桌宠无法写入语音工作目录，请检查发布目录下的 data 权限。",
        COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException => "Windows 无法播放语音。",
        _ => error.Message
    };


    void ShowNotice(string message) => tray.ShowBalloonTip(3000, "昭玥", message, System.Windows.Forms.ToolTipIcon.Info);

    async void ToggleVoice()
    {
        if (!inputWindow.IsVisible || TalkBusy || recognition is not null || quitting || locked || hidden) return;
        if (microphone is null)
        {
            if ((backend.Mock || backend.IsLite) && backend.Lite?.Config is not { Enabled: true, CloudStt: true } && !Dictation.Installed)
            {
                Keyboard.Focus(input);
                SetMicStatus("可在输入框按 Win+H 听写，或安装离线语音组件。");
                return;
            }
            using var starting = new CancellationTokenSource();
            recognition = starting;
            openingMic = true;
            mic.IsEnabled = false;
            try
            {
                StopSpeaking();
                SetMicStatus("正在准备麦克风…");
                await backend.Audio.Acquire(true, false, CancelVoiceInput, starting.Token);
                starting.Token.ThrowIfCancellationRequested();
                if (!inputWindow.IsVisible || hidden || locked || quitting || TalkBusy) return;
                localInput.Reset();
                microphone = new Microphone(Microphone.SelectDevice(backend.Lite?.Config));
                sprite.SetListening(true);
                ClearRecordingRetry();
                recordingLimit.Start();
                SetButtonLabel(mic, "\uE71A", "停止", "停止录音并转写");
                SetMicStatus(backend.Lite?.Config is { Enabled: true, CloudStt: true }
                    ? "正在录音 · 停止或满 30 秒后上传至 Lite 接口"
                    : "正在录音，再点一次结束 · 最长 30 秒");
            }
            catch (OperationCanceledException) when (starting.IsCancellationRequested) { }
            catch (Exception error) when (VoiceError(error)) { SetMicStatus(VoiceMessage(error)); }
            finally
            {
                openingMic = false;
                recognition = null;
                mic.IsEnabled = true;
                if (microphone == null)
                {
                    backend.Audio.FinishCapture(false);
                    ResetMicButton();
                }
            }
            return;
        }

        recordingLimit.Stop();
        byte[] samples;
        try
        {
            using var completed = microphone;
            microphone = null;
            sprite.SetListening(false);
            samples = completed.Finish();
        }
        catch (Exception error) when (VoiceError(error))
        {
            backend.Audio.FinishCapture(false);
            ResetMicButton();
            SetMicStatus(VoiceMessage(error));
            return;
        }
        backend.Audio.FinishCapture(true);
        TranscribeRecording(samples);
    }

    async void TranscribeRecording(byte[] samples)
    {
        if (!inputWindow.IsVisible || TalkBusy || recognition is not null || microphone is not null || quitting) return;
        ClearRecordingRetry();
        using var cancellation = new CancellationTokenSource();
        recognition = cancellation;
        try
        {
            if (samples.Length < Microphone.SampleRate / 2)
            {
                SetMicStatus("录音太短，请再说一次。");
                return;
            }
            SetButtonLabel(mic, "\uE823", "转写", "正在转写语音");
            mic.IsEnabled = false;
            SetMicStatus(backend.Lite?.Config is { Enabled: true, CloudStt: true } ? "正在用 Lite 接口转写…" : backend.Mock || backend.IsLite ? "正在本机识别…" : "正在用网关语音服务转写…");
            var task = backend.Transcribe(samples, cancellation.Token);
            dictationTask = task;
            string transcript = await task;
            if (cancellation.IsCancellationRequested || !inputWindow.IsVisible) return;
            if (string.IsNullOrWhiteSpace(transcript))
            {
                SetMicStatus("没听清，请再说一次。");
                return;
            }
            int available = input.MaxLength - input.Text.Length + input.SelectionLength;
            if (transcript.Length > available)
            {
                SetMicStatus("输入已接近 4000 字，请删减一段后再录。");
                return;
            }
            int end = input.SelectionStart + transcript.Length;
            input.SelectedText = transcript;
            input.CaretIndex = end;
            Keyboard.Focus(input);
            SetMicStatus("已转成文字，可编辑后发送。");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (VoiceError(error))
        {
            if (cancellation.IsCancellationRequested || !inputWindow.IsVisible) return;
            if (error is VoiceUnavailable { Retryable: true })
            {
                pendingRecording = samples;
                retryTranscription.Visibility = Visibility.Visible;
            }
            SetMicStatus(VoiceMessage(error));
        }
        finally
        {
            if (ReferenceEquals(recognition, cancellation))
            {
                microphone = null;
                recognition = null;
                dictationTask = null;
                ResetMicButton();
            }
        }
    }

    void ClearRecordingRetry()
    {
        pendingRecording = null;
        retryTranscription.Visibility = Visibility.Collapsed;
    }

    void CancelVoiceInput()
    {
        ClearRecordingRetry();
        recordingLimit.Stop();
        microphone?.Dispose();
        microphone = null;
        sprite.SetListening(talk?.Holding == true);
        recognition?.Cancel();
        backend.Audio.FinishCapture(false);
        if (recognition is null) ResetMicButton();
        SetMicStatus("");
    }

    void ResetMicButton()
    {
        SyncLocalInput();
        SetButtonLabel(mic, "\uE720", "语音", backend.Lite?.Config is { Enabled: true, CloudStt: true } ? "录音后上传给已选择的 Lite 接口转写" : "语音输入");
        mic.IsEnabled = true;
    }

    void SetMicStatus(string message)
    {
        micStatus.Text = message;
        micStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (inputWindow.IsVisible) Layout();
    }
}
