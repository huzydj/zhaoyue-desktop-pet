using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

sealed class StreamUnsupported() : Exception("服务端暂不支持流式朗读。");

static class ReplyStream
{
    internal static async Task Read(HttpClient client, Guid id, bool audio, Action<Snapshot>? update,
        Func<byte[], CancellationToken, Task>? play, CancellationToken token)
    {
        string path = $"/v1/requests/{id:D}/voice/stream" + (audio ? "" : "?audio=0");
        using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new StreamUnsupported();
        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadFromJsonAsync<VoiceProblem>(token);
            if (problem?.Code == "stream_unsupported") throw new StreamUnsupported();
            throw new VoiceUnavailable(problem?.Error ?? $"语音接口返回 HTTP {(int)response.StatusCode}。");
        }
        if (response.Content.Headers.ContentType?.MediaType != "application/x-ndjson")
            throw new InvalidDataException("语音流格式不符。");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
        int received = 0;
        while (await reader.ReadLineAsync(token) is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.Length == 0) continue;
            if (line.Length > 512 * 1024) throw new InvalidDataException("语音流分块过大。");
            using var item = JsonDocument.Parse(line);
            var record = item.RootElement;
            string? Field(string key) => record.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            switch (Field("type"))
            {
                case "status":
                    if (Field("status") is "waiting" or "queued" or "tool")
                        update?.Invoke(new(Field("status")!, Tool: Field("tool")));
                    break;
                case "text":
                    string text = Field("text") ?? "";
                    var expression = record.TryGetProperty("final", out var final) && final.ValueKind == JsonValueKind.True &&
                        record.TryGetProperty("expression", out var face) && face.ValueKind == JsonValueKind.Object
                            ? face.Clone() : (JsonElement?)null;
                    update?.Invoke(text.Length == 0 ? new("waiting") : new("streaming", Answer: text, Expression: expression));
                    break;
                case "audio":
                    if (!audio || play is null || !record.TryGetProperty("pcm", out var data)
                        || !data.TryGetBytesFromBase64(out var bytes) || bytes.Length == 0 || bytes.Length % 2 != 0)
                        throw new InvalidDataException("语音流中的采样数据无效。");
                    received = checked(received + bytes.Length);
                    if (received > 48_000 * 180) throw new InvalidDataException("语音流超出时长限制。");
                    await play(bytes, token);
                    break;
                case "done": return;
                case "error":
                    if (Field("code") == "stream_unsupported" && received == 0) throw new StreamUnsupported();
                    throw new VoiceUnavailable(Field("error") ?? "流式回复中断。");
            }
        }
        throw new EndOfStreamException("流式回复中断。");
    }
}

// Measure the PCM samples without changing them. The envelope advances on the
// playback clock, including gaps while the next network packet is outstanding.
internal sealed class SpeechMeter
{
    internal readonly record struct Block(IntPtr Header, long EndSample, double Level);
    double current;

    internal static double Measure(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        if (samples.IsEmpty) return 0;
        long sum = 0;
        foreach (int sample in samples) sum += (long)sample * sample;
        double rms = Math.Sqrt((double)sum / samples.Length);
        // Map roughly -45 to -13 dBFS onto 0..1. Ignore the low noise floor.
        return rms <= 175 ? 0 : Math.Min(1, Math.Log10(rms / 175) / 1.6);
    }

    internal double At(Queue<Block> pending, long playedSamples)
    {
        double target = 0;
        foreach (var block in pending)
        {
            if (block.EndSample <= playedSamples) continue;
            target = block.Level;
            break;
        }
        // 20 ms UI ticks. A short attack catches consonants, a slower release
        // prevents a wide-open mouth from snapping shut on a single quiet tick.
        current += (target - current) * (target > current ? .82 : .55);
        if (current < .02) current = 0;
        return current;
    }
}

