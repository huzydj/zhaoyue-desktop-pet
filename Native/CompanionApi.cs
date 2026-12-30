using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

record CompanionStarted(string? Id, string? State = null, int DeliveryVersion = 1, bool DisplayAck = false,
    bool Voice = false, string? Route = null, string? Provider = null, string? Model = null,
    string? ReasoningEffort = null, bool Fallback = false, string? FallbackReason = null)
{
    internal string RouteLabel
    {
        get
        {
            var parts = new[] { Route switch { "siwc" => "订阅", "api" => "API", _ => Route },
                Provider, Model, ReasoningEffort };
            string name = string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
            if (name.Length == 0) return "共享模型由服务端选择";
            return (Fallback ? "共享备用模型 · " : "共享模型 · ") + name +
                (Fallback && !string.IsNullOrWhiteSpace(FallbackReason) ? $"（{FallbackReason}）" : "");
        }
    }
}
record CompanionSay(string? Id, string? Text, string? Emote, int? TtlMs = null);
record CompanionObserveHint(bool Paused, int MinIntervalMs);
record CompanionHeartbeatReply(string? State, CompanionSay? Say, CompanionObserveHint? ObserveHint, bool Sensitive = false);
record CompanionFeedback(string NoteId, string Action, int AfterMs);
record CompanionHeartbeatRequest(
    bool Typing,
    int IdleSec,
    bool SharedFg,
    bool Fullscreen,
    bool TitleSensitive,
    int SnoozeMinutes,
    IReadOnlyList<CompanionFeedback>? Feedback,
    int SourceEpoch = 0,
    string? Observations = null);
record CompanionObservation(string? Note, JsonElement? Activity, string? Emote = null, string? State = null, bool Sensitive = false);
record CompanionAnswer(string? Answer, string? Text, string? Emote = null, string? VoiceId = null, JsonElement? Expression = null);
record CompanionStopped(string? Summary, bool? Pending = null, bool? Remembered = null);

sealed class CompanionBusy : Exception;

sealed class CompanionRequestFailure(HttpStatusCode status, string? code)
    : HttpRequestException(null, null, status)
{
    internal string? Code { get; } = code;
    internal bool IsClosed => StatusCode == HttpStatusCode.Gone || Code == "companion_closed";
    internal bool Retryable => StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge
        or HttpStatusCode.UnsupportedMediaType or HttpStatusCode.TooManyRequests
        or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.ServiceUnavailable
        || Code is "companion_model_failed" or "companion_timeout";
}

