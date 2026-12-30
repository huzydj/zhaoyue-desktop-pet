using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Microsoft.Win32;

namespace Zhaoyue;

sealed class ReplyVoice : IDisposable
{
    const int Async = 1;
    const int Purge = 2;
    const int PlainText = 16;
    dynamic? speaker;

    internal void Speak(string text, int rate)
    {
        speaker ??= CreateSpeaker();
        speaker.Rate = rate;
        speaker.Speak(text, Async | Purge | PlainText);
    }

    internal bool Done => speaker is null || speaker.WaitUntilDone(0);

    static object CreateSpeaker()
    {
        const string catalog = @"SOFTWARE\Microsoft\Speech\Voices\Tokens";
        using var voices = Registry.LocalMachine.OpenSubKey(catalog);
        string? mandarin = voices?.GetSubKeyNames().FirstOrDefault(id =>
        {
            using var properties = voices.OpenSubKey(id + @"\Attributes");
            return properties?.GetValue("Language") is string languages &&
                languages.Split(';').Any(language => language.Trim().TrimStart('0') == "804");
        });
        if (mandarin is null) throw new InvalidOperationException("Windows 没有安装普通话朗读语音。");
        var tokenType = Type.GetTypeFromProgID("SAPI.SpObjectToken", throwOnError: true)!;
        var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: true)!;
        dynamic token = Activator.CreateInstance(tokenType)!;
        try
        {
            token.SetId($@"HKEY_LOCAL_MACHINE\{catalog}\{mandarin}");
            dynamic candidate = Activator.CreateInstance(voiceType)!;
            try
            {
                candidate.Voice = token;
                return candidate;
            }
            catch
            {
                Marshal.ReleaseComObject(candidate);
                throw;
            }
        }
        finally { Marshal.ReleaseComObject(token); }
    }

    internal void Stop()
    {
        if (speaker is null) return;
        try { speaker.Speak("", Async | Purge | PlainText); }
        catch (COMException) { }
    }

    public void Dispose()
    {
        Stop();
        if (speaker is not null) Marshal.ReleaseComObject(speaker);
        speaker = null;
    }
}

sealed class ReplyAudio : IDisposable
{
    MediaPlayer? player;
    string? path;
    Action<bool>? speaking;
    TaskCompletionSource<bool>? finished;

    internal Task<bool> Play(VoiceClip clip, double speed, Action<bool> setSpeaking)
    {
        Stop();
        string directory = Path.Combine(Backend.DirectoryPath, "voice-work");
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, $"reply-{Guid.NewGuid():N}{clip.Extension}");
        try
        {
            File.WriteAllBytes(path, clip.Bytes);
            var current = new MediaPlayer();
            player = current;
            var completion = finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
            current.MediaOpened += (_, _) =>
            {
                if (player != current) return;
                speaking = setSpeaking;
                setSpeaking(true);
            };
            current.MediaEnded += (_, _) => { if (player == current) Stop(completed: true); };
            current.MediaFailed += (_, _) => { if (player == current) Stop(); };
            current.Open(new Uri(path));
            current.SpeedRatio = speed;
            current.Play();
            return completion.Task;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    internal void Stop(bool completed = false)
    {
        var current = player;
        player = null;
        var notify = speaking;
        speaking = null;
        notify?.Invoke(false);
        current?.Close();
        finished?.TrySetResult(completed);
        finished = null;
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        path = null;
    }

    public void Dispose() => Stop();
}

static class Dictation
{
    static readonly string DirectoryPath = PetPaths.Folder("voice");
    static readonly string Executable = Path.Combine(DirectoryPath, "sherpa-onnx.exe");
    static readonly string Model = Path.Combine(DirectoryPath, "model.int8.onnx");
    static readonly string Tokens = Path.Combine(DirectoryPath, "tokens.txt");
    internal static bool Installed => StreamingAsr.Installed || (File.Exists(Executable) && File.Exists(Model) && File.Exists(Tokens));

