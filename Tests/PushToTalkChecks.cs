using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal static class PushToTalkChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("PTT " + message);
    }

    // Synthetic bridge. No keyboard hooks, real microphone, account or network.
    sealed class Bridge : HttpMessageHandler
    {
        internal readonly List<string> Actions = new();
        internal readonly List<string> Ids = new();
        internal string? Hold, Fail;
        internal HttpStatusCode Failure = HttpStatusCode.Conflict;
        internal TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            const string prefix = "/v1/voice/ptt/";
            string path = request.RequestUri!.AbsolutePath;
            Check(request.Method == HttpMethod.Post && path.StartsWith(prefix) &&
                request.Headers.Authorization?.ToString() == "Bearer mock" &&
                request.Content?.Headers.ContentType?.MediaType == "application/json", "wrong route, auth or content");
            string action = path[prefix.Length..];
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            string id = body.GetProperty("id").GetString()!;
            Check(body.EnumerateObject().Count() == 1 && Guid.TryParseExact(id, "N", out var parsed) &&
                parsed.ToString("N") == id, "expected only a lowercase GUID");
            Actions.Add(action);
            Ids.Add(id);
            if (action == Hold) await Gate.Task.WaitAsync(token);
            if (action == Fail) return new(Failure) { Content = JsonContent.Create(new { code = "busy" }) };
            return new(HttpStatusCode.OK)
            {
                Content = action == "stop" ? JsonContent.Create(new { ok = true, text = " 本次问题 " }) :
                    JsonContent.Create(new { ok = true })
            };
        }

        internal async Task WaitFor(string action)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (!Actions.Contains(action)) await Task.Delay(10, deadline.Token);
        }

        internal void Reset(string? hold = null)
        {
            Actions.Clear();
            Ids.Clear();
            Hold = hold;
            Fail = null;
            Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    internal static async Task Run()
    {
        Check(TalkRequest.KeepRecording(true, 29_999), "stopped too early");
        Check(!TalkRequest.KeepRecording(true, 30_000), "recorded past limit");
        Check(!TalkRequest.KeepRecording(false, 500), "recorded after key up");

        async Task RunCase(string transcript, int ms, bool before, bool after, bool cancel, int stops, int sent)
        {
            using var source = new CancellationTokenSource();
            int transcriptions = 0, questions = 0;
            bool allowed = before;
            Task<string> Stop()
            {
                transcriptions++;
                allowed = after;
                if (cancel) source.Cancel();
                return Task.FromResult(transcript);
            }
            Task<bool> Ask(string question)
            {
                questions++;
                Check(question == transcript.Trim(), "incorrect question");
                return Task.FromResult(true);
            }
            await TalkRequest.Send(ms, Stop, () => allowed, Ask, _ => { }, source.Token);
            Check(transcriptions == stops && questions == sent, "unexpected send");
        }
        await RunCase(" 这是什么？ ", 250, true, true, false, 1, 1);
        await RunCase("短按", 249, true, true, false, 0, 0);
        await RunCase("暂停", 300, false, false, false, 0, 0);
        await RunCase("已换窗口", 300, true, false, false, 1, 0);
        await RunCase("取消后才返回", 300, true, true, true, 1, 0);
        await RunCase("   ", 300, true, true, false, 1, 0);
        await RunCase(new string('测', 4001), 300, true, true, false, 1, 0);

        var bridge = new Bridge();
        using var client = new HttpClient(bridge) { BaseAddress = new Uri("http://127.0.0.1:17743") };
        client.DefaultRequestHeaders.Authorization = new("Bearer", "mock");
        var mic = new RoomMicrophone(client);
        await mic.Start();
        await mic.Start();
        await mic.Ping(799);
        await mic.Ping(800);
        await mic.Ping(1599);
        await mic.Ping(1600);
        Check(mic.Ready && mic.Holding && (await mic.Stop()).Trim() == "本次问题", "lease did not transcribe");
        await mic.Ping(2600);
        await mic.Cancel();
        Check(bridge.Actions is ["start", "ping", "ping", "stop"] && bridge.Ids.TrueForAll(x => x == bridge.Ids[0]),
            "duplicate start, expired ping or cancel after successful stop");
        string first = bridge.Ids[0];

        bridge.Reset("start");
        mic = new RoomMicrophone(client);
        var starting = mic.Start();
        await bridge.WaitFor("start");
        Check(!mic.Ready && mic.Holding && bridge.Ids[0] != first, "stale id or false acknowledgement");
        var released = mic.Stop();
        Check(!mic.Holding && !released.IsCompleted, "release lost during start");
        bridge.Gate.SetResult();
        await starting;
        Check((await released).Trim() == "本次问题" && bridge.Actions is ["start", "stop"], "fast key-up hung");
        await mic.Cancel();

        bridge.Reset("ping");
        mic = new RoomMicrophone(client);
        await mic.Start();
        var ping = mic.Ping(800);
        await bridge.WaitFor("ping");
        await mic.Ping(1600);
        Check((await mic.Stop().WaitAsync(TimeSpan.FromSeconds(1))).Trim() == "本次问题" &&
            bridge.Actions is ["start", "ping", "stop"], "key-up waited for ping or duplicated it");
        bridge.Gate.SetResult();
        await ping;
        await mic.Cancel();

        foreach (var action in new[] { "start", "stop" })
        {
            bridge.Reset(action);
            mic = new RoomMicrophone(client);
            Task blocked = mic.Start();
            if (action == "stop") { await blocked; blocked = mic.Stop(); }
            await bridge.WaitFor(action);
            await mic.Cancel();
            await mic.Cancel();
            try { await blocked; throw new InvalidOperationException("cancelled request completed"); }
            catch (OperationCanceledException) { }
            Check(bridge.Actions[^1] == "cancel" && bridge.Actions.Count == (action == "start" ? 2 : 3) &&
                bridge.Ids.TrueForAll(x => x == bridge.Ids[0]), "stale hold leaked or sent duplicate cancellation");
        }

        foreach (var status in new[] { HttpStatusCode.Conflict, HttpStatusCode.ServiceUnavailable })
        {
            bridge.Reset();
            bridge.Fail = "start";
            bridge.Failure = status;
            mic = new RoomMicrophone(client);
            try { await mic.Start(); throw new InvalidOperationException("failed start considered ready"); }
            catch (VoiceUnavailable error) { Check(error.Message.Contains("房间麦"), "missing room microphone error"); }
            await mic.Cancel();
            Check(bridge.Actions is ["start", "cancel"], "failed lease fell back to another microphone");
        }

        bridge.Reset();
        bridge.Fail = "ping";
        mic = new RoomMicrophone(client);
        await mic.Start();
        try { await mic.Ping(800); throw new InvalidOperationException("renewal failure was hidden"); }
        catch (VoiceUnavailable) { await mic.Cancel(); }
        Check(bridge.Actions is ["start", "ping", "cancel"], "failed renewal allowed transcription");

        bridge.Reset("start");
        mic = new RoomMicrophone(client);
        var unconfirmed = mic.Start();
        try { await mic.Stop().WaitAsync(TimeSpan.FromSeconds(5)); throw new InvalidOperationException("no start ack"); }
        catch (VoiceUnavailable) { await mic.Cancel(); }
        Check(unconfirmed.IsFaulted && bridge.Actions is ["start", "cancel"], "stalled start blocked key-up");
    }
}
