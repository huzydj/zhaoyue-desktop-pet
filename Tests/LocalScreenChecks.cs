using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class LocalScreenChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("LocalScreen " + message);
    }

    internal static Task Run()
    {
        var display = new Rectangle(-245, 1440, 3840, 2160);
        var region = new Rectangle(-245, 1520, 640, 320);
        Check(LocalScreenCapture.Selection(display, null) == display, "whole display");
        Check(LocalScreenCapture.Selection(display, region) == region, "negative X, nonzero Y");
        foreach (var bad in new Rectangle[]
        {
            new(-246, 1520, 640, 320), new(0, 1400, 120, 120), new(3590, 1500, 10, 10),
            new(0, 3599, 5, 5), new(0, 1500, 0, 10), new(0, 1500, 10, -1), new(int.MaxValue, 1520, 12, 12)
        })
        {
            try { LocalScreenCapture.Selection(display, bad); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("LocalScreen out-of-bounds region accepted");
        }

        // Exercise the real GDI path against a memory DC. No monitor pixels are read.
        using var pattern = new Bitmap(2400, 320);
        using (var g = Graphics.FromImage(pattern))
        {
            g.Clear(Color.Black);
            DrawPattern(g, new Rectangle(320, 120, 2000, 160));
        }
        var dc = CreateCompatibleDC(IntPtr.Zero);
        Check(dc != IntPtr.Zero, "memory DC");
        try
        {
            var bitmap = pattern.GetHbitmap();
            var old = SelectObject(dc, bitmap);
            try
            {
                Check(old != IntPtr.Zero, "select test card");
                var frame = LocalScreenCapture.Copy(dc, new Rectangle(320, 120, 2000, 160));
                AssertPattern(frame, 1600, 128);
            }
            finally
            {
                SelectObject(dc, old);
                DeleteObject(bitmap);
            }
        }
        finally { DeleteDC(dc); }
        return Task.CompletedTask;
    }

    // Run only on explicit request with a visible, non-activating test card.
    internal static async Task RunDesktop()
    {
        var desktop = Screen.PrimaryScreen!.WorkingArea;
        using var card = new TestCard
        {
            ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, TopMost = true,
            AutoScaleMode = AutoScaleMode.None, StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(desktop.Left + 40, desktop.Top + 40, 224, 112)
        };
        card.Show();
        card.Update();
        await Task.Delay(220);
        var rect = card.RectangleToScreen(Rectangle.Inflate(card.ClientRectangle, -16, -16));
        using var capture = new LocalScreenCapture(Screen.FromHandle(card.Handle), rect);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await capture.Next(canceled.Token);
            throw new InvalidOperationException("LocalScreen ignored cancellation");
        }
        catch (OperationCanceledException) { }
        await capture.Refresh(CancellationToken.None);
        foreach (int x in new[] { rect.Left, rect.Left + rect.Width / 2, rect.Right - 1 })
        foreach (int y in new[] { rect.Top, rect.Top + rect.Height / 2, rect.Bottom - 1 })
            Check(WindowFromPoint(new Point(x, y)) == card.Handle, "test card obscured");
        var frame = await capture.Next(CancellationToken.None);
        card.Close();
        AssertPattern(frame, rect.Width, rect.Height);
        capture.Dispose();
        Check(await capture.Next(CancellationToken.None) == null, "frame after disposal");
    }

    static void DrawPattern(Graphics graphics, Rectangle rect)
    {
        graphics.FillRectangle(Brushes.Red, rect);
        graphics.FillRectangle(Brushes.Cyan, rect.X + rect.Width / 2, rect.Y, rect.Width / 2, rect.Height);
    }

    static void AssertPattern(BitmapSource? image, int width, int height)
    {
        if (image is not { IsFrozen: true }) throw new InvalidOperationException("LocalScreen missing frozen frame");
        Check(image.PixelWidth == width && image.PixelHeight == height, "dimensions");
        byte[] pixels = new byte[width * height * 4];
        image.CopyPixels(pixels, width * 4, 0);
        int left = (height / 2 * width + width / 8) * 4;
        int right = (height / 2 * width + width * 7 / 8) * 4;
        Check(pixels[left] < 80 && pixels[left + 1] < 80 && pixels[left + 2] > 170, "red patch");
        Check(pixels[right] > 170 && pixels[right + 1] > 170 && pixels[right + 2] < 80, "cyan patch");
    }

    sealed class TestCard : Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override void OnPaint(PaintEventArgs e) => DrawPattern(e.Graphics, ClientRectangle);
    }

    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point point);
}
