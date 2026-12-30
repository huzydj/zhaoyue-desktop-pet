using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

// A compatibility experiment. The only model here is a deterministic test function.
// All messages stay in-process. No web server, SSH, disk credentials or screen access.
internal static class LiteProof
{
    sealed class LocalChat(Func<string, string> generate) : HttpMessageHandler
    {
        internal readonly Dictionary<Guid, (string Input, Snapshot Result)> Receipts = new();

        static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(body) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Headers.Authorization != null) throw new InvalidOperationException("Unexpected authorization");
            string[] path = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (path is ["v1", "health"]) return Json(new BridgeHealth(Companion:new(false,"disabled","仅文本")));
            if (path.Length < 3 || path[0] != "v1" || path[1] != "requests" || !Guid.TryParse(path[2],out var id))
                throw new InvalidOperationException("Unexpected local route");
            bool found = Receipts.TryGetValue(id, out var prior);
            if (request.Method == HttpMethod.Get)
            {
                if (!found) return Json(new { code = "unknown_request" }, HttpStatusCode.NotFound);
                if (path.Length == 3) return Json(prior.Result);
                if (path is ["v1","requests",_,"voice","stream"] && request.RequestUri.Query=="?audio=0" && prior.Input=="流式")
                {
                    const string lines = "{\"type\":\"text\",\"text\":\"你好\"}\n{\"type\":\"done\"}\n";
                    return new(HttpStatusCode.OK) { Content = new StringContent(lines,Encoding.UTF8,"application/x-ndjson") };
                }
                return new(HttpStatusCode.NotFound);
            }
            if (request.Method != HttpMethod.Put || path.Length != 3) throw new InvalidOperationException("Unexpected write");
            var body = await request.Content!.ReadFromJsonAsync<Dictionary<string,string>>(token);
            var text = body!["text"];
            if (found) return prior.Input == text ? Json(prior.Result) : new(HttpStatusCode.Conflict);
            var answer = generate(text);
            var final = string.IsNullOrEmpty(answer) ? new Snapshot("failed",Error:"测试失败") : new Snapshot("completed",Answer:answer);
            Receipts.Add(id, (text,final));
            return Json(new Snapshot("queued"));
        }
    }

    internal static async Task Run()
    {
        const string queue = "native-local-outbox.json";
        if (Backend.Read<Job[]>(queue) is { Length: > 0 }) throw new InvalidOperationException("Use a clean test output");
        int calls = 0;
        using var handler = new LocalChat(text => { calls++; return text switch { "流式"=>"你好呀", "普通"=>"你好", _=>"" }; });
        // Simulate restarting with a pending item that has already been processed.
        var prior = new Job(Guid.NewGuid(),"已处理");
        handler.Receipts.Add(prior.Id,(prior.Text,new("completed",Answer:"恢复回执")));
        Directory.CreateDirectory(Backend.DirectoryPath);
        Backend.Save(queue, new[] { prior });
        using var backend = new Backend(false,handler);
        if (backend.Mock || (await backend.Audio.Health(default)).Companion?.Available != false)
            throw new InvalidOperationException("Incorrect provider selection");
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new List<Snapshot>();
        string? partial = null;
        int noStream = 0;
        backend.FollowReply = async (id, ct) =>
        {
            try { await backend.StreamReply(id, false, s => partial = s.Answer, null, ct); }
            catch (StreamUnsupported) { noStream++; }
        };
        backend.Changed += s =>
        {
            if (s.Status is not ("completed" or "failed")) return;
            results.Add(s);
            if (results.Count == 4) complete.TrySetResult();
        };
        await backend.Run().WaitAsync(TimeSpan.FromSeconds(5));
        backend.Send("普通");
        backend.Send("流式");
        backend.Send("失败");
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (calls!=3 || noStream!=2 || partial!="你好" || results[0].RequestId!=prior.Id ||
            !results.Select(s=>s.Answer).SequenceEqual(new string?[]{"恢复回执","你好","你好呀",null}) ||
            results[^1].Status!="failed" || Backend.Read<Job[]>(queue) is not { Length:0 })
            throw new InvalidOperationException("Outbox or receipt mismatch");
        Console.WriteLine("PASS in-process Lite proof: 4 receipts, 3 generated, 1 resumed, NDJSON text, no-stream fallback, terminal failure, outbox empty");
        await RunRealLiteHandlerProof();
    }

    sealed class FakeOpenAiUpstream : HttpMessageHandler
    {
        internal int Calls;
        internal string? LastAuth, LastHost;
        internal string?[] Contents = [];
        internal readonly Pipe Sse = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            LastAuth = request.Headers.Authorization?.ToString();
            LastHost = request.RequestUri!.Host;
            // Match only the current user message, including when JSON escapes non-ASCII
            // characters or the previous streaming prompt reappears in the history.
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            Contents = body.GetProperty("messages").EnumerateArray()
                .Select(m => m.GetProperty("content").GetString()).ToArray();
            if (Contents[^1] == "流式云端")
            {
                await Sse.Writer.WriteAsync(Encoding.UTF8.GetBytes(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\n"), token);
                var content = new StreamContent(Sse.Reader.AsStream());
                content.Headers.ContentType = new("text/event-stream");
                return new(HttpStatusCode.OK) { Content = content };
            }
            const string json = "{\"choices\":[{\"message\":{\"content\":\"非流式回复\"}}]}";
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    static async Task<string?> SendAndWait(HttpClient client, Guid id, string text)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string route = $"/v1/requests/{id:D}";
        using var put = await client.PutAsJsonAsync(route, new { text }, timeout.Token);
        put.EnsureSuccessStatusCode();
        while (true)
        {
            var receipt = await client.GetFromJsonAsync<Snapshot>(route, timeout.Token);
            if (receipt?.Status == "completed") return receipt.Answer;
            if (receipt?.Status == "failed") throw new InvalidOperationException(receipt.Error);
            await Task.Delay(20, timeout.Token);
        }
    }

    static async Task CheckStreaming(HttpClient client, FakeOpenAiUpstream upstream, Guid id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var put = await client.PutAsJsonAsync($"/v1/requests/{id:D}", new { text = "流式云端" }, timeout.Token);
            put.EnsureSuccessStatusCode();
            string? last = null;
            Task read = ReplyStream.Read(client, id, false, s =>
            {
                if (s.Status != "streaming") return;
                last = s.Answer;
                first.TrySetResult(last);
            }, null, timeout.Token);
            // The final chunk is withheld until the real bubble reader sees the first.
            if (await first.Task.WaitAsync(timeout.Token) != "你好" || read.IsCompleted)
                throw new InvalidOperationException("Lite did not publish an intermediate reply");
            await upstream.Sse.Writer.WriteAsync(Encoding.UTF8.GetBytes(
                "data: {\"choices\":[{\"delta\":{\"content\":\"呀！\"}}]}\n\ndata: [DONE]\n\n"), timeout.Token);
            // Keep the underlying connection open. [DONE] must terminate the stream.
            await read.WaitAsync(timeout.Token);
            var receipt = await client.GetFromJsonAsync<Snapshot>($"/v1/requests/{id:D}", timeout.Token);
            if (last != "你好呀！" || receipt is not { Status: "completed", Answer: "你好呀！" })
                throw new InvalidOperationException("Incomplete Lite SSE reply or receipt");
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidOperationException(first.Task.IsCompleted
                ? "SSE did not finish at [DONE] before EOF" : "First SSE delta was buffered", error);
        }
        finally { await upstream.Sse.Writer.CompleteAsync(); }
    }

    static async Task RunRealLiteHandlerProof()
    {
        string secret = "test-" + Guid.NewGuid().ToString("N");
        string encrypted = LiteChat.ProtectSecret(secret);
        if (encrypted == secret || LiteChat.UnprotectSecret(encrypted) != secret)
            throw new InvalidOperationException("DPAPI secret round-trip failed");

        string dir = Directory.CreateTempSubdirectory("zhaoyue-lite-test-").FullName;
        try
        {
            using var upstream = new FakeOpenAiUpstream();
            string store = Path.Combine(dir, LiteChat.StoreFile);
            var cfg = new LiteConfig(true, "https://one.invalid/v1", "test-model", "你是昭玥", 6);
            LiteChat.SaveConfig(dir, cfg);
            var interruptedId = Guid.NewGuid();
            File.WriteAllText(store, JsonSerializer.Serialize(new LiteStoreData(
                new() { [interruptedId] = new("中断前", new Snapshot("waiting")) },
                new(), cfg.BaseUrl), new JsonSerializerOptions(JsonSerializerDefaults.Web)));

            var afterSwitch = Guid.NewGuid();
            var origin = new Uri("http://pet.invalid/");
            using (var handler = new LiteChatHandler(dir, upstream))
            using (var client = new HttpClient(handler, disposeHandler: false) { BaseAddress = origin })
            {
                handler.UpdateConfig(cfg, secret);
                handler.UpdateConfig(cfg with { BaseUrl = cfg.BaseUrl + "/" }, null);
                if (LiteChat.UnprotectSecret(LiteChat.LoadConfig(dir).ProtectedApiKey) != secret)
                    throw new InvalidOperationException("Same endpoint lost saved key");
                var recovered = await client.GetFromJsonAsync<Snapshot>($"/v1/requests/{interruptedId:D}");
                if (recovered?.Status != "failed" || upstream.Calls != 0)
                    throw new InvalidOperationException("Interrupted receipt was not safely failed without re-billing");

                var id = Guid.NewGuid();
                await CheckStreaming(client, upstream, id);
                if (upstream.LastAuth != "Bearer " + secret)
                    throw new InvalidOperationException("Missing configured test authorization");
                using var conflict = await client.PutAsJsonAsync($"/v1/requests/{id:D}", new { text = "不同正文" });
                if (conflict.StatusCode != HttpStatusCode.Conflict)
                    throw new InvalidOperationException("Expected 409 Conflict for mismatched id reuse");

                if (await SendAndWait(client, Guid.NewGuid(), "普通云端") != "非流式回复" || upstream.Calls != 2 ||
                    !upstream.Contents.SequenceEqual(new[] { cfg.SystemPrompt, "流式云端", "你好呀！", "普通云端" }))
                    throw new InvalidOperationException("JSON reply or same-endpoint context mismatch");

                handler.UpdateConfig(handler.Config with { BaseUrl = "https://two.invalid/v1" }, null);
                if (await SendAndWait(client, afterSwitch, "换地址") != "非流式回复" ||
                    upstream.LastHost != "two.invalid" || upstream.LastAuth != null ||
                    !upstream.Contents.SequenceEqual(new[] { cfg.SystemPrompt, "换地址" }) ||
                    !string.IsNullOrEmpty(LiteChat.LoadConfig(dir).ProtectedApiKey))
                    throw new InvalidOperationException("New endpoint inherited old key or messages");

                handler.ClearHistory();
                if (File.Exists(store))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(store));
                    // Decode strings before checking, as the store can escape Chinese text.
                    static bool HasText(JsonElement e) => e.ValueKind switch
                    {
                        JsonValueKind.Array => e.EnumerateArray().Any(HasText),
                        JsonValueKind.Object => e.EnumerateObject().Any(p => HasText(p.Value)),
                        JsonValueKind.String => e.GetString() is "换地址" or "非流式回复" or "流式云端" or "你好呀！" or "普通云端" or "中断前",
                        _ => false
                    };
                    if (HasText(doc.RootElement))
                        throw new InvalidOperationException("Cleared Lite store retained message text");
                }
            }

            // Restart with the same store. Clearing text must not turn an old ID into a new billable request.
            var restarted = new LiteChatHandler(dir, upstream);
            Backend.Save("native-local-outbox.json", new[] {
                new Job(Guid.NewGuid(), "旧地址待发", cfg.BaseUrl), new Job(Guid.NewGuid(), "未绑定的旧待发")
            });
            using (var backend = new Backend(false, restarted))
            using (var client = new HttpClient(restarted, disposeHandler: false) { BaseAddress = origin })
            {
                if (!backend.IsLite) throw new InvalidOperationException("Backend did not select Lite");
                int blocked = 0;
                backend.Changed += s => { if (s.Status == "failed") blocked++; };
                await backend.Run().WaitAsync(TimeSpan.FromSeconds(5));
                if (blocked != 2 || upstream.Calls != 3)
                    throw new InvalidOperationException("Stale outbox sent to a different endpoint");
                using var replay = await client.PutAsJsonAsync($"/v1/requests/{afterSwitch:D}", new { text = "换地址" });
                if (replay.StatusCode is not (HttpStatusCode.Gone or HttpStatusCode.Conflict))
                {
                    replay.EnsureSuccessStatusCode();
                    var result = await replay.Content.ReadFromJsonAsync<Snapshot>();
                    if (result?.Status is not ("failed" or "completed") || !string.IsNullOrEmpty(result.Answer))
                        throw new InvalidOperationException("Cleared request returned content or requeued");
                }
                if (upstream.Calls != 3) throw new InvalidOperationException("Cleared request was billed twice");
            }
            Console.WriteLine("PASS Lite: DPAPI, recovery, first delta, DONE before EOF, JSON, 409, endpoint isolation, clear/replay, disposal");
        }
        finally { Directory.Delete(dir, true); }
    }
}
