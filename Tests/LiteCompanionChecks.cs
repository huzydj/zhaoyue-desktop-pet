using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal static class LiteCompanionChecks
{
    sealed class Capture : HttpMessageHandler
    {
        internal int Calls;
        internal string Last = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Last = body.GetProperty("model").GetString() + " " + string.Join(" ",
                body.GetProperty("messages").EnumerateArray().Select(x => x.GetProperty("content").ToString()));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = "好呀" } } } }) };
        }
    }

    internal static async Task Run()
    {
        static void Check(bool ok) { if (!ok) throw new Exception("Lite sharing policy failed"); }
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            using var capture = new Capture();
            using var lite = new LiteChatHandler(temp.FullName,capture);
            var cfg = new LiteConfig(true,"https://mock.invalid/v1","text",UserName:"小雨", UserProfile:"爱猫", VisionModel:"eyes");
            lite.UpdateConfig(cfg,null);
            var api = new CompanionApi(null,lite:lite);
            byte[] jpeg = [255,216,1,2,3];
            string scene = "LOOK_ONLY";
            var id = (await api.Start(null,10,"normal",default))!.Id!;
            await api.Observe(id,jpeg,"secret-title",default,observations:scene);
            Check(capture.Calls == 0);
            await api.Chat(id,"你好",jpeg,false,default,observations:scene);
            Check(capture.Last.Contains("小雨") && capture.Last.Contains("爱猫") &&
                !capture.Last.Contains(scene) && !capture.Last.Contains("image_url"));
            lite.UpdateConfig(cfg with { SendImages = true },null);
            await api.Chat(id,"这个",jpeg,false,default,observations:scene);
            Check(capture.Last.StartsWith("eyes ") && capture.Last.Contains("image_url") && !capture.Last.Contains(scene));
            await api.Stop(id,observations:scene);
            Check(lite.Memory.ListEntries("share").Count == 0 && lite.Memory.ListEntries("pending").Count == 0);
            lite.UpdateConfig(cfg with { ShareObservations=true, Proactive=true },null);
            id = (await api.Start(null,10,"normal",default))!.Id!;
            await api.Chat(id,"现在",jpeg,false,default,observations:scene);
            Check(capture.Last.Contains(scene) && !capture.Last.Contains("image_url"));
            await api.Observe(id,jpeg,null,default,observations:scene);
            Check(capture.Calls == 3);
            await api.Stop(id,remember:true,observations:scene);
            Check(lite.Memory.ListEntries("share").Single().Body.Contains(scene));
            // Both permissions enabled: an automatic cue must still be text-only.
            lite.UpdateConfig(cfg with { ShareObservations = true, SendImages = true, Proactive = true }, null);
            using var second = new LiteChatHandler(temp.FullName,capture);
            var local = new CompanionApi(null,lite:second);
            var grant = (await local.Start(null,10,"chatty",default))!.Id!;
            string snapshot = "本次共享重点\n[00:01] 抵达湖畔\n近30分钟摘要\n[05:00] 经过木桥\n近2分钟画面\n" +
                string.Concat(Enumerable.Repeat("[14:00] " + new string('云', 50) + "\n", 27)) + "[15:00] 刚进山洞";
            var brief = ObservationJournal.Fit(snapshot, 256);
            Check(brief.Length <= 256 && brief.Contains("抵达湖畔") && brief.Contains("经过木桥") && brief.Contains("刚进山洞"));
            var auto = await local.Observe(grant,jpeg,"secret-title",default,observations:snapshot);
            Check(capture.Last.StartsWith("text ") && capture.Last.Contains("抵达湖畔") && capture.Last.Contains("刚进山洞"));
            Check(auto?.Note == "好呀" && !capture.Last.Contains("image_url") && !capture.Last.Contains("secret-title"));
            second.Presented(auto!.Note!);
            await local.Observe(grant,jpeg,null,default,observations:scene+"2");
            Check(capture.Calls == 4);
            await local.Stop(grant,pending:true,observations:scene);
            Check(second.Memory.ListEntries("pending").Single().Body.Contains("主动搭话"));
            Console.WriteLine("Lite sharing OK · opt-in / text / image / proactive / cooldown / end");
        }
        finally { temp.Delete(true); }
    }
}
