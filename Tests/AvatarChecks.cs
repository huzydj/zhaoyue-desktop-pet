using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Zhaoyue;

internal static class AvatarChecks
{
    static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
    }

    sealed class Responses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"type":"text","text":"a","expression":{"emotion":"cheer","intensity":0.5}}
                    {"type":"text","final":true,"text":"abc","expression":{"mood":"shy","emotion":"amused","intensity":0.7}}
                    {"type":"done"}
                    """, Encoding.UTF8, "application/x-ndjson")
            });
    }

    internal static async Task Run(string[] args)
    {
        var updates = new List<Snapshot>();
        using var client = new HttpClient(new Responses()) { BaseAddress = new Uri("https://test.invalid/") };
        await ReplyStream.Read(client, Guid.NewGuid(), false, updates.Add, null, CancellationToken.None);
        Check(updates.Count == 2 && updates[0].Expression == null &&
            AvatarFace.Read(updates[1].Expression) == new AvatarFace("shy", .7), "final expression");
        Check(AvatarFace.Read(JsonSerializer.SerializeToElement(new { emotion = "amused", intensity = .6, gesture = "shy" })).Mood == "shy", "gesture");
        Check(AvatarFace.Read(JsonSerializer.SerializeToElement(new { mood = "happy", intensity = 1.2 })) == default, "range");
        Check(AvatarFace.Read(null, "worried").Mood == "sad" && AvatarFace.Read(null, "other") == default, "legacy");
        var temp = Directory.CreateTempSubdirectory("pet-check-");
        try
        {
            string file = Path.Combine(temp.FullName, "desktop-pet.token");
            var local = new Connection("loopback", null, null, 17743, 0, null, file);
            string value = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(file, "dpapi:v1:" + Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)) + "\n");
            Check(LocalBridge.Token(local) == value, "DPAPI");
            File.WriteAllText(file, value);
            try { LocalBridge.Token(local); throw new Exception("plaintext token file"); }
            catch (InvalidDataException) { }
            Check(LocalBridge.Token(local with { TokenFile = null, Token = value }) == value, "loopback");
            var f = Path.Combine(temp.FullName, "test.model3.json");
            File.WriteAllText(f, """{"FileReferences":{"Moc":"../external.moc3","Textures":["one.png"]}}""");
            try { _ = new AvatarPack(temp.FullName); throw new Exception("escaped folder"); }
            catch (InvalidDataException) { }
            foreach (var name in new[] { "test.moc3", "one.png", "live2dcubismcore.min.js", "pixi.min.js", "cubism4.min.js" })
                File.WriteAllText(Path.Combine(temp.FullName, name), "fixture");
            const string manifest = """
                {"FileReferences":{"Moc":"test.moc3","Textures":["one.png"],"Expressions":null,"Physics":"",
                  "Pose":" ","UserData":null,"Motions":{"Idle":null,"Tap":[]} }}
                """;
            File.WriteAllText(f, manifest, new UTF8Encoding(true));
            var normalized = new AvatarPack(temp.FullName, temp.FullName);
            using var document = normalized.Resource(AvatarPack.Origin + "model/avatar.model3.json")!.Value.Data;
            using var json = JsonDocument.Parse(document);
            var refs = json.RootElement.GetProperty("FileReferences");
            Check(refs.GetProperty("Moc").GetString() == "test.moc3" && !refs.TryGetProperty("Physics", out _) &&
                !refs.TryGetProperty("Expressions", out _) && !refs.TryGetProperty("Pose", out _) &&
                !refs.TryGetProperty("UserData", out _) && !refs.GetProperty("Motions").TryGetProperty("Idle", out _) &&
                refs.GetProperty("Motions").GetProperty("Tap").GetArrayLength() == 0, "optional references");
            Check(File.ReadAllText(f) == manifest && File.ReadAllBytes(f)[0] == 0xef, "untouched manifest");
            foreach (string malformed in new[] { manifest.Replace("test.moc3", ""), manifest.Replace("one.png", ""),
                manifest.Replace("\"Idle\":null", "\"Idle\":{}"), manifest.Replace("\"Pose\":\" \"", "\"Pose\":3"),
                manifest.Replace("\"Tap\":[]", "\"Tap\":[{}]") })
            {
                File.WriteAllText(f, malformed);
                try { _ = new AvatarPack(temp.FullName, temp.FullName); throw new Exception("invalid model"); }
                catch (InvalidDataException) { }
            }
        }
        finally { temp.Delete(true); }
        if (args.Length < 2) return;

        var pack = new AvatarPack(args[1], args.Length == 3 ? args[2] : null);
        Check(pack.Resource("https://unknown.invalid/") == null && pack.Resource(AvatarPack.Origin + "other.json") == null, "undeclared file");
        using var avatar = new LiveAvatar(pack);
        var window = new Window
        {
            Width = 120, Height = 160, Left = -119, Top = 0, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, AllowsTransparency = true, Background = Brushes.Transparent,
            Content = avatar
        };
        bool failed = false, finished = false;
        avatar.Failed += () => failed = true;
        avatar.Finished += () => finished = true;
        async Task Until(Func<bool> predicate, string label, int limit = 5000)
        {
            long start = Environment.TickCount64;
            while (!predicate())
            {
                if (failed || Environment.TickCount64 - start > limit)
                    throw new InvalidOperationException("Render check failed " + label + " at frame " + avatar.FrameCount +
                        $" phase={avatar.RenderedPhase} mood={avatar.RenderedMood} mouth={avatar.Mouth:F3} yaw={avatar.Yaw:F2}");
                await Task.Delay(40);
            }
        }
        try
        {
            window.Show();
            avatar.Play("idle", false, true);
            await Until(() => avatar.Ready && avatar.FrameCount >= 3, "idle", 45000);
            int occupied = 0;
            for (int y = 0; y < 80; y++)
                for (int x = 0; x < 60; x++)
                    if (avatar.Opaque((x + .5) / 60, (y + .5) / 80)) occupied++;
            Check(occupied is > 100 and < 4700, "transparent mask");
            avatar.Play("thinking", false, true, listening: true);
            await Until(() => avatar.RenderedPhase == "listening" && avatar.Mouth == 0, "listening");
            avatar.Play("thinking", false, true);
            await Until(() => avatar.RenderedPhase == "thinking" && Math.Abs(avatar.Yaw) > 2, "thinking");
            double yaw = avatar.Yaw;
            avatar.SetExpression(new AvatarFace("shy", .8));
            avatar.Play("talk", false, true, speaking: true);
            avatar.SetLevel(.75);
            await Until(() => avatar.RenderedPhase == "speaking" && avatar.RenderedMood == "shy" &&
                avatar.Mouth > .2 && avatar.Mouth <= .751, "mouth");
            double mouth = avatar.Mouth;
            avatar.SetCloseUp(true);
            await Until(() => avatar.RenderedCloseUp && avatar.Mouth == mouth && avatar.RenderedMood == "shy", "close-up");
            avatar.SetCloseUp(false);
            await Until(() => !avatar.RenderedCloseUp && avatar.Mouth == mouth, "normal framing");
            avatar.Play("idle", false, true);
            await Until(() => avatar.RenderedPhase == "idle" && avatar.Mouth == 0, "silence");
            // A second gesture belongs to the next cue, not to the last voice.
            avatar.Play("happy", true, true);
            await Until(() => avatar.RenderedMood == "happy", "previous face leaked", 2200);
            avatar.Play("thinking", true, true);
            await Until(() => avatar.RenderedPhase == "speaking" && avatar.RenderedMood == "focused", "focused response");
            avatar.SetExpression(new AvatarFace("angry", .7));
            avatar.Play("thinking", true, true, reply: true);
            await Until(() => avatar.RenderedPhase == "speaking" && avatar.RenderedMood == "angry", "reply expression");
            avatar.SetExpression(default);
            finished = false;
            avatar.Play("happy", true, true);
            await Until(() => finished && avatar.RenderedMood == "happy", "gesture");
            avatar.Play("idle", false, false);
            await Until(() => avatar.RenderedPhase == "idle", "pause");
            long frozen = avatar.FrameCount;
            await Task.Delay(460);
            Check(frozen == avatar.FrameCount, "pause stops frame loop");
            avatar.Play("idle", false, true);
            await Until(() => avatar.FrameCount > frozen, "resume");
            Check(!failed, "renderer error");
            Console.WriteLine($"Rendered {avatar.FrameCount} frames, opaque {occupied}/4800, thinking {yaw:F2}, lip {mouth:F3}, returned to silence.");
        }
        finally { window.Close(); }
    }
}
