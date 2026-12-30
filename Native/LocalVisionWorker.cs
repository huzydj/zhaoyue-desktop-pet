using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Zhaoyue;

// A single request/response pipe per worker. No screenshots, titles, prompts or
// model output are written to disk. Python and its inference server share a job.
internal sealed class LocalVisionWorker(string? directory = null) : ILocalVisionWorker
{
    static readonly Encoding Utf8 = new UTF8Encoding(false);
    readonly object gate = new();
    readonly object pipe = new();
    Process? process;
    Process? server;
    SafeFileHandle? job;
    bool disposed;
    int sequence;

    internal int? ServerId { get { lock (gate) return server?.Id; } }

    public bool IsAlive
    {
        get
        {
            lock (gate) return process is { HasExited: false } && server is { HasExited: false };
        }
    }

    public void Load()
    {
        lock (pipe)
        {
            int id = ++sequence;
            using var response = Exchange(JsonSerializer.Serialize(new { id, op = "load" }));
            var root = response.RootElement;
            if (root.GetProperty("id").GetInt32() != id || root.GetProperty("ready").ValueKind != JsonValueKind.True)
                throw new InvalidDataException("本地视觉未确认加载完成。");
            TrackServer(root.GetProperty("pid").GetInt32());
        }
    }

    public string Classify(byte[] jpeg) => Request(jpeg, false).Event;
    public LocalObservation Observe(byte[] jpeg) => Request(jpeg, true);

    LocalObservation Request(byte[] jpeg, bool describe)
    {
        lock (pipe)
        {
            int id = ++sequence;
            using var response = Exchange(describe
                ? JsonSerializer.Serialize(new { id, image = jpeg, observe = true })
                : JsonSerializer.Serialize(new { id, image = jpeg }));
            var root = response.RootElement;
            var result = ParseObservation(root, id);
            // A first frame may still start the engine directly. Legacy replies omit pid.
            if (root.TryGetProperty("pid", out var pid)) TrackServer(pid.GetInt32());
            return result;
        }
    }

    // Keep blocking reads off the lifecycle lock so Dispose can interrupt a stalled load.
    JsonDocument Exchange(string command)
    {
        var child = GetProcess();
        child.StandardInput.WriteLine(command);
        return JsonDocument.Parse(child.StandardOutput.ReadLine() ?? throw new EndOfStreamException());
    }

    void TrackServer(int pid)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (pid <= 0 || pid == process!.Id || process.HasExited)
                throw new InvalidDataException("本地视觉进程无效。");
            if (server != null)
            {
                if (server.Id != pid || server.HasExited) throw new IOException("本地推理进程已退出。");
                return;
            }

            // Pin the exact child handle. A recycled PID must never count as a live model.
            var candidate = Process.GetProcessById(pid);
            try
            {
                if (!IsProcessInJob(candidate.SafeHandle, job!, out bool inJob))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!inJob || candidate.HasExited) throw new InvalidDataException("本地推理进程无效。");
                server = candidate;
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }
    }

    internal static string Parse(string line, int id) => ParseObservation(line, id).Event;

    internal static LocalObservation ParseObservation(string line, int id)
    {
        using var document = JsonDocument.Parse(line);
        return ParseObservation(document.RootElement, id);
    }

    static LocalObservation ParseObservation(JsonElement root, int id)
    {
        if (root.GetProperty("id").GetInt32() == id && root.GetProperty("event").GetString() is string value &&
            value is "battle" or "win" or "loss" or "reward" or "menu" or "quiet" or "other")
        {
            bool sensitive = root.TryGetProperty("sensitive", out var flag) && flag.GetBoolean();
            string? privacy = root.TryGetProperty("privacy", out var field)
                ? field.ValueKind == JsonValueKind.String ? field.GetString() : null
                : "safe";
            if (privacy is not ("safe" or "skip" or "block"))
                throw new InvalidDataException("本地视觉未返回有效的隐私判断。");
            if (privacy != "safe" || sensitive)
                return new("other", "", true, privacy == "skip" ? "skip" : "block");
            var text = root.TryGetProperty("fact", out var fact) ? fact.GetString() ?? "" : "";
            return new(value, text);
        }
        throw new InvalidDataException("本地视觉未返回对应画面的事件。");
    }

    Process GetProcess()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process != null) return process;
        }

        string root = directory ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "LocalVision"));
        string script = Path.Combine(root, "vision-worker.py");
        if (!File.Exists(script)) throw new FileNotFoundException("本地视觉脚本不存在。");
        // Exclude Windows' Store alias. A missing runtime must not open a foreground window.
        string python = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(path => path.Trim('"')).Where(path => Path.IsPathFullyQualified(path)
                && !path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.Combine(path, "python.exe")).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("找不到 Python。");
        var start = new ProcessStartInfo(python)
        {
            WorkingDirectory = root,
            ArgumentList = { "-u", "-X", "utf8", script, "--mode", "vision" },
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        };
        var (child, handle) = StartInJob(start);
        lock (gate)
        {
            if (disposed)
            {
                handle.Dispose();
                child.Dispose();
                throw new ObjectDisposedException(nameof(LocalVisionWorker));
            }
            job = handle;
            return process = child;
        }
    }

    internal static (Process Process, SafeFileHandle Job) StartInJob(ProcessStartInfo start)
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        Process? child = null;
        try
        {
            var limits = new JobLimits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (handle.IsInvalid || !SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf<JobLimits>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            child = Process.Start(start) ?? throw new InvalidOperationException("启动本地视觉失败。");
            if (!AssignProcessToJobObject(handle, child.SafeHandle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            child.BeginErrorReadLine(); // Drain diagnostics without copying them into user logs.
            return (child, handle);
        }
        catch
        {
            handle.Dispose();
            if (child != null)
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or AggregateException) { }
                child.Dispose();
            }
            throw;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            job?.Dispose();
            server?.Dispose();
            process?.Dispose();
            server = null;
            process = null;
            job = null;
        }
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, including BASIC_LIMIT_INFORMATION and IO_COUNTERS.
    [StructLayout(LayoutKind.Sequential)]
    struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits info, int length);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool result);
}
