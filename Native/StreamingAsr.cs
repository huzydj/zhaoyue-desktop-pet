using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Zhaoyue;

// sherpa-onnx v2.0.3, win-x64 shared MD, include/sherpa-onnx/c-api/c-api.h.
// Recognition and disposal are serialized by the single channel reader.
internal sealed class StreamingAsr : IDisposable
{
    const string Api = "sherpa-onnx-c-api.dll";
    static readonly string Folder = PetPaths.Folder("voice");
    static readonly (string File,string Hash)[] Parts =
    [
        (Api,"033EAEC2D65ECA6EE15E3D5E40FE7D1B0FB8952EA428FF95231A095F35F6EAC4"),
        ("onnxruntime.dll","422D776AB0E3218260F7F628FCB84606AAA5C21116F720C8619A6DA5E0B2E0F9"),
        ("model.int8.onnx","68C9C943840F7D9CF3E8A4970BA50F404FEB5277F611FA82B7E72267786FA84A"),
        ("tokens.txt","6FED8C6C248516F38E7FAA19404B57413E8CE259F1CBC1FA4AEBC86EAC32FDFD")
    ];
    internal static bool Installed => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        Array.TrueForAll(Parts,p => File.Exists(Path.Combine(Folder,p.File)));

    static StreamingAsr()
    {
        NativeLibrary.SetDllImportResolver(typeof(StreamingAsr).Assembly,(name,assembly,_) =>
            name == Api ? NativeLibrary.Load(Path.Combine(Folder,Api),assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32) : IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Model
    {
        public IntPtr Encoder,Decoder,Joiner,ParaEncoder,ParaDecoder,Zip,Tokens;
        public int Threads;
        public IntPtr Provider;
        public int Debug;
        public IntPtr Type,Unit,Bpe,TokensBuffer;
        public int BufferSize;
        public IntPtr Nemo,Tone;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Config
    {
        public int Rate,Dimension;
        public Model Model;
        public IntPtr Method;
        public int Paths,Endpoint;
        public float Silence1,Silence2,Length;
        public IntPtr Hotwords;
        public float Score;
        public IntPtr Graph;
        public int Active;
        public IntPtr Rules,Archives;
        public float BlankPenalty;
        public IntPtr Words;
        public int WordSize;
        public IntPtr Dict,Lexicon,Homophones;
    }

    IntPtr recognizer,stream;
    static VoiceUnavailable Missing() => new("本机流式识别组件缺失或与版本不符，请重新安装离线语音包。");
    StreamingAsr()
    {
        if (!Installed) throw Missing();
        foreach (var part in Parts)
        {
            using var file = File.OpenRead(Path.Combine(Folder,part.File));
            if (Convert.ToHexString(SHA256.HashData(file)) != part.Hash) throw Missing();
        }
        var config = new Config { Rate = 16000, Dimension = 80, Model = new Model { Threads = 2 } };
        try
        {
            config.Model.Zip = Marshal.StringToCoTaskMemUTF8(Path.Combine(Folder,"model.int8.onnx"));
            config.Model.Tokens = Marshal.StringToCoTaskMemUTF8(Path.Combine(Folder,"tokens.txt"));
            config.Model.Provider = Marshal.StringToCoTaskMemUTF8("cpu");
            config.Method = Marshal.StringToCoTaskMemUTF8("greedy_search");
            recognizer = SherpaOnnxCreateOnlineRecognizer(ref config);
            if (recognizer == IntPtr.Zero) throw Missing();
        }
        finally
        {
            Marshal.FreeCoTaskMem(config.Model.Zip);
            Marshal.FreeCoTaskMem(config.Model.Tokens);
            Marshal.FreeCoTaskMem(config.Model.Provider);
            Marshal.FreeCoTaskMem(config.Method);
        }
    }

    // UI owns the session. Preload once per share, serialize native access even
    // when a cancelled turn is still unwinding. Each utterance gets a new stream.
    internal sealed class Session : IDisposable
    {
        readonly Task<StreamingAsr> engine=Task.Run(() => new StreamingAsr());
        Task tail=Task.CompletedTask;
        bool disposed;

        internal Task<string> Decode(ChannelReader<byte[]> input,Action<string>? partial,CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var prior=tail;
            var job=Task.Run(async () =>
            {
                await prior;
                token.ThrowIfCancellationRequested();
                try { return await (await engine).Read(input,partial,token); }
                catch (DllNotFoundException)
                {
                    throw new VoiceUnavailable("无法加载语音组件，请检查 Microsoft Visual C++ x64 运行库和离线语音包。");
                }
                catch (Exception e) when (e is BadImageFormatException or EntryPointNotFoundException
                    or UnauthorizedAccessException or IOException) { throw Missing(); }
            });
            tail=job.ContinueWith(t=>{ _=t.Exception; },TaskScheduler.Default);
            return job;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            var prior=tail;
            _=Task.Run(async () =>
            {
                await prior;
                await ((Task)engine).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (engine.IsCompletedSuccessfully) engine.Result.Dispose();
            });
        }
    }

    internal static async Task<string> Run(ChannelReader<byte[]> input,Action<string>? partial,CancellationToken token)
    {
        using var once=new Session();
        return await once.Decode(input,partial,token).ConfigureAwait(false);
    }

    async Task<string> Read(ChannelReader<byte[]> input,Action<string>? partial,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stream=SherpaOnnxCreateOnlineStream(recognizer);
        if (stream==IntPtr.Zero) throw Missing();
        try
        {
            string last = "";
            await foreach (byte[] block in input.ReadAllAsync(token))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    var samples = new float[block.Length/2];
                    for(int i=0;i<samples.Length;i++) samples[i] = BitConverter.ToInt16(block,2*i)/32768f;
                    var text = Feed(samples,false,token);
                    if (text.Length > 0 && last != text) partial?.Invoke(last = text);
                }
                finally { Array.Clear(block); }
            }
            token.ThrowIfCancellationRequested();
            return Feed(new float[9600],true,token);
        }
        finally
        {
            SherpaOnnxDestroyOnlineStream(stream);
            stream=IntPtr.Zero;
        }
    }

    string Feed(float[] samples,bool end,CancellationToken token)
    {
        SherpaOnnxOnlineStreamAcceptWaveform(stream,16000,samples,samples.Length);
        if (end) SherpaOnnxOnlineStreamInputFinished(stream);
        bool changed = end;
        while (SherpaOnnxIsOnlineStreamReady(recognizer,stream)!=0)
        {
            token.ThrowIfCancellationRequested();
            SherpaOnnxDecodeOnlineStream(recognizer,stream);
            changed = true;
        }
        if (!changed) return "";
        IntPtr result=SherpaOnnxGetOnlineStreamResult(recognizer,stream);
        if (result == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(result))?.Trim() ?? ""; }
        finally { SherpaOnnxDestroyOnlineRecognizerResult(result); }
    }

