using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// Visual slots only. Keep the original 0..37 bindings stable for existing skins.
internal static class DeskKeyMap
{
    internal static int SlotOf(int vk) => vk switch
    {
        0x20 => 0, 0x11 or 0xA2 or 0xA3 => 1, 0x12 or 0xA4 or 0xA5 => 2, // Space, Ctrl, Alt
        0xBF => 3, 0xBE => 4, 0xBC => 5,
        'M' => 6, 'N' => 7, 'B' => 8, 'V' => 9, 'C' => 10, 'X' => 11, 'Z' => 12,
        0x10 or 0xA0 or 0xA1 => 13, 0xBA => 14, // Shift, semicolon
        'L' => 15, 'K' => 16, 'J' => 17, 'H' => 18, 'G' => 19, 'F' => 20, 'D' => 21,
        0x0D => 22, 'S' => 23, 'A' => 24, 0x09 => 25, // Enter, S, A, Tab
        'I' => 26, 'U' => 27, 'Y' => 28, 'T' => 29, 'R' => 30, 'E' => 31, 'W' => 32, 'Q' => 33,
        0x08 => 34, 0x1B => 35, 'O' => 36, 'P' => 37, // Backspace, Esc
        >= '0' and <= '9' => 38 + vk - '0',
        >= 0x25 and <= 0x28 => 48 + vk - 0x25, // Left, Up, Right, Down
        0x14 => 52, 0x5B or 0x5C => 53, 0x5D => 54, // Caps, Win, Menu
        0xC0 => 55, 0xBD => 56, 0xBB => 57, // grave, minus, equals
        0xDB => 58, 0xDD => 59, 0xDC => 60, 0xDE => 61, // brackets, backslash, quote
        _ => -1
    };

    // Measured centres in desk_base.png. Space is nearest her and 1 is on
    // screen right. The compact artwork shares a few caps, never the slot bits.
    internal static Rect CapRect(int slot)
    {
        static Rect Cap(double x, double y, double width = 24) => new(x - width / 2, y - 5.5, width, 11);
        return slot switch
        {
            0 => Cap(625, 757, 166), 1 => Cap(786, 757), 2 => Cap(725, 757),
            53 => Cap(756, 757), 54 => Cap(491, 757),
            48 => Cap(521, 757), 49 => Cap(491, 757), 50 => Cap(462, 757), 51 => Cap(478, 770, 62),
            3 => Cap(478, 770, 62), 13 => Cap(782, 770, 46),
            >= 4 and <= 12 => Cap(528 + (slot - 4) * 26.4, 770), // period through Z
            22 or 61 => Cap(467, 783, 52), 52 => Cap(793, 783, 38),
            >= 14 and <= 21 => Cap(512 + (slot - 14) * 27.2, 783), // semicolon through D
            23 => Cap(730, 783), 24 => Cap(757, 783),
            25 => Cap(804, 796, 34), 59 or 60 => Cap(451, 796, 36), 58 => Cap(487, 796),
            37 => Cap(515, 796), 36 => Cap(543, 796),
            >= 26 and <= 33 => Cap(572 + (slot - 26) * 28.3, 796), // I through Q
            34 => Cap(454, 810, 50), 57 => Cap(497, 810), 56 => Cap(527, 810),
            38 => Cap(555, 810), >= 39 and <= 47 => Cap(818 - (slot - 39) * 29.2, 810),
            35 or 55 => Cap(818, 810),
            _ => Cap(629, 783)
        };
    }

    internal static Point CapCenter(int slot)
    {
        var r = CapRect(slot);
        return new Point(r.X + r.Width * 0.5, r.Y + r.Height * 0.5);
    }
}

internal sealed class DeskLayeredArt
{
    const double Canvas = 1024.0;
    const double FaceX = 368.0, FaceY = 348.0, FaceW = 278.0, FaceH = 134.0;

