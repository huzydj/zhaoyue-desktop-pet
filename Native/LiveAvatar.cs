using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Zhaoyue;

internal readonly record struct AvatarFace(string? Mood, double Strength)
{
    internal static AvatarFace Read(JsonElement? expression, string? legacy = null)
    {
        string? mood = null;
        double strength = .75;
        if (expression is { ValueKind: JsonValueKind.Object } source)
        {
            string? Field(string field) => source.TryGetProperty(field, out var v) &&
                v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (source.TryGetProperty("intensity", out var amount) && (amount.ValueKind != JsonValueKind.Number ||
                !amount.TryGetDouble(out strength) || !(strength >= 0 && strength <= 1))) return default;
            mood = Field("mood") switch
            {
                "happy" or "playful" or "warm" or "shy" or "surprised" or
                "sad" or "angry" or "sleepy" or "focused" => Field("mood"),
                _ => Field("gesture") == "shy" ? "shy" : null
            };
            legacy = Field("emotion") ?? legacy;
        }
        mood ??= legacy switch
        {
            "playful" or "warm" or "surprised" or "sad" or "angry" => legacy,
            "cheer" or "happy" or "bye" => "happy", "amused" or "peek" or "stretch" => "playful",
            "shy" => "shy", "curious" or "ears" or "lift" => "surprised",
            "worried" => "sad", "grumpy" => "angry", "sleepy" or "sleep" => "sleepy",
            "focused" or "thinking" => "focused", _ => null
        };
        return mood == null ? default : new(mood, strength);
    }
}

internal sealed class LiveAvatar : Grid, IDisposable
{
    readonly AvatarPack pack;
    readonly WebView2CompositionControl web;
    readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(40) };
    readonly DispatcherTimer finish = new();
    bool started, ready, disposed, failed, active;
    double level;
    string clip = "idle", phase = "idle";
    string? previous;
    AvatarFace face;
    bool useReplyFace, closeUp;
    internal bool RenderedCloseUp { get; private set; }
    byte[]? mask;
    internal event Action? Finished;
    internal event Action? Failed;
    internal long FrameCount { get; private set; }
    internal bool IsAnimating => active && ready && !disposed;
    internal bool Ready => ready;
    internal string? RenderedPhase { get; private set; }
    internal string? RenderedMood { get; private set; }
    internal double Mouth { get; private set; }
    internal double Yaw { get; private set; }

    internal LiveAvatar(AvatarPack pack)
    {
        this.pack = pack;
        Width = 120;
        Height = 160;
        Background = Brushes.Transparent;
        web = new WebView2CompositionControl
        {
            Width = 360, Height = 480, Focusable = false, IsHitTestVisible = false,
            DefaultBackgroundColor = System.Drawing.Color.Transparent
        };
        Children.Add(new Viewbox { Child = web, IsHitTestVisible = false });
        Loaded += Start;
        watchdog.Tick += (_, _) => Fail();
        finish.Tick += (_, _) => { finish.Stop(); Finished?.Invoke(); };
    }

    async void Start(object sender, RoutedEventArgs args)
    {
        if (started || disposed) return;
        started = true;
        watchdog.Start();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Backend.DirectoryPath, "avatar-cache"));
            if (disposed) return;
            await web.EnsureCoreWebView2Async(env);
            if (disposed) return;
            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsZoomControlEnabled = false;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.ProcessFailed += (_, _) => Fail();
            const string page = AvatarPack.Origin + "index.html";
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != page;
            core.NavigationCompleted += (_, e) => { if (!e.IsSuccess) Fail(); };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                try
                {
                    var resource = e.Request.Method == "GET" ? pack.Resource(e.Request.Uri) : null;
                    e.Response = resource is { } r
                        ? env.CreateWebResourceResponse(r.Data, 200, "OK",
                            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Type: " + r.Type)
                        : env.CreateWebResourceResponse(null, 404, "Not Found", "");
                }
                catch
                {
                    e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
                    Fail();
                }
            };
            core.WebMessageReceived += (_, e) =>
            {
                if (disposed || e.Source != page) return;
                try { OnFrame(e.WebMessageAsJson); } catch { Fail(); }
            };
            core.Navigate(page);
        }
        catch { Fail(); }
    }

    void OnFrame(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var item = doc.RootElement;
        if (item.TryGetProperty("error", out _)) { Fail(); return; }
        if (item.TryGetProperty("mask", out var hit) && hit.ValueKind == JsonValueKind.String &&
            hit.TryGetBytesFromBase64(out var bytes) && bytes.Length == 600 && bytes.Any(b => b != 0))
            mask = bytes;
        FrameCount = item.GetProperty("frames").GetInt64();
        RenderedCloseUp = item.TryGetProperty("closeUp", out var framing) && framing.ValueKind == JsonValueKind.True;
        RenderedPhase = item.GetProperty("phase").GetString();
        RenderedMood = item.TryGetProperty("mood", out var mood) ? mood.GetString() : null;
        Mouth = item.GetProperty("mouth").GetDouble();
        Yaw = item.GetProperty("yaw").GetDouble();
        if (!ready)
        {
            ready = true;
            Send();
        }
        if (mask != null) watchdog.Stop();
    }

    void Fail()
    {
        if (disposed || failed) return;
        failed = true;
        watchdog.Stop();
        Dispatcher.BeginInvoke(new Action(() => { if (!disposed) Failed?.Invoke(); }));
    }

    internal bool Opaque(double x, double y)
    {
        if (!(x >= 0 && y >= 0 && x < 1 && y < 1)) return false;
        int bit = (int)(y * 80) * 60 + (int)(x * 60);
        return mask == null || (mask[bit >> 3] & (1 << (bit & 7))) != 0;
    }

    internal void SetCloseUp(bool value)
    {
        closeUp = value;
        Send();
    }

    internal void SetExpression(AvatarFace next)
    {
        face = next;
        Send();
    }

    internal void SetLevel(double value)
    {
        level = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        if (phase == "speaking") Send();
    }

    internal void Play(string next, bool once, bool animate, bool listening = false, bool speaking = false, bool reply = false)
    {
        if (disposed) return;
        if (phase == "speaking" && !speaking) level = 0;
        if (next != clip || !animate || !once) finish.Stop();
        clip = next;
        active = animate;
        // An idle gesture, preview or touch never inherits the last reply.
        // A one-shot thinking clip is a focused response, not pending work.
        useReplyFace = speaking || reply;
        phase = !animate ? "idle" : speaking ? "speaking" : listening ? "listening" : next switch
        {
            "thinking" when !once => "thinking", "idle" => "idle", "listen" => "listening", _ => "speaking"
        };
        if (animate && once && !finish.IsEnabled)
        {
            finish.Interval = TimeSpan.FromMilliseconds(next == "land" ? 550 : 2450);
            finish.Start();
        }
        Send();
    }

    void Send()
    {
        if (!ready || disposed || failed) return;
        var hint = phase == "speaking" && useReplyFace && face.Mood != null ? face : AvatarFace.Read(null, clip);
        var payload = JsonSerializer.Serialize(new { active, phase, closeUp, mood = hint.Mood, intensity = hint.Strength,
            mouth = clip == "talk" ? Math.Round(level, 2) : 0 });
        if (payload == previous) return;
        try
        {
            web.CoreWebView2.PostWebMessageAsJson(payload);
            previous = payload;
        }
        catch { Fail(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        watchdog.Stop();
        finish.Stop();
        web.Dispose();
    }
}
