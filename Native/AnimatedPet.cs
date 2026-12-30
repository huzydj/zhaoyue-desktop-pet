using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

sealed class AnimatedPet : Canvas
{
    const double SourceWidth = 960;
    const double SourceHeight = 1280;
    const double BlinkLength = 0.20;
    readonly DispatcherTimer frames;
    readonly Stopwatch clock = new();
    readonly RotateTransform tail;
    readonly RotateTransform tassel;
    readonly ScaleTransform leftEye;
    readonly ScaleTransform rightEye;
    readonly ScaleTransform breath;
    readonly TranslateTransform lift = new();
    readonly OrbitPet? orbit;
    static readonly string[] LayerNames = ["tail", "body", "tassel", "head", "eye-left", "eye-right", "front"];
    // Checking the form menu must not decode seven full-size images.
    internal static bool HasLayers { get; } = Array.TrueForAll(LayerNames, name =>
    {
        using var stream = PetTheme.OpenPicture(name);
        return stream != null;
    });
    static readonly Lazy<BitmapSource[]?> Planes = new(() =>
    {
        if (!HasLayers) return null;
        var layers = new BitmapSource[LayerNames.Length];
        for (int i = 0; i < LayerNames.Length; i++)
        {
            if (PetTheme.Picture(LayerNames[i]) is not { } image) return null;
            layers[i] = image;
        }
        return layers;
    });
    double nextBlink = 1.7;
    double blinkAt = double.NegativeInfinity;
    double replyAt = double.NegativeInfinity;
    bool animationEnabled = true;

    internal long FrameCount { get; private set; }
    internal int BlinkCount { get; private set; }
    internal int ReplyCount { get; private set; }
    internal bool IsAnimating => frames.IsEnabled;

    internal AnimatedPet(double width, double height)
    {
        Width = width;
        Height = height;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        var artwork = new Canvas();
        Children.Add(artwork);
        // Leave clearance around the drawing for moving ear tips, shoes and tail.
        double artWidth = width * 0.94;
        double artHeight = height * 0.94;
        artwork.Width = artWidth;
        artwork.Height = artHeight;
        SetLeft(artwork, (width - artWidth) / 2);
        SetTop(artwork, (height - artHeight) / 2);
        breath = new ScaleTransform(1, 1, artWidth * 0.48, artHeight * 0.96);
        artwork.RenderTransform = new TransformGroup { Children = { breath, lift } };

        tail = new RotateTransform(0, 545 * artWidth / SourceWidth, 862 * artHeight / SourceHeight);
        tassel = new RotateTransform(0, 520 * artWidth / SourceWidth, 600 * artHeight / SourceHeight);
        leftEye = new ScaleTransform(1, 1, 375 * artWidth / SourceWidth, 329 * artHeight / SourceHeight);
        rightEye = new ScaleTransform(1, 1, 506 * artWidth / SourceWidth, 295 * artHeight / SourceHeight);
        if (Planes.Value is { } layers)
        {
            Transform?[] transforms = [tail, null, tassel, null, leftEye, rightEye, null];
            for (int i = 0; i < layers.Length; i++)
            {
                var image = new Image { Width = artWidth, Height = artHeight, Source = layers[i],
                    RenderTransform = transforms[i] ?? Transform.Identity };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                artwork.Children.Add(image);
            }
        }
        else
        {
            orbit = new OrbitPet { Width = artWidth, Height = artHeight };
            artwork.Children.Add(orbit);
        }

        frames = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(42)
        };
        frames.Tick += (_, _) => Tick();
        Loaded += (_, _) => RefreshVisibility();
        Unloaded += (_, _) => RefreshVisibility();
        IsVisibleChanged += (_, _) => RefreshVisibility();
    }

    // Preserve the original rectangular hit target for layered artwork.
    internal bool Opaque(double x, double y) => orbit == null ||
        VisualTreeHelper.HitTest(this, new Point(x * Width, y * Height)) != null;

    void RefreshVisibility()
    {
        if (animationEnabled && IsLoaded && IsVisible && PresentationSource.FromVisual(this) is not null)
        {
            clock.Start();
            frames.Start();
        }
        else
        {
            frames.Stop();
            clock.Stop();
        }
    }

    internal void SetAnimationEnabled(bool enabled)
    {
        animationEnabled = enabled;
        if (!enabled) ApplyPose(0, double.PositiveInfinity, double.PositiveInfinity);
        RefreshVisibility();
    }

    internal void PlayReply()
    {
        if (!IsAnimating) return;
        double now = clock.Elapsed.TotalSeconds;
        replyAt = now;
        nextBlink = Math.Min(nextBlink, now + 0.13);
        ReplyCount++;
    }

    void Tick()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (now >= nextBlink)
        {
            blinkAt = now;
            nextBlink = now + 3.2 + Random.Shared.NextDouble() * 2.8;
            BlinkCount++;
        }
        ApplyPose(now, now - blinkAt, now - replyAt);
        FrameCount++;
    }

    internal void ApplyPose(double time, double blinkElapsed, double replyElapsed)
    {
        double blink = Pulse(blinkElapsed, BlinkLength);
        double reaction = Pulse(replyElapsed, 0.78);
        if (orbit != null)
        {
            orbit.Pose(time, blink, reaction);
            return;
        }
        tail.Angle = 1.85 * Math.Sin(time * 2.03) + 2.55 * reaction;
        tassel.Angle = 1.6 * Math.Sin(time * 1.87 - 0.5) + 2.4 * reaction;
        breath.ScaleY = 1 + 0.008 * Math.Sin(time * 1.65) - 0.005 * reaction;
        lift.Y = -1.8 * reaction;
        rightEye.ScaleY = leftEye.ScaleY = 1 - 0.94 * blink;
    }

    static double Pulse(double elapsed, double duration) =>
        elapsed >= 0 && elapsed < duration ? Math.Pow(Math.Sin(Math.PI * elapsed / duration), 2) : 0;
}

