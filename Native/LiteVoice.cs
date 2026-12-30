using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

// null endpoint means explicit use of the chat connection. An independent
// address with an empty key is anonymous, even if the chat key is set.
internal sealed record VoiceEndpoint(string Url, string? ProtectedKey=null, string? KeyUrl=null)
{
    internal VoiceEndpoint Normalized()
    {
        string url=Url?.Trim().TrimEnd('/') ?? "";
        return KeyUrl==url ? this with { Url=url } : new VoiceEndpoint(url);
    }

    internal static VoiceEndpoint Save(string url, string raw, VoiceEndpoint? old)
    {
        url=url.Trim().TrimEnd('/');
        if (!LiteChat.ValidUrl(url)) throw new InvalidOperationException("请检查独立语音 API 地址。");
        if (raw.Length==0 && old?.Url==url) return old.Normalized();
        var value=raw.Trim();
        return value.Length==0 ? new(url) : new(url,LiteChat.ProtectSecret(value),url);
    }
}

internal static class LiteVoice
{
    internal static Task<string> Transcribe(LiteConfig cfg, byte[] samples, CancellationToken token,
        HttpMessageHandler? transport = null)
    {
        if (!cfg.Enabled || !cfg.CloudStt) throw new VoiceUnavailable("未启用 Lite 接口转写。");
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(cfg.SttModel), "model");
        var audio = new ByteArrayContent(Dictation.ToWave(samples));
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "speech.wav");
        return Post(cfg, "transcriptions", form, token, transport, (body, _) =>
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                return text.GetString()!.Trim();
            throw new VoiceUnavailable("接口没有返回转写文本。");
        });
    }

    internal static Task<VoiceClip> Synthesize(LiteConfig cfg, string text, CancellationToken token,
        HttpMessageHandler? transport = null)
    {
        if (!cfg.Enabled || !cfg.CloudTts) throw new VoiceUnavailable("未启用 Lite 接口朗读。");
        var data = JsonContent.Create(new { model = cfg.TtsModel, voice = cfg.TtsVoice, input = text, response_format = "mp3" });
        return Post(cfg, "speech", data, token, transport, (body, type) =>
        {
            if (body.Length == 0) throw new VoiceUnavailable("接口返回了空音频。");
            return new VoiceClip(body, type switch
            {
                "audio/wav" or "audio/x-wav" => ".wav",
                "audio/mp3" or "audio/mpeg" or "application/octet-stream" => ".mp3",
                _ => throw new VoiceUnavailable("语音接口需要返回 MP3 或 WAV。")
            });
        });
    }

    static async Task<T> Post<T>(LiteConfig cfg, string path, HttpContent content, CancellationToken token,
        HttpMessageHandler? transport, Func<byte[], string?, T> read)
    {
        using (content)
        try
        {
            var endpoint = (path=="transcriptions" ? cfg.SttEndpoint : cfg.TtsEndpoint)?.Normalized();
            if (endpoint!=null)
                cfg=cfg with { BaseUrl=endpoint.Url, KeyBaseUrl=endpoint.KeyUrl, ProtectedApiKey=endpoint.ProtectedKey };
            using var client = LiteSetup.Client(cfg, transport: transport);
            using var response = await client.PostAsync("audio/" + path, content, token);
            if (!response.IsSuccessStatusCode)
                throw new VoiceUnavailable($"语音接口返回 {(int)response.StatusCode}，请检查模型和权限。");
            return read(await response.Content.ReadAsByteArrayAsync(token), response.Content.Headers.ContentType?.MediaType);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException
            or InvalidOperationException or FormatException)
        {
            throw new VoiceUnavailable("语音接口不可用，请检查地址、模型和网络。", true);
        }
    }
}
