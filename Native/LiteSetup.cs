using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal static class LiteSetup
{
    internal static (string Name, string Prompt) ReadCard(string text, bool json)
    {
        if (!json && !string.IsNullOrWhiteSpace(text)) return ("", text.Trim());
        if (!json) throw new InvalidDataException();
        using var document = JsonDocument.Parse(text);
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (data.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object) data = nested;
        string Field(string name) => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim() : "";
        string prompt = string.Join("\n\n", new[] { "description", "personality", "scenario", "system_prompt", "systemPrompt" }
            .Select(Field).Where(s => s.Length > 0));
        if (prompt.Length == 0) throw new InvalidDataException();
        return (Field("name"), prompt);
    }

    // A draft address must never inherit the saved provider's key.
    internal static HttpClient Client(LiteConfig cfg, string? newKey = null, HttpMessageHandler? transport = null)
    {
        if (!LiteChat.ValidUrl(cfg.BaseUrl)) throw new InvalidOperationException("请检查 API 地址。");
        var key = newKey ?? (cfg.KeyBaseUrl == cfg.BaseUrl ? LiteChat.UnprotectSecret(cfg.ProtectedApiKey) : "");
        if (key.Any(char.IsControl)) throw new InvalidOperationException("密钥格式错误。");
        var client = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false }, transport == null)
        {
            BaseAddress = new Uri(cfg.BaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(90),
            MaxResponseContentBufferSize = 10 * 1024 * 1024
        };
        if (key.Length > 0) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    internal static async Task<string[]> Probe(LiteConfig cfg, string? newKey, bool list, CancellationToken token,
        HttpMessageHandler? transport = null)
    {
        using var client = Client(cfg, newKey, transport);
        using var response = list ? await client.GetAsync("models", token)
            : await client.PostAsJsonAsync("chat/completions", new
            {
                model = cfg.Model, stream = false, max_tokens = 64,
                messages = new[] { new { role = "user", content = "Reply OK" } }
            }, token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var root = doc.RootElement;
        if (list && root.TryGetProperty("data", out var rows))
            return rows.EnumerateArray().Where(item => item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .Select(item => item.GetProperty("id").GetString()!).Where(s => s.Length > 0).Distinct().Order().ToArray();
        if (!list && root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
            choices[0].TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            return [];
        throw new InvalidDataException();
    }
}
