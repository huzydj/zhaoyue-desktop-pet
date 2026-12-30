using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Zhaoyue;

sealed partial class Desktop
{
    CancellationTokenSource? talkAssist;
    bool assistReady, assistSeen;

    void SyncTalkAssist()
    {
        talkAssist?.Cancel();
        talkAssist = null;
        assistReady = assistSeen = false;
        if (quitting || !talkInput.CanAssist) return;
        talkAssist = new CancellationTokenSource();
        _ = WatchTalkAssist(talkAssist, talkVersion);
    }

    // All continuations run on the UI dispatcher. A new session, pause or
    // settings change invalidates any pending reply before it can start speech.
    async Task WatchTalkAssist(CancellationTokenSource owner, int version)
    {
        using var lifetime = owner;
        var token = lifetime.Token;
        var one = new byte[1];
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream($"Zhaoyue.Talk.{Environment.ProcessId}",
                        PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(token);
                    if (version != talkVersion || !TalkAssistPeer.Matches(pipe)) continue;
                    assistReady = true;
                    TalkStatus(talkStage);
                    bool first = true;
                    while (version == talkVersion && !token.IsCancellationRequested)
                    {
                        byte request = talkInput.AssistRequest;
                        if (request != 0)
                        {
                            long start = Environment.TickCount64;
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                            timeout.CancelAfter(600);
                            one[0] = request;
                            await pipe.WriteAsync(one.AsMemory(), timeout.Token);
                            if (await pipe.ReadAsync(one.AsMemory(), timeout.Token) != 1 ||
                                (one[0] & ~request) != 0 || Environment.TickCount64 - start > 600) break;
                            if (version != talkVersion || token.IsCancellationRequested) return;
                            talkInput.AssistSample(request, one[0], first);
                            first = false;
                            if (one[0] != 0 && !assistSeen)
                            {
                                assistSeen = true;
                                TalkStatus(talkStage);
                            }
                            PollTalk();
                        }
                        await Task.Delay(24, token);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
                finally
                {
                    if (version == talkVersion && assistReady)
                    {
                        assistReady = false;
                        if (talk is { Holding: true } turn && talkInput.Assisted(turn.Trigger))
                        {
                            CancelTalk();
                            ShowPetCaption("按键助手已断开，这次录音已取消。");
                        }
                        talkInput.DisconnectAssist();
                        TalkStatus(talkStage);
                    }
                }
                await Task.Delay(200, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { if (talkAssist == owner) talkAssist = null; }
    }
}

internal static class TalkAssistPeer
{
    internal static bool Matches(NamedPipeServerStream pipe, string fileName = "Zhaoyue.TalkAssist.exe", int expectedPid = 0, string directory = "talk-dist")
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || (expectedPid != 0 && pid != expectedPid)) return false;
        using var handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle.IsInvalid) return false;
        int size = 1024;
        var path = new StringBuilder(size);
        return QueryFullProcessImageName(handle, 0, path, ref size) &&
            string.Equals(path.ToString(), Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", directory, fileName)), StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32")] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags, StringBuilder path, ref int size);
}
