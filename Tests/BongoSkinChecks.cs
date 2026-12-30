using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class BongoSkinChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    // Transparent fixtures with disjoint marks. No third-party skin is needed.
    static void Mark(string folder, string fileName, int x, int y, int w = 160, int h = 60)
    {
        var pixels = new byte[w * h * 4];
        for (int j = y; j < y + 6; j++)
            for (int i = x; i < x + 6; i++)
                pixels[(j * w + i) * 4 + 3] = 255;
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, 4 * w);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(folder, fileName));
        png.Save(stream);
    }

    static void Frame(BongoSkin skin, int left = 0, int right = 0, bool blink = false)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) skin.Draw(dc, left, right, 0, blink);
        var output = new RenderTargetBitmap(160, 120, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);
        var pixels = new byte[160 * 120 * 4];
        output.CopyPixels(pixels, 640, 0);
        for (int i = 0; i < 160 * 120; i++)
            Check(skin.Opaque((i % 160 + .5) / 160, (i / 160 + .5) / 120) == (pixels[i * 4 + 3] >= 16),
                "Bongo hit test must follow the visible pixels.");
    }

    static bool At(BongoSkin skin, int x, int y) => skin.Opaque((x + 2.5) / 160, (y + 62.5) / 120);

    // Optional visual integration test, using the owner's local Mver profiles.
    // Exercise the client's actual input state and WPF compositor without
    // subscribing to devices, capturing input, or starting a model executable.
    internal static void Proof(string root, string path)
    {
        string[] modes = ["standard", "keyboard", "gamepad"];
        string[,] labels = {
            { "键鼠   /   待机", "鼠标向右上移动", "W  +  鼠标左键" },
            { "键盘   /   待机", "单键  D", "双手按键  A  +  J" },
            { "手柄   /   待机", "双摇杆反向推到底", "方向上  +  A" }
        };
        const int w = 348, h = 358;
        var board = new DrawingVisual();
        using (var dc = board.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(233, 237, 249)), null, new Rect(0, 0, w*3, h*3));
            for (int y = 0; y < 3; y++)
            {
                var skin = new BongoSkin(Path.Combine(root, modes[y]));
                PadPose pad = default;
                var desk = new DeskSprite(false, skin, () => pad);
                Check(desk.UsesGamepad == (y == 2), "wrong device for " + modes[y]);
                desk.EnableInput(true);
                desk.Play("idle", false, true);
                long now = Environment.TickCount64;
                var frames = new System.Collections.Generic.HashSet<string>();
                for (int x = 0; x < 3; x++)
                {
                    if (x == 1)
                    {
                        desk.MoveMouse(460, -380);
                        if (y == 1) desk.PressKeySlot(DeskKeyMap.SlotOf('D'));
                        pad = DeskActivity.Pose(0, 0, 0, short.MaxValue, short.MaxValue, short.MinValue, short.MinValue);
                    }
                    if (x == 2)
                    {
                        desk.MoveMouse(-800, 640);
                        desk.PressKeySlot(DeskKeyMap.SlotOf('D'), false);
                        desk.PressKeySlot(DeskKeyMap.SlotOf(y == 1 ? 'A' : 'W'));
                        if (y == 1) desk.PressKeySlot(DeskKeyMap.SlotOf('J'));
                        desk.PressMouseButton(1);
                        pad = DeskActivity.Pose(0x1001, 0, 0, 0, 0, 0, 0);
                    }
                    for (int t = 0; t < 4; t++) desk.Tick(now += 65);
                    var pose = desk.Pose;
                    Check(y == 2 ? pose.HeldSlots == 0 && pose.MouseButtons == 0 && pose.Pad == pad :
                        pose.Pad == default, "mixed inputs " + modes[y]);
                    var cell = new DrawingVisual();
                    using (var render = cell.RenderOpen())
                    {
                        render.PushTransform(new MatrixTransform(4,0,0,4,-80,0));
                        desk.Draw(render, pose);
                        render.Pop();
                    }
                    var shot = new RenderTargetBitmap(480, 480, 96, 96, PixelFormats.Pbgra32);
                    shot.Render(cell);
                    var pixels = new byte[480 * 480 * 4];
                    shot.CopyPixels(pixels, 480 * 4, 0);
                    Check(frames.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))),
                        "static pose in " + modes[y]);
                    double a = w*x, b = h*y;
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(a+7, b+7, w-14, h-14), 16, 16);
                    dc.DrawImage(shot, new Rect(a+22, b+9, 304, 304));
                    var text = new FormattedText(labels[y,x], System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                        FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 16, Brushes.MidnightBlue, 1);
                    dc.DrawText(text, new Point(a+(w-text.Width)/2, b+317));
                }
                desk.Play("idle", false, false);
            }
        }
        var output = new RenderTargetBitmap(w*3, h*3, 96, 96, PixelFormats.Pbgra32);
        output.Render(board);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(output));
        using var stream = File.Create(path);
        png.Save(stream);
    }

    public static void Run()
    {
        string root = Directory.CreateTempSubdirectory("zhaoyue-bongo-").FullName;
        try
        {
            string moon = Directory.CreateDirectory(Path.Combine(root, "moon")).FullName;
            File.WriteAllText(Path.Combine(moon, "skin.json"), "{\"lift\":10,\"press_keys\":true}");
            Mark(moon, "bg.png", 0, 0);
            Mark(moon, "paw_l.png", 15, 30);
            Mark(moon, "paw_r.png", 45, 30);
            Mark(moon, "eyes_closed.png", 33, 12);
            var skin = new BongoSkin(moon);
            Frame(skin);
            Check(At(skin, 0, 0) && At(skin, 15, 20) && At(skin, 45, 20) && !At(skin, 33, 12), "Moon idle");
            Frame(skin, 1, 0, true);
            Check(At(skin, 15, 30) && !At(skin, 15, 20) && At(skin, 45, 20) && At(skin, 33, 12), "Moon left and blink");
            File.WriteAllText(Path.Combine(moon, "skin.json"),
                """{"lift":10,"paw_boxes":{"l":[1,1,4,4]},"eye_box":[32,12,41,20]}""");
            var cropped = new BongoSkin(moon);
            Frame(cropped, 1, 0, true);
            Check(!At(cropped, 15, 30) && At(cropped, 45, 20) && At(cropped, 33, 12), "Moon crop areas");
            Mark(moon, "paw_r.png", 10, 5, 100);
            try { _ = new BongoSkin(moon); throw new Exception("Accepted mismatched PNG."); }
            catch (InvalidDataException) { }

            var mania = Directory.CreateDirectory(Path.Combine(root, "img", "mania")).FullName;
            Mark(mania, "leftup.png", 0, 11); Mark(mania, "rightup.png", 20, 11);
            foreach (bool seven in new[] { false, true })
            {
                var keys = Directory.CreateDirectory(Path.Combine(mania, seven ? "7K" : "4K")).FullName;
                Mark(keys, "bg.png", 0, 0);
                Mark(mania, seven ? "left1.png" : "left2.png", 0, 31);
                Mark(mania, seven ? "right1.png" : "right0.png", 20, 31);
                Mark(keys, "1.png", 40, 41); Mark(keys, seven ? "5.png" : "2.png", 60, 41);
                var osu = new BongoSkin(seven ? keys : root);
                Frame(osu, 0, 1);
                Check(At(osu, 0, 11) && At(osu, 20, 31) && !At(osu, 40, 41) && At(osu, 60, 41), "mania pads");
            }
            var baked = Directory.CreateDirectory(Path.Combine(root, "poses")).FullName;
            File.WriteAllText(Path.Combine(baked, "skin.json"), "{\"format\":\"bongo-poses-v1\",\"blink\":true}");
            for (int pose = 0; pose < 8; pose++) Mark(baked, $"pose-{pose}.png", 10 * pose, 10);
            var rendered = new BongoSkin(baked);
            for (int pose = 0; pose < 8; pose++)
            {
                Frame(rendered, pose & 1, (pose >> 1) & 1, pose >= 4);
                Check(At(rendered, 10 * pose, 10), "Cubism pose");
            }

            var mver = Directory.CreateDirectory(Path.Combine(root, "mver")).FullName;
            File.WriteAllText(Path.Join(mver, "skin.json"),
                """{"format":"bongo-mver-v1","mode":"keyboard","left":[65],"right":[74]}""");
            for (int i = 0; i < 4; i++) Mark(mver, $"pose-{i}.png", 40 + i*40, 80, 480, 480);
            Mark(mver, "left-0.png", 360, 240, 480, 480);
            Mark(mver, "right-0.png", 120, 240, 480, 480);
            var dual = new BongoSkin(mver);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen()) dual.Draw(dc, default(DeskPose) with
            {
                HeldSlots = (1UL << DeskKeyMap.SlotOf('A')) | (1UL << DeskKeyMap.SlotOf('J'))
            });
            bool Hit(int x, int y) => dual.Opaque((x + 83d) / 640, (y + 3d) / 480);
            Check(!dual.UsesGamepad && Hit(160,80) && Hit(360,240) && Hit(120,240) && !Hit(40,80), "Mver hand overlays");
        }
        finally { Directory.Delete(root, true); }
    }
}
