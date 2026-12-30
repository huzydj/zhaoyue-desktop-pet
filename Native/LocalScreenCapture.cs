using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using PixelFormats = System.Windows.Media.PixelFormats;

namespace Zhaoyue;

// Only Next reads pixels. Both the selected monitor and region use physical virtual-desktop coordinates.
internal sealed class LocalScreenCapture : IWindowCapture
{
    readonly Screen screen;
    readonly Rectangle area;
    int closed;
    int generation;

    public event Action? Closed;

    internal LocalScreenCapture(Screen screen, Rectangle? region = null)
    {
        this.screen = screen;
        area = Selection(screen.Bounds, region);
    }

    internal static Rectangle Selection(Rectangle display, Rectangle? region)
    {
        var rect = region ?? display;
        if (rect.Width < 2 || rect.Height < 2 || rect.X < display.X || rect.Y < display.Y ||
            (long)rect.X + rect.Width > (long)display.X + display.Width ||
            (long)rect.Y + rect.Height > (long)display.Y + display.Height)
            throw new ArgumentException("请在同一块屏幕内重新框选区域。", nameof(region));
        return rect;
    }

    bool Available()
    {
        if (Volatile.Read(ref closed) != 0) return false;
        var current = Screen.FromPoint(area.Location);
        if (current.Equals(screen) && current.DeviceName == screen.DeviceName && current.Bounds == screen.Bounds)
            return true;
        // Never follow Windows' nearest-screen fallback after a display is detached or rearranged.
        if (Interlocked.Exchange(ref closed, 1) == 0) Closed?.Invoke();
        return false;
    }

    public async Task<BitmapSource?> Next(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int ticket = Volatile.Read(ref generation);
        var frame = await Task.Run(() =>
        {
            if (!Available() || ticket != Volatile.Read(ref generation)) return null;
            IntPtr desktop = GetDC(IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new InvalidOperationException("无法读取屏幕。");
            try { return Copy(desktop, area, includeLayered: true); }
            catch (Exception error) when (error is ExternalException or OutOfMemoryException)
            {
                throw new InvalidOperationException("无法生成所选屏幕的画面。", error);
            }
            finally { ReleaseDC(IntPtr.Zero, desktop); }
        }, token);
        token.ThrowIfCancellationRequested();
        return Available() && ticket == Volatile.Read(ref generation) ? frame : null;
    }

    public Task Refresh(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A copy already in flight cannot satisfy a request for a fresh frame.
        Interlocked.Increment(ref generation);
        return Task.CompletedTask;
    }

    public void Dispose() => Interlocked.Exchange(ref closed, 1);

    internal static BitmapSource Copy(IntPtr source, Rectangle rect, bool includeLayered = false)
    {
        // Match CompanionFrames' longest edge directly in GDI, off the WPF dispatcher.
        double scale = Math.Min(1, 1600d / Math.Max(rect.Width, rect.Height));
        int width = Math.Max(2, (int)Math.Round(rect.Width * scale));
        int height = Math.Max(2, (int)Math.Round(rect.Height * scale));
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var destination = graphics.GetHdc();
            try
            {
                const int halftone = 4;
                const uint srcCopy = 0x00CC0020, captureBlt = 0x40000000;
                if (scale < 1 && SetStretchBltMode(destination, halftone) != 0)
                    SetBrushOrgEx(destination, 0, 0, IntPtr.Zero);
                if (!StretchBlt(destination, 0, 0, width, height, source,
                    rect.X, rect.Y, rect.Width, rect.Height, includeLayered ? srcCopy | captureBlt : srcCopy))
                    throw new InvalidOperationException("读取所选屏幕区域失败。");
            }
            finally { graphics.ReleaseHdc(destination); }
        }

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var frame = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null,
                data.Scan0, data.Stride * height, data.Stride);
            frame.Freeze();
            return frame;
        }
        finally { bitmap.UnlockBits(data); }
    }

    [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
    [DllImport("gdi32")] static extern bool StretchBlt(IntPtr destination, int dx, int dy, int dw, int dh,
        IntPtr source, int sx, int sy, int sw, int sh, uint operation);
}
