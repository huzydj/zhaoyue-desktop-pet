using System;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

// The desk animation clock is independent of chat, capture and inference.
// Neither the renderer nor the animation state sees a key code.
internal sealed class DeskSprite : FrameworkElement
{
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    readonly BongoSkin? skin;
    readonly DeskArt? art;
    DeskTextureCache? textures;
    int textureWidth;
    internal async System.Threading.Tasks.Task PrepareTexturesAsync(int width)
    {
        if (skin != null || DeskLayeredArt.TryLoad() is not { } layers) return;
        if (width != textureWidth) textures = null;
        textureWidth = width;
        var next = await layers.PrepareAsync(width);
        if (textureWidth != width || next == null) return;
        textures = next;
        InvalidateVisual();
    }
    readonly Func<PadPose> readPad;
    internal bool UsesGamepad { get; }
    string clip = "idle", leaving = "idle";
    long since, leftAt = -1000, rightAt = -1000, last, epoch, wake;
    bool input, alternating, once, active;
    double turn, mouth = -1;
    double targetX, targetY, cursorX, cursorY, keyReach, keyTarget;
    ulong heldSlots, tappedSlots;
    int heldButtons, tappedButtons, activeKeySlot = -1, activeMouseBtn;
    long lastMove;
    PadPose pendingPad;
    internal string CurrentClip => clip;
    internal event Action? Finished;
    internal bool IsAnimating => timer.IsEnabled;
    internal long FrameCount { get; private set; }
    internal DeskPose Pose { get; private set; }