// waveOut keeps each WAVEHDR and its samples until WHDR_DONE. Keep at most
// 200 ms queued, so playback can begin on the first packet and stop immediately.
sealed class PcmOutput : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Align, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public IntPtr Data;
        public uint Length, Recorded;
        public UIntPtr User;
        public uint Flags, Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }

    static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();
    static readonly int FlagsOffset = Marshal.OffsetOf<Header>(nameof(Header.Flags)).ToInt32();
    [StructLayout(LayoutKind.Sequential, Size = 12)]
    struct WaveTime { public uint Type, Value; } // MMTIME with its 8-byte union

    readonly Queue<SpeechMeter.Block> playing = new();
    readonly SpeechMeter meter = new();
    readonly int blockBytes;
    readonly uint rate;
    long submitted;
    IntPtr device;

    internal PcmOutput(double speed)
    {
        rate = (uint)Math.Round(24000 * speed);
        blockBytes = (int)(rate / 25) * 2; // 40 ms at the selected speed
        var fmt = new Format { Tag = 1, Channels = 1, Rate = rate, BytesPerSecond = rate * 2, Align = 2, Bits = 16 };
        Check(waveOutOpen(out device, uint.MaxValue, ref fmt, IntPtr.Zero, IntPtr.Zero, 0));
    }

    internal async Task Write(byte[] pcm, CancellationToken token)
    {
        for (int offset = 0; offset < pcm.Length;)
        {
            await WaitForSpace(5, token);
            int count = Math.Min(blockBytes, pcm.Length - offset);
            QueueBlock(pcm, offset, count);
            offset += count;
        }
    }

    internal Task Drain(CancellationToken token) => WaitForSpace(1, token);

    internal double SpeechLevel()
    {
        if (device == IntPtr.Zero) return -1;
        const uint timeMs = 1, timeSamples = 2, timeBytes = 4;
        var position = new WaveTime { Type = timeSamples };
        long played = 0;
        if (waveOutGetPosition(device, ref position, (uint)Marshal.SizeOf<WaveTime>()) == 0)
            played = position.Type switch
            {
                timeSamples => position.Value,
                timeBytes => position.Value / 2,
                timeMs => (long)position.Value * rate / 1000,
                _ => 0
            };
        // Some drivers give only a coarse position. Headers can complete
        // between packets even when no Write/Drain call is polling the queue.
        foreach (var block in playing)
        {
            if (!Done(block.Header)) break;
            played = Math.Max(played, block.EndSample);
        }
        return meter.At(playing, played);
    }

    static bool Done(IntPtr header) => (Marshal.ReadInt32(header, FlagsOffset) & 1) != 0;

    async Task WaitForSpace(int limit, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(device == IntPtr.Zero, this);
            while (playing.TryPeek(out var first) && Done(first.Header))
                ReleaseFirst();
            if (playing.Count < limit) return;
            await Task.Delay(7, token);
        }
    }

    void QueueBlock(byte[] pcm, int offset, int count)
    {
        IntPtr data = Marshal.AllocHGlobal(count);
        IntPtr header = IntPtr.Zero;
        bool prepared = false;
        try
        {
            header = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.Copy(pcm, offset, data, count);
            Marshal.StructureToPtr(new Header { Data = data, Length = (uint)count }, header, false);
            Check(waveOutPrepareHeader(device, header, HeaderSize));
            prepared = true;
            Check(waveOutWrite(device, header, HeaderSize));
        }
        catch
        {
            if (prepared) waveOutUnprepareHeader(device, header, HeaderSize);
            Marshal.FreeHGlobal(header);
            Marshal.FreeHGlobal(data);
            throw;
        }
        submitted += count / 2;
        playing.Enqueue(new(header, submitted, SpeechMeter.Measure(pcm.AsSpan(offset, count))));
    }

    void ReleaseFirst()
    {
        IntPtr head = playing.Peek().Header;
        Check(waveOutUnprepareHeader(device, head, HeaderSize));
        playing.Dequeue();
        Marshal.FreeHGlobal(Marshal.ReadIntPtr(head));
        Marshal.FreeHGlobal(head);
    }

    public void Dispose()
    {
        if (device == IntPtr.Zero) return;
        waveOutReset(device);
        while (playing.Count > 0) ReleaseFirst();
        waveOutClose(device);
        device = IntPtr.Zero;
    }

    static void Check(uint result)
    {
        if (result != 0) throw new Win32Exception((int)result, $"Windows 音频输出失败（{result}）。");
    }

    [DllImport("winmm")] static extern uint waveOutOpen(out IntPtr device, uint deviceId, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm")] static extern uint waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveOutWrite(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveOutGetPosition(IntPtr device, ref WaveTime time, uint size);
    [DllImport("winmm")] static extern uint waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveOutReset(IntPtr device);
    [DllImport("winmm")] static extern uint waveOutClose(IntPtr device);
}
