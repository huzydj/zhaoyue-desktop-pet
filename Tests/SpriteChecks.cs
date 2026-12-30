using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class SpriteChecks
{
    static void Check(bool ok,string what)
    {
        if (!ok) throw new InvalidOperationException("PNG: " + what);
    }

    static void InvalidFiles(PetView view)
    {
        var original = view.Png;
        var temp = Directory.CreateTempSubdirectory("sprite-test-");
        try
        {
            string path = Path.Combine(temp.FullName,"bad.sprite.json");
            string image = Path.Combine(temp.FullName,"idle.png");
            File.Copy(Path.Combine(PetPaths.Cat,"sprite","idle.png"),image);
            var data = JsonNode.Parse("""{"schema":"crescentcat-sprite-v1","canvas":{"width":768,"height":1024},"base_states":{"idle":"idle.png"}}""")!;
            void Reject(string reason)
            {
                File.WriteAllText(path,data.ToJsonString());
                try { view.UseForm("sprite",path); throw new Exception("accepted " + reason); }
                catch (Exception e) when (Q01Sprite.AssetError(e)) { Check(original==view.Png,"replaced good avatar"); }
            }
            foreach (string bad in new[]{"../idle.png", @"..\idle.png","https://example.invalid/a.png","file.js","lost.png"})
            {
                data["base_states"]!["idle"] = bad;
                Reject(bad);
            }
            data["base_states"]!["idle"] = "idle.png";
            data["canvas"]!["width"] = 769;
            Reject("size");
            data["canvas"]!["width"] = 768;
            data["closeup_viewport"] = JsonNode.Parse("""{"x":50,"y":10,"width":750,"height":150}""");
            Reject("bad crop");
            data.AsObject().Remove("closeup_viewport");
            File.WriteAllText(path,data.ToJsonString());
            Check(new SpritePack(path).Select("shy","speaking",true,true)=="idle.png","minimal pack");
            using (var oversized = File.OpenWrite(image)) oversized.SetLength(16*1024*1024+1);
            Reject("large image");
            var bytes = new byte[24];
            using (var f = File.OpenRead(image)) f.ReadExactly(bytes);
            bytes[16]=bytes[20]=16;
            data["canvas"]!["width"]=4096;
            data["canvas"]!["height"]=4096;
            foreach (var state in new[]{"idle","talk","blink","thinking"})
            {
                File.WriteAllBytes(Path.Combine(temp.FullName,state+".png"),bytes);
                data["base_states"]![state] = state+".png";
            }
            Reject("pixel budget");
        }
        finally { temp.Delete(true); }
    }

    internal static async Task Run(string? preview)
    {
        var pack = new SpritePack(PetPaths.CatSprite);
        var json = JsonNode.Parse(File.ReadAllText(PetPaths.CatSprite))!;
        var paths = new HashSet<string>();
        foreach (var item in json["base_states"]!.AsObject()) paths.Add(item.Value!.GetValue<string>());
        foreach (var mood in SpritePack.Moods)
        {
            var map = json["emotions"]![mood]!;
            foreach (var phase in new[]{"idle","listening","thinking","speaking","retry"})
            foreach (bool mouth in new[]{false,true})
            foreach (bool blink in new[]{false,true})
            {
                bool talk = phase=="speaking" && mouth;
                string key = blink ? talk ? "talk_blink" : "blink" : phase=="speaking" && !talk ? "idle" : phase;
                var name = pack.Select(mood,phase,mouth,blink);
                Check(name==map[key]!.GetValue<string>(),mood+"/"+key);
                paths.Add(name);
            }
        }
        Check(paths.Count==41 && pack.ImageCount==41,"unique images");
        foreach (var path in paths)
        {
            var frame = pack.Get(path);
            Check(frame.IsFrozen && frame.PixelWidth==384 && frame.PixelHeight==512,path);
        }
        Console.WriteLine("PASS 41 PNGs, 9 moods × 5 phases × 2 mouth × 2 blink values");
        using var source = new HwndSource(new HwndSourceParameters("PNG check"){WindowStyle=0,Width=120,Height=160});
        var view = new PetView(120,160,null,true);
        source.RootVisual = view;
        view.SetPresenceEnabled(false);
        view.UseForm("cat-daily");
        void Layout() { view.Measure(new(120,160)); view.Arrange(new(0,0,120,160)); view.UpdateLayout(); }
        Layout();
        await Task.Delay(120);
        var daily = view.Imported!;
        var png = view.Png!;
        Check(daily.IsVisible && !png.IsVisible, "idle motion");
        view.SetListening(true);
        Layout();
        Check(!daily.IsVisible && png.IsVisible && png.Current=="listening.png","listen");
        view.SetListening(false);
        view.SetStatus("queued",null);
        Check(png.Current=="thinking.png","think");
        view.SetStatus("offline",null);
        Check(png.Current=="retry.png","retry");
        view.SetStatus("completed",null);
        Check(daily.IsVisible && !png.IsAnimating,"return to daily");
        view.SetExpression(JsonSerializer.SerializeToElement(new { mood="shy", intensity=.8 }));
        view.SetStatus("completed","ears");
        Check(png.Current=="emo_shy_idle.png" && png.IsVisible,"text-only mood");
        view.SetSpeechLevel(0);
        view.SetSpeaking(true);
        Check(png.Current=="emo_shy_idle.png","closed at start");
        view.SetSpeechLevel(.8);
        Check(png.Current=="emo_shy_talk.png","open");
        view.SetSpeechLevel(.01);
        Check(png.Current=="emo_shy_idle.png","pause");
        view.SetSpeechLevel(.9);
        view.SetSpeaking(false);
        Check(!png.IsVisible && !png.IsAnimating && daily.IsVisible,"speech finished");
        view.UseForm("sprite",PetPaths.CatSprite);
        Layout();
        png = view.Png!;
        Check(view.Imported==null && png.Current=="idle.png" && view.Opaque(.5,.5) && !view.Opaque(.01,.01),"external avatar");
        InvalidFiles(view);
        view.SetSpeaking(true);
        var first = png.Current;
        await Task.Delay(190);
        Check(first=="talk.png" && png.Current=="idle.png","unmetered speech");
        view.SetSpeaking(false);
        var board = new DrawingVisual();
        using (var dc=board.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(38,34,57)),null,new Rect(0,0,1080,540));
            for(int i=0;i<SpritePack.Moods.Length;i++)
            {
                string mood=SpritePack.Moods[i];
                view.SetExpression(JsonSerializer.SerializeToElement(new { mood, intensity=.8 }));
                view.SetStatus("completed","ears");
                view.SetSpeechLevel(0);
                view.SetSpeaking(true);
                for(int row=0;row<3;row++)
                {
                    png.SetCloseUp(row==2);
                    view.SetSpeechLevel(row==1 ? .8 : 0);
                    Layout();
                    Check(png.Current==pack.Select(mood,"speaking",row==1,false),mood+" rendered");
                    var frame = new RenderTargetBitmap(120,160,96,96,PixelFormats.Pbgra32);
                    frame.Render(view);
                    dc.DrawImage(frame,new Rect(i*120,32+row*166,120,160));
                }
                png.SetCloseUp(false);
                view.SetSpeaking(false);
                var label = new FormattedText(mood,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"),16,Brushes.Lavender,1);
                dc.DrawText(label,new Point(i*120+60-label.Width/2,10));
            }
        }
        if (preview!=null)
        {
            var sheet=new RenderTargetBitmap(1080,540,96,96,PixelFormats.Pbgra32);
            sheet.Render(board);
            using var file=File.Create(preview);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(sheet));
            encoder.Save(file);
        }
        view.SetExpression(null,"worried");
        view.SetSpeaking(true);
        view.SetSpeechLevel(.9);
        for(int n=0;n<330 && png.BlinkCount==0;n++) await Task.Delay(20);
        Check(png.BlinkCount>0 && png.Current=="emo_sad_talk_blink.png","timed blink + mouth");
        await Task.Delay(180);
        Check(png.Current=="emo_sad_talk.png","recover after blink");
        view.SetSpeaking(false);
        Check(png.Current=="idle.png","closed after stop");
        view.UseForm("desk");
        Check(!png.IsAnimating,"detached clock");
        source.RootVisual=null;
        Console.WriteLine("PASS WPF daily handoff, import guards, speech meter + fallback, blink, close-up and shutdown");
    }
}
