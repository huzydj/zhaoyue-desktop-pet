using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;
using System.Diagnostics;

namespace Zhaoyue;

internal static class StreamingChecks
{
    internal static async Task Run(string wav)
    {
        var bytes=File.ReadAllBytes(wav);
        int start=bytes.AsSpan().IndexOf("data"u8)+8;
        if (start<12 || BitConverter.ToInt32(bytes,24)!=16000 || BitConverter.ToInt16(bytes,22)!=1 ||
            BitConverter.ToInt16(bytes,34)!=16) throw new Exception("Expected 16k mono PCM16 wav");
        var queue=Channel.CreateUnbounded<byte[]>();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var partial=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock=Stopwatch.StartNew();
        int count=0;
        using var session=new StreamingAsr.Session();
        var decode=session.Decode(queue.Reader,text => { partial.TrySetResult(text); count++; },deadline.Token);
        for (int i=start; i<bytes.Length;i+=1280) queue.Writer.TryWrite(bytes[i..Math.Min(i+1280,bytes.Length)]);
        if (await Task.WhenAny(partial.Task,decode,Task.Delay(15000))!=partial.Task)
        {
            if (decode.IsCompleted) await decode;
            throw new Exception("No partial before key release");
        }
        Console.WriteLine($"Partial before release: {(await partial.Task).Length} chars at {clock.ElapsedMilliseconds}ms (unpaced input)");
        queue.Writer.Complete();
        var result=await decode;
        if(result.Length<2) throw new Exception("no final");
        if (await Dictation.Transcribe(bytes[start..],deadline.Token)!=result)
            throw new Exception("ordinary chat and streaming results differ");
        var silence=Channel.CreateUnbounded<byte[]>();
        silence.Writer.TryWrite(new byte[32000]);
        silence.Writer.Complete();
        if ((await session.Decode(silence.Reader,null,deadline.Token)).Length!=0)
            throw new Exception("transcript leaked across utterances");
        Console.WriteLine($"PASS streaming ASR, {count} partials, {clock.ElapsedMilliseconds} ms total, {result}");
    }
}