    static readonly Point LeftShoulder = new(430.0, 520.0);
    static readonly Point RightShoulder = new(585.0, 520.0);
    static readonly Point BodyPivot = new(512.0, 520.0);
    static readonly Point LeftSocket = new(307.2, 799.8);
    static readonly Point RightSocket = new(704.9, 800.0);
    static readonly Point LeftBallRest = new(307.2, 754.0);
    static readonly Point RightBallRest = new(704.9, 754.0);
    static readonly Point AbxyHandRest = new(425.0, 756.0);
    static readonly Point DpadHandRest = new(590.0, 758.0);
    const double KeyboardZoneSplitX = 645;

    static readonly Brush KeyGlowFill = FrozenBrush(Color.FromArgb(165, 255, 224, 128));
    static readonly Pen KeyGlowPen = FrozenPen(Color.FromArgb(220, 255, 245, 200), 2.5);
    static readonly Brush PadGlowFill = FrozenBrush(Color.FromArgb(165, 232, 165, 255));
    static readonly Pen PadGlowPen = FrozenPen(Color.FromArgb(230, 255, 232, 165), 3.0);
    static readonly Brush MouseClickFill = FrozenBrush(Color.FromArgb(160, 255, 210, 120));
    static readonly Pen ShaftOutline = FrozenPen(Color.FromRgb(86, 70, 108), 15.0);
    static readonly Pen ShaftCore = FrozenPen(Color.FromRgb(198, 194, 218), 9.0);
    static readonly Pen ShaftShine = FrozenPen(Color.FromRgb(238, 236, 250), 3.0);
    static readonly Brush SocketCap = FrozenBrush(Color.FromRgb(115, 98, 140));
    static readonly Brush TriggerBar = FrozenBrush(Color.FromRgb(255, 208, 112));
    static readonly Brush BallSpec = FrozenBrush(Color.FromArgb(200, 255, 250, 255));
    static readonly Pen BallOutline = FrozenPen(Color.FromRgb(86, 70, 108), 3.0);
    static readonly Brush BallFill = FrozenBallBrush();
    static readonly Brush GoldBadge = FrozenBrush(Color.FromRgb(255, 212, 108));
    static readonly Brush PinkBadge = FrozenBrush(Color.FromRgb(255, 166, 196));
    static readonly Brush VioletBadge = FrozenBrush(Color.FromRgb(154, 108, 206));
    static readonly Brush BlushGlow = FrozenBrush(Color.FromArgb(95, 255, 146, 174));
    static readonly Pen BadgeHalo = FrozenPen(Color.FromRgb(255, 250, 246), 24.0);
    static readonly Pen BadgeRim = FrozenPen(Color.FromRgb(255, 250, 246), 7.0);
    static readonly Pen AlertCore = FrozenPen(Color.FromRgb(243, 150, 67), 13.0);
    static readonly Pen VioletCore = FrozenPen(Color.FromRgb(147, 100, 199), 12.0);
    static readonly Pen GrumpyHalo = FrozenPen(Color.FromRgb(255, 246, 250), 18.0);
    static readonly Pen GrumpyCore = FrozenPen(Color.FromRgb(226, 98, 134), 9.0);
    static readonly Geometry SparkGeo = FrozenGeo("M0 -34 Q5 -6 30 0 Q5 6 0 34 Q-5 6 -30 0 Q-5 -6 0 -34Z");
    static readonly Geometry HeartGeo = FrozenGeo("M0 32 C-82 -20 -20 -58 0 -24 C32 -56 72 -12 0 32Z");
    static readonly Geometry QuestionGeo = FrozenGeo("M-24 -20 C-23 -70 50 -52 18 -18 Q-2 -9 0 5");
    static readonly Geometry ZzzGeo = FrozenGeo("M-20 -24 H22 L-19 20 H23");
    static readonly Geometry GrumpyGeo = FrozenGeo("M-24 -8 Q-8 -8 -8 -24 M8 -24 Q8 -8 24 -8 M-24 8 Q-8 8 -8 24 M8 24 Q8 8 24 8");

    static readonly (ushort Mask, double X, double Y)[] FaceButtons =
    [
        (0x1000, 444, 768), // A nearest her, Y nearest viewer
        (0x2000, 399, 787), // B
        (0x4000, 484, 787), // X
        (0x8000, 438, 807), // Y
    ];

