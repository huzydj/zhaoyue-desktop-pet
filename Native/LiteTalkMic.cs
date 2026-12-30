using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Zhaoyue;

// One immutable provider snapshot per hold. Only final text may enter Chat.
// Cloud STT receives bytes only on a valid release, never on cancel/short press.
internal sealed class LiteTalkMic(LiteCapture capture, LiteConfig config,
    Func<LiteConfig,byte[],CancellationToken,Task<string>>? upload=null) : ITalkMic
{
    readonly CancellationTokenSource lifetime=new();
    readonly Channel<byte[]> chunks=Channel.CreateUnbounded<byte[]>();
    Task<string>? decoder;
    readonly MemoryStream audio=new();
    volatile string partial="";
    int bytes;
    bool cancelled;
    internal string Partial => partial;
    public bool Holding { get; private set; }=true;
    public bool Ready { get; private set; }
    public CancellationToken Token => lifetime.Token;

    public Task Start()
    {
        if (!config.CloudStt && !StreamingAsr.Installed)
            throw new VoiceUnavailable("请安装离线语音组件，或在 Lite 设置中配置接口听写。");
        capture.Start(data =>
        {
            bytes+=data.Length;
            if (bytes>Microphone.SampleRate*2*31) { Array.Clear(data); return; }
            if (config.CloudStt)
            {
                audio.Write(data);
                Array.Clear(data);
            }
            else if (!chunks.Writer.TryWrite(data)) Array.Clear(data);
        });
        if (!config.CloudStt)
            decoder=capture.Engine?.Decode(chunks.Reader,text=>partial=text,Token)
                ?? StreamingAsr.Run(chunks.Reader,text=>partial=text,Token);
        Ready=true;
        return Task.CompletedTask;
    }

    public bool PingDue(long elapsedMs) => decoder?.IsFaulted==true;
    public Task Ping(long elapsedMs) => decoder ?? Task.CompletedTask;

    public async Task<string> Stop()
    {
        if (!Holding || !Ready) throw new VoiceUnavailable("本机麦未在录音。");
        Holding=false;
        capture.End(true);
        chunks.Writer.TryComplete();
        if (bytes==0) throw new VoiceUnavailable("未收到本机录音，请检查麦克风。");
        if (decoder!=null) return await decoder.WaitAsync(Token);
        if (!config.CloudStt) throw new VoiceUnavailable("未启用接口听写。");
        var clip=audio.ToArray();
        try
        {
            Token.ThrowIfCancellationRequested();
            return upload==null ? await LiteVoice.Transcribe(config,clip,Token) : await upload(config,clip,Token);
        }
        finally { Array.Clear(clip); }
    }

    public async Task Cancel()
    {
        if (cancelled) return;
        cancelled=true;
        if (Holding) capture.End(false);
        Holding=false;
        lifetime.Cancel();
        chunks.Writer.TryComplete();
        Array.Clear(audio.GetBuffer());
        audio.Dispose();
        if (decoder!=null)
        {
            try { await decoder.ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or VoiceUnavailable or InvalidOperationException) { }
        }
        while (chunks.Reader.TryRead(out var data)) Array.Clear(data);
        partial="";
        lifetime.Dispose();
    }
}
