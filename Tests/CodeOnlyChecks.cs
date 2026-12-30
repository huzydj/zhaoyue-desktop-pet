using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

// Run on the WPF dispatcher in a clean build without any art packs. No tray
// registration, input hooks, microphones, network or saved preferences.
internal static class CodeOnlyChecks
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Code-only pet: " + why);
    }

    static byte[] Render(FrameworkElement control, int width, int height)
    {
        control.Measure(new Size(width, height));
        control.Arrange(new Rect(0, 0, width, height));
        control.UpdateLayout();
        var output = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        output.Render(control);
        var data = new byte[width * height * 4];
        output.CopyPixels(data, width * 4, 0);
        int visible = 0;
        for (int i = 3; i < data.Length; i += 4) if (data[i] > 64) visible++;
        Check(visible > width * height / 10, "empty " + control.GetType().Name);
        return data;
    }

    // Older user packs supply twelve required strips and no optional gestures.
    // A single generated test strip exercises the decoder without shipping art.
    static async Task CheckLegacyAtlas()
    {
        var folder = Directory.CreateTempSubdirectory("ZhaoyueAtlas-");
        try
        {
            string[] ids = ["idle", "curious", "ears", "happy", "thinking", "talk",
                "shy", "grumpy", "sleep", "lift", "land", "bye"];
            var actions = ids.Select(id => new { id, name = id, frames = 1, file = id + ".png",
                loop = id is "idle" or "thinking" or "talk" or "sleep" or "lift" });
            File.WriteAllText(Path.Combine(folder.FullName, "actions.json"),
                JsonSerializer.Serialize(new { fps = 24, width = 240, height = 320, columns = 12, actions }));
            const int stride = 12 * 240;
            var strip = BitmapSource.Create(stride, 320, 96, 96, PixelFormats.Gray8, null, new byte[stride * 320], stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(strip));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var bytes = stream.ToArray();
            foreach (string id in ids) File.WriteAllBytes(Path.Combine(folder.FullName, id + ".png"), bytes);
            var sprite = new Q01Sprite(folder.FullName);
            Check(sprite.Current.Id == "idle" && sprite.Opaque(.5, .5), "legacy initial strip");
            sprite.Play("peek", true, false);
            for (int i = 0; i < 100 && sprite.Current.Id != "curious"; i++) await Task.Delay(20);
            Check(sprite.Current.Id == "curious" && !sprite.IsAnimating, "legacy optional gesture fallback");
            File.Delete(Path.Combine(folder.FullName, "talk.png"));
            try { _ = new Q01Sprite(folder.FullName); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Incomplete Q01 pack was accepted.");
        }
        finally { folder.Delete(true); }
    }

    internal static async Task Run()
    {
        Check(!Q01Sprite.Installed && !AnimatedPet.HasLayers && DeskLayeredArt.TryLoad() == null &&
            PetTheme.AvatarImage is DrawingImage && typeof(PetTheme).Assembly.GetManifestResourceInfo("avatar.ico") == null,
            "use a clean build without Q01, PetArt, DeskArt or avatar files");
        using (var first = PetTheme.TrayIcon())
        using (var second = PetTheme.TrayIcon())
        {
            Check(first.Handle != second.Handle, "tray handles shared");
            using var image = first.ToBitmap();
            Check(image.GetPixel(image.Width / 2, image.Height / 2).A > 128, "empty generated tray icon");
        }
        Render(PetTheme.Avatar(24), 24, 24);
        Render(Desktop.ReplyCard(new TextBlock { Text = "Hello" }), 310, 55);
        Render(Desktop.Composer(new(), new() { Content = "私聊" }, new(), new(), new(),
            () => { }, () => { }, () => { }), 310, 110);

        var view = new PetView(120, 160, null, true);
        int failures = 0;
        view.ModelFailed += () => failures++;
        view.UseModel(true);
        Check(view.Form == "classic" && view.Children[0] is AnimatedPet, "first daily form");
        var classic = (AnimatedPet)view.Children[0];
        using var source = new HwndSource(new HwndSourceParameters("Zhaoyue.Vector.Check")
            { WindowStyle = 0, Width = 120, Height = 160 });
        source.RootVisual = view;
        try
        {
            for (int i = 0; i < 50 && view.FrameCount == 0; i++) await Task.Delay(40);
            Check(view.IsAnimating && view.FrameCount > 0, "clock did not start");
            view.PlayReply();
            Check(classic.ReplyCount == 1, "reply cue");
            view.SetAnimationEnabled(false);
            Check(!view.IsAnimating, "animation toggle");
            var resting = Render(view, 120, 160);
            Check(classic.Opaque(.5, .5) && !classic.Opaque(.01, .01), "transparent corners");
            classic.ApplyPose(0, .1, double.PositiveInfinity);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var blinking = Render(view, 120, 160);
            Check(!resting.AsSpan().SequenceEqual(blinking), "blink did not change the drawing");
            classic.ApplyPose(0, double.PositiveInfinity, .39);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var replying = Render(view, 120, 160);
            Check(!resting.AsSpan().SequenceEqual(replying), "reply did not move the drawing");

            view.SetAnimationEnabled(true);
            view.UseForm("desk");
            Check(!classic.IsAnimating && view.Desk is { UsesGamepad: false }, "desk transition");
            var desk = Render(view, 160, 160);
            view.UseForm("game");
            Check(view.Desk is { UsesGamepad: true }, "game transition");
            var game = Render(view, 160, 160);
            Check(!desk.AsSpan().SequenceEqual(game), "desk and game drawings identical");
            view.UseModel(true);
            view.UseModel(true);
            Check(failures == 0 && view.Form == "classic" && view.Children.Count == 1,
                "daily switch emitted an asset error or duplicated the visual");
        }
        finally
        {
            view.SetAnimationEnabled(false);
            source.RootVisual = null;
        }
        await CheckLegacyAtlas();
    }
}
