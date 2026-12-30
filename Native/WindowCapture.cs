using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace Zhaoyue;

sealed record ShareWindow(IntPtr Handle, uint Process, string Title)
{
    static readonly string[] ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    internal static IReadOnlyList<ShareWindow> Enumerate(bool includeOwn = false)
    {
        var windows = new List<ShareWindow>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out uint process);
            if (!includeOwn && process == Environment.ProcessId) return true;
            string title = WindowText(handle, false);
            if (title.Length == 0) return true;
            var candidate = new ShareWindow(handle, process, title);
            if (candidate.Available) windows.Add(candidate);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    internal bool Available
    {
        get
        {
            if (Handle == IntPtr.Zero || Process == 0 || Handle == GetShellWindow() ||
                !IsWindowVisible(Handle) || IsIconic(Handle) || GetAncestor(Handle, 2) != Handle ||
                ShellClasses.Contains(WindowText(Handle, true))) return false;
            GetWindowThreadProcessId(Handle, out uint process);
            return process == Process &&
                DwmGetWindowAttribute(Handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked == 0;
        }
    }

    static string WindowText(IntPtr handle, bool className)
    {
        var text = new StringBuilder(className ? 256 : 1024);
        if (className) GetClassName(handle, text, text.Capacity);
        else GetWindowText(handle, text, text.Capacity);
        return text.ToString().Trim();
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr state);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc callback, IntPtr state);
    [DllImport("user32")] static extern IntPtr GetShellWindow();
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int limit);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int limit);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}

interface IWindowCapture : IDisposable
{
    event Action? Closed;
    Task<BitmapSource?> Next(CancellationToken token);
    Task Refresh(CancellationToken token);
}

sealed class WindowCapture : IWindowCapture
{
    readonly IDirect3DDevice device;
    readonly Direct3D11CaptureFramePool pool;
    readonly GraphicsCaptureSession session;
    readonly GraphicsCaptureItem item;
    readonly SemaphoreSlim copying = new(1);
    SizeInt32 size;
    volatile bool disposed;
    bool released;

    public event Action? Closed;

    internal WindowCapture(ShareWindow window)
    {
        if (!window.Available || !GraphicsCaptureSession.IsSupported())
            throw new InvalidOperationException("所选窗口无法使用 Windows 图形采集。");
        item = CreateItem(window.Handle);
        size = item.Size;
        ValidateSize(size);
        device = CreateDevice();
        try
        {
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
            try
            {
                session = pool.CreateCaptureSession(item);
                session.IsCursorCaptureEnabled = false;
                item.Closed += OnClosed;
                session.StartCapture();
            }
            catch
            {
                item.Closed -= OnClosed;
                session?.Dispose();
                pool.Dispose();
                throw;
            }
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    void OnClosed(GraphicsCaptureItem _, object __) => Closed?.Invoke();

    public async Task<BitmapSource?> Next(CancellationToken token)
    {
        await copying.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (disposed) return null;
            var frame = pool.TryGetNextFrame();
            if (frame is null) return null;
            SizeInt32 content;
            using (frame)
            {
                content = frame.ContentSize;
                ValidateSize(content);
                if (content.Width == size.Width && content.Height == size.Height)
                {
                    using var copied = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore).AsTask(token);
                    token.ThrowIfCancellationRequested();
                    return ReadBitmap(copied);
                }
            }
            pool.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, content);
            size = content;
            return null;
        }
        finally
        {
            if (disposed) ReleasePool();
            copying.Release();
        }
    }

    public async Task Refresh(CancellationToken token)
    {
        await copying.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!disposed) pool.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        }
        finally
        {
            if (disposed) ReleasePool();
            copying.Release();
        }
    }

    internal static void ValidateSize(SizeInt32 size)
    {
        if (size.Width < 1 || size.Height < 1 || size.Width > 8192 || size.Height > 8192 ||
            (long)size.Width * size.Height > 32_000_000)
            throw new InvalidOperationException("所选窗口尺寸超出采集范围。");
    }

    static BitmapSource ReadBitmap(SoftwareBitmap bitmap)
    {
        int stride = checked(bitmap.PixelWidth * 4), count = checked(stride * bitmap.PixelHeight);
        var storage = new Windows.Storage.Streams.Buffer((uint)count) { Length = (uint)count };
        bitmap.CopyToBuffer(storage);
        using var reader = DataReader.FromBuffer(storage);
        byte[] rgba = new byte[count];
        reader.ReadBytes(rgba);
        var source = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96,
            PixelFormats.Bgr32, null, rgba, stride);
        source.Freeze();
        return source;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        item.Closed -= OnClosed;
        try { session.Dispose(); }
        finally
        {
            if (copying.Wait(0))
            {
                try { ReleasePool(); }
                finally { copying.Release(); }
            }
        }
    }

    void ReleasePool()
    {
        if (released) return;
        released = true;
        try { pool.Dispose(); }
        finally { device.Dispose(); }
    }

    static GraphicsCaptureItem CreateItem(IntPtr handle)
    {
        var interop = GraphicsCaptureItem.As<ICaptureItemInterop>();
        Guid iid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(interop.CreateForWindow(handle, in iid, out IntPtr result));
        try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(result); }
        finally { Marshal.Release(result); }
    }

    static IDirect3DDevice CreateDevice()
    {
        IntPtr native = IntPtr.Zero, dxgi = IntPtr.Zero, result = IntPtr.Zero;
        try
        {
            const uint bgraSupport = 0x20;
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, bgraSupport,
                IntPtr.Zero, 0, 7, out native, IntPtr.Zero, IntPtr.Zero));
            Guid iid = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, in iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out result));
            return MarshalInterface<IDirect3DDevice>.FromAbi(result);
        }
        finally
        {
            if (result != IntPtr.Zero) Marshal.Release(result);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (native != IntPtr.Zero) Marshal.Release(native);
        }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(IntPtr window, in Guid iid, out IntPtr result);
    }

    [DllImport("d3d11")] static extern int D3D11CreateDevice(IntPtr adapter, uint driver, IntPtr software,
        uint flags, IntPtr levels, uint levelCount, uint sdk, out IntPtr device, IntPtr feature, IntPtr context);
    [DllImport("d3d11")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
}