    internal static async Task<string> Transcribe(byte[] samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        if (StreamingAsr.Installed)
        {
            var queue=System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
            for (int i=0;i<samples.Length;i+=1280)
                queue.Writer.TryWrite(samples[i..Math.Min(i+1280,samples.Length)]);
            queue.Writer.Complete();
            return await StreamingAsr.Run(queue.Reader,null,deadline.Token);
        }
        // Legacy installs with the CLI only.
        string work = Path.Combine(Backend.DirectoryPath, "voice-work");
        Directory.CreateDirectory(work);
        string wav = Path.Combine(work, $"dictation-{Guid.NewGuid():N}.wav");
        try
        {
            File.WriteAllBytes(wav, ToWave(samples));
            var start = new ProcessStartInfo(Executable)
            {
                WorkingDirectory = DirectoryPath,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add("--zipformer2-ctc-model=model.int8.onnx");
            start.ArgumentList.Add("--tokens=tokens.txt");
            start.ArgumentList.Add("--enable-endpoint=false");
            start.ArgumentList.Add("--num-threads=2");
            start.ArgumentList.Add(wav);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动语音识别。");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                if (token.IsCancellationRequested) throw;
                throw new InvalidOperationException("语音识别超时，请再试一次。");
            }
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("离线识别启动失败，请检查 voice 目录。");
            return ReadTranscript(stdout.Result) ?? ReadTranscript(stderr.Result)
                ?? throw new InvalidOperationException("离线识别没有返回结果。");
        }
        finally { File.Delete(wav); }
    }

    static string? ReadTranscript(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            string value = line.Trim();
            if (!value.StartsWith('{')) continue;
            using var json = JsonDocument.Parse(value);
            if (json.RootElement.TryGetProperty("text", out var text)) return text.GetString()?.Trim();
        }
        return null;
    }

    internal static byte[] ToWave(byte[] samples)
    {
        using var stream = new MemoryStream(44 + samples.Length);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Microphone.SampleRate);
        writer.Write(Microphone.SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length);
        writer.Write(samples);
        return stream.ToArray();
    }
}

sealed partial class Microphone : IDisposable
{
    internal const int SampleRate = 16000;
    internal const int MaxSeconds = 30;
    readonly byte[] buffer = new byte[SampleRate * 2 * MaxSeconds];
    GCHandle pinned;
    IntPtr device;
    IntPtr header;
    bool prepared;
    static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();

    internal Microphone(int deviceIndex=-1)
    {
        var format = new WaveFormat
        {
            FormatTag = 1, Channels = 1, SampleRate = SampleRate,
            BytesPerSecond = SampleRate * 2, BlockAlign = 2, BitsPerSample = 16
        };
        try
        {
            Check(waveInOpen(out device, unchecked((uint)deviceIndex), ref format, IntPtr.Zero, IntPtr.Zero, 0));
            pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            header = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.StructureToPtr(new WaveHeader
            {
                Data = pinned.AddrOfPinnedObject(), BufferLength = (uint)buffer.Length
            }, header, false);
            Check(waveInPrepareHeader(device, header, HeaderSize));
            prepared = true;
            Check(waveInAddBuffer(device, header, HeaderSize));
            Check(waveInStart(device));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal byte[] Finish()
    {
        Check(waveInReset(device));
        int count = Math.Min((int)Marshal.PtrToStructure<WaveHeader>(header).BytesRecorded, buffer.Length);
        return buffer[..(count & ~1)];
    }

    public void Dispose()
    {
        if (device != IntPtr.Zero)
        {
            waveInReset(device);
            if (prepared) waveInUnprepareHeader(device, header, HeaderSize);
            waveInClose(device);
            device = IntPtr.Zero;
        }
        if (header != IntPtr.Zero) Marshal.FreeHGlobal(header);
        header = IntPtr.Zero;
        if (pinned.IsAllocated) pinned.Free();
        Array.Clear(buffer);
    }

    static void Check(uint result)
    {
        if (result != 0) throw new Win32Exception((int)result, "无法录音，请检查 Windows 的默认麦克风和麦克风访问权限。");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SampleRate, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength, BytesRecorded;
        public UIntPtr User;
        public uint Flags, Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }

    [DllImport("winmm")] static extern uint waveInOpen(out IntPtr device, uint deviceId, ref WaveFormat format,
        IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm")] static extern uint waveInPrepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveInUnprepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveInAddBuffer(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm")] static extern uint waveInStart(IntPtr device);
    [DllImport("winmm")] static extern uint waveInReset(IntPtr device);
    [DllImport("winmm")] static extern uint waveInClose(IntPtr device);
}
