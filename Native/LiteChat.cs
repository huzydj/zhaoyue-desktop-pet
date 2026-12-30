using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Zhaoyue;

internal sealed record LiteConfig(
    bool Enabled = false,
    string BaseUrl = "https://api.openai.com/v1",
    string Model = "gpt-4o-mini",
    string SystemPrompt = LiteChat.DefaultPrompt,
    int MaxHistoryTurns = 20,
    string? ProtectedApiKey = null,
    string? KeyBaseUrl = null,
    string UserName="", string UserProfile="", string CharacterName="昭玥",
    int ContextTokens=32768, bool LongTermMemory=false, int RecallCount=5,
    bool Proactive=false, int CooldownSeconds=180, bool ShareObservations=false,
    bool SendImages=false, string VisionModel="", bool CloudStt=false, bool CloudTts=false,
    string SttModel="whisper-1", string TtsModel="tts-1", string TtsVoice="alloy", bool PreheatMic=false, int MicDevice=-1, string? MicName=null,
    VoiceEndpoint? SttEndpoint=null, VoiceEndpoint? TtsEndpoint=null)
{
    internal string ScreenHint => (ShareObservations ? "可发送本机观察文字" : "不发送本机观察") +
        (SendImages ? " · 手动提问直接附图" : " · 提问不附图");
}

internal sealed record LiteTurn(string Role, string Content);
internal sealed record LiteReceipt(string Input, Snapshot Result);
internal sealed record LiteStoreData(Dictionary<Guid, LiteReceipt> Receipts, List<LiteTurn> History, string? BaseUrl = null);

internal static class LiteChat
{
    internal const string ConfigFile = "lite-config.json";
    internal const string StoreFile = "lite-store.json";
    internal const string DefaultPrompt =
        "你是昭玥，一位活泼、细心的桌面伙伴。回复简洁自然，像在桌面旁陪着对方聊天。";

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static LiteConfig LoadConfig(string dir)
    {
        string path = Path.Combine(dir, ConfigFile);
        if (!File.Exists(path)) return new();
        try
        {
            var cfg = JsonSerializer.Deserialize<LiteConfig>(File.ReadAllText(path), Json) ?? new();
            var current = Normalize(cfg);
            return current.KeyBaseUrl == current.BaseUrl ? current : current with { ProtectedApiKey = null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal static void SaveConfig(string dir, LiteConfig cfg)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, ConfigFile);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(Normalize(cfg), Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    internal static LiteConfig Normalize(LiteConfig cfg) => cfg with
    {
        SttEndpoint = cfg.SttEndpoint?.Normalized(),
        TtsEndpoint = cfg.TtsEndpoint?.Normalized(),
        BaseUrl = cfg.BaseUrl?.Trim().TrimEnd('/') ?? "",
        Model = string.IsNullOrWhiteSpace(cfg.Model) ? "gpt-4o-mini" : cfg.Model.Trim(),
        SystemPrompt = string.IsNullOrWhiteSpace(cfg.SystemPrompt) ? DefaultPrompt : cfg.SystemPrompt.Trim(),
        ContextTokens = Math.Clamp(cfg.ContextTokens,2048,131072),
        RecallCount = Math.Clamp(cfg.RecallCount,0,20),
        CooldownSeconds = Math.Clamp(cfg.CooldownSeconds,30,86400),
        MaxHistoryTurns = Math.Clamp(cfg.MaxHistoryTurns, 0, 30)
    };

    internal static bool ValidUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    // Windows DPAPI (CurrentUser) via crypt32.dll so API keys are never stored in plaintext.
    internal static string ProtectSecret(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        byte[] input = Encoding.UTF8.GetBytes(plain);
        var inBlob = new DataBlob();
        var outBlob = new DataBlob();
        var handle = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            inBlob.Size = input.Length;
            inBlob.Data = handle.AddrOfPinnedObject();
            if (!CryptProtectData(ref inBlob, "ZhaoyueLiteKey", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out outBlob))
                throw new InvalidOperationException($"无法使用 Windows DPAPI 加密密钥（错误码 {Marshal.GetLastWin32Error()}）。");
            byte[] output = new byte[outBlob.Size];
            Marshal.Copy(outBlob.Data, output, 0, outBlob.Size);
            return Convert.ToBase64String(output);
        }
        finally
        {
            handle.Free();
            if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
        }
    }

    internal static string UnprotectSecret(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return "";
        byte[] input;
        try { input = Convert.FromBase64String(protectedBase64); }
        catch (FormatException) { return ""; }
        var inBlob = new DataBlob();
        var outBlob = new DataBlob();
        var handle = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            inBlob.Size = input.Length;
            inBlob.Data = handle.AddrOfPinnedObject();
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out outBlob))
                return "";
            byte[] output = new byte[outBlob.Size];
            Marshal.Copy(outBlob.Data, output, 0, outBlob.Size);
            return Encoding.UTF8.GetString(output);
        }
        finally
        {
            handle.Free();
            if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DataBlob dataIn, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr promptStruct, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr promptStruct, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);
}

