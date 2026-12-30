using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal static class LiteSetupChecks
{
    static void Check(bool value) { if (!value) throw new Exception("Lite setup or speech contract failed."); }

    sealed class Fixture : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Check(request.RequestUri!.Host == "test.invalid");
            Check(request.Headers.Authorization?.Parameter == (Calls == 1 ? "draft" : null));
            string path = request.RequestUri.AbsolutePath;
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            HttpContent content;
            switch (path)
            {
                case "/v1/models":
                    Check(request.Method == HttpMethod.Get);
                    content = JsonContent.Create(new { data = new[] { new { id = "mini" } } });
                    break;
                case "/v1/chat/completions":
                    Check(body.Contains("Reply OK") && !body.Contains("PRIVATE"));
                    content = JsonContent.Create(new { choices = new[] { new { message = new { content = "OK" } } } });
                    break;
                case "/v1/audio/transcriptions":
                    Check(body.Contains("RIFF") && body.Contains("whisper-1"));
                    content = JsonContent.Create(new { text = " 听写成功 " });
                    break;
                case "/v1/audio/speech":
                    Check(body.Contains("tts-1") && body.Contains("alloy") && body.Contains("hello"));
                    content = new ByteArrayContent([73,68,51]);
                    content.Headers.ContentType = new("audio/mpeg");
                    break;
                default: throw new Exception(path);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    internal static async Task Run()
    {
        Check(LiteSetup.ReadCard(" abc ", false).Prompt == "abc");
        var card = LiteSetup.ReadCard("""{"data":{"name":"月","description":"简介","personality":"性格","url":"secret"}}""", true);
        Check(card == ("月","简介\n\n性格"));
        using var fixture = new Fixture();
        var cfg = new LiteConfig(Enabled: true, BaseUrl:"https://test.invalid/v1", Model:"mini", SystemPrompt:"PRIVATE",
            KeyBaseUrl:"https://previous.invalid/v1", ProtectedApiKey:LiteChat.ProtectSecret("old"));
        Check((await LiteSetup.Probe(cfg, "draft", true, default, fixture))[0] == "mini");
        await LiteSetup.Probe(cfg, null, false, default, fixture);
        try { await LiteVoice.Transcribe(cfg, [], default, fixture); throw new Exception("Unexpected STT opt-in"); }
        catch (VoiceUnavailable) { }
        try { await LiteVoice.Synthesize(cfg, "hello", default, fixture); throw new Exception("Unexpected TTS opt-in"); }
        catch (VoiceUnavailable) { }
        Check(fixture.Calls == 2);
        Check(await LiteVoice.Transcribe(cfg with { CloudStt=true }, new byte[128], default, fixture) == "听写成功");
        var clip = await LiteVoice.Synthesize(cfg with { CloudTts=true }, "hello", default, fixture);
        Check(clip.Extension == ".mp3" && clip.Bytes.Length == 3 && fixture.Calls == 4);
        Console.WriteLine("Lite setup, role card, model probe, STT and TTS consent checks passed.");
    }
}