    public void Dispose()
    {
        if (stream!=IntPtr.Zero) SherpaOnnxDestroyOnlineStream(stream);
        if (recognizer!=IntPtr.Zero) SherpaOnnxDestroyOnlineRecognizer(recognizer);
        recognizer = stream = IntPtr.Zero;
    }

    [DllImport(Api)] static extern IntPtr SherpaOnnxCreateOnlineRecognizer(ref Config config);
    [DllImport(Api)] static extern IntPtr SherpaOnnxCreateOnlineStream(IntPtr recognizer);
    [DllImport(Api)] static extern void SherpaOnnxOnlineStreamAcceptWaveform(IntPtr stream,int rate,float[] samples,int n);
    [DllImport(Api)] static extern void SherpaOnnxOnlineStreamInputFinished(IntPtr stream);
    [DllImport(Api)] static extern int SherpaOnnxIsOnlineStreamReady(IntPtr recognizer, IntPtr stream);
    [DllImport(Api)] static extern void SherpaOnnxDecodeOnlineStream(IntPtr recognizer, IntPtr stream);
    [DllImport(Api)] static extern IntPtr SherpaOnnxGetOnlineStreamResult(IntPtr recognizer, IntPtr stream);
    [DllImport(Api)] static extern void SherpaOnnxDestroyOnlineRecognizerResult(IntPtr result);
    [DllImport(Api)] static extern void SherpaOnnxDestroyOnlineStream(IntPtr stream);
    [DllImport(Api)] static extern void SherpaOnnxDestroyOnlineRecognizer(IntPtr recognizer);
}
