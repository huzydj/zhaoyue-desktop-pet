using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class CatProof
{
    // Exercise the real importer without changing the installed user's skin or input bindings.
    internal static async Task Run(string output)
    {
        if (!PetPaths.CatInstalled) throw new InvalidOperationException("Missing sample");
        Directory.CreateDirectory(output);
        var daily = new PetView(120,160,null,true);
        var desk = new PetView(120,160,null,true);
        var pad = new PetView(120,160,null,true);
        using var host = new HwndSource(new HwndSourceParameters("Cat proof"){ WindowStyle=0, Width=120, Height=160 });
        host.RootVisual = daily;
        daily.UseForm("vpet", Path.Combine(PetPaths.Cat,"vpet"));
        desk.UseForm("bongo", Path.Combine(PetPaths.Cat,"desk"));
        pad.UseForm("bongo", Path.Combine(PetPaths.Cat,"gamepad"));
        if (daily.Imported == null || desk.Desk!.UsesGamepad || !pad.Desk!.UsesGamepad)
            throw new InvalidDataException("Skin mapping failed");
        daily.SetPresenceEnabled(false);
        daily.Measure(new(120,160)); daily.Arrange(new(0,0,120,160)); daily.UpdateLayout();
        var pack = new VPetPack(Path.Combine(PetPaths.Cat,"vpet"));
        foreach (var action in new[]{"idle","talk","sleep","lift","land","happy","thinking","ears","nuzzle","shy","grumpy","peek","stretch","curious","bye"})
        {
            var frames = pack.For(action);
            Console.WriteLine($"{action}: {frames.Start.Length}/{frames.Loop.Length}/{frames.End.Length}");
            if (frames.Loop.Length==0 || action!="idle" && frames==pack.For("idle"))
                throw new InvalidDataException("Fallback to idle: " + action);
        }
        string[] actions = ["idle","talk","happy","thinking","lift","land","sleep","bye"];
        var clock = Stopwatch.StartNew();
        for(int i=0;i<192;i++)
        {
            if(i%24==0) daily.Imported.Play(actions[i/24],false,true);
            double t=i/24d;
            var p = new DeskPose("idle","idle",t,t,1,0,
                DeskSprite.Pulse(i%9*42), DeskSprite.Pulse((i+4)%9*42), Math.Sin(t*3),-1,i%58 is 13 or 14,false);
            ushort keys = ((i/12)%8) switch { 2=>0x1000, 3=>1, 4=>0x2008,5=>0x300,6=>0x00c0,_=>0 };
            var axis = new PadPose(Math.Sin(t*3),Math.Cos(t*3),Math.Cos(t*4),Math.Sin(t*4),
                i%96>84?1:0,0,false,false,keys);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
            {
                for(int row=0;row<2;row++)
                {
                    int top=row*326;
                    dc.DrawRectangle(row==0 ? Brushes.MidnightBlue : Brushes.Lavender,null,new Rect(0,top,960,326));
                    dc.PushTransform(new TranslateTransform(20,top+3));
                    dc.PushTransform(new ScaleTransform(2,2));
                    dc.DrawDrawing(VisualTreeHelper.GetDrawing(daily.Imported));
                    dc.Pop();dc.Pop();
                    dc.PushTransform(new TranslateTransform(265,top+43));
                    dc.PushTransform(new ScaleTransform(2,2));
                    desk.Desk.Draw(dc,p);
                    dc.Pop();dc.Pop();
                    dc.PushTransform(new TranslateTransform(583,top+13));
                    dc.PushTransform(new ScaleTransform(2.5,2.5));
                    pad.Desk.Draw(dc,p with {Game=true,Pad=axis});
                    dc.Pop();dc.Pop();
                }
            }
            var rt=new RenderTargetBitmap(960,652,96,96,PixelFormats.Pbgra32);
            rt.Render(visual);
            using(var file=File.Create(Path.Combine(output,$"cat-{i:000}.png")))
            {
                var enc=new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rt));enc.Save(file);
            }
            await Task.Delay(Math.Max(1,(int)((i+1)*1000/24d-clock.Elapsed.TotalMilliseconds)));
        }
        if(daily.Imported.FrameCount<15)throw new InvalidOperationException("Daily playback stalled");
        Console.WriteLine($"PASS CrescentCat, VPet frames={daily.Imported.FrameCount}, elapsed={clock.Elapsed.TotalSeconds:F2}s");
        daily.SetAnimationEnabled(false);
        host.RootVisual=null;
    }
}
