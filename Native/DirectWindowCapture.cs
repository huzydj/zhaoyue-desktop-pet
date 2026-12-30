using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// Ask only the selected HWND to paint its client area. Never substitute pixels
// from the desktop, even if another window is covering the target.
internal sealed class DirectWindowCapture(ShareWindow window) : IWindowCapture
{
    internal sealed class CaptureFailure(string message) : InvalidOperationException(message);

    // PrintWindow is synchronous and can't be interrupted. Keep the slot until
    // it actually returns, even if the user has stopped and started sharing.
    static readonly SemaphoreSlim Printing = new(1, 1);
    const uint ClientOnly = 1, RenderFullContent = 2;
    volatile bool disposed;
    int generation, initialBlanks;

    public event Action? Closed;

    public async Task<BitmapSource?> Next(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (disposed) return null;
        int ticket = Volatile.Read(ref generation);
        BitmapSource? frame;
        try
        {
            frame = await Task.Run(() => ReadFrame(token), token)
                .WaitAsync(TimeSpan.FromSeconds(2), token);
        }
        catch (TimeoutException)
        {
            Dispose();
            throw new CaptureFailure("这个窗口迟迟没有响应，已停止共享。可以改用框选区域。");
        }
        token.ThrowIfCancellationRequested();
        if (disposed) return null;
        if (frame is null || !window.Available)
        {
            var revoked = Closed;
            Dispose();
            revoked?.Invoke();
            return null;
        }
        if (ticket != Volatile.Read(ref generation)) return null;
        if (initialBlanks >= 0)
        {
            if (!CompanionFrames.IsBlank(frame)) initialBlanks = -1;
            else if (++initialBlanks >= 3)
                throw new CaptureFailure("这个窗口只返回黑画面，已停止共享。可以改用框选区域。");
        }
        return frame;
    }

    BitmapSource? ReadFrame(CancellationToken token)
    {
        if (disposed || !window.Available) return null;
        if (!Printing.Wait(0))
            throw new CaptureFailure("上一个窗口还在响应，请稍后再试或改用框选区域。");
        try
        {
            CheckProtection();
            if (!GetClientRect(window.Handle, out var rect))
                throw new CaptureFailure("无法读取窗口大小，请重新选择窗口。");
            int width = rect.Right, height = rect.Bottom; // Client origin is (0, 0).
            WindowCapture.ValidateSize(new() { Width = width, Height = height });
            using var image = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            using var graphics = Graphics.FromImage(image);
            var dc = graphics.GetHdc();
            try
            {
                token.ThrowIfCancellationRequested();
                if (disposed || !window.Available) return null;
                // Initialize even pixels which the application leaves untouched.
                const uint blackness = 0x00000042;
                if (!PatBlt(dc, 0, 0, width, height, blackness) ||
                    !PrintWindow(window.Handle, dc, ClientOnly | RenderFullContent))
                    throw new CaptureFailure("这个窗口不支持直接共享，请重新选择画面。");
                token.ThrowIfCancellationRequested();
                if (disposed || !window.Available) return null;
                CheckProtection();
                return LocalScreenCapture.Copy(dc, new Rectangle(0, 0, width, height));
            }
            finally { graphics.ReleaseHdc(dc); }
        }
        catch (Exception error) when (error is ExternalException or OutOfMemoryException)
        {
            throw new CaptureFailure("无法生成窗口画面，请缩小窗口后重试。");
        }
        finally { Printing.Release(); }
    }

    void CheckProtection()
    {
        if (GetWindowDisplayAffinity(window.Handle, out uint affinity) && affinity != 0)
            throw new CaptureFailure("所选窗口已禁止截取，已停止共享。");
    }

    public Task Refresh(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Increment(ref generation);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        disposed = true;
        Closed = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32")] static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("gdi32")] static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint operation);
}
