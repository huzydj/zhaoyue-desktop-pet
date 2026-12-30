using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class VisualChecks
{
    static Button? FindButton(DependencyObject element, string label)
    {
        if (element is Button { Content: string caption } button && caption == label) return button;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (FindButton(VisualTreeHelper.GetChild(element, index), label) is { } match) return match;
        return null;
    }

    static void Click(DependencyObject element, string label)
    {
        var button = FindButton(element, label);
        if (button == null || !button.IsEnabled) throw new InvalidOperationException("Missing button " + label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    sealed class SimulatedCapture(BitmapSource frame) : IWindowCapture
    {
        public event Action? Closed { add { } remove { } }
        public Task<BitmapSource?> Next(CancellationToken token) => Task.FromResult<BitmapSource?>(frame);
        public Task Refresh(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }

    static void Render(FrameworkElement view, int width, string name, string? root, int maxHeight = 1000)
    {
        var size = new Size(width, maxHeight);
        view.InvalidateMeasure();
        view.Measure(size);
        int height = (int)Math.Ceiling(view.DesiredSize.Height);
        if (height < 14 || height > maxHeight) throw new InvalidOperationException("Bad layout: " + name);
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        var target = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        target.Render(view);
        if (root == null) return;
        Directory.CreateDirectory(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var output = File.Create(Path.Combine(root, name + ".png"));
        encoder.Save(output);
    }

    internal static async Task Run(string? root)
    {
        var screen = new System.Drawing.Rectangle(-243, 1440, 2560, 1440);
        if (RegionPicker.Region(screen, new Point(802, 1990), new Point(-280, 1390)) !=
            new System.Drawing.Rectangle(-243, 1440, 1045, 550))
            throw new InvalidOperationException("Reverse drag on second display");
        using var backend = new Backend(true);
        var panel = new CompanionPanel(backend, sampleTelemetry: (_, _, _) => new LocalTelemetry(false, 2, true, false, false, null),
            showDiagnostics: false);
        var view = (FrameworkElement)panel.Content;
        Render(view, 420, "choose", root);
        foreach (var display in System.Windows.Forms.Screen.AllScreens)
        {
            var overlay = new RegionPicker(display.Bounds);
            var handle = new WindowInteropHelper(overlay).EnsureHandle();
            if (System.Windows.Forms.Screen.FromHandle(handle).DeviceName != display.DeviceName || overlay.IsVisible)
                throw new InvalidOperationException("Picker was positioned on the wrong screen");
            overlay.Cancel();
            if (overlay.Selection != null) throw new InvalidOperationException("Cancelled overlay returned a region");
        }
        var bar = Desktop.Composer(new(), new() { Content = "共享中 · 带画面 ⇄" }, new(), new(), new(), () => { }, () => { }, () => { });
        bar.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Microsoft YaHei UI"));
        Render(bar, 310, "composer", root);
        var art = new DrawingVisual();
        using (var dc = art.RenderOpen())
        {
            dc.DrawRectangle(PetTheme.Tint, null, new Rect(0, 0, 640, 360));
            dc.DrawImage(PetTheme.AvatarImage, new Rect(140, 0, 360, 360));
        }
        var preview = new RenderTargetBitmap(640, 360, 96, 96, PixelFormats.Pbgra32);
        preview.Render(art);
        preview.Freeze();
        var still = new CompanionFrames();
        still.Add(TimeSpan.Zero, preview);
        if (still.Story(TimeSpan.FromSeconds(1)) != null || still.Story(TimeSpan.FromSeconds(3)) == null ||
            still.Story(TimeSpan.FromSeconds(6)) != null)
            throw new InvalidOperationException("Static sharing should be observed once");
        still.Add(TimeSpan.FromSeconds(17), preview);
        if (still.Story(TimeSpan.FromSeconds(21)) != null)
            throw new InvalidOperationException("Static image was re-sent after expiry");
        // Exercise first use via the context menu before the panel has ever been shown.
        var quick = new CompanionPanel(backend, sampleTelemetry: (_, _, _) => new LocalTelemetry(false, 1, true, false, false, null),
            showDiagnostics: false);
        new WindowInteropHelper(quick).EnsureHandle();
        quick.Choose(null, new SimulatedCapture(preview), "主屏", true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!quick.IsCollapsedToPet || quick.IsVisible || !quick.Session.Active || quick.SourceLabel != "主屏")
            throw new InvalidOperationException("Quick sharing did not start from a hidden panel");
        quick.Close();
        if (quick.Session.Active) throw new InvalidOperationException("Closing quick share retained a grant");
        var grant = panel.Session;
        try
        {
            await grant.Start(new SimulatedCapture(preview), null, 30);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Render(view, 420, "live", root);
            var key = grant.SessionKey;
            Click(view, "换画面");
            if (!grant.PrivacyPaused || grant.CanShareNow) throw new InvalidOperationException("Switch did not pause");
            Render(view, 420, "switch", root);
            Click(view, "返回原画面");
            if (!grant.CanShareNow || key != grant.SessionKey)
                throw new InvalidOperationException("Cancel failed to resume same session");
            await Task.Delay(2100);
            Click(view, "聊两句");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (backend.Companion.MockQuestions != 1) throw new InvalidOperationException("Empty conversation starter");
            Render(view, 420, "start-chat", root);
            if (!grant.Ready || !grant.CanShareNow || grant.MarkFrame(new Point(.4, .4)) == null ||
                !await grant.Ask("这里是什么？", useMarker: true) || await grant.Ask("重复", useMarker: true))
                throw new InvalidOperationException("Marker was missing or consumed twice");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Render(view, 420, "sharing", root);
            Render(view, 340, "small", root, 420);
            grant.MarkFrame(new Point(.5, .5));
            grant.SetPrivacyPaused(true);
            if (await grant.Ask("过期", useMarker: true)) throw new InvalidOperationException("Stale marker");
            Render(view, 420, "paused", root);
        }
        finally
        {
            grant.Stop("test", remember: false);
            panel.Close();
        }
    }
}
