using System;
using System.Windows;
using System.Windows.Media;

namespace Zhaoyue;

// Use the pose's own clock. No overlays outside the pet window and no extra animation timer.
sealed partial class Q01Sprite
{
    bool accents;
    static readonly Geometry Glint = Geometry.Parse(
        "M0,-1 C.09,-.3 .25,-.14 .79,0 C.25,.13 .09,.25 0,1 C-.09,.25 -.25,.13 -.79,0 C-.25,-.14 -.09,-.3 0,-1 Z");
    static readonly Geometry Moon = Geometry.Parse(
        "M.18,-1 A1,1 0 1 0 .96,.26 A.8,.8 0 0 1 .18,-1 Z");
    static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(255, 220, 139));
    static readonly Brush Rose = new SolidColorBrush(Color.FromRgb(255, 162, 209));
    static readonly Brush Lilac = new SolidColorBrush(Color.FromRgb(200, 175, 255));
    static readonly Pen Rim = new(Brushes.White, .2) { LineJoin = PenLineJoin.Round };

    void OnPoseChanged()
    {
        bool show = Current.Id is "land" or "lift" or "nuzzle" or "stretch" or "peek" or "happy";
        if (show || accents) InvalidateVisual();
        accents = show;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!accents) return;
        dc.PushTransform(new ScaleTransform(ActualWidth / 120, ActualHeight / 160));
        PaintAccents(dc, Current.Id, FrameIndex);
        dc.Pop();
    }

    internal static void PaintAccents(DrawingContext dc, string id, int frame)
    {
        // Each spark has its own start and path. Grow fast, float up, then fade.
        void Spark(int start, int span, double x, double y, double dx, double dy,
            double size, Brush ink, bool crescent = false, double arc = 0)
        {
            double t = (double)(frame - start) / span;
            if (t <= 0 || t >= 1) return;
            double ease = t * (2 - t);
            double bright = Math.Min(1, Math.Min(5 * t, (1 - t) * 2.4));
            double radius = size * (.3 + .7 * bright);
            Matrix transform = Matrix.Identity;
            transform.Scale(radius, radius);
            transform.Rotate((t - .5) * (crescent ? 34 : 72));
            transform.Translate(x + dx * ease, y + dy * ease - arc * 4 * t * (1 - t));
            dc.PushOpacity(bright);
            dc.PushTransform(new MatrixTransform(transform));
            dc.DrawGeometry(ink, Rim, crescent ? Moon : Glint);
            dc.Pop();
            dc.Pop();
        }
        switch (id)
        {
            case "nuzzle":
                Spark(3, 24, 28, 47, -12, -23, 5, Rose);
                Spark(9, 22, 21, 52, -10, -13, 3.3, Gold);
                Spark(23, 21, 89, 26, 13, -14, 4.1, Gold);
                Spark(29, 23, 30, 43, -11, -19, 4.3, Lilac);
                break;
            case "stretch":
                Spark(10, 45, 22, 46, -6, -25, 7, Gold, true);
                Spark(15, 29, 26, 49, -1, -15, 3.5, Lilac);
                Spark(23, 24, 13, 43, -5, -15, 3, Gold);
                break;
            case "peek":
                Spark(10, 19, 22, 48, -9, -12, 4.4, Gold);
                Spark(16, 21, 20, 53, -10, -4, 2.8, Lilac);
                break;
            case "lift":
                Spark(2, 19, 71, 138, 9, 9, 3.8, Gold);
                Spark(9, 17, 48, 136, -10, 8, 2.9, Lilac);
                Spark(24, 20, 44, 134, -8, 12, 3.6, Gold);
                Spark(30, 18, 73, 134, 11, 9, 2.7, Lilac);
                break;
            case "land":
            case "happy":
                int hit = id == "land" ? 5 : 17;
                foreach (int side in new[] { -1, 1 })
                {
                    Spark(hit, 16, 58 + side * 8, 153, side * 28, 1, 4.3, Gold, arc: 11);
                    Spark(hit + 2, 16, 58 + side * 9, 154, side * 18, 2, 3.3, Lilac, arc: 5);
                }
                break;
        }
    }
}
