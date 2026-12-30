using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Zhaoyue;

sealed class BrowserWindowCapture : IWindowCapture
{
    const string Page = "https://zhaoyue-capture.invalid/";
    readonly Panel host;
    readonly WebView2 view;
    bool disposed;
    bool allowed;

    public event Action? Closed;
    internal event Action? Granted;
    internal event Action? Denied;

    internal BrowserWindowCapture(Panel host, double pickerHeight)
    {
        this.host = host;
        view = new WebView2 { Height = pickerHeight };
        host.Children.Add(view);
    }

    internal async Task Load()
    {
        var args = Environment.GetCommandLineArgs();
        bool diagnose = args.Contains("--companion-dev") && args.Contains("--software-capture");
        string userData = Path.Combine(Backend.DirectoryPath, diagnose ? "companion-webview-software" : "companion-webview");
        var options = diagnose ? new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disable-gpu" } : null;
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userData, options: options);
        if (disposed) return;
        await view.EnsureCoreWebView2Async(environment);
        if (disposed) return;
        var browser = view.CoreWebView2;
        browser.Settings.AreDevToolsEnabled = false;
        browser.Settings.AreDefaultContextMenusEnabled = false;
        browser.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
        browser.NewWindowRequested += (_, e) => e.Handled = true;
        browser.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        browser.ScreenCaptureStarting += (_, e) => e.Cancel = disposed || allowed || e.OriginalSourceFrameInfo.Source != Page;
        browser.ProcessFailed += (_, _) => Closed?.Invoke();
        browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        browser.WebResourceRequested += (_, e) =>
        {
            bool document = e.Request.Uri == Page && e.ResourceContext == CoreWebView2WebResourceContext.Document;
            e.Response = environment.CreateWebResourceResponse(
                document ? new MemoryStream(Encoding.UTF8.GetBytes(Html), writable: false) : null,
                document ? 200 : 403, document ? "OK" : "Forbidden",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n");
        };
        browser.WebMessageReceived += (_, e) =>
        {
            if (disposed || e.Source != Page) return;
            switch (e.TryGetWebMessageAsString())
            {
                case "granted":
                    allowed = true;
                    view.Height = 24;
                    Granted?.Invoke();
                    break;
                case "denied":
                    Denied?.Invoke();
                    break;
                case "closed":
                    Closed?.Invoke();
                    break;
            }
        };
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        browser.Navigate(Page);
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)))
            throw new IOException("系统共享选择器的本地页面无法加载。");
    }

    public async Task<BitmapSource?> Next(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (disposed || !allowed) return null;
        string json = await view.ExecuteScriptAsync("window.readFrame()").WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (disposed || json.Length > 1_100_000) return null;
        string? base64 = JsonSerializer.Deserialize<string>(json);
        if (string.IsNullOrEmpty(base64)) return null;
        using var stream = new MemoryStream(Convert.FromBase64String(base64), writable: false);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    public Task Refresh(CancellationToken token) => Task.CompletedTask;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        allowed = false;
        host.Children.Remove(view);
        view.Dispose();
    }

    const string Html = """
        <!doctype html><html lang="zh-CN"><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy"
              content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; media-src blob:">
        <style>body { margin: 0; background: #fdf9ff; font: 14px 'Microsoft YaHei UI'; }
        button { font: inherit; padding: 8px 14px; color: white; background: #68418b;
        border: 1px solid #68418b; border-radius: 7px; }
        button:disabled { opacity: .6; } video { position: absolute; right: 0; bottom: 0; width: 1px; height: 1px; opacity: .01; }
        #capture { display: none; font-size: 12px; color: #68418b; }
        button[hidden] + #capture { display: inline; }</style>
        <button id="choose">打开系统共享选择器</button><span id="capture">系统共享已授权</span><video muted playsinline></video>
        <script>
        const choose = document.querySelector('button');
        const video = document.querySelector('video');
        const canvas = document.createElement('canvas');
        const notify = message => window.chrome.webview.postMessage(message);
        let track;
        function isWindow() {
          const surface = track?.getSettings().displaySurface;
          return track?.readyState === 'live' && (surface === 'window' || surface === 'browser');
        }
        function stop() {
          video.srcObject?.getTracks().forEach(item => item.stop());
          video.srcObject = null;
          track = null;
        }
        choose.addEventListener('click', async () => {
          choose.disabled = true;
          let stream;
          try {
            stream = await navigator.mediaDevices.getDisplayMedia({
              video: { displaySurface: 'window', frameRate: { ideal: 3, max: 5 } },
              audio: false, monitorTypeSurfaces: 'exclude', surfaceSwitching: 'exclude', selfBrowserSurface: 'exclude'
            });
            track = stream.getVideoTracks()[0];
            if (!isWindow()) throw new Error('Single-window source required');
            track.addEventListener('ended', () => { stop(); notify('closed'); }, { once: true });
            track.addEventListener('mute', () => { stop(); notify('closed'); }, { once: true });
            video.srcObject = stream;
            await video.play();
            choose.hidden = true;
            notify('granted');
          } catch {
            stream?.getTracks().forEach(item => item.stop());
            stop();
            notify('denied');
          }
        });
        window.readFrame = () => {
          if (!isWindow()) { stop(); notify('closed'); return null; }
          if (!video.videoWidth || video.readyState < 2) return null;
          const factor = Math.min(1, 1600 / Math.max(video.videoWidth, video.videoHeight));
          canvas.width = Math.max(1, Math.round(video.videoWidth * factor));
          canvas.height = Math.max(1, Math.round(video.videoHeight * factor));
          canvas.getContext('2d', { alpha: false }).drawImage(video, 0, 0, canvas.width, canvas.height);
          return canvas.toDataURL('image/jpeg', .88).split(',')[1];
        };
        window.addEventListener('pagehide', stop);
        </script></html>
        """;
}