sealed class CompanionApi(HttpClient? http, DesktopAudio? audio = null, LiteChatHandler? lite = null)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    string? mockSession;
    bool mockDisconnected;
    internal int MockObservations { get; private set; }
    internal int MockQuestions { get; private set; }
    internal bool Mock => http is null && lite == null;
    internal bool Lite => lite != null;

    internal async Task<CompanionStarted?> Start(string? goal, int minutes, string chattiness, CancellationToken token)
    {
        if (lite != null) return lite.BeginShare(goal, chattiness);
        if (!Mock && audio != null)
        {
            var route = (await audio.Health(token)).Companion;
            // Only start can refresh the subscription's cold model catalog.
            if (route is { Available: false } && route.Code != "siwc_catalog_pending")
                throw new VoiceUnavailable((route.Reason ?? "当前共享模型不可用。") +
                    (route.Code is null ? "" : $"（{route.Code}）"));
        }
        string level = chattiness is "quiet" or "normal" or "chatty" ? chattiness : "normal";
        HttpContent body = JsonContent.Create(new { goal, minutes, chattiness = level, deliveryVersion = 2,
            displayAck = true, voice = true, localObservation = true }, options: Json);
        return await Call("start", body, 18, token, null, () =>
        {
            mockDisconnected = false;
            MockObservations = MockQuestions = 0;
            mockSession = Guid.NewGuid().ToString("N");
            return new CompanionStarted(mockSession, "active", 2);
        });
    }

    internal Task<CompanionHeartbeatReply?> Heartbeat(string id, CompanionHeartbeatRequest? state, CancellationToken token)
    {
        if (lite != null) return Task.FromResult<CompanionHeartbeatReply?>(lite.Pulse(id, state));
        HttpContent? body = state is null ? null : JsonContent.Create(state, options: Json);
        return Call($"{id}/heartbeat", body, 4, token, null, () =>
        {
            CheckMock(id);
            return new CompanionHeartbeatReply("active", null, new CompanionObserveHint(false, 12000));
        });
    }

    internal Task<CompanionObservation?> Observe(string id, byte[] jpeg, string? windowTitle, CancellationToken token,
        int sourceEpoch = 0, int? roundId = null, string? observations = null)
    {
        if (lite != null) return lite.React(id, observations, token);
        CheckJpeg(jpeg);
        var upload = JsonContent.Create(new { imageBase64 = jpeg, observations }, options: Json);
        var headers = new Dictionary<string, string> {
            ["X-Source-Epoch"] = sourceEpoch.ToString(CultureInfo.InvariantCulture)
        };
        if (roundId is > 0) headers["X-Game-Round"] = roundId.Value.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(windowTitle))
        {
            string clipped = windowTitle.Length > 160 ? windowTitle[..160] : windowTitle;
            headers["X-Window-Title"] = Uri.EscapeDataString(clipped);
        }
        return Call($"{id}/observe", upload, 40, token, headers, () =>
        {
            CheckMock(id);
            MockObservations++;
            return new CompanionObservation(null, null, "neutral", "active");
        });
    }

    internal Task<CompanionAnswer?> Chat(string id, string text, byte[]? jpeg, bool detail, CancellationToken token,
        IReadOnlyList<CompanionFeedback>? feedback = null, int sourceEpoch = 0,
        string? observations = null, byte[]? historyJpeg = null, bool fromPreset = false)
    {
        if (lite != null) return lite.AskShare(id, text, jpeg, observations, token);
        if (jpeg is not null) CheckJpeg(jpeg);
        else historyJpeg = null;
        if (historyJpeg is not null) CheckJpeg(historyJpeg);
        // Serialize bytes directly, avoiding a second string with JSON-escaped Base64 '+'.
        HttpContent body = JsonContent.Create(new { text, imageBase64 = jpeg, detail, fromPreset, feedback, sourceEpoch,
            observations, historyImageBase64 = historyJpeg }, options: Json);
        return Call($"{id}/chat", body, detail ? 65 : 50, token, null, () =>
        {
            CheckMock(id);
            MockQuestions++;
            return new CompanionAnswer(detail ? "模拟陪伴（看仔细点）已收到你的问题。" : "模拟陪伴已收到你的问题。", null);
        });
    }

    internal Task<byte[]> Voice(string id, string voiceId, int sourceEpoch, CancellationToken token)
    {
        // Never submit screen text or copy it into the private chat audio archive.
        if (Mock || !ValidId(id) || !ValidId(voiceId)) throw new InvalidOperationException("共享语音不可用。");
        return Post($"{id}/voice", JsonContent.Create(new { voiceId, sourceEpoch }, options: Json),
            35, token, pcm: true);
    }

    internal Task<CompanionStopped?> Stop(string id, bool remember = false, IReadOnlyList<CompanionFeedback>? feedback = null,
        bool pending = false, string? observations = null, string? reason = null) =>
        lite != null ? Task.FromResult<CompanionStopped?>(lite.EndShare(id, remember, pending, observations)) :
        Call($"{id}/stop", JsonContent.Create(new { remember, pending, feedback,
            observations = remember || pending ? observations : null, reason = pending ? reason : null }, options: Json),
            remember ? 60 : 6, CancellationToken.None, null, () =>
        {
            if (mockSession != id) return new CompanionStopped(null);
            mockSession = null;
            return new CompanionStopped(remember ? "模拟共享已结束。" : null, pending, remember);
        });

    internal void SimulateDisconnect() => mockDisconnected = true;

    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 128 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    static void CheckJpeg(byte[] jpeg)
    {
        if (jpeg.Length is < 4 or > CompanionFrames.MaxBytes || jpeg[0] != 0xff || jpeg[1] != 0xd8)
            throw new InvalidOperationException("窗口画面不是符合大小限制的 JPEG。");
    }

    void CheckMock(string id)
    {
        if (mockDisconnected || mockSession != id) throw new HttpRequestException("模拟陪伴连接已断开。");
    }

    async Task<T?> Call<T>(string path, HttpContent? body, int timeout, CancellationToken token,
        IReadOnlyDictionary<string, string>? headers, Func<T> simulate)
        where T : class
    {
        if (Mock)
        {
            using (body)
            {
                token.ThrowIfCancellationRequested();
                return simulate();
            }
        }
        var payload = await Post(path, body, timeout, token, headers);
        return payload.Length == 0 ? null : JsonSerializer.Deserialize<T>(payload, Json);
    }

    async Task<byte[]> Post(string path, HttpContent? body, int timeout, CancellationToken token,
        IReadOnlyDictionary<string, string>? headers = null, bool pcm = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/companion/{path}") { Content = body };
        if (headers is not null)
        {
            foreach (var kv in headers) request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
        using var response = await http!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (!response.IsSuccessStatusCode)
        {
            VoiceProblem? problem = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                await response.Content.LoadIntoBufferAsync(8 * 1024, deadline.Token);
                try { problem = await response.Content.ReadFromJsonAsync<VoiceProblem>(deadline.Token); }
                catch (JsonException) { }
            }
            string? code = problem?.Code;
            if (path == "start" && response.StatusCode == HttpStatusCode.ServiceUnavailable &&
                !string.IsNullOrWhiteSpace(code))
                throw new VoiceUnavailable((problem?.Error ?? "共享服务暂不可用。") + $"（{code}）");
            if (response.StatusCode == HttpStatusCode.Conflict && code == "companion_busy") throw new CompanionBusy();
            throw new CompanionRequestFailure(response.StatusCode, code);
        }
        if (!pcm && (int)response.StatusCode == 204) return [];
        if (pcm && response.Content.Headers.ContentType?.MediaType != "audio/pcm")
            throw new InvalidOperationException("共享语音格式错误。");
        await response.Content.LoadIntoBufferAsync(pcm ? 48_000 * 180 : 64 * 1024, deadline.Token);
        var payload = await response.Content.ReadAsByteArrayAsync(deadline.Token);
        if (pcm && (payload.Length == 0 || payload.Length % 2 != 0))
            throw new InvalidOperationException("共享语音采样无效。");
        return payload;
    }
}