// In-process OpenAI-compatible text chat transport matching Backend.cs and ReplyStream.cs.
// Sends only user text, persona and bounded recent turns; never sends screen, mic or Agent logs.
internal sealed partial class LiteChatHandler : HttpMessageHandler
{
    const int MaxReceipts = 100;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly string dir;
    readonly HttpClient upstream;
    readonly object gate = new();
    readonly Dictionary<Guid, LiteReceipt> receipts = new();
    readonly List<LiteTurn> history = new();
    readonly Dictionary<Guid, Channel<string>> streams = new();
    readonly CancellationTokenSource shutdown = new();
    int disposed;
    LiteConfig config;

    internal LiteMemory Memory { get; private set; }
    internal LiteConfig Config { get { lock (gate) return config; } }

    internal LiteChatHandler(string dataDirectory, HttpMessageHandler? upstreamHandler = null)
    {
        dir = dataDirectory;
        Directory.CreateDirectory(dir);
        config = LiteChat.LoadConfig(dir);
        upstream = upstreamHandler != null
            ? new HttpClient(upstreamHandler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(2) }
            : new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromMinutes(2) };
        Memory = new LiteMemory(dir, config.BaseUrl);
        LoadStore();
    }

    internal void UpdateConfig(LiteConfig next, string? plainApiKey)
    {
        lock (gate)
        {
            next = LiteChat.Normalize(next);
            if (!LiteChat.ValidUrl(next.BaseUrl)) throw new ArgumentException("API 地址无效。");
            bool changed = config.BaseUrl != next.BaseUrl;
            string? key = plainApiKey?.Trim() switch
            {
                null => changed ? null : config.ProtectedApiKey,
                "" => null,
                _ => LiteChat.ProtectSecret(plainApiKey.Trim())
            };
            next = next with { ProtectedApiKey = key, KeyBaseUrl = key == null ? null : next.BaseUrl };
            if (changed)
            {
                ClearHistory();
                Memory.Dispose();
                Memory = new LiteMemory(dir, next.BaseUrl);
            }
            else if (next.MaxHistoryTurns == 0 && config.MaxHistoryTurns > 0) ClearHistory(true);
            else if (history.Count > next.MaxHistoryTurns * 2)
            {
                history.RemoveRange(0, history.Count - next.MaxHistoryTurns * 2);
                SaveStoreLocked();
            }
            LiteChat.SaveConfig(dir, next);
            config = next;
        }
    }

    internal void ClearHistory() => ClearHistory(false);

    void ClearHistory(bool turnsOnly)
    {
        lock (gate)
        {
            share = null;
            if (turnsOnly) Memory.ClearTurns(); else Memory.Clear();
            history.Clear();
            // Keep only request IDs so an old outbox entry cannot be billed twice.
            foreach (Guid id in receipts.Keys.ToArray()) receipts[id] = Forgotten;
            foreach (var channel in streams.Values) channel.Writer.TryComplete();
            streams.Clear();
            SaveStoreLocked();
        }
    }

    static readonly LiteReceipt Forgotten = new("", new Snapshot("failed", Error: "本地对话已清空，未重新发送。"));

    void LoadStore()
    {
        string path = Path.Combine(dir, LiteChat.StoreFile);
        if (!File.Exists(path)) return;
        try
        {
            var data = JsonSerializer.Deserialize<LiteStoreData>(File.ReadAllText(path), Json);
            if (data == null) return;
            bool sameEndpoint = data.BaseUrl == config.BaseUrl;
            bool recovered = !sameEndpoint;
            foreach (var (id, item) in data.Receipts)
            {
                if (!sameEndpoint) receipts[id] = Forgotten;
                else if (item.Result.Status is "queued" or "waiting")
                {
                    receipts[id] = item with { Result = new Snapshot("failed", Error: "上次请求在返回前中断，未自动重试以避免重复计费。") };
                    recovered = true;
                }
                else receipts[id] = item;
            }
            if (sameEndpoint) history.AddRange(data.History.TakeLast(config.MaxHistoryTurns * 2));
            if (recovered) SaveStoreLocked();
        }
        catch (JsonException error) { throw new InvalidDataException("Lite 回执文件损坏，已停止自动发送。", error); }
    }

    void SaveStoreLocked()
    {
        while (receipts.Count > MaxReceipts)
            receipts.Remove(receipts.First(p => !streams.ContainsKey(p.Key)).Key);
        string path = Path.Combine(dir, LiteChat.StoreFile);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new LiteStoreData(receipts, history, config.BaseUrl), Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    static HttpResponseMessage JsonResponse(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string[] path = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path is ["v1", "health"])
            return JsonResponse(new BridgeHealth(Companion: new(false, "disabled", "Lite 不使用远程桥接")));

        if (path.Length < 3 || path[0] != "v1" || path[1] != "requests" || !Guid.TryParse(path[2], out var id))
            return JsonResponse(new { code = "not_found" }, HttpStatusCode.NotFound);

        if (request.Method == HttpMethod.Get)
        {
            LiteReceipt? prior;
            Channel<string>? channel;
            lock (gate)
            {
                receipts.TryGetValue(id, out prior);
                streams.TryGetValue(id, out channel);
            }
            if (prior == null)
                return JsonResponse(new { code = "unknown_request" }, HttpStatusCode.NotFound);
            if (path.Length == 3)
                return JsonResponse(prior.Result);
            if (path is ["v1", "requests", _, "voice", "stream"] && channel != null)
            {
                var content = new PushStreamContent(channel.Reader, token);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            return JsonResponse(new { code = "not_found" }, HttpStatusCode.NotFound);
        }

        if (request.Method != HttpMethod.Put || path.Length != 3)
            return JsonResponse(new { code = "bad_request" }, HttpStatusCode.BadRequest);

        var body = await request.Content!.ReadFromJsonAsync<Dictionary<string, string>>(token);
        string text = body?.GetValueOrDefault("text")?.Trim() ?? "";
        if (string.IsNullOrEmpty(text))
            return JsonResponse(new { code = "empty" }, HttpStatusCode.BadRequest);

        Channel<string>? streamChannel = null;
        LiteConfig activeCfg;
        List<LiteTurn> contextSnapshot;
        lock (gate)
        {
            if (receipts.TryGetValue(id, out var existing))
                return existing.Input == text
                    ? JsonResponse(existing.Result)
                    : new HttpResponseMessage(HttpStatusCode.Conflict);

            activeCfg = config;
            nextCue = Environment.TickCount64 + config.CooldownSeconds * 1000L;
            if (!activeCfg.Enabled || !LiteChat.ValidUrl(activeCfg.BaseUrl))
            {
                var failed = new Snapshot("failed", Error: "尚未启用或配置有效的轻量对话 API，请右键 → 更多 → 轻量对话设置 (Lite)…");
                receipts[id] = new(text, failed);
                SaveStoreLocked();
                return JsonResponse(failed);
            }

            receipts[id] = new(text, new Snapshot("queued"));
            try { SaveStoreLocked(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                receipts.Remove(id);
                throw new IOException("无法写入 Lite 回执，未发送。", e);
            }
            // Every text event is cumulative. Slow readers only need the latest snapshots.
            streamChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(8)
                { FullMode = BoundedChannelFullMode.DropOldest });
            streams[id] = streamChannel;
            int keep = Memory.RecentCount(text, activeCfg with { SystemPrompt = Profile(activeCfg) }) * 2;
            activeCfg = activeCfg with { SystemPrompt = Persona(activeCfg, text) };
            contextSnapshot = keep > 0
                ? history.Skip(Math.Max(0, history.Count - keep)).ToList()
                : new List<LiteTurn>();
        }

        var lifetime = shutdown.Token;
        _ = Task.Run(() => ExecuteAsync(id, text, activeCfg, contextSnapshot, streamChannel, lifetime));
        return JsonResponse(new Snapshot("queued"));
    }

    async Task ExecuteAsync(Guid id, string userText, LiteConfig cfg, List<LiteTurn> priorTurns, Channel<string> channel, CancellationToken lifetime)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var token = timeout.Token;
            string endpoint = cfg.BaseUrl + "/chat/completions";
            var messages = new List<object>(priorTurns.Count + 2)
            {
                new { role = "system", content = cfg.SystemPrompt }
            };
            foreach (var t in priorTurns)
                messages.Add(new { role = t.Role, content = t.Content });
            messages.Add(new { role = "user", content = userText });

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(new { model = cfg.Model, messages, stream = true })
            };
            string apiKey = LiteChat.UnprotectSecret(cfg.ProtectedApiKey);
            if (!string.IsNullOrEmpty(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await upstream.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
            if (!resp.IsSuccessStatusCode)
            {
                string detail = resp.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "API Key 无效或没有权限（HTTP " + (int)resp.StatusCode + "）。",
                    HttpStatusCode.NotFound => "API 地址或模型名称不存在（HTTP 404）。",
                    HttpStatusCode.TooManyRequests => "云端 API 触发限流或配额不足（HTTP 429）。",
                    _ => $"云端 API 返回错误（HTTP {(int)resp.StatusCode}）。"
                };
                Finish(id, userText, new Snapshot("failed", Error: detail), channel, null);
                return;
            }

            string answer = await ReadAnswer(resp, token, channel);
            if (string.IsNullOrEmpty(answer))
                Finish(id, userText, new Snapshot("failed", Error: "云端模型返回了空回复。"), channel, null);
            else
                Finish(id, userText, new Snapshot("completed", Answer: answer), channel, answer);
        }
        catch (OperationCanceledException)
        {
            Finish(id, userText, new Snapshot("failed", Error: "等待云端 API 回复超时。"), channel, null);
        }
        catch (HttpRequestException error)
        {
            Finish(id, userText, new Snapshot("failed", Error: "无法连接云端 API：" + error.Message), channel, null);
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or FormatException)
        {
            Finish(id, userText, new Snapshot("failed", Error: "解析云端 API 回复失败：" + error.Message), channel, null);
        }
    }

    static async Task<string> ReadAnswer(HttpResponseMessage resp, CancellationToken token, Channel<string>? channel = null)
    {
        string? media = resp.Content.Headers.ContentType?.MediaType;
        var full = new StringBuilder();
        if (string.Equals(media, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = await resp.Content.ReadAsStreamAsync(token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (true)
            {
                string? line = await reader.ReadLineAsync(token);
                if (line == null) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string payload = line[5..].Trim();
                if (payload == "[DONE]") break;
                if (payload.Length == 0) continue;
                string? delta = ExtractDelta(payload);
                if (string.IsNullOrEmpty(delta)) continue;
                full.Append(delta);
                channel?.Writer.TryWrite(JsonSerializer.Serialize(new { type = "text", text = full.ToString() }));
            }
        }
        else
        {
            string raw = await resp.Content.ReadAsStringAsync(token);
            string? text = ExtractFullContent(raw);
            if (!string.IsNullOrEmpty(text))
            {
                full.Append(text);
                channel?.Writer.TryWrite(JsonSerializer.Serialize(new { type = "text", text }));
            }
        }

        return full.ToString().Trim();
    }

    void Finish(Guid id, string userText, Snapshot result, Channel<string> channel, string? answer)
    {
        lock (gate)
        {
            if (disposed != 0 || !streams.Remove(id)) return; // Cleared or switched endpoints while the request was running.
            receipts[id] = new(userText, result);
            if (!string.IsNullOrEmpty(answer) && config.MaxHistoryTurns > 0)
            {
                history.Add(new("user", userText));
                history.Add(new("assistant", answer));
                int maxItems = config.MaxHistoryTurns * 2;
                if (history.Count > maxItems)
                    history.RemoveRange(0, history.Count - maxItems);
            }
            try
            {
                if (!string.IsNullOrEmpty(answer)) Memory.AddTurn(userText, answer, config);
                SaveStoreLocked();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                receipts[id] = new("", new Snapshot("failed", Error: "无法保存 Lite 回复，未自动重试。"));
            }
        }
        channel.Writer.TryWrite("{\"type\":\"done\"}");
        channel.Writer.TryComplete();
    }

    static string? ExtractDelta(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return null;
            var first = choices[0];
            if (first.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var c) &&
                c.ValueKind == JsonValueKind.String)
                return c.GetString();
            if (first.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var mc) &&
                mc.ValueKind == JsonValueKind.String)
                return mc.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    static string? ExtractFullContent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            return null;
        var first = choices[0];
        if (first.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c) &&
            c.ValueKind == JsonValueKind.String)
            return c.GetString();
        return null;
    }

    sealed class PushStreamContent : HttpContent
    {
        readonly ChannelReader<string> reader;
        readonly CancellationToken cancel;

        internal PushStreamContent(ChannelReader<string> reader, CancellationToken cancel)
        {
            this.reader = reader;
            this.cancel = cancel;
            Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson") { CharSet = "utf-8" };
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
            await foreach (string line in reader.ReadAllAsync(cancel))
            {
                await writer.WriteLineAsync(line);
                await writer.FlushAsync(cancel);
            }
        }

        // HttpContent's default ReadAsStreamAsync buffers the entire body.
        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(default);
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken token)
        {
            var pipe = new Pipe();
            _ = Pump(pipe.Writer, token);
            return Task.FromResult(pipe.Reader.AsStream());
        }

        async Task Pump(PipeWriter output, CancellationToken token)
        {
            Exception? failure = null;
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, token);
                await foreach (var line in reader.ReadAllAsync(linked.Token))
                {
                    var flush = await output.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), linked.Token);
                    if (flush.IsCompleted || flush.IsCanceled) break;
                }
            }
            catch (Exception ex) { failure = ex; }
            finally { await output.CompleteAsync(failure); }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref disposed, 1) == 0)
        {
            shutdown.Cancel();
            lock (gate) Memory.Dispose();
            upstream.Dispose();
            shutdown.Dispose();
        }
        base.Dispose(disposing);
    }
}