// An original vector companion for builds without the optional seven layers.
// All sizes share the same face. The window supplies the only animation clock.
sealed class OrbitPet : FrameworkElement
{
    static readonly Brush Pearl = new RadialGradientBrush
    {
        GradientOrigin = new(.32, .19), Center = new(.42, .33), RadiusX = .68, RadiusY = .72,
        GradientStops = { new(Colors.White, 0), new(Color.FromRgb(246, 241, 255), .52),
            new(Color.FromRgb(211, 198, 251), .82), new(Color.FromRgb(169, 150, 229), 1) }
    };
    static readonly Brush Peach = new SolidColorBrush(Color.FromRgb(255, 172, 185));
    static readonly Brush Gold = new LinearGradientBrush(Color.FromRgb(255, 240, 183), Color.FromRgb(255, 185, 92), 90);
    static readonly Brush Shadow = new SolidColorBrush(Color.FromArgb(52, 56, 38, 96));
    static readonly Pen Edge = new(PetTheme.Accent, 2.5);
    static readonly Pen Glint = new(Brushes.White, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    static readonly Pen Smile = new(PetTheme.Ink, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    static readonly Pen Rim = new(new SolidColorBrush(Color.FromRgb(138, 88, 93)), 1.8) { LineJoin = PenLineJoin.Round };
    static readonly Geometry Spark = Geometry.Parse("M0,-10 Q1,-2 8,0 Q1,2 0,10 Q-1,2 -8,0 Q-1,-2 0,-10Z");
    static readonly Geometry Shine = Geometry.Parse("M-31,-16 Q-27,-26 -16,-30");
    static readonly Geometry Lip = Geometry.Parse("M-5,4 Q0,10 5,4");
    static readonly Pen RingEdge = new(Rim.Brush, 7);
    static readonly Pen Band = new(Gold, 3.6);
    static readonly Geometry BackArc = Geometry.Parse("M-53,0 A53,16 0 0 1 53,0");
    static readonly Geometry FrontArc = Geometry.Parse("M-53,0 A53,16 0 0 0 53,0");
    double time, blink, reply;

    internal void Pose(double seconds, double blinkAmount, double response)
    {
        (time, blink, reply) = (seconds, blinkAmount, response);
        InvalidateVisual();
    }

    static void Face(DrawingContext d, double blink)
    {
        d.DrawEllipse(Pearl, Edge, new(), 42, 42);
        d.DrawGeometry(null, Glint, Shine);
        d.DrawEllipse(Brushes.White, null, new(-10, -33), 1.6, 1.6);
        for (int side = -1; side <= 1; side += 2)
        {
            d.DrawEllipse(Peach, null, new(side * 24, 2), 5.5, 2.8);
            d.PushTransform(new ScaleTransform(1, 1 - .83 * blink, 0, -5));
            d.DrawEllipse(PetTheme.Ink, null, new(side * 15, -5), 3.6, 6);
            d.DrawEllipse(Brushes.White, null, new(side * 15 - 1, -7.5), 1.2, 1.5);
            d.Pop();
        }
        d.DrawGeometry(null, Smile, Lip);
    }

    internal static DrawingImage Portrait()
    {
        var face = new DrawingGroup();
        using (var d = face.Open()) Face(d, 0);
        var image = new DrawingImage(face);
        image.Freeze();
        return image;
    }

    protected override void OnRender(DrawingContext d)
    {
        d.PushTransform(new ScaleTransform(ActualWidth / 120, ActualHeight / 160));
        double wave = Math.Sin(time * 1.8), rise = 2.6 * wave + 7 * reply;
        d.DrawEllipse(Shadow, null, new(60, 139), 28 - rise * .45, 3.4);
        d.PushTransform(new TranslateTransform(60, 78 - rise));
        var tilt = new RotateTransform(-14 + 3 * wave - 6 * reply);
        void Ring(Geometry arc)
        {
            d.PushTransform(new TranslateTransform(0, 12));
            d.PushTransform(tilt);
            d.DrawGeometry(null, RingEdge, arc);
            d.DrawGeometry(null, Band, arc);
            d.Pop();
            d.Pop();
        }
        Ring(BackArc);
        d.PushTransform(new RotateTransform(2 * Math.Sin(time * 1.3) + 5 * reply));
        Face(d, blink);
        d.Pop();
        Ring(FrontArc);
        void Star(double x, double y, double scale)
        {
            d.PushTransform(new TranslateTransform(x, y));
            d.PushTransform(new ScaleTransform(scale, scale));
            d.DrawGeometry(Gold, Rim, Spark);
            d.Pop();
            d.Pop();
        }
        Star(34, -40, .97 + .1 * wave + .2 * reply);
        Star(46, -30, .45 - .07 * wave);
        Star(-45, -27, .55 + .11 * wave);
        d.Pop();
        d.Pop();
    }
}