    static readonly (ushort Mask, double X, double Y)[] DpadButtons =
    [
        (0x0001, 590, 806), // Up points towards the viewer
        (0x0002, 585, 772), // Down
        (0x0004, 615, 788), // Left
        (0x0008, 560, 788), // Right
    ];

    // Four front shoulder buttons along y=852 (viewer left -> right: RT, RB, LB, LT)
    static readonly (ushort Mask, double X, bool IsTrigger, bool IsRight)[] ShoulderButtons =
    [
        (0, 393, true, true),       // RT
        (0x0200, 472, false, true), // RB
        (0x0100, 552, false, false),// LB
        (0, 631, true, false),      // LT
    ];

    readonly BitmapSource bodyIdle, faceBlink, faceTalkSmall, faceTalkOpen, faceHappy;
    readonly BitmapSource deskBase, gameBase, mouse;
    readonly DeskArmMesh deskArmLeft, deskArmRight, gameArmLeft, gameArmRight, gameArmAbxy, gameArmDpad;

    static DeskLayeredArt? cached;
    static bool triedLoad;

    internal static DeskLayeredArt? TryLoad()
    {
        if (triedLoad) return cached;
        triedLoad = true;
        var dir = FindArtDirectory();
        if (dir == null) return null;
        try { cached = new DeskLayeredArt(dir); }
        catch { cached = null; }
        return cached;
    }

    static string? FindArtDirectory()
    {
        return File.Exists(Path.Combine(PetPaths.Desk, "body_idle.png")) ? PetPaths.Desk : null;
    }

    DeskLayeredArt(string dir)
    {
        bodyIdle = LoadPng(dir, "body_idle.png");
        faceBlink = LoadPng(dir, "face_blink.png");
        faceTalkSmall = LoadPng(dir, "face_talk_small.png");
        faceTalkOpen = LoadPng(dir, "face_talk_open.png");
        faceHappy = LoadPng(dir, "face_happy.png");
        deskBase = LoadPng(dir, "desk_base.png");
        gameBase = LoadPng(dir, "game_base.png");
        mouse = LoadPng(dir, "mouse.png");

        deskArmLeft = new(LoadPng(dir, "desk_arm_left.png"));
        deskArmRight = new(LoadPng(dir, "desk_arm_right.png"));
        gameArmLeft = new(LoadPng(dir, "game_arm_left.png"));
        gameArmRight = new(LoadPng(dir, "game_arm_right.png"));
        gameArmAbxy = File.Exists(Path.Combine(dir, "game_arm_abxy.png"))
            ? new(LoadPng(dir, "game_arm_abxy.png"))
            : deskArmLeft;
        gameArmDpad = File.Exists(Path.Combine(dir, "game_arm_dpad.png"))
            ? new(LoadPng(dir, "game_arm_dpad.png"))
            : deskArmRight;
    }

