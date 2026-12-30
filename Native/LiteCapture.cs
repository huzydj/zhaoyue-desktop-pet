using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Zhaoyue;

internal interface IPcmSource : IDisposable
{
    void Drain(bool finish);
}

// Keep the WinMM queue on the WPF dispatcher. A completed buffer is copied
// before it is reused. Reset returns even the last partial block on release.
sealed partial class Microphone
{
    internal sealed class Pump : IPcmSource
    {
        const int Bytes = SampleRate * 2 * 40 / 1000;
        readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(25) };
        readonly List<(IntPtr Header,IntPtr Data)> blocks = new();
        readonly Action<byte[]> receive;
        IntPtr handle;
        int next;

        internal Pump(Action<byte[]> receive, Action<string> failed, int device)
        {
            this.receive = receive;
            var format = new WaveFormat { FormatTag=1, Channels=1, SampleRate=SampleRate,
                BytesPerSecond=SampleRate*2, BlockAlign=2, BitsPerSample=16 };
            try
            {
                Check(waveInOpen(out handle,unchecked((uint)device),ref format,IntPtr.Zero,IntPtr.Zero,0));
                for(int i=0;i<8;i++)
                {
                    var h=Marshal.AllocHGlobal((int)HeaderSize);
                    var data=Marshal.AllocHGlobal(Bytes);
                    blocks.Add((h,data));
                    Marshal.StructureToPtr(new WaveHeader { Data=data,BufferLength=Bytes },h,false);
                    Check(waveInPrepareHeader(handle,h,HeaderSize));
                    Check(waveInAddBuffer(handle,h,HeaderSize));
                }
                Check(waveInStart(handle));
                timer.Tick += (_,_) =>
                {
                    try { Drain(false); }
                    catch (Win32Exception e) { failed(e.Message); }
                };
                timer.Start();
            }
            catch { Dispose(); throw; }
        }

        public void Drain(bool finish)
        {
            if (handle==IntPtr.Zero) return;
            if (finish) Check(waveInReset(handle));
            for(int i=0;i<blocks.Count;i++)
            {
                var block=blocks[next];
                var info=Marshal.PtrToStructure<WaveHeader>(block.Header);
                if ((info.Flags & 1)==0) break;
                int n=(int)Math.Min(info.BytesRecorded,Bytes) & ~1;
                if (n>0)
                {
                    var bytes=new byte[n];
                    Marshal.Copy(block.Data,bytes,0,n);
                    receive(bytes);
                }
                next=(next+1)%blocks.Count;
                Check(waveInAddBuffer(handle,block.Header,HeaderSize));
            }
            if (finish) Check(waveInStart(handle));
        }

        public void Dispose()
        {
            timer.Stop();
            if (handle==IntPtr.Zero) return;
            waveInReset(handle);
            foreach(var block in blocks)
            {
                waveInUnprepareHeader(handle,block.Header,HeaderSize);
                Marshal.FreeHGlobal(block.Data);
                Marshal.FreeHGlobal(block.Header);
            }
            blocks.Clear();
            waveInClose(handle);
            handle=IntPtr.Zero;
        }
    }

    [DllImport("winmm")] static extern uint waveInGetNumDevs();
    [DllImport("winmm",CharSet=CharSet.Unicode)] static extern uint waveInGetDevCapsW(UIntPtr index,IntPtr caps,uint size);
    internal static int SelectDevice(LiteConfig? config)
    {
        if(config==null || config.MicDevice==-1) return -1;
        if (config.MicDevice>=0 && Devices().TryGetValue(config.MicDevice,out var name) && name==config.MicName)
            return config.MicDevice;
        throw new VoiceUnavailable("之前选择的麦克风已改变，请在 Lite 语音设置中重新选择。");
    }

    internal static Dictionary<int,string> Devices()
    {
        var result=new Dictionary<int,string> { [-1]="Windows 默认麦克风" };
        // WAVEINCAPSW.szPname starts after two WORDs and one DWORD.
        var caps=Marshal.AllocHGlobal(80);
        try
        {
            for(uint i=0;i<waveInGetNumDevs();i++)
                if(waveInGetDevCapsW(i,caps,80)==0)
                    result[(int)i]=Marshal.PtrToStringUni(caps+8,32)!.TrimEnd('\0');
        }
        finally { Marshal.FreeHGlobal(caps); }
        return result;
    }
}

internal sealed class LiteCapture
{
    readonly Func<Action<byte[]>,Action<string>,int,IPcmSource> open;
    readonly Queue<byte[]> history=new();
    IPcmSource? source;
    Action<byte[]>? sink;
    object? grant;
    int device=-1;
    long last;
    bool warm;
    internal StreamingAsr.Session? Engine { get; private set; }
    internal bool Warm => warm && source!=null;
    internal string? Error { get; private set; }
    internal event Action<string>? Failed;

    internal LiteCapture(Func<Action<byte[]>,Action<string>,int,IPcmSource>? factory=null) =>
        open=factory ?? ((data,error,id)=>new Microphone.Pump(data,error,id));

    void Receive(byte[] data)
    {
        long now=Environment.TickCount64;
        if (sink!=null) sink(data);
        else if (warm)
        {
            if (now-last>400) Clear();
            while (history.Count>=8) Array.Clear(history.Dequeue());
            history.Enqueue(data);
            last=now;
        }
        else Array.Clear(data);
    }

    void Clear() { while(history.TryDequeue(out var block)) Array.Clear(block); }
    void Close() { source?.Dispose(); source=null; Clear(); }
    void Fault(string message)
    {
        Close();
        Error=message;
        Failed?.Invoke(message);
    }

    internal void Configure(object? session,bool preheat,int index, LiteConfig? settings=null)
    {
        bool offline=session!=null && settings is { CloudStt:false } && StreamingAsr.Installed;
        if (ReferenceEquals(grant,session) && (Engine!=null)==offline && warm==preheat && index==device && (!warm || source!=null || Error!=null)) return;
        if (sink!=null) throw new InvalidOperationException("请先结束录音。");
        Close();
        if (!ReferenceEquals(grant,session) || !offline) { Engine?.Dispose(); Engine=null; }
        if (offline) Engine ??= new();
        grant=session;
        warm=preheat && session!=null;
        device=index;
        Error=null;
        if (warm)
        {
            try
            {
                if(settings!=null) Microphone.SelectDevice(settings);
                source=open(Receive,Fault,device);
            }
            catch (Exception e) when (e is Win32Exception or VoiceUnavailable) { Error=e.Message; }
        }
    }

    internal void Start(Action<byte[]> process)
    {
        if (grant==null || sink!=null) throw new VoiceUnavailable("共享已停止或麦克风正忙。");
        source ??= open(Receive,Fault,device);
        Error=null;
        source.Drain(false);
        sink=process;
        if(Environment.TickCount64-last>400) Clear();
        while(history.TryDequeue(out var block)) process(block);
    }

    internal void End(bool flush)
    {
        if (sink==null) return;
        try { if (flush) source?.Drain(true); }
        catch (Win32Exception e) { Close(); Error=e.Message; throw; }
        finally
        {
            sink=null;
            Clear();
            if (!warm || !flush) Close();
        }
    }

    internal void Reset()
    {
        sink=null;
        Engine?.Dispose();
        Engine=null;
        grant=null;
        warm=false;
        Close();
        Error=null;
    }
}
