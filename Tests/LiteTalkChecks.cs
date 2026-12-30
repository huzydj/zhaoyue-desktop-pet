using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class LiteTalkChecks
{
    static void Check(bool passed,string name)
    {
        if (!passed) throw new InvalidOperationException("Lite PTT: "+name);
    }

    sealed class Input : IPcmSource
    {
        internal int Opens,Closes;
        internal Action<byte[]> Send = null!;
        internal IPcmSource Attach(Action<byte[]> send,Action<string> error,int device)
        { Opens++; Send=send; return this; }
        public void Dispose() { Closes++; Send=null!; }
        public void Drain(bool finish) { }
    }

    sealed class Routes : HttpMessageHandler
    {
        internal int Calls;
        internal string? Question;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken ct)
        {
            Calls++;
            var address=message.RequestUri!;
            var secret=message.Headers.Authorization?.Parameter;
            HttpContent data;
            switch (address.Host)
            {
                case "stt.invalid":
                case "anonymous.invalid":
                    Check(address.AbsolutePath=="/v1/audio/transcriptions" &&
                        secret==(address.Host=="stt.invalid" ? "stt-token" : null),"STT key isolation");
                    data=JsonContent.Create(new { text="测试" });
                    break;
                case "tts.invalid":
                    Check(address.AbsolutePath=="/speech-api/audio/speech" && secret=="tts-token","TTS key isolation");
                    data=new ByteArrayContent([1,2,3]);
                    data.Headers.ContentType=new("audio/mpeg");
                    break;
                case "chat.invalid":
                    Check(address.AbsolutePath=="/v1/chat/completions" && secret=="chat-token","chat isolation");
                    Question=await message.Content!.ReadAsStringAsync(ct);
                    data=JsonContent.Create(new { choices=new[]{new {message=new {content="收到"}}} });
                    break;
                default: throw new Exception("Unexpected call");
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=data};
        }
    }

    static LiteConfig Config => new(Enabled:true,BaseUrl:"https://chat.invalid/v1",CloudStt:true,CloudTts:true,
        SttEndpoint:VoiceEndpoint.Save("https://stt.invalid/v1/","stt-token",null),
        TtsEndpoint:VoiceEndpoint.Save("https://tts.invalid/speech-api","tts-token",null));

    internal static async Task Run()
    {
        var temp=Directory.CreateTempSubdirectory("ptt-settings-");
        try
        {
            using var fixture=new Routes();
            using var lite=new LiteChatHandler(temp.FullName,fixture);
            lite.UpdateConfig(Config,"chat-token");
            var text=File.ReadAllText(Path.Combine(temp.FullName,LiteChat.ConfigFile));
            Check(!text.Contains("-token"),"plaintext credentials");
            var saved=LiteChat.LoadConfig(temp.FullName);
            await LiteVoice.Transcribe(saved,new byte[8000],default,fixture);
            await LiteVoice.Synthesize(saved,"朗读",default,fixture);
            var changed=saved.SttEndpoint! with {Url="https://anonymous.invalid/v1"};
            await LiteVoice.Transcribe(saved with { SttEndpoint=changed },new byte[8000],default,fixture);
            Check(fixture.Calls==3 && changed.Normalized().ProtectedKey==null,"changed endpoint");
            Check(VoiceEndpoint.Save(saved.SttEndpoint!.Url," ",saved.SttEndpoint).ProtectedKey==null,"clear key");
        }
        finally { temp.Delete(true); }

        var input=new Input();
        var capture=new LiteCapture(input.Attach);
        object grant=new();
        capture.Configure(grant,false,-1);
        Check(input.Opens==0,"default must stay cold");
        var uploads=0;
        byte[]? sent=null;
        Task<string> Upload(LiteConfig cfg,byte[] clip,CancellationToken token)
        { uploads++; sent=clip.ToArray(); return Task.FromResult("小猫"); }
        var mic=new LiteTalkMic(capture,Config,Upload);
        await mic.Start();
        input.Send([1,2]);
        await TalkRequest.Send(140,mic.Stop,()=>true,_=>throw new Exception("short press"),_=>{},mic.Token);
        await mic.Cancel();
        Check(uploads==0 && input.Closes==1,"short press release");
        capture.Configure(grant,true,-1);
        Check(capture.Warm,"warm");
        for(byte i=1;i<=12;i++) input.Send(Enumerable.Repeat(i,1280).ToArray());
        mic=new(capture,Config,Upload);
        await mic.Start();
        input.Send([42,42]);
        Check(uploads==0,"no early upload");
        Check(await mic.Stop()=="小猫" && sent is {Length:10242} && sent[0]==5 && sent[^1]==42,"320ms circular buffer");
        await mic.Cancel();
        input.Send([4,4]);
        capture.Configure(new object(),true,-1);
        mic=new(capture,Config,Upload);
        await mic.Start();
        input.Send([7,7]);
        await mic.Stop();
        await mic.Cancel();
        Check(sent is [7,7],"no crossing grant");
        mic=new(capture,Config,Upload);
        await mic.Start();
        input.Send([9,9]);
        await mic.Cancel();
        capture.Reset();
        Check(input.Opens==input.Closes && !capture.Warm && uploads==2,"cancel closes device");
        Console.WriteLine("PASS Lite mic cold/warm, 320 ms, short/cancel/reauthorize, independent DPAPI STT/TTS and no key fallback");
    }

    // Actual WPF press/release and CompanionSession, synthetic screen + public test WAV only.
    internal static int DesktopReplay(string wav)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var folder=Directory.CreateTempSubdirectory("ptt-replay-");
        using var fixture=new Routes();
        using var lite=new LiteChatHandler(folder.FullName,fixture);
        lite.UpdateConfig(Config with {CloudStt=false,CloudTts=false,PreheatMic=true,SendImages=true},"chat-token");
        using var backend=new Backend(false,lite);
        var desktop=(Desktop)Activator.CreateInstance(typeof(Desktop),flags,null,new object[]{backend,false,false,true},null)!;
        void Set(string key,object value) => typeof(Desktop).GetField(key,flags)!.SetValue(desktop,value);
        void Call(string key,params object[] args) => typeof(Desktop).GetMethod(key,flags)!.Invoke(desktop,args);
        var input=new Input();
        var capture=new LiteCapture(input.Attach);
        Set("localInput",capture);
        Set("hotkeys",new PetHotkeys((_,_,_)=>true,_=>{}));
        var panel=new CompanionPanel(backend,sampleTelemetry:(_,_,typing)=>new LocalTelemetry(typing,3,true,false,false,null));
        Set("companionPanel",panel);
        Call("WireCompanionPanel",panel);
        int code=1;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var session=panel.Session;
                var answer=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.ChatExchange+=(question,_,_)=>answer.TrySetResult(question);
                await session.Start(new SessionChecks.Capture(SessionChecks.Frame(224)),null,15);
                await Task.Delay(350);
                Check(capture.Warm && session.Ready,"start share");
                Call("HoldTalkButton",true,false);
                var bytes=File.ReadAllBytes(wav);
                for(int i=bytes.AsSpan().IndexOf("data"u8)+8;i<bytes.Length;i+=1280)
                    input.Send(bytes[i..Math.Min(i+1280,bytes.Length)]);
                await Task.Delay(500);
                Check(fixture.Calls==0,"no send while held");
                Call("HoldTalkButton",false,false);
                string text=await answer.Task.WaitAsync(timeout.Token);
                Check(text.Contains("研究") && fixture.Calls==1 && fixture.Question!.Contains("image_url"),"transcript + authorized image");
                await Task.Delay(100);
                Call("HoldTalkButton",true,false);
                input.Send(new byte[1280]);
                session.SetPrivacyPaused(true);
                Check(!capture.Warm && input.Opens==input.Closes,"pause while recording");
                session.SetPrivacyPaused(false);
                await Task.Delay(150);
                Check(capture.Warm && fixture.Calls==1,"resume");
                session.Stop("done",pending:false);
                await session.StopCompletion;
                Check(!capture.Warm && input.Opens==input.Closes,"share end");
                Console.WriteLine("PASS WPF hold -> real streaming transcript + pinned synthetic screen -> mock chat, pause during capture, resume, release");
                code=0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { Call("Exit"); }
        });
        app.Run();
        backend.Dispose();
        folder.Delete(true);
        return code;
    }
}