    static BitmapSource LoadPng(string dir, string name)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(Path.Combine(dir, name), UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    // Desk and game views use one size-keyed job, including facial overlays.
    // UI-thread requests only. A resize cancels the old job between scanlines.
    int wantedWidth;
    CancellationTokenSource? preparing;
    Task<DeskTextureCache?>? job;
    internal Task<DeskTextureCache?> PrepareAsync(int pixels)
    {
        if (pixels == wantedWidth && job != null) return job;
        wantedWidth = pixels;
        preparing?.Cancel();
        preparing?.Dispose();
        preparing = null;
        if (pixels is < 32 or >= 900) return job = Task.FromResult<DeskTextureCache?>(null);
        preparing = new();
        var token = preparing.Token;
        return job = Task.Run<DeskTextureCache?>(() =>
        {
            try
            {
                var result = new DeskTextureCache(pixels);
                var canvas = new Rect(0,0,Canvas,Canvas);
                var face = new Rect(FaceX,FaceY,FaceW,FaceH);
                result.Add(bodyIdle,canvas,true,token);
                result.Add(deskBase,canvas,false,token);
                result.Add(gameBase,canvas,false,token);
                result.Add(mouse,canvas,true,token);
                foreach (var image in new[] { faceBlink, faceTalkSmall, faceTalkOpen, faceHappy })
                    result.Add(image,face,true,token);
                return token.IsCancellationRequested ? null : result;
            }
            catch (Exception e) when (e is OperationCanceledException or OverflowException || Q01Sprite.AssetError(e))
            {
                return null; // The unfiltered high-quality drawing stays available.
            }
        });
    }

    static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static Pen FrozenPen(Color c, double width)
    {
        var p = new Pen(FrozenBrush(c), width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        p.Freeze();
        return p;
    }

    static Geometry FrozenGeo(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    static void DrawReactions(DrawingContext d, DeskPose p)
    {
        double bounce = 8.0 * Math.Sin(p.Time * 5.0);
        void Badge(string kind, double amount, double x, double y, double rot = -10.0)
        {
            if (amount <= 0.02) return;
            double s = Math.Clamp(amount, 0, 1.15);
            var tx = new TransformGroup();
            tx.Children.Add(new ScaleTransform(s, s));
            tx.Children.Add(new RotateTransform(rot));
            tx.Children.Add(new TranslateTransform(x, y + bounce));
            d.PushTransform(tx);
            if (kind == "spark")
                d.DrawGeometry(GoldBadge, BadgeRim, SparkGeo);
            else if (kind == "heart")
                d.DrawGeometry(PinkBadge, BadgeRim, HeartGeo);
            else if (kind == "!")
            {
                d.DrawLine(BadgeHalo, new Point(0, -44), new Point(0, 4));
                d.DrawLine(AlertCore, new Point(0, -44), new Point(0, 4));
                d.DrawEllipse(GoldBadge, BadgeRim, new Point(0, 30), 11, 11);
            }
            else if (kind == "?")
            {
                d.DrawGeometry(null, BadgeHalo, QuestionGeo);
                d.DrawGeometry(null, VioletCore, QuestionGeo);
                d.DrawEllipse(VioletBadge, BadgeRim, new Point(0, 33), 10, 10);
            }
            else if (kind == "z")
            {
                d.DrawGeometry(null, BadgeHalo, ZzzGeo);
                d.DrawGeometry(null, VioletCore, ZzzGeo);
            }
            else if (kind == "grumpy")
            {
                d.DrawGeometry(null, GrumpyHalo, GrumpyGeo);
                d.DrawGeometry(null, GrumpyCore, GrumpyGeo);
            }
            d.Pop();
        }

        double happy = p.Amount("happy");
        Badge("spark", happy, 130, 290);
        Badge("spark", happy, 888, 190, 12);
        Badge("heart", Math.Min(1.0, p.Amount("shy") + p.Amount("bye") + p.Amount("nuzzle")), 135, 340);
        Badge("!", Math.Min(1.0, p.Amount("ears") + p.Amount("listen") * 0.85), 125, 270);
        Badge("?", Math.Min(1.0, p.Amount("curious") + p.Amount("peek")), 892, 185, 8);
        double sleep = p.Amount("sleep");
        Badge("z", sleep * 0.62, 855, 225, -6);
        Badge("z", sleep, 905, 152, -12);
        Badge("grumpy", p.Amount("grumpy"), 878, 220, 8);

        double think = p.Amount("thinking");
        if (think > 0.08)
        {
            d.PushOpacity(Math.Clamp(think, 0, 1));
            for (int i = 0; i < 3; i++)
                d.DrawEllipse(VioletBadge, BadgeRim, new Point(92 + i * 34, 336 + 8 * Math.Sin(p.Time * 5.2 - i * 0.9)), 11, 11);
            d.Pop();
        }
    }

    static Vector ShoulderWorldDisp(Point anchor, double bodyDx, double bodyDy, double bodyRotDeg)
    {
        double rad = bodyRotDeg * Math.PI / 180.0;
        double c = Math.Cos(rad), s = Math.Sin(rad);
        double ax = anchor.X - BodyPivot.X, ay = anchor.Y - BodyPivot.Y;
        return new Vector(bodyDx + (c * ax - s * ay - ax), bodyDy + (s * ax + c * ay - ay));
    }

    static RadialGradientBrush FrozenBallBrush()
    {
        var b = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.34, 0.32),
            Center = new Point(0.45, 0.45),
            RadiusX = 0.68,
            RadiusY = 0.68
        };
        b.GradientStops.Add(new GradientStop(Color.FromRgb(244, 228, 255), 0.0));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(197, 158, 235), 0.55));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(146, 105, 194), 1.0));
        b.Freeze();
        return b;
    }

    static void DrawBall(DrawingContext d, Point center)
    {
        d.DrawEllipse(BallFill, BallOutline, center, 23.0, 23.0);
        d.DrawEllipse(BallSpec, null, new Point(center.X - 7.5, center.Y - 8.5), 6.5, 4.5);
    }

    static void DrawShaft(DrawingContext d, Point socket, Point ball)
    {
        d.DrawLine(ShaftOutline, socket, ball);
        d.DrawLine(ShaftCore, socket, ball);
        d.DrawLine(ShaftShine, new Point(socket.X - 1.5, socket.Y), new Point(ball.X - 1.5, ball.Y));
        d.DrawEllipse(SocketCap, null, socket, 8.0, 4.0);
    }

    internal void Draw(DrawingContext d, DeskPose p, DeskTextureCache? cache = null)
    {
        void Image(BitmapSource source, Rect box)
        {
            if (cache == null) d.DrawImage(source, box);
            else cache.Draw(d, source);
        }
        double scale = 160.0 / Canvas;
        d.PushTransform(new ScaleTransform(scale, scale));

        double rest = p.Amount("sleep");
        double breathe = Math.Sin(p.Time * 2.6);
        double happy = p.Amount("happy");
        double grumpy = p.Amount("grumpy");
        double ears = p.Amount("ears");
        double think = p.Amount("thinking");
        double shy = p.Amount("shy");
        double bye = p.Amount("bye");
        double stretch = p.Amount("stretch");
        double lift = p.Amount("lift");
        double bodyDx = 10.0 * p.Turn + 2.0 * Math.Sin(p.Time * 1.4)
            + 6.0 * grumpy * Math.Sin(p.Seconds * 14.0)
            + 5.0 * bye * Math.Sin(p.Seconds * 7.5);
        double bodyDy = 3.2 * breathe + 24.0 * rest - 0.55 * p.Lift
            - 10.0 * ears * Math.Abs(Math.Sin(p.Seconds * 9.0))
            + 5.5 * think + 6.0 * grumpy;
        double bodyRot = 2.6 * p.Turn + 3.8 * p.Amount("curious") - 3.0 * p.Amount("listen")
            + 2.5 * rest + 0.7 * Math.Sin(p.Time * 1.7)
            + 2.6 * ears * Math.Sin(p.Seconds * 16.0)
            + 2.2 * shy * Math.Sin(p.Time * 5.0)
            + 3.2 * bye * Math.Sin(p.Seconds * 7.5)
            + 2.8 * lift * Math.Sin(p.Time * 4.5)
            - 2.2 * think;

        // 1) Shared armless upper body + expression face overlay
        var bodyTx = new TransformGroup();
        bodyTx.Children.Add(new RotateTransform(bodyRot, BodyPivot.X, BodyPivot.Y));
        bodyTx.Children.Add(new TranslateTransform(bodyDx, bodyDy));
        d.PushTransform(bodyTx);
        Image(bodyIdle, new Rect(0, 0, Canvas, Canvas));

        BitmapSource? face = null;
        if (happy > 0.35 || bye > 0.45)
            face = faceHappy;
        else if (p.Blink || p.Lid > 0.65 || rest > 0.55 || shy > 0.65 || stretch > 0.45)
            face = faceBlink;
        else if (p.Clip == "talk" || p.Mouth > 0.12)
        {
            double m = p.Mouth >= 0 ? p.Mouth : 0.45 + 0.45 * Math.Sin(p.Time * 16.0);
            if (m > 0.52) face = faceTalkOpen;
            else if (m > 0.14) face = faceTalkSmall;
        }
        if (face != null)
            Image(face, new Rect(FaceX, FaceY, FaceW, FaceH));
        double blush = Math.Clamp(shy * 0.9 + grumpy * 0.75 + happy * 0.35, 0, 1);
        if (blush > 0.05)
        {
            d.PushOpacity(blush);
            d.DrawEllipse(BlushGlow, null, new Point(432, 434), 28, 12);
            d.DrawEllipse(BlushGlow, null, new Point(586, 434), 28, 12);
            d.Pop();
        }
        d.Pop();

        var shL = ShoulderWorldDisp(LeftShoulder, bodyDx, bodyDy, bodyRot);
        var shR = ShoulderWorldDisp(RightShoulder, bodyDx, bodyDy, bodyRot);

        if (p.Game)
        {
            // 2a) Dual-stick arcade base
            Image(gameBase, new Rect(0, 0, Canvas, Canvas));

            // Exact ABXY diamond lights
            foreach (var b in FaceButtons)
                if ((p.Pad.Buttons & b.Mask) != 0)
                    d.DrawEllipse(PadGlowFill, PadGlowPen, new Point(b.X, b.Y), 21, 13);

            // Exact D-pad direction lights
            foreach (var dp in DpadButtons)
                if ((p.Pad.Buttons & dp.Mask) != 0)
                    d.DrawEllipse(PadGlowFill, PadGlowPen, new Point(dp.X, dp.Y), 15, 11);

            // Exact 4 shoulder buttons + analog trigger pressure bar
            foreach (var sb in ShoulderButtons)
            {
                double pressure = sb.IsTrigger
                    ? (sb.IsRight ? p.Pad.RT : p.Pad.LT)
                    : ((p.Pad.Buttons & sb.Mask) != 0 ? 1.0 : 0.0);
                if (pressure < 0.02) continue;
                d.PushOpacity(Math.Clamp(0.45 + 0.55 * pressure, 0, 1));
                d.DrawRoundedRectangle(KeyGlowFill, KeyGlowPen, new Rect(sb.X - 29, 844, 58, 16), 8, 8);
                d.DrawRoundedRectangle(TriggerBar, null, new Rect(sb.X - 27, 855, 54 * pressure, 4), 2, 2);
                d.Pop();
            }

            // L3 / R3 socket glow
            if ((p.Pad.Buttons & 0x0080) != 0)
                d.DrawEllipse(PadGlowFill, PadGlowPen, LeftSocket, 28, 15);
            if ((p.Pad.Buttons & 0x0040) != 0)
                d.DrawEllipse(PadGlowFill, PadGlowPen, RightSocket, 28, 15);

            // Independent per-hand switching: ABXY -> right hand leaves left stick; D-pad -> left hand leaves right stick
            var (lx, ly, lt) = p.Grip(true);  // screen-left = her right hand (RX, RY, RT)
            var (rx, ry, rt) = p.Grip(false); // screen-right = her left hand (LX, LY, LT)

            Point? faceTarget = null;
            foreach (var b in FaceButtons)
                if ((p.Pad.Buttons & b.Mask) != 0) { faceTarget = new Point(b.X, b.Y); break; }

            Point? dpadTarget = null;
            foreach (var dp in DpadButtons)
                if ((p.Pad.Buttons & dp.Mask) != 0) { dpadTarget = new Point(dp.X, dp.Y); break; }

            if (faceTarget is { } ft)
            {
                DrawShaft(d, LeftSocket, LeftBallRest);
                DrawBall(d, LeftBallRest);
                var reachL = new Vector((ft.X - AbxyHandRest.X) * 0.78, (ft.Y - AbxyHandRest.Y) * 0.55 + 3.0);
                gameArmAbxy.Draw(d, shL, reachL);
            }
            else
            {
                var handL = new Vector(22.0 * lx, 13.0 * ly + 4.0 * Math.Max(p.Left, lt));
                DrawShaft(d, LeftSocket, LeftBallRest + handL);
                gameArmLeft.Draw(d, shL, handL);
            }

            if (dpadTarget is { } dt)
            {
                DrawShaft(d, RightSocket, RightBallRest);
                DrawBall(d, RightBallRest);
                var reachR = new Vector((dt.X - DpadHandRest.X) * 0.85, (dt.Y - DpadHandRest.Y) * 0.60 + 3.0);
                gameArmDpad.Draw(d, shR, reachR);
            }
            else
            {
                var handR = new Vector(22.0 * rx, 13.0 * ry + 4.0 * Math.Max(p.Right, rt));
                DrawShaft(d, RightSocket, RightBallRest + handR);
                gameArmRight.Draw(d, shR, handR);
            }
        }
        else
        {
            // 2b) Keyboard + Mouse base
            Image(deskBase, new Rect(0, 0, Canvas, Canvas));

            // Exact keycap glow + 2-zone keyboard arm selection (inner zone uses native inward arm)
            var keyArm = deskArmRight;
            Vector keyHandDisp;
            if (p.KeySlot >= 0)
            {
                var target = DeskKeyMap.CapCenter(p.KeySlot);
                bool inner = target.X < KeyboardZoneSplitX;
                if (inner) keyArm = gameArmDpad;
                // Aim the fingertips, not the palm centre, at the most recent key.
                double dx = Math.Clamp((target.X - (inner ? 590 : 700)) * .9, -100, 98);
                keyHandDisp = new Vector(dx, (target.Y - 789) * .85 + 6.0 * p.Right);
                if (p.Right > 0.03)
                {
                    d.PushOpacity(Math.Clamp(p.Right, 0, 1));
                    ulong keys = p.HeldSlots != 0 ? p.HeldSlots : 1UL << p.KeySlot;
                    while (keys != 0)
                    {
                        int slot = System.Numerics.BitOperations.TrailingZeroCount(keys);
                        d.DrawRoundedRectangle(KeyGlowFill, KeyGlowPen, DeskKeyMap.CapRect(slot), 4, 4);
                        keys &= keys - 1;
                    }
                    d.Pop();
                }
            }
            else
            {
                keyHandDisp = new Vector(32.0 * p.Reach, 8.0 * p.Right);
                if (p.Right > 0.03)
                {
                    double gx = 630.0 + 95.0 * p.Reach;
                    d.PushOpacity(Math.Clamp(p.Right, 0, 1));
                    d.DrawRoundedRectangle(KeyGlowFill, KeyGlowPen, new Rect(gx - 15, 774, 30, 14), 4, 4);
                    d.Pop();
                }
            }

            // Independent mouse movement + LMB/RMB/Wheel highlight
            double mx = 42.0 * p.MouseX;
            double my = 18.0 * p.MouseY;
            var mouseDisp = new Vector(mx, my + 4.0 * p.Left);

            d.PushTransform(new TranslateTransform(mx, my));
            Image(mouse, new Rect(0, 0, Canvas, Canvas));
            if (p.Left > 0.05)
            {
                d.PushOpacity(Math.Clamp(p.Left, 0, 1));
                int buttons = p.MouseButtons != 0 ? p.MouseButtons : 1 << Math.Max(0, p.MouseBtn - 1);
                if ((buttons & 1) != 0) d.DrawEllipse(MouseClickFill, null, new Point(287, 795), 14, 10);
                if ((buttons & 2) != 0) d.DrawEllipse(MouseClickFill, null, new Point(257, 790), 11, 9);
                if ((buttons & 4) != 0) d.DrawEllipse(PadGlowFill, null, new Point(274, 784), 8, 11);
                if ((buttons & 8) != 0) d.DrawEllipse(PadGlowFill, null, new Point(330, 778), 8, 6);
                if ((buttons & 16) != 0) d.DrawEllipse(PadGlowFill, null, new Point(316, 794), 8, 6);
                d.Pop();
            }
            d.Pop();

            // Pinned-shoulder mesh-warped full arms (wave right hand gently during bye)
            if (bye > 0.15 && p.Left < 0.1)
                mouseDisp += new Vector(18.0 * Math.Sin(p.Seconds * 11.0) * bye, -34.0 * bye);
            deskArmLeft.Draw(d, shL, mouseDisp);
            keyArm.Draw(d, shR, keyHandDisp);
        }

        // 3) P3 reaction badges (spark / heart / ! / ? / zzz / thinking dots / grumpy mark)
        DrawReactions(d, p);

        d.Pop();
    }
}

