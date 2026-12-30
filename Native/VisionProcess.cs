using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Zhaoyue;

// Kill the local inference process even on abrupt client exit.
internal static class VisionProcess
{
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
}
