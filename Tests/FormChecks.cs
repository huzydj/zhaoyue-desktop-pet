using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class FormChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("Form " + label);
    }
    static byte[] RenderClipPixels(DeskSprite sprite, string clip)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
            sprite.Draw(dc, new DeskPose(clip, "idle", 0.55, 1.25, 1.0, 0, 0, 0, 0, -1, false, false));
        var bmp = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var buf = new byte[160 * 160 * 4];
        bmp.CopyPixels(buf, 160 * 4, 0);
        return buf;
    }
    static int PixelDiffCount(byte[] a, byte[] b)
    {
        int diff = 0;
        for (int i = 0; i < a.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) + Math.Abs(a[i + 3] - b[i + 3]) > 24)
                diff++;
        return diff;
    }
    internal static async Task Quality(string folder)
    {
        Directory.CreateDirectory(folder);
        var layers = DeskLayeredArt.TryLoad() ?? throw new InvalidOperationException("Need private desk layers");
        foreach (int size in new[] {160,240,320})
        {
            var pending = layers.PrepareAsync(size);
            await Dispatcher.Yield(DispatcherPriority.Input);
            Check(await pending != null, "missing filtered textures");
            foreach(bool pad in new[] {false,true})
            {
                var model = new DeskSprite(pad);
                await model.PrepareTexturesAsync(size);
                Check(ReferenceEquals(layers.PrepareAsync(size),pending),"cache not shared");
                var view = new System.Windows.Controls.Viewbox { Child = model };
                view.Measure(new(size,size));
                view.Arrange(new Rect(0,0,size,size));
                view.UpdateLayout();
                var image = new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
                image.Render(view);
                using var file = File.Create(Path.Combine(folder,$"{size}-{(pad ? "Game" : "Desk")}.png"));
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(file);
            }
        }
        Console.WriteLine("PASS three physical sizes, shared desk + game cache");
    }

    internal static async Task Run()
    {
        var g = Desktop.RelativeGrip(new(-130, 170), new(-160, 50, 120, 160));
        Check(g == new Point(.25, .75), "DPI initial grab");
        Check(Desktop.DragOrigin(new(15,80),g,180,240) == new Point(-30,-100), "DPI 100→150");
        Check(DeskSprite.Pulse(32)>.9 && DeskSprite.Pulse(200)==0,"hand timing");
        DeskArmMeshChecks.Run();
        var view = new PetView(120,160,true,true);
        using var source = new HwndSource(new HwndSourceParameters("Zhaoyue.Test")
            { WindowStyle=0, Width=160, Height=160 });
        source.RootVisual = view;
        view.UseForm("desk");
        view.Measure(new(160,160)); view.Arrange(new(0,0,160,160)); view.UpdateLayout();
        await Task.Delay(120);
        var desk = view.Desk!;
        desk.EnableInput(true);
        desk.MoveMouse(230, -160);
        await Task.Delay(145);
        Check(desk.Pose.MouseX < -.2 && desk.Pose.MouseY > .2, "opposite desk mouse axes");
        var opposite = desk.Pose with { Pad = new(.75,-.5,-.25,.4,.93,.12,false,false) };
        Check(opposite.Grip(true) == (.25,.4,.12) && opposite.Grip(false) == (-.75,-.5,.93), "player perspective, sides and triggers");
        desk.EnableInput(false);
        bool cat = !Q01Sprite.Installed && PetPaths.CatInstalled;
        Check(view.Compact && view.Width == 160 && view.Height == (cat ? 120 : 160) && desk.FrameCount > 0, "desk mounted");
        if (DeskLayeredArt.TryLoad() is { } textures)
        {
            var first = textures.PrepareAsync(160);
            var resized = textures.PrepareAsync(240);
            var last = textures.PrepareAsync(320);
            await Task.WhenAll(first, resized, last);
            Check(last.Result != null && ReferenceEquals(last, textures.PrepareAsync(320)), "latest cache reused");
            await desk.PrepareTexturesAsync(160);
            Check(await textures.PrepareAsync(160) != null, "cache warmed");
        }
        if (File.Exists(Path.Combine(PetPaths.Desk, "body_idle.png")))
            Check(DeskLayeredArt.TryLoad() != null, "installed layered DeskArt loaded");
        Console.WriteLine(cat ? "Testing bundled CrescentCat" : DeskLayeredArt.TryLoad() == null ? "Testing vector DeskArt" : "Testing layered DeskArt");
        Check(desk.Opaque(.5,.45) && !desk.Opaque(.01,.01), "desk alpha");
        // Verify P3 event expressions/reactions visibly render distinct pixels at 160x160
        var native = cat ? new DeskSprite(false) : desk;
        byte[] idlePx = RenderClipPixels(native, "idle");
        foreach (string p3Clip in new[] { "thinking", "ears", "grumpy", "happy", "sleep", "bye", "curious" })
            Check(PixelDiffCount(idlePx, RenderClipPixels(native, p3Clip)) > 120, $"P3 visual diff: {p3Clip}");
        view.ReactToTask(new AgentCue("test", AgentEvent.Working));
        Check(desk.CurrentClip=="thinking", "agent");
        view.ReactToTask(new AgentCue("test", AgentEvent.Question));
        Check(desk.CurrentClip=="ears", "prompt");
        view.ReactToTask(new AgentCue("test", AgentEvent.Finished));
        Check(desk.CurrentClip=="happy", "task done");
        view.SetListening(true);
        Check(desk.CurrentClip=="listen","listen");
        view.SetListening(false);
        view.SetSpeaking(true);
        view.SetSpeechLevel(.88);
        Check(desk.CurrentClip=="talk", "speech preemption");
        view.UseForm("game");
        Check(view.Desk!.UsesGamepad && view.Height == (cat ? 120 : 160), "game layout");
        await view.Desk.PrepareTexturesAsync(160);
        Check(view.Desk!.CurrentClip=="talk" && !desk.IsAnimating, "switch during stream");
        view.SetSpeaking(false);
        view.PlayReply("cheer");
        Check(view.Desk.CurrentClip=="happy","win");
        view.SetDragging(true);
        Check(view.Desk.CurrentClip=="lift","drag preemption");
        view.SetDragging(false);
        Check(view.Desk.CurrentClip=="land","release");
        await Task.Delay(750);
        Check(view.Desk.CurrentClip=="idle","land return");
        view.SetAnimationEnabled(false);
        Check(!view.Desk.IsAnimating,"stop");
        view.UseModel(true);
        Check(view.Form==Q01Sprite.DailyForm && !view.Compact && view.Height==160, "restore");
        if (Q01Sprite.Installed)
            Check(view.Model!=null && !view.Opaque(.001,.001) && view.Opaque(.49,.22), "Q01 alpha");
        else if (PetPaths.CatInstalled) Check(view.Imported != null, "daily cat");
        else Check(view.Children[0] is AnimatedPet, "daily classic fallback");
        var restored = view.Children[0];
        try { view.UseForm("bongo", Path.Join(Path.GetTempPath(),Guid.NewGuid().ToString())); throw new Exception("invalid skin"); }
        catch (IOException) { Check(view.Children[0] == restored, "bad skin preserves pose"); }
        view.UseModel(false);
        Check(view.Form=="classic", "legacy");
        source.RootVisual = null;
    }

    // Replay inputs only. DeskSprite.Draw is also called by the live OnRender.
    const int Fps = 24, Width = 1920, Height = 1080;
    static readonly int[] DemoKeys = [0x57, 0x41, 0x53, 0x44, 0x20, 0x47, 0x4A, 0x0D, 0x51, 0x45, 0x52, 0x5A];

    static (DeskPose Pose, string Caption) Demo(int frame, bool game)
    {
        double t = frame / (double)Fps;
        (string action, double start, string keyboard, string controller) = t switch
        {
            < 3    => ("idle",  0, "移动与敲击", "双杆转向"),
            < 4.5  => (game ? "curious" : "ears", 3, "竖耳提醒", "单手按 ABXY"),
            < 6    => ("talk", 4.5, "说话与敲击", "单手按方向键"),
            < 8    => ("happy", 6, "抬身庆祝", "握杆庆祝"),
            < 9.75 => ("idle", 8, "跨区敲击", "双手内收"),
            < 11.5 => ("happy", 9.75, "敲击与庆祝", "按键庆祝"),
            < 12   => ("idle", 11.5, "回中", "重新握杆"),
            < 15   => ("sleep", 12, "打盹", "打盹"),
            < 18   => ("bye", 15, "挥手", "告别"),
            < 21   => ("grumpy", 18, "不满", "不满"),
            < 24   => ("thinking", 21, "思考", "思考"),
            _      => ("shy", 24, "害羞", "害羞")
        };
        double s = t - start;
        double weight = DeskSprite.Ease(s / (action == "sleep" ? .55 : .18));
        if (action == "happy") weight *= DeskSprite.Ease((DeskSprite.Duration(action) - s) / .28);
        double lid = DeskSprite.BlinkWeight(t);
        double mouth = action == "talk" ? .46 + .44 * Math.Sin(t * 18) : -1;
        var pose = new DeskPose(action, "idle", s, t, weight, 0, 0, 0, 0, mouth, lid > .8, game, Lid: lid);
        if (t >= 12) return (pose, game ? controller : keyboard);

        if (!game)
        {
            double amplitude = DeskSprite.Ease(t / .4) * DeskSprite.Ease((12 - t) / .6);
            double mx = amplitude * Math.Sin(t * 2.7), my = amplitude * Math.Sin(t * 3.2 - .6);
            int slot = t < 11.5 ? DeskKeyMap.SlotOf(DemoKeys[(frame / 9) % DemoKeys.Length]) : -1;
            return (pose with { MouseX = mx, MouseY = my, Turn = mx * .45, MouseBtn = frame / 26 % 3 + 1,
                Left = DeskSprite.Pulse(frame % 16 * 1000 / Fps), KeySlot = slot,
                Right = slot >= 0 ? DeskSprite.Pulse(frame % 9 * 1000 / Fps) : 0 }, keyboard);
        }

        // Leave both sticks free of button overrides during the first celebration.
        int buttons = 0;
        if (t is >= 3 and < 4.5 or >= 8 and < 11.5) buttons |= 0x1000 << (frame / 9 % 4);
        if (t is >= 4.5 and < 6 or >= 8 and < 11.5) buttons |= 1 << (frame / 10 % 4);
        double swing = DeskSprite.Ease(t / .4) * DeskSprite.Ease((6 - t) / .5);
        short Axis(double x) => (short)(short.MaxValue * swing * x);
        byte Trigger(double x) => (byte)(255 * swing * Math.Max(0, x));
        var pad = DeskActivity.Pose((ushort)buttons, Trigger(Math.Sin(5*t)), Trigger(Math.Cos(4*t)),
            Axis(Math.Sin(2.25*t)), Axis(Math.Cos(2.25*t)), Axis(Math.Sin(3.8*t)), Axis(Math.Cos(3.8*t)));
        return (pose with { Pad = pad, Turn = -pad.LX, Left = pad.Right ? 1 : 0, Right = pad.Left ? 1 : 0 }, controller);
    }

    static RenderTargetBitmap Frame(DeskSprite desk, DeskSprite game, int frame)
    {
        var v=new DrawingVisual();
        using(var dc=v.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(34,29,55),Color.FromRgb(82,64,111),90),null,new Rect(0,0,Width,Height));
            for(int panel=0; panel<2; panel++)
            {
                double center = (panel + .5) * Width / 2;
                var (pose, caption) = Demo(frame, panel == 1);
                dc.PushTransform(new TranslateTransform(center - 512, 0));
                dc.PushTransform(new ScaleTransform(6.4, 6.4));
                (panel == 0 ? desk : game).Draw(dc, pose);
                dc.Pop(); dc.Pop();
                var label = new FormattedText((panel == 0 ? "键鼠" : "手柄") + "  ·  " + caption,
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"),
                    32, Brushes.LavenderBlush, 1.0);
                dc.DrawText(label, new Point(center - label.Width / 2, 982 - label.Height / 2));
            }
        }
        var bmp = new RenderTargetBitmap(Width,Height,96,96,PixelFormats.Pbgra32);
        bmp.Render(v);
        return bmp;
    }

    internal static void Render(string folder, bool sample = false)
    {
        Console.WriteLine(DeskLayeredArt.TryLoad() == null ? "Rendering vector DeskArt" : "Rendering layered DeskArt");
        Directory.CreateDirectory(folder);
        var desk = new DeskSprite(false);
        var game = new DeskSprite(true);
        foreach(int frame in sample ? new[] {0,16,52,102,124,163,178,201,251,280,309,389,463,530,598} : System.Linq.Enumerable.Range(0,12 * Fps))
        {
            var bmp=Frame(desk,game,frame);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var output = File.Create(Path.Combine(folder,$"desk-{frame:000}.png"));
            png.Save(output);
            if (frame == 0) Console.WriteLine("First frame ready");
        }
    }
}

