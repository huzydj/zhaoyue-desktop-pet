using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class LiteReplayChecks
{
    // Opt-in only. Input: 4-second JPEG samples. Never reads desktop, mic or installed settings.
    internal static async Task Run(string frames, string root, string report)
    {
        string dir = Directory.CreateTempSubdirectory("lite-replay-").FullName;
        try
        {
            var notes = new StringBuilder();
            void Log(string text) { Console.WriteLine(text); notes.AppendLine(text); }
            using var handler = new LiteChatHandler(dir);
            handler.UpdateConfig(new LiteConfig(true, "http://127.0.0.1:8080/v1", "qwen4",
                Proactive:true, CooldownSeconds:30, ShareObservations:true, LongTermMemory:true), null);
            using var client = new HttpClient(handler, false) { BaseAddress = new Uri("http://pet.invalid/") };

            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            var ct = cancel.Token;
            Log("# Lite 本机录屏回放\n\nMiniCPM-V 4.7 1B 负责读图，Qwen4 仅收到文字。时间为每 4 秒取样的起点，推理按顺序加速执行。\n");
            var timer = Stopwatch.StartNew();
            var request = Guid.NewGuid();
            using var response = await client.PutAsJsonAsync($"v1/requests/{request}", new { text = "我准备玩游戏了，一句话打个招呼吧。" }, ct);
            response.EnsureSuccessStatusCode();
            int updates = 0;
            await ReplyStream.Read(client, request, false, s => { if (s.Status == "streaming") updates++; }, null, ct);
            var result = await client.GetFromJsonAsync<Snapshot>($"v1/requests/{request}", ct);
            if (result?.Status != "completed") throw new Exception(result?.Error);
            Log($"私聊（{timer.ElapsedMilliseconds} ms，流式更新 {updates} 次） · {result.Answer}\n");
            // Reopen Lite to simulate the subsequent sharing session, independent of the private-chat cooldown.
            using var sharing = new LiteChatHandler(dir);
            var api = new CompanionApi(client, lite:sharing);
            var id = (await api.Start("陪我看游戏", 10, "chatty", ct))!.Id!;
            var vision = new LocalVision(VisionSettings.Factory(new(true, root))!);
            var schedule = new ObservationSchedule();
            try
            {
                timer.Restart();
                await vision.EnsureLoaded(TimeSpan.Zero);
                if (!vision.Loaded) throw new Exception("MiniCPM load failed");
                Log($"本地观察加载 {timer.ElapsedMilliseconds} ms\n\n| 起点 | 推理 ms | 事件 | 最新记录 |\n|---|---:|---|---|");
                int i = 0;
                byte[]? jpeg = null;
                foreach (string path in Directory.GetFiles(frames,"*.jpg").Order())
                {
                    jpeg = File.ReadAllBytes(path);
                    using var stream = new MemoryStream(jpeg);
                    var frame = new WriteableBitmap(BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad));
                    frame.Freeze();
                    var now = TimeSpan.FromSeconds(i++ * 4);
                    timer.Restart();
                    var sample = await vision.SampleWithEvent(now, i, frame);
                    if (vision.Failed) throw new Exception("MiniCPM inference failed", vision.LastFailure);
                    if (!vision.Sensitive) schedule.Update(vision.Context(now));
                    Log($"| {now.TotalSeconds}s | {timer.ElapsedMilliseconds} | {vision.PrivacyStatus ?? sample.EventKind ?? "—"} | {(vision.Sensitive ? "跳过" : schedule.Snapshot?.Split('\n').Last())} |");
                    if (vision.Sensitive) continue;
                    await api.Heartbeat(id,new(false,0,true,true,false,0,null,Observations:schedule.ForHeartbeat),ct);
                    schedule.Confirm(schedule.ForHeartbeat);
                    if (vision.TakeTrigger(now,"chatty",i))
                    {
                        var obs = await api.Observe(id,vision.TriggerJpeg!,null,ct,observations:schedule.Snapshot);
                        Log($"| 触发 | | {vision.TriggerKind} | {obs?.Note ?? "保持安静"} |");
                        if (obs?.Note != null) sharing.Presented(obs.Note);
                    }
                }
                if (string.IsNullOrEmpty(schedule.ForStop)) throw new Exception("No accepted observations");
                // Hold the last frame on screen and advance only the ambient scheduler.
                if (!vision.Sensitive && vision.TakeTrigger(TimeSpan.FromSeconds(310),"chatty",i))
                {
                    var auto = await api.Observe(id,vision.TriggerJpeg!,null,ct,observations:schedule.Snapshot);
                    Log("\n附加模拟 · 保持最后一帧并把环境搭话时钟推进到 310 秒 · " + (auto?.Note ?? "保持安静"));
                    if (auto?.Note != null) sharing.Presented(auto.Note);
                }
                timer.Restart();
                var reply = await api.Chat(id,"刚才画面里发生了什么？没有明确结果请不要猜测。",jpeg,false,ct,observations:schedule.Snapshot);
                Log($"\n手动提问（{timer.ElapsedMilliseconds} ms） · {reply?.Answer}\n");
                var end = await api.Stop(id,pending:true,observations:schedule.ForStop,reason:"expired");
                var entry = sharing.Memory.ListEntries("pending").Single();
                if (end?.Pending != true || sharing.Memory.ListEntries("share").Count != 0 ||
                    !sharing.Memory.Accept(entry.Id) || sharing.Memory.ListEntries("share").Count != 1)
                    throw new Exception("pending share");
                Log("## 模拟到期并接受后的本地记忆\n\n" + entry.Body.Replace("\n","  \n"));
            }
            finally { vision.Reset(); }
            File.WriteAllText(report, notes.ToString());
        }
        finally { Directory.Delete(dir,true); }
    }
}
