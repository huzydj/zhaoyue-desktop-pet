using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Zhaoyue;

sealed class EdgeWindowCapture(bool shareScreen = false) : IWindowCapture
{
    WebApplication? listener;
    Process? isolatedProcess;
    string? isolatedProfile;
    readonly object gate = new();
    readonly string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly TaskCompletionSource revoked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    string origin = "";
    byte[]? latest;
    long lastSeen;
    bool granted;
    bool stopped;
    bool reportedFirstFrame;
    public event Action? Closed;
    internal event Action? Granted;
    internal event Action<string>? StageChanged;
    internal bool ShareScreen => shareScreen;
    internal int? LaunchExitCode { get; private set; }

    void ReportStage(string stage) => StageChanged?.Invoke(stage);

    internal async Task<Uri> Listen()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [],
            ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestBodySize = CompanionFrames.MaxBytes;
        });
        var app = builder.Build();
        app.Run(Respond);
        try { await app.StartAsync().ConfigureAwait(false); }
        catch { await app.DisposeAsync().ConfigureAwait(false); throw; }
        lock (gate)
        {
            if (!stopped) listener = app;
        }
        if (listener is null)
        {
            await ShutDown(app).ConfigureAwait(false);
            throw new OperationCanceledException();
        }
        foreach (var address in app.Urls) origin = address;
        ReportStage("listen_ok");
        return new Uri($"{origin}/{secret}/");
    }

    internal async Task Open()
    {
        string edge = FindEdge();
        using var listenTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var page = await Task.Run(Listen, listenTimeout.Token).WaitAsync(listenTimeout.Token);
        lock (gate) { if (stopped) return; }

        if (await TryLaunchIsolated(edge, page)) return;

        string detail = LaunchExitCode is int code ? $"（Edge 退出码 {code}）" : "";
        throw new IOException($"独立 Edge 选择器页面未能就绪{detail}。");
    }

    static string FindEdge()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            string candidate = Path.Combine(Environment.GetFolderPath(folder), "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("未找到 Microsoft Edge。");
    }

    async Task<bool> TryLaunchIsolated(string edge, Uri page)
    {
        string profile = Path.Combine(Path.GetTempPath(), "zhaoyue-edge-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(profile);
        ReportStage("launch_isolated");
        var start = new ProcessStartInfo(edge) { UseShellExecute = false };
        start.ArgumentList.Add("--user-data-dir=" + profile);
        start.ArgumentList.Add("--no-first-run");
        start.ArgumentList.Add("--no-default-browser-check");
        start.ArgumentList.Add("--window-size=500,350");
        start.ArgumentList.Add("--app=" + page.AbsoluteUri);
        Process? process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("无法打开独立 Edge 选择器。");
        }
        catch
        {
            TryDeleteDirectory(profile);
            throw;
        }
        lock (gate)
        {
            if (stopped)
            {
                _ = StopIsolatedProcess(process, profile);
                return false;
            }
            isolatedProcess = process;
            isolatedProfile = profile;
        }
        return await WaitForReadyOrFailFast(process, TimeSpan.FromSeconds(8));
    }

    async Task<bool> WaitForReadyOrFailFast(Process process, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        var exitTask = process.WaitForExitAsync(deadline.Token);
        try
        {
            var first = await Task.WhenAny(pageReady.Task, exitTask, Task.Delay(Timeout.Infinite, deadline.Token)).ConfigureAwait(false);
            if (pageReady.Task.IsCompletedSuccessfully) return true;
            if (first == exitTask)
            {
                int exitCode = process.ExitCode;
                LaunchExitCode = exitCode;
                ReportStage("launch_isolated_exit_" + exitCode);
                if (exitCode != 0) return false;
                // Exit code 0 means Edge's launcher stub handed off to the real browser process; keep waiting for pageReady.
                await pageReady.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                return true;
            }
            return pageReady.Task.IsCompletedSuccessfully;
        }
        catch (OperationCanceledException)
        {
            return pageReady.Task.IsCompletedSuccessfully;
        }
    }

    async Task Respond(HttpContext context)
    {
        var req = context.Request;
        var res = context.Response;
        res.StatusCode = 403;
        res.Headers["Cache-Control"] = "no-store";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; " +
            "style-src 'unsafe-inline'; media-src blob:; connect-src 'self'; frame-ancestors 'none'";
        string root = $"/{secret}/";
        try
        {
            string path = req.Path.Value ?? "";
            if (origin.Length == 0 || req.Host.Value != new Uri(origin).Authority ||
                !path.StartsWith(root, StringComparison.Ordinal)) return;
            lock (gate) { if (stopped) return; }
            if (req.Method == "GET" && path == root)
            {
                ReportStage("http_get");
                res.StatusCode = 200;
                res.ContentType = "text/html; charset=utf-8";
                string html = Page.Replace("__SCREEN_MODE__", shareScreen ? "true" : "false");
                await res.WriteAsync(html, Encoding.UTF8, context.RequestAborted).ConfigureAwait(false);
                return;
            }
            if (req.Method != "POST" || req.Headers.Origin.ToString() != origin) return;
            switch (path[root.Length..])
            {
                case "ready":
                    res.StatusCode = 204;
                    if (pageReady.TrySetResult()) ReportStage("page_ready");
                    break;
                case "window":
                case "monitor":
                    string kind = path[root.Length..];
                    if (shareScreen != (kind == "monitor")) return;
                    lock (gate)
                    {
                        if (stopped || granted) return;
                        granted = true;
                        lastSeen = Environment.TickCount64;
                    }
                    res.StatusCode = 204;
                    ReportStage("granted_" + kind);
                    Granted?.Invoke();
                    break;
                case "frame":
                    if (req.ContentType != "image/jpeg" || req.ContentLength is not long size ||
                        size is < 4 or > CompanionFrames.MaxBytes) return;
                    var frame = new byte[(int)size];
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                        await req.Body.ReadExactlyAsync(frame, timeout.Token).ConfigureAwait(false);
                    if (frame[0] != 0xff || frame[1] != 0xd8 || frame[^2] != 0xff || frame[^1] != 0xd9) return;
                    lock (gate)
                    {
                        if (stopped || !granted) return;
                        latest = frame;
                        lastSeen = Environment.TickCount64;
                    }
                    res.StatusCode = 204;
                    break;
                case "alive":
                    lock (gate)
                    {
                        if (stopped || !granted) return;
                    }
                    res.StatusCode = 204;
                    break;
                case "watch":
                    lock (gate)
                    {
                        if (stopped) return;
                    }
                    await revoked.Task.WaitAsync(context.RequestAborted).ConfigureAwait(false);
                    res.StatusCode = 410;
                    break;
                case "end":
                    res.StatusCode = 204;
                    lock (gate)
                    {
                        if (stopped) return;
                        stopped = true;
                        latest = null;
                    }
                    revoked.TrySetResult();
                    Closed?.Invoke();
                    break;
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    public Task<BitmapSource?> Next(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[]? frame;
        lock (gate)
        {
            if (stopped) throw new IOException("Edge 共享已结束。");
            if (!granted) return Task.FromResult<BitmapSource?>(null);
            if (Environment.TickCount64 - lastSeen > 8000)
                throw new IOException("Edge 共享没有返回新画面。");
            frame = latest;
            latest = null;
        }
        if (frame is null) return Task.FromResult<BitmapSource?>(null);
        using var stream = new MemoryStream(frame, writable: false);
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        if (!reportedFirstFrame)
        {
            reportedFirstFrame = true;
            ReportStage($"first_frame_{bitmap.PixelWidth}x{bitmap.PixelHeight}");
        }
        return Task.FromResult<BitmapSource?>(bitmap);
    }

    public Task Refresh(CancellationToken token) => Task.CompletedTask;

    public void Dispose()
    {
        WebApplication? app;
        Process? proc;
        string? profile;
        lock (gate)
        {
            stopped = true;
            latest = null;
            app = listener;
            listener = null;
            proc = isolatedProcess;
            isolatedProcess = null;
            profile = isolatedProfile;
            isolatedProfile = null;
        }
        revoked.TrySetResult();
        pageReady.TrySetCanceled();
        if (app is not null) _ = ShutDown(app);
        if (proc is not null || profile is not null) _ = StopIsolatedProcess(proc, profile);
    }

    static async Task StopIsolatedProcess(Process? process, string? profile)
    {
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
                    try { await process.WaitForExitAsync(wait.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            finally { process.Dispose(); }
        }
        if (profile is not null)
        {
            foreach (int delay in new[] { 400, 800, 1500 })
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (TryDeleteDirectory(profile)) break;
            }
        }
    }

    static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            return !Directory.Exists(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static async Task ShutDown(WebApplication app)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally { await app.DisposeAsync().ConfigureAwait(false); }
    }

    const string Page = """
        <!doctype html>
        <html lang="zh-CN">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>昭玥 · 共享窗口</title>
        <style>
        *{box-sizing:border-box}
        body{margin:0;min-height:100vh;padding:clamp(10px,4vmin,20px);display:flex;
          background:#faf8fe;color:#352C49;font:1rem/1.55 "Microsoft YaHei UI",system-ui,sans-serif}
        main{margin:auto;width:100%;max-width:30rem;min-width:0;padding:clamp(16px,5vw,26px);
          background:white;border:1px solid #e9e3f4;border-radius:20px;box-shadow:0 4px 16px #352c4908}
        header{display:flex;align-items:center;justify-content:space-between;gap:10px}
        svg{width:44px;height:44px;padding:8px;border-radius:14px;background:#F3EFFB;color:#7453B5}
        #badge{display:inline-flex;align-items:center;gap:.5rem;color:#675e77;font-size:.84rem}
        #badge::before{content:"";width:.55rem;height:.55rem;border-radius:50%;background:currentColor}
        h1{margin:.85rem 0 .3rem;font-size:1.32rem;font-weight:600;line-height:1.35}
        p{margin:0;color:#645b74;font-size:.94rem;overflow-wrap:anywhere}
        footer{margin-top:1.3rem;display:flex;flex-wrap:wrap;gap:.65rem}
        button{padding:.6rem 1.25rem;background:#7453B5;color:white;font:inherit;font-weight:600;
          border:1px solid transparent;border-radius:11px;cursor:pointer;flex:1 0 auto;max-width:100%}
        button:hover{background:#6442a5}
        button:focus-visible{outline:3px solid #7453B5;outline-offset:3px}
        button:disabled{background:#8b7aa8;cursor:wait}
        #stop{background:#F3EFFB;color:#352C49;flex-grow:0}
        #stop:hover{background:#e9e2f7}
        [data-state=waiting] #badge{color:#7453B5}
        [data-state=live] #badge{color:#17725b}
        [data-state=live] #stop{background:#fff0f3;color:#a02b46;flex-grow:1}
        [data-state=live] #stop:hover{background:#ffe2ea}
        [data-state=error] #badge{color:#a02b46}
        [data-state=live] #pick,[data-state=error] footer,[data-state=ended] footer,[data-state=ended] #badge,
        body.screen .window,body:not(.screen) .monitor{display:none}
        @media(max-height:275px),(max-width:340px){
          body{padding:6px}main{padding:12px 14px;border-radius:14px}
          svg{width:34px;height:34px;padding:5px;border-radius:10px}
          h1{margin-top:.55rem;font-size:1.15rem}footer{margin-top:.8rem}button{padding:.5rem .85rem}
        }
        video{position:absolute;right:0;bottom:0;width:1px;height:1px;opacity:.01}
        </style>
        <body data-state="ready">
        <main>
          <section role="status" aria-live="polite" aria-atomic="true">
            <header>
              <svg viewBox="0 0 28 28" fill="none" stroke="currentColor" stroke-width="1.8"
                   stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                <g class="window"><rect x="2.5" y="4" width="23" height="20" rx="3"/>
                  <path d="M3 10h22M6.5 7h.1M10 7h.1"/></g>
                <g class="monitor"><rect x="2.5" y="3.5" width="23" height="16.5" rx="3"/>
                  <path d="M14 20v4.5M9 24.5h10"/></g>
                <path d="M18 11.5q.7 4 4.5 4.5-3.8.5-4.5 4.5-.7-4-4.5-4.5 3.8-.5 4.5-4.5Z"
                      fill="currentColor" stroke="none" class="window"/>
                <path d="m9 12 3.5 3.5L19 9" class="monitor"/>
              </svg>
              <span id="badge">未共享</span>
            </header>
            <h1 id="heading">与昭玥共享窗口</h1>
            <p id="status">在系统弹窗里选中一个应用窗口，再点「共享」。</p>
          </section>
          <footer>
            <button id="pick">选窗口</button>
            <button id="stop">取消</button>
          </footer>
        </main>
        <video muted playsinline></video>
        <script>
        const video=document.querySelector('video'), canvas=document.createElement('canvas');
        const screenMode=__SCREEN_MODE__;
        const heading=document.querySelector('#heading'), status=document.querySelector('#status'), pick=document.querySelector('#pick');
        const badge=document.querySelector('#badge'), stopButton=document.querySelector('#stop');
        if(screenMode){
          document.body.classList.add('screen');
          document.title='昭玥 · 共享屏幕';
          heading.textContent='与昭玥共享整块屏幕';
          status.textContent='在「整个屏幕」里选一块显示器。这块屏幕上的窗口和通知都会入画。';
          pick.textContent='选一块屏幕';
        }
        let media, stopped=false;
        async function send(path,body,type){
          const response=await fetch(path,{method:'POST',body,headers:type?{'Content-Type':type}:undefined,
            signal:AbortSignal.timeout(1800)});
          if(!response.ok) throw Error('共享已结束');
        }
        function stop(message,appearance='ended'){
          if(stopped)return;
          stopped=true;
          pick.disabled=true;
          media?.getTracks().forEach(track=>track.stop());
          video.srcObject=null;
          document.body.dataset.state=appearance;
          badge.textContent=appearance==='error'?'未完成':'已停止';
          heading.textContent=appearance==='error'?'共享未能继续':'共享已结束';
          status.textContent=message;
          fetch('end',{method:'POST',keepalive:true}).catch(()=>{});
        }
        const pause=ms=>new Promise(resolve=>setTimeout(resolve,ms));
        async function start(){
          pick.disabled=true;
          document.body.dataset.state='waiting';
          badge.textContent='等待确认';
          const preference=screenMode?'monitor':'window';
          try{
            media=await navigator.mediaDevices.getDisplayMedia({audio:false,video:{displaySurface:preference,frameRate:{ideal:3,max:5}},
              monitorTypeSurfaces:screenMode?'include':'exclude',selfBrowserSurface:'exclude',surfaceSwitching:'exclude'});
            const track=media.getVideoTracks()[0], kind=track?.getSettings().displaySurface;
            if(stopped || kind!==preference){
              media.getTracks().forEach(t=>t.stop());
              throw Error(screenMode?'请在「整个屏幕」中选择一块显示器。':'请选择单个窗口。');
            }
            track.addEventListener('ended',()=>stop('现在可以关闭此页。'));
            track.addEventListener('mute',()=>stop('画面已中断。请回到桌宠面板重新选择。','error'));
            await send(kind);
            video.srcObject=media; await video.play();
            if(!stopped){
              document.body.dataset.state='live';
              badge.textContent=screenMode?'整屏共享中':'窗口共享中';
              heading.textContent='回到桌宠面板就能提问';
              status.textContent='可以最小化此页。关闭此页会停止共享。';
              stopButton.textContent='停止共享';
            }
            while(!stopped && track.readyState==='live' && track.getSettings().displaySurface===kind){
              if(video.videoWidth && video.readyState>=2){
                const scale=Math.min(1,1600/Math.max(video.videoWidth,video.videoHeight));
                canvas.width=Math.max(1,Math.round(video.videoWidth*scale));
                canvas.height=Math.max(1,Math.round(video.videoHeight*scale));
                canvas.getContext('2d',{alpha:false}).drawImage(video,0,0,canvas.width,canvas.height);
                let frame;
                for(const quality of [.85,.68,.5]){
                  frame=await new Promise(resolve=>canvas.toBlob(resolve,'image/jpeg',quality));
                  if(frame && frame.size<=600000) break;
                }
                if(!stopped && frame && frame.size<=600000) await send('frame',frame,'image/jpeg');
                else if(!stopped) await send('alive');
              }else await send('alive');
              await pause(350);
            }
            stop('现在可以关闭此页。');
          }catch(e){
            const message=e?.name==='NotAllowedError'||e?.name==='AbortError'?'已取消选择或未获得授权。':
              e?.message?.startsWith('请')?e.message:'未能连接到所选画面。';
            stop(message+'可回到桌宠面板重试。','error');
          }
        }
        pick.onclick=start;
        stopButton.onclick=()=>stop('现在可以关闭此页。');
        window.addEventListener('pagehide',()=>stop('此页已关闭。'));
        send('ready').then(()=>fetch('watch',{method:'POST'}))
          .catch(()=>{}).finally(()=>stop('桌宠已关闭本次共享，可以关闭此页。'));
        </script></body></html>
        """;
}
