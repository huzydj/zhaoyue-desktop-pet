using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Zhaoyue;

// Maintain the same input target and Viewbox while replacing just the artwork.
sealed class PetView : Grid
{
    readonly string directory = PetPaths.Q01;
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(900) };
    readonly DispatcherTimer presenceTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    readonly PetPresence presence = new(Random.Shared);
    AnimatedPet? classic;
    WeakReference<Q01Sprite>? recentModel;
    internal VPetSprite? Imported { get; private set; }
    internal DeskSprite? Desk { get; private set; }
    internal string Form { get; private set; } = "";
    internal bool Compact => Desk != null;
    internal bool Listening { get; private set; }
    internal Q01Sprite? Model { get; private set; }
    internal event Action? ModelFailed;
    internal event Action<string>? AvatarFailed;
    internal LiveAvatar? Avatar { get; private set; }
    internal SpriteAvatar? Png { get; private set; }
    bool ShowingPng => Png?.Visibility == Visibility.Visible;
    AvatarFace replyFace;
    internal string? ReplyMood => replyFace.Mood;
    bool retry;
    internal bool IsAnimating => ShowingPng ? Png!.IsAnimating : Avatar?.IsAnimating ?? Model?.IsAnimating ?? Desk?.IsAnimating ?? Imported?.IsAnimating ?? classic?.IsAnimating ?? false;
    internal long FrameCount => (Png?.FrameCount ?? 0) + (Avatar?.FrameCount ?? Model?.FrameCount ?? Desk?.FrameCount ?? Imported?.FrameCount ?? classic?.FrameCount ?? 0);
    internal int BlinkCount => Png?.BlinkCount ?? classic?.BlinkCount ?? 0; // Q01 blinks are baked into the frames.
    internal int ReplyCount { get; private set; }
    bool enabled, dragging, landing, speaking, thinking, sharedThinking;
    bool presenceEnabled = true;
    internal Func<bool>? AllowIdle { get; set; }
    string? reaction, gesture;
    bool Active => enabled && IsLoaded && IsVisible && PresentationSource.FromVisual(this) is not null;
    bool Busy => dragging || landing || speaking || thinking || sharedThinking || Listening;
    internal bool CanPreview => classic == null && Active && !Busy;

    internal PetView(double width, double height, bool? useQ01, bool animate)
    {
        Width = width;
        Height = height;
        Cursor = Cursors.Hand;
        ClipToBounds = true;
        enabled = animate;
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => Refresh();
        presenceTimer.Tick += (_, _) => UpdatePresence();
        MouseEnter += (_, _) => { if (presenceEnabled && CanPreview && reaction == null && gesture == null) hover.Start(); };
        MouseLeave += (_, _) => { hover.Stop(); presence.LeaveHead(); };
        PreviewMouseDown += (_, _) => { hover.Stop(); presence.LeaveHead(); };
        MouseMove += (_, e) =>
        {
            if (!CanTouch || IsMouseCaptured || e.LeftButton != MouseButtonState.Released ||
                e.RightButton != MouseButtonState.Released || e.MiddleButton != MouseButtonState.Released) return;
            var point = e.GetPosition(this);
            if (presence.Stroke(Environment.TickCount64, point.X / Width, point.Y / Height) is { } clip) Touch(clip);
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!CanTouch || !IsMouseCaptured) return;
            var point = e.GetPosition(this);
            Touch(presence.Tap(Environment.TickCount64, point.X / Width, point.Y / Height));
        };
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (!presenceEnabled || !IsMouseOver || IsMouseCaptured || !CanPreview || reaction != null ||
                gesture != null || AllowIdle?.Invoke() == false) return;
            presence.Interact(Environment.TickCount64);
            gesture = Random.Shared.Next(4) switch { 0 => "shy", 1 => "peek", _ => "curious" };
            Refresh();
        };
        if (useQ01.HasValue) UseModel(useQ01.Value);
    }

    bool CanTouch => presenceEnabled && Active && !Busy && reaction == null;

    void Touch(string clip)
    {
        hover.Stop();
        if (classic != null) { classic.PlayReply(); return; }
        gesture = clip;
        Refresh();
    }

    internal void UseModel(bool useQ01) => UseForm(useQ01 ? "normal" : "classic");

    internal void UseForm(string form, string? path = null)
    {
        if (form == "normal") form = Q01Sprite.DailyForm;
        if (form == Form && path == null) return;
        // Validate a selected folder before detaching the current animation.
        var avatar = form == "live2d" ? new LiveAvatar(new AvatarPack(path!)) : null;
        bool cat = PetPaths.CatInstalled && (!Q01Sprite.Installed || form.StartsWith("cat-", StringComparison.Ordinal));
        var imported = form == "vpet" ? new VPetSprite(path!) :
            cat && form is ("normal" or "cat-daily") ? new VPetSprite(Path.Combine(PetPaths.Cat,"vpet")) : null;
        SpriteAvatar? png = form switch
        {
            "sprite" => new SpriteAvatar(path!),
            "cat-sprite" => new SpriteAvatar(PetPaths.CatSprite),
            _ => null
        };
        if (cat && imported != null && form != "vpet" && File.Exists(PetPaths.CatSprite))
        {
            // Missing or damaged optional dialogue art must not take down the daily pet.
            try { png = new SpriteAvatar(PetPaths.CatSprite); }
            catch (Exception e) when (Q01Sprite.AssetError(e) || e is OverflowException) { }
        }
        bool game = form is "game" or "cat-game";
        var desk = form is "desk" or "game" or "bongo" or "cat-desk" or "cat-game"
            ? new DeskSprite(game, form == "bongo" ? new BongoSkin(path!) :
                cat ? new BongoSkin(Path.Combine(PetPaths.Cat,game ? "gamepad" : "desk")) : null) : null;
        hover.Stop();
        StopPresence();
        landing = false;
        reaction = null;
        classic?.SetAnimationEnabled(false);
        Model?.Play("idle", false, false);
        if (Model != null) recentModel = form == "classic" ? null : new(Model);
        Imported?.Play("idle", false, false);
        Desk?.Play("idle", false, false);
        Png?.Stop();
        Png = png;
        Avatar?.Dispose();
        Avatar = avatar;
        Children.Clear();
        classic = null;
        Model = null;
        Imported = imported;
        Desk = desk;
        Width = desk?.Width ?? 120;
        Height = desk?.Height ?? 160;
        Form = form;
        if (avatar != null)
        {
            avatar.Finished += Completed;
            avatar.Failed += () =>
            {
                if (Avatar != avatar) return;
                UseModel(true);
                AvatarFailed?.Invoke("Live2D 未能渲染，已切回日常形态。请检查本地模型、运行库与显卡支持。");
            };
            Children.Add(avatar);
            Refresh();
            return;
        }
        if (png != null)
        {
            png.Finished += Completed;
            if (imported != null)
            {
                png.Visibility = Visibility.Hidden;
                imported.Finished += Completed;
                Children.Add(imported);
            }
            Children.Add(png);
            Refresh();
            return;
        }
        if (desk != null || imported != null)
        {
            if (desk != null) { desk.Finished += Completed; Children.Add(desk); }
            else { imported!.Finished += Completed; Children.Add(imported); }
            Refresh();
            return;
        }
        bool useQ01 = form == "normal";
        if (useQ01)
        {
            try
            {
                if (recentModel != null && recentModel.TryGetTarget(out var recent)) Model = recent;
                else
                {
                    Model = new Q01Sprite(directory);
                    Model.Finished += Completed;
                    var loaded = Model;
                    Model.Failed += () => { if (Model == loaded) { UseModel(false); ModelFailed?.Invoke(); } };
                }
                Children.Add(Model);
            }
            catch (Exception error) when (Q01Sprite.AssetError(error)) { Model = null; }
        }
        if (Model == null)
        {
            Form = "classic";
            classic = new AnimatedPet(Width, Height);
            classic.SetAnimationEnabled(enabled);
            Children.Add(classic);
            if (useQ01) ModelFailed?.Invoke();
        }
        Refresh();
    }

    void Completed()
    {
        if (landing) landing = false;
        else
        {
            reaction = null;
            if (!speaking) replyFace = default;
        }
        gesture = null;
        Refresh();
    }

    internal bool Opaque(double x, double y) => ShowingPng ? Png!.Opaque(x,y) : Model?.Opaque(x, y) ?? Imported?.Opaque(x, y)
        ?? Desk?.Opaque(x, y) ?? Avatar?.Opaque(x, y) ?? classic?.Opaque(x, y) ?? true;

    internal void SetExpression(System.Text.Json.JsonElement? expression, string? emote = null)
    {
        replyFace = AvatarFace.Read(expression, emote);
        Avatar?.SetExpression(replyFace);
        if (Png != null) Refresh();
    }

    internal void SetAnimationEnabled(bool value)
    {
        enabled = value;
        classic?.SetAnimationEnabled(value);
        Refresh();
    }

    internal void SetPresenceEnabled(bool value)
    {
        if (presenceEnabled == value) return;
        presenceEnabled = value;
        StopPresence();
        Refresh();
    }

    void StopPresence()
    {
        hover.Stop();
        presenceTimer.Stop();
        gesture = null;
        presence.Reset(Environment.TickCount64);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LastInputInfo { public uint Size, Time; }
    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInputInfo info);

    void UpdatePresence()
    {
        if (!presenceEnabled || !CanPreview || reaction != null || gesture != null || hover.IsEnabled || AllowIdle?.Invoke() == false) return;
        // Only the age of the last system input is needed, never keys, windows or screen content.
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return;
        long now = Environment.TickCount64;
        uint elapsed = unchecked((uint)now - info.Time);
        if (elapsed > int.MaxValue) return;
        bool sleeping = presence.Sleeping;
        gesture = presence.Tick(now, (int)(elapsed / 1000));
        if (gesture != null || presence.Sleeping != sleeping) Refresh();
    }

    internal void ReactToTask(AgentCue task)
    {
        // A direct question or completion must remain visible even just after a working cue.
        if (Compact && presenceEnabled && CanPreview && (reaction == null || reaction == "ears") &&
            task.Kind is AgentEvent.Question or AgentEvent.Finished or AgentEvent.Stopped)
        {
            Preview(PetPresence.ClipFor(task.Emote) ?? "ears");
            return;
        }
        ReactSilently(task.Emote);
    }

    internal void ReactSilently(string? emote)
    {
        if (!presenceEnabled || !Active || Busy || reaction != null || hover.IsEnabled) return;
        // A short fight can finish before the four-second focus pose ends.
        // SilentReaction enforces the minimum focus time and outcome cooldown.
        if (gesture != null && !(gesture == "thinking" && emote is "cheer" or "worried")) return;
        if (presence.SilentReaction(Environment.TickCount64, emote) is not { } clip) return;
        if (classic != null) { classic.PlayReply(); return; }
        gesture = clip;
        Refresh();
    }

    internal void SetDragging(bool value)
    {
        if (dragging == value) return;
        if (value) reaction = null;
        dragging = value;
        landing = !value && classic == null && Active;
        Refresh();
    }

    internal void SetSpeaking(bool value)
    {
        if (speaking == value) return;
        if (value) reaction = null;
        if (!value && !thinking && !sharedThinking) replyFace = default;
        speaking = value;
        Refresh();
    }

    internal void SetSpeechLevel(double level)
    {
        Model?.SetSpeechLevel(level);
        Desk?.SetSpeechLevel(level);
        Avatar?.SetLevel(level);
        Png?.SetLevel(level);
    }

    internal void SetListening(bool value)
    {
        if (value == Listening) return;
        if (value && !speaking) replyFace = default;
        Listening = value;
        if (value) reaction = null;
        Refresh();
    }

    internal void SetStatus(string status, string? replyClip)
    {
        retry = status is "offline" or "retry";
        if (status == "queued") SetExpression(null);
        if (status is "failed" or "offline" && !speaking) replyFace = default;
        thinking = status is "queued" or "waiting" or "tool" or "streaming";
        if (thinking) reaction = null;
        if (status == "completed" && replyClip != null) PlayClip(replyClip);
        else Refresh();
    }

    internal void SetSharedThinking(bool value)
    {
        if (value == sharedThinking) return;
        if (value) reaction = null;
        if (value) SetExpression(null);
        sharedThinking = value;
        Refresh();
    }

    internal void PlayReply(string? emote = null) => PlayClip(PetPresence.ClipFor(emote) ?? "ears");

    void PlayClip(string clip)
    {
        if (!Active) return;
        ReplyCount++;
        if (classic != null)
        {
            presence.Interact(Environment.TickCount64);
            classic.PlayReply();
            return;
        }
        // Shared answers arrive just before the asking flag clears. Keep that
        // handoff, but don't replay an interrupted reaction after speech or drag.
        reaction = speaking || dragging || landing || thinking ? null : clip;
        Refresh();
    }

    internal void Preview(string id, string? mood = null)
    {
        if (!CanPreview) return;
        hover.Stop();
        presence.Interact(Environment.TickCount64);
        gesture = null;
        SetExpression(null,mood);
        reaction = id == "idle" ? null : id;
        Refresh();
    }

    void Refresh()
    {
        if (!Active)
        {
            hover.Stop();
            StopPresence();
            landing = false;
            reaction = null;
            Model?.Play("idle", false, false);
            Imported?.Play("idle", false, false);
            Desk?.Play("idle", false, false);
            Avatar?.Play("idle", false, false);
            Png?.Stop();
            if (Png != null && Imported != null)
            {
                Png.Visibility = Visibility.Hidden;
                Imported.Visibility = Visibility.Visible;
            }
            return;
        }
        if (presenceEnabled && classic == null && !presenceTimer.IsEnabled)
        {
            presence.Reset(Environment.TickCount64);
            presenceTimer.Start();
        }
        // Interrupt small gestures immediately. Don't replay them after a drag, reply or speech.
        if (Busy || reaction != null)
        {
            hover.Stop();
            gesture = null;
            presence.Interact(Environment.TickCount64);
        }
        // After landing, re-evaluate current audio/request state, not a stale snapshot.
        var action = PetBehaviorController.Animation(dragging, landing, speaking, thinking || sharedThinking,
            reaction, gesture, presence.Sleeping);
        if (Listening && !dragging && !landing && !speaking)
            action = (Desk != null ? "listen" : "thinking", false);
        Model?.Play(action.Clip, action.Once, true);
        if (Png != null)
        {
            bool reply = action.Once && reaction != null && !landing;
            bool dialogue = !dragging && !landing &&
                (speaking || Listening || thinking || sharedThinking || retry || reply && replyFace.Mood != null);
            if (Imported == null || dialogue)
            {
                if (Imported != null)
                {
                    Imported.Play("idle",false,false);
                    Imported.Visibility = Visibility.Hidden;
                }
                Png.Visibility = Visibility.Visible;
                string phase = dialogue ? speaking ? "speaking" : Listening ? "listening" :
                    thinking || sharedThinking ? "thinking" : retry ? "retry" : "idle" :
                    action.Clip == "talk" ? "speaking" : "idle";
                string? mood = dialogue ? replyFace.Mood
                    : AvatarFace.Read(null,action.Clip).Mood;
                Png.Play(phase,mood,action.Once ? action.Clip : null);
                return;
            }
            Png.Stop();
            Png.Visibility = Visibility.Hidden;
            Imported.Visibility = Visibility.Visible;
        }
        Imported?.Play(action.Clip, action.Once, true);
        Desk?.Play(action.Clip, action.Once, true);
        Avatar?.Play(action.Clip, action.Once, true, Listening, speaking, reply: action.Once && reaction != null && !landing);
    }
}
