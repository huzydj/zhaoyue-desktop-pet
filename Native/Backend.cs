using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

record Connection(string? Mode, string? SshHost, string? SshIdentity, int Port, int RemotePort, string? Token, string? TokenFile = null);
record Job(Guid Id, string Text, [property: System.Text.Json.Serialization.JsonIgnore(
    Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? LiteEndpoint = null);
record Snapshot(string Status, string? Tool = null, string? Answer = null, string? Error = null, string? LastTool = null,
    JsonElement? Expression = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal Guid? RequestId { get; init; }
}
record MissingRequest(string Code);
record Transcript(string? Text);
record VoiceProblem(string? Code, string? Error);
record VoiceClip(byte[] Bytes, string Extension);
sealed class VoiceUnavailable(string message, bool retryable = false) : Exception(message)
{
    internal bool Retryable { get; } = retryable;
}

sealed class Backend : IDisposable
{
    internal static readonly bool LitePreview = Environment.GetCommandLineArgs().Contains("--lite-preview");
    internal static readonly string DirectoryPath = Environment.GetCommandLineArgs().Contains("--studio")
        ? Path.Combine(AppContext.BaseDirectory,"studio-data")
        : LitePreview ? Path.Combine(AppContext.BaseDirectory,"lite-preview-data") : PetPaths.Folder("data");
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly CancellationTokenSource stop = new();
    readonly List<Job> pending;
    readonly Dictionary<Guid, (Job Job, DateTime Start)> simulated = new();
    readonly string queue;
    readonly Connection? settings;
    readonly HttpClient? http;
    Process? tunnel;
    bool running;
    DateTime offlineUntil;

    internal bool Mock => http is null;
    internal bool IsLite { get; }
    internal LiteChatHandler? Lite { get; }
    internal event Action<Snapshot>? Changed;
    internal Func<Guid, CancellationToken, Task>? FollowReply { get; set; }
    internal event Action? TunnelLost;
    internal CompanionApi Companion { get; }
    internal DesktopAudio Audio { get; }

    internal Backend(bool forceMock, HttpMessageHandler? local = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        settings = forceMock || LitePreview || local != null ? null : Read<Connection>("connection.json");
        if (!forceMock && local != null)
        {
            // In-process transport. A local provider never reads the live credentials or outbox.
            http = new HttpClient(local) { BaseAddress = new Uri("http://pet.invalid/"), Timeout = Timeout.InfiniteTimeSpan };
            IsLite = local is LiteChatHandler;
            Lite = local as LiteChatHandler;
        }
        else if (settings?.Mode is "live" or "loopback")
        {
            string? token = settings.Mode == "loopback" ? LocalBridge.Token(settings) : settings.Token;
            if (settings.Port is < 1024 or > 65535 || token is null || token.Length < 24 ||
                (settings.Mode == "live" && (settings.RemotePort is < 1024 or > 65535 ||
                !System.Text.RegularExpressions.Regex.IsMatch(settings.SshHost ?? "", @"^[\w.-]+@[\w.-]+$") ||
                !Path.IsPathFullyQualified(settings.SshIdentity ?? ""))))
                throw new InvalidDataException("connection.json 中的私聊配置不完整。");
            http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}"),
                Timeout = Timeout.InfiniteTimeSpan
            };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else if (!forceMock && LiteChat.LoadConfig(DirectoryPath).Enabled)
        {
            Lite = new LiteChatHandler(DirectoryPath);
            IsLite = true;
            http = new HttpClient(Lite) { BaseAddress = new Uri("http://pet.invalid/"), Timeout = Timeout.InfiniteTimeSpan };
        }
        queue = Mock ? "native-mock-outbox.json" : (local != null || IsLite) ? "native-local-outbox.json" : "native-outbox.json";
        pending = Read<List<Job>>(queue) ?? new();
        Audio = new DesktopAudio(IsLite ? null : http, stop.Token);
        Companion = new CompanionApi(http, Audio, Lite);
        if (settings?.Mode == "live") _ = KeepTunnel();
    }

    internal static T? Read<T>(string name)
    {
        string path = Path.Combine(DirectoryPath, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
    }

    internal static void Save<T>(string name, T data)
    {
        string path = Path.Combine(DirectoryPath, name);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(data, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    internal void Send(string text)
    {
        if (pending.Count >= 20) throw new InvalidOperationException("队列已满，请等待回复。");
        if (text.Length is < 1 or > 4000) throw new ArgumentException("请输入 1–4000 字。");
        var job = new Job(Guid.NewGuid(), text, Lite?.Config.BaseUrl);
        Save(queue, pending.Append(job));
        pending.Add(job);
        if (pending.Count == 1) Changed?.Invoke(new("queued"));
        _ = Run();
    }

    internal async Task Run()
    {
        if (running) return;
        running = true;
        Snapshot? previous = null;
        Guid? followed = null;
        try
        {
            while (pending.Count > 0 && !stop.IsCancellationRequested)
            {
                var job = pending[0];
                Snapshot result;
                try
                {
                    result = Mock ? Simulate(job) : await Request(job, false) ?? await Request(job, true)
                        ?? throw new InvalidDataException("服务器未确认入队。");
                }
                catch (Exception error) when (!stop.IsCancellationRequested &&
                    error is HttpRequestException or IOException or JsonException or TaskCanceledException)
                {
                    result = new("offline");
                }

                if (!Mock && followed != job.Id && result.Status is "queued" or "waiting" or "tool" && FollowReply is not null)
                {
                    followed = job.Id;
                    Changed?.Invoke(result);
                    await FollowReply(job.Id, stop.Token);
                    // The persisted receipt decides delivery even if the stream was interrupted.
                    continue;
                }

                bool done = result.Status is "completed" or "failed";
                if (done)
                {
                    try { Save(queue, pending.Skip(1)); }
                    catch (IOException)
                    {
                        Changed?.Invoke(new("offline", Error: "本地待发记录暂时无法更新，正在重试…"));
                        await Task.Delay(2200, stop.Token);
                        continue;
                    }
                    pending.RemoveAt(0);
                    result = result with { RequestId = job.Id };
                }
                if (result != previous) Changed?.Invoke(result);
                previous = done ? null : result;
                if (!done) await Task.Delay(result.Status == "offline" ? 2200 : 900, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { running = false; }
    }

    async Task<Snapshot?> Request(Job job, bool send)
    {
        if (send && Lite != null && job.LiteEndpoint != Lite.Config.BaseUrl)
            return new("failed", Error: "待发消息所属的 Lite 地址已改变或无法确认，未发送。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        using var request = new HttpRequestMessage(send ? HttpMethod.Put : HttpMethod.Get, $"/v1/requests/{job.Id:D}");
        if (send) request.Content = JsonContent.Create(new { text = job.Text });
        using var response = await http!.SendAsync(request, token);
        if (!send && response.StatusCode == HttpStatusCode.NotFound &&
            (await response.Content.ReadFromJsonAsync<MissingRequest>(token))?.Code == "unknown_request")
            return null;
        int code = (int)response.StatusCode;
        if (code is 400 or 409 or 413) return new("failed", Error: $"服务器拒绝请求（HTTP {code}）。");
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<Snapshot>(token);
        if (result?.Status is "queued" or "waiting" or "tool" or "completed" or "failed") return result;
        throw new InvalidDataException("服务器返回了未知状态。");
    }

    internal async Task<string> Transcribe(byte[] samples, CancellationToken token)
    {
        if (Lite?.Config is { Enabled: true, CloudStt: true } cfg) return await LiteVoice.Transcribe(cfg, samples, token);
        if (Mock || IsLite) return await Dictation.Transcribe(samples, token);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/voice/transcriptions");
        request.Content = new ByteArrayContent(Dictation.ToWave(samples));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        var result = await ReadVoice(request, 64 * 1024, token,
            (content, ct) => content.ReadFromJsonAsync<Transcript>(ct));
        return result?.Text?.Trim() ?? throw new VoiceUnavailable("语音服务没有返回转写结果。");
    }

    internal RoomMicrophone RoomMic() => new(http ?? throw new VoiceUnavailable("房间麦未连接。"), stop.Token, Audio);

    internal async Task StreamReply(Guid id, bool audio, Action<Snapshot>? update,
        Func<byte[], CancellationToken, Task>? play, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try { await ReplyStream.Read(http!, id, audio, update, play, deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !stop.IsCancellationRequested)
        { throw new VoiceUnavailable("流式回复等待超时。"); }
        catch (HttpRequestException) { throw new VoiceUnavailable("桌宠与网关的语音流连接中断。"); }
    }

    internal async Task<VoiceClip> GetVoice(Guid? requestId, CancellationToken token)
    {
        string path = requestId.HasValue ? $"/v1/requests/{requestId:D}/voice" : "/v1/voice/preview";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await ReadVoice(request, 5 * 1024 * 1024, token, async (content, ct) =>
        {
            string extension = content.Headers.ContentType?.MediaType switch
            {
                "audio/mpeg" or "audio/mp3" => ".mp3",
                "audio/wav" or "audio/x-wav" => ".wav",
                _ => throw new VoiceUnavailable("语音服务返回了暂不支持的音频格式。")
            };
            var bytes = await content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0) throw new VoiceUnavailable("语音服务没有返回音频。");
            return new VoiceClip(bytes, extension);
        });
    }

    Task<T> ReadVoice<T>(HttpRequestMessage request, int maximum, CancellationToken token,
        Func<HttpContent, CancellationToken, Task<T>> read) =>
        ReadVoice(http!, stop.Token, request, maximum, token, read, 75_000);

    internal static async Task<T> ReadVoice<T>(HttpClient client, CancellationToken shutdown,
        HttpRequestMessage request, int maximum, CancellationToken token,
        Func<HttpContent, CancellationToken, Task<T>> read, int timeoutMs)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        deadline.CancelAfter(timeoutMs);
        var ct = deadline.Token;
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await response.Content.LoadIntoBufferAsync(response.IsSuccessStatusCode ? maximum : 64 * 1024, ct);
            if (response.IsSuccessStatusCode) return await read(response.Content, ct);
            VoiceProblem? problem = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
                problem = await response.Content.ReadFromJsonAsync<VoiceProblem>(ct);
            bool retryable = response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => problem?.Code == "voice_quota_busy",
                HttpStatusCode.ServiceUnavailable => problem?.Code is not
                    ("voice_disabled" or "desktop_pet_disabled" or "voice_not_configured"),
                HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError or
                    HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout => true,
                _ => false
            };
            throw new VoiceUnavailable(problem?.Error ?? response.StatusCode switch
            {
                HttpStatusCode.Conflict when request.RequestUri!.AbsolutePath.StartsWith("/v1/voice/ptt/") =>
                    "房间麦正忙，请稍后再试。",
                HttpStatusCode.ServiceUnavailable when request.RequestUri!.AbsolutePath.StartsWith("/v1/voice/ptt/") =>
                    "房间麦暂时不可用，请稍后再试。",
                HttpStatusCode.Conflict when request.RequestUri!.AbsolutePath.StartsWith("/v1/voice/audio/") =>
                    "房间语音正在使用，请稍后再试。",
                HttpStatusCode.NotFound => "服务端语音入口或音频暂不可用。",
                HttpStatusCode.TooManyRequests => "语音次数已用完，请稍后再试。",
                _ => $"服务端语音请求失败（HTTP {(int)response.StatusCode}）。"
            }, retryable);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !shutdown.IsCancellationRequested)
        {
            throw new VoiceUnavailable("等待服务端语音超时，请稍后再试。", retryable: true);
        }
        catch (HttpRequestException)
        {
            throw new VoiceUnavailable("暂时连不上网关的语音服务。", retryable: true);
        }
        catch (JsonException)
        {
            throw new VoiceUnavailable("语音服务返回了无法读取的结果。");
        }
    }

    Snapshot Simulate(Job job)
    {
        var now = DateTime.UtcNow;
        if (now < offlineUntil) return new("offline");
        if (!simulated.TryGetValue(job.Id, out var accepted))
        {
            simulated.Add(job.Id, (job, now));
            if (job.Text == "/断线")
            {
                offlineUntil = now.AddSeconds(3.5);
                return new("offline");
            }
            return new("queued");
        }
        double age = (now - accepted.Start).TotalSeconds;
        if (age < 1.8) return new("waiting");
        if (job.Text.Contains("窗口") && age < 3.6) return new("tool", "模拟截图");
        if (job.Text == "/失败") return new("failed", Error: "模拟后端失败。");
        return new("completed", Answer: job.Text == "/长回复"
            ? string.Concat(Enumerable.Repeat("我在这里。", 60))
            : $"收到：「{accepted.Job.Text}」");
    }

    async Task KeepTunnel()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe"))
                    { UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in new[] { "-N", "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
                    "-o", "ExitOnForwardFailure=yes", "-o", "ConnectTimeout=5", "-o", "ServerAliveInterval=10",
                    "-o", "ServerAliveCountMax=2", "-i", settings!.SshIdentity!, "-L",
                    $"127.0.0.1:{settings.Port}:127.0.0.1:{settings.RemotePort}", settings.SshHost! })
                    start.ArgumentList.Add(arg);
                using var child = Process.Start(start);
                tunnel = child;
                if (child != null) await child.WaitForExitAsync(stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (System.ComponentModel.Win32Exception) { }
            finally
            {
                bool hadTunnel = tunnel is not null;
                tunnel = null;
                if (hadTunnel && !stop.IsCancellationRequested) TunnelLost?.Invoke();
            }
            try { await Task.Delay(3000, stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        if (tunnel is { HasExited: false })
        {
            try { tunnel.Kill(); }
            catch (InvalidOperationException) { }
        }
        stop.Cancel();
        http?.Dispose();
    }
}