    internal DeskSprite(bool game, BongoSkin? skin = null, Func<PadPose>? readPad = null)
    {
        UsesGamepad = skin?.UsesGamepad ?? game;
        this.readPad = readPad ?? DeskActivity.Gamepad;
        this.skin = skin;
        if (skin == null)
        {
            art = DeskArt.Load();
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        Width = 160;
        Height = skin == null ? 160 : 120;
        epoch = Environment.TickCount64;
        timer.Tick += (_, _) => Tick(Environment.TickCount64);
        Unloaded += (_, _) => Play("idle", false, false);
        Tick(epoch);
    }

    internal void EnableInput(bool value)
    {
        input = value;
        if (input) return;
        ResetInput();
        Tick(Environment.TickCount64);
    }

    // Preserve a short auto-mode tap through the next animation tick.
    internal void LatchPad(PadPose value)
    {
        if (UsesGamepad && input && active) pendingPad = value;
    }

    internal void LatchKey(int slot, bool stillHeld)
    {
        PressKeySlot(slot);
        if (!stillHeld) PressKeySlot(slot, false);
        Beat(false);
    }

    void ResetInput()
    {
        pendingPad = default;
        leftAt = rightAt = -1000;
        lastMove = wake = 0;
        alternating = false;
        turn = cursorX = cursorY = targetX = targetY = keyReach = keyTarget = 0;
        activeKeySlot = -1;
        heldSlots = tappedSlots = 0;
        heldButtons = tappedButtons = activeMouseBtn = 0;
    }

    // Her right hand is on screen left, forward is toward the viewer.
    internal void MoveMouse(int dx, int dy)
    {
        if (!active || !input || UsesGamepad) return;
        targetX = Math.Clamp(targetX - dx / 360d, -1, 1);
        targetY = Math.Clamp(targetY - dy / 300d, -1, 1);
        lastMove = Environment.TickCount64;
        if (clip == "sleep") wake = lastMove;
    }

    internal void Beat(bool mouse)
    {
        if (!active || !input || UsesGamepad) return;
        long now = Environment.TickCount64;
        if (skin != null)
        {
            if (mouse || (alternating = !alternating)) rightAt = now;
            else leftAt = now;
        }
        else if (mouse) leftAt = now;
        else { rightAt = now; if (activeKeySlot < 0) keyTarget = Math.Round(2 * Math.Sin(now * .0091)) * .5; }
        if (clip == "sleep") wake = now;
        // Advance the first reaction without raising the steady-state frame rate.
        if (timer.Interval.TotalMilliseconds > 16) timer.Interval = TimeSpan.FromMilliseconds(16);
    }

    internal void PressKeySlot(int slot, bool down = true)
    {
        if (!active || !input || UsesGamepad || (uint)slot >= 64) return;
        ulong bit = 1UL << slot;
        if (!down) { heldSlots &= ~bit; return; }
        heldSlots |= bit;
        tappedSlots |= bit;
        activeKeySlot = slot;
    }

    internal void PressMouseButton(int button, bool down = true)
    {
        if (!active || !input || UsesGamepad || (uint)button > 5) return;
        int index = button == 0 ? 3 : button; // A wheel pulse must never release a held middle button.
        int bit = 1 << (index - 1);
        if (!down) { heldButtons &= ~bit; return; }
        if (button != 0) heldButtons |= bit;
        tappedButtons |= bit;
        activeMouseBtn = index;
        if (button == 0)
        {
            leftAt = Environment.TickCount64;
            if (clip == "sleep") wake = leftAt;
        }
    }

    internal void Play(string name, bool single, bool enabled)
    {
        if (active == enabled && name == clip && once == single) return;
        var now = Environment.TickCount64;
        if (clip != name || !active)
        {
            leaving = active && !once ? clip : "idle";
            since = now;
        }
        active = enabled;
        once = single;
        clip = name;
        if (!enabled)
        {
            timer.Stop();
            epoch = now;
            ResetInput();
        }
        Tick(now);
        if (enabled) timer.Start();
    }

    internal void SetSpeechLevel(double value) => mouth = value;
    internal static double Duration(string name) => name switch
    {
        "land" => .48, "thinking" => 3.8, "sleep" => 3.2, "talk" => 2,
        "ears" or "curious" or "listen" => 1.65, "happy" => 1.75, _ => 2.2
    };
    internal static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    internal static double Pulse(long millis) => millis < 0 || millis > 200 ? 0 :
        millis < 38 ? Ease((millis + 10) / 48d) : 1 - Ease((millis - 76) / 124d);

    internal void Tick(long now)
    {
        var delta = Math.Clamp(now - last, 0, 100);
        last = now;
        double t = (now - since) * .001;
        if (once && t >= Duration(clip))
        {
            timer.Stop();
            active = false;
            Finished?.Invoke();
            return;
        }
        var pad = UsesGamepad && active && input ? readPad() : default;
        if (pendingPad != default && !DeskActivity.HasGamepadActivity(pad)) pad = pendingPad;
        pendingPad = default;
        if (pad != default) wake = now;
        // A down/up pair between animation ticks still lights up for one frame.
        ulong keys = heldSlots | tappedSlots;
        int buttons = heldButtons | tappedButtons;
        tappedSlots = 0;
        tappedButtons = 0;
        if (keys != 0)
        {
            if ((keys & (1UL << activeKeySlot)) == 0) activeKeySlot = BitOperations.TrailingZeroCount(keys);
            keyTarget = Math.Clamp((DeskKeyMap.CapCenter(activeKeySlot).X - 629) / 175, -1, 1);
        }
        else if (activeKeySlot >= 0 || now - rightAt > 200)
        {
            if (skin == null) rightAt = -1000;
            keyTarget = 0;
            activeKeySlot = -1;
        }
        if (buttons == 0 && activeMouseBtn != 0)
        {
            if (skin == null) leftAt = -1000;
            activeMouseBtn = 0;
        }
        else if (buttons != 0 && (buttons & (1 << (activeMouseBtn - 1))) == 0)
            activeMouseBtn = BitOperations.TrailingZeroCount((uint)buttons) + 1;
        double step = 1 - Math.Exp(-delta / 62d);
        if (now - lastMove > 900)
        {
            targetX *= Math.Exp(-delta/470d);
            targetY *= Math.Exp(-delta/470d);
        }
        cursorX += step*(targetX-cursorX);
        cursorY += step*(targetY-cursorY);
        keyReach += (1 - Math.Exp(-delta / 56d)) * (keyTarget - keyReach);
        turn += ((UsesGamepad ? -pad.LX : cursorX*.45) - turn) * step;
        double l = pad.Right || skin == null && buttons != 0 ? 1 : Pulse(now - leftAt);
        double r = pad.Left || skin == null && keys != 0 ? 1 : Pulse(now - rightAt);
        double weight = Ease(t / (clip == "sleep" ? .55 : .18));
        if (once) weight *= Ease((Duration(clip) - t) / .28);
        if (clip == "sleep" && now - wake < 2600) weight = 0;
        double time = (now - epoch) * .001;
        double lid = BlinkWeight(time);
        bool blink = lid > .8;
        Pose = new(clip, leaving, t, time, weight, 1 - Ease(t / .25), l, r, turn, mouth, blink, UsesGamepad,
            cursorX, cursorY, keyReach, pad, lid, activeKeySlot, activeMouseBtn, keys, buttons);
        InvalidateVisual();
        var period = clip == "sleep" && weight >= 1 ? 100 : 41;
        if (timer.Interval.TotalMilliseconds != period) timer.Interval = TimeSpan.FromMilliseconds(period);
    }

    internal static double BlinkWeight(double time)
    {
        double cycle = time % 5.9;
        return Math.Max(Ease((cycle-3.58)/.1)*Ease((3.89-cycle)/.12),
            Ease((cycle-3.96)/.08)*Ease((4.21-cycle)/.12));
    }

    protected override void OnRender(DrawingContext dc)
    {
        FrameCount++;
        Draw(dc, Pose);
    }

    internal void Draw(DrawingContext dc, DeskPose p)
    {
        if (skin != null)
        {
            // Honor the geometry of the user's own skin. Emotes never require a mouth layer.
            dc.PushTransform(new TranslateTransform(0, -p.Lift * .12));
            skin.Draw(dc, p);
            dc.Pop();
        }
        else if (textures != null && DeskLayeredArt.TryLoad() is { } layered)
            layered.Draw(dc, p, textures);
        else art!.Draw(dc, p);
    }

    readonly byte[] pixel = new byte[4];
    readonly RenderTargetBitmap sample = new(1, 1, 96, 96, PixelFormats.Pbgra32);
    internal bool Opaque(double x, double y)
    {
        if (!(x >= 0 && y >= 0 && x < 1 && y < 1)) return false;
        if (skin != null) return skin.Opaque(x, y + Pose.Lift * .001);
        // Sample just the requested pixel and only while hovering this window.
        var point = new DrawingVisual();
        using (var dc = point.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-x * Width, -y * Height));
            dc.DrawDrawing(VisualTreeHelper.GetDrawing(this));
            dc.Pop();
        }
        sample.Clear();
        sample.Render(point);
        sample.CopyPixels(pixel, 4, 0);
        return pixel[3] >= 16;
    }
}

internal readonly record struct DeskPose(string Clip, string Leaving, double Seconds, double Time,
    double In, double Out, double Left, double Right, double Turn, double Mouth, bool Blink, bool Game,
    double MouseX = 0, double MouseY = 0, double Reach = 0, PadPose Pad = default, double Lid = 0,
    int KeySlot = -1, int MouseBtn = 0, ulong HeldSlots = 0, int MouseButtons = 0)
{
    internal (double X, double Y, double Trigger) Grip(bool screenLeft) =>
        screenLeft ? (-Pad.RX, Pad.RY, Pad.RT) : (-Pad.LX, Pad.LY, Pad.LT);
    internal double Amount(string id) => Clip == id ? In : Leaving == id ? Out : 0;
    internal double Lift => Amount("happy") * (20 + 16 * Math.Sin(Seconds * 10))
        + 18 * Amount("lift") + 11 * Amount("stretch") - 12 * Amount("land");
}
