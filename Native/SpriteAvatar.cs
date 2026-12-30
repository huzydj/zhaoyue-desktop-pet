using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal sealed class SpriteAvatar : FrameworkElement
{
    readonly DispatcherTimer blink = new(DispatcherPriority.Background);
    readonly DispatcherTimer syllable = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(145) };
    readonly DispatcherTimer finish = new(DispatcherPriority.Background);
    readonly byte[] sample = new byte[4];
    readonly SpritePack pack;
    BitmapSource image;
    bool closed, fallbackOpen, closeUp;
    int mouth = -1;
    string? mood, once;
    internal string Phase { get; private set; } = "idle";
    internal string Current { get; private set; } = "";
    internal bool IsAnimating => blink.IsEnabled;
    internal bool HasViewport => pack.Viewport.HasValue;
    internal long FrameCount { get; private set; }
    internal int BlinkCount { get; private set; }
    internal event Action? Finished;

    internal SpriteAvatar(string path)
    {
        pack = new(path);
        image = pack.Idle;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        blink.Tick += (_,_) =>
        {
            closed = !closed;
            if (closed) BlinkCount++;
            blink.Interval = closed ? TimeSpan.FromMilliseconds(125) : Delay();
            DrawFrame();
        };
        syllable.Tick += (_,_) => { fallbackOpen = !fallbackOpen; DrawFrame(); };
        finish.Tick += (_,_) => { finish.Stop(); once = null; Finished?.Invoke(); };
        Unloaded += (_,_) => Stop();
        DrawFrame();
    }

    static TimeSpan Delay() => TimeSpan.FromMilliseconds(Random.Shared.Next(2600,6100));

    internal void SetCloseUp(bool value)
    {
        if (closeUp == value) return;
        closeUp = value;
        Current = "";
        DrawFrame();
    }

    internal void SetLevel(double level)
    {
        mouth = Q01Sprite.MouthFor(level);
        if (Phase != "speaking") return;
        syllable.IsEnabled = mouth < 0 && IsAnimating;
        DrawFrame();
    }

    internal void Play(string phase, string? face, string? single)
    {
        if (phase != Phase)
        {
            if (phase == "speaking") fallbackOpen = true;
            else mouth = -1;
        }
        Phase = phase;
        mood = face;
        if (!blink.IsEnabled) { blink.Interval = Delay(); blink.Start(); }
        syllable.IsEnabled = phase == "speaking" && mouth < 0;
        if (single != once)
        {
            finish.Stop();
            once = single;
            if (single != null)
            {
                finish.Interval = TimeSpan.FromMilliseconds(single == "land" ? 450 : 2250);
                finish.Start();
            }
        }
        DrawFrame();
    }

    internal void Stop()
    {
        blink.Stop();
        syllable.Stop();
        finish.Stop();
        once = mood = null;
        Phase = "idle";
        closed = false;
        mouth = -1;
        DrawFrame();
    }

    void DrawFrame()
    {
        string next = pack.Select(mood,Phase,mouth < 0 ? fallbackOpen : mouth > 0,closed);
        if (Current == next) return;
        Current = next;
        try { image = pack.Get(next); }
        catch (Exception e) when (Q01Sprite.AssetError(e) || e is OverflowException) { image = pack.Idle; }
        if (closeUp) image = pack.Crop(image);
        FrameCount++;
        InvalidateVisual();
    }

    Rect Area()
    {
        double scale = Math.Min(ActualWidth/image.PixelWidth, ActualHeight/image.PixelHeight);
        double w = image.PixelWidth*scale, h = image.PixelHeight*scale;
        return new((ActualWidth-w)/2,closeUp ? (ActualHeight-h)/2 : ActualHeight-h,w,h);
    }

    protected override void OnRender(DrawingContext dc) => dc.DrawImage(image,Area());

    internal bool Opaque(double x, double y)
    {
        var area = Area();
        x = (x*ActualWidth-area.X)/area.Width;
        y = (y*ActualHeight-area.Y)/area.Height;
        if (!(x >= 0 && x < 1 && y >= 0 && y < 1)) return false;
        image.CopyPixels(new Int32Rect((int)(x*image.PixelWidth),(int)(y*image.PixelHeight),1,1),sample,4,0);
        return sample[3] >= 16;
    }
}
