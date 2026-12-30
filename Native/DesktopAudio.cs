using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal record ShareHealth(bool? Available, string? Code, string? Reason);
internal record BridgeHealth(int AudioCoordination = 0, bool RoomVoiceEnabled = false, ShareHealth? Companion = null);

// Called on the WPF dispatcher. One lease covers one physical recording or the
// entire speaker queue, including gaps between PCM chunks and the final drain.
internal sealed class DesktopAudio(HttpClient? client, CancellationToken shutdown = default)
{
    sealed record Receipt(bool Ok, bool? Coordinated);
    Lease? active;
    bool roomSeen, warned;
    long roomMicAfter;
    internal Task Released { get; private set; } = Task.CompletedTask;
    internal event Action<string>? Warning;

    internal async Task<BridgeHealth> Health(CancellationToken token)
    {
        if (client == null) return new();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        deadline.CancelAfter(2200);
        try
        {
            using var response = await client.GetAsync("/v1/health", HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return new();
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(64 * 1024, deadline.Token);
            var health = await response.Content.ReadFromJsonAsync<BridgeHealth>(deadline.Token)
                ?? throw new JsonException();
            roomSeen |= health.RoomVoiceEnabled;
            return health;
        }
        catch (Exception error) when (Failure(error) || error is JsonException)
        {
            token.ThrowIfCancellationRequested();
            throw new VoiceUnavailable("无法确认桌宠服务状态，请检查连接后重试。");
        }
    }

    static bool Failure(Exception error) => error is VoiceUnavailable or OperationCanceledException
        or IOException or HttpRequestException or ObjectDisposedException;

    internal async Task<Lease> Acquire(bool capture, bool unattended, Action interrupted, CancellationToken token)
    {
        if (active != null) throw new VoiceUnavailable("桌宠语音正在使用，请稍后再试。");
        var lease = active = new Lease(this, capture, interrupted);
        try
        {
            await lease.Open(unattended, token);
            return lease;
        }
        catch
        {
            lease.End(false);
            throw;
        }
    }

    internal void CancelPlayback()
    {
        if (active is { Capture: false }) active.End(false);
    }

    internal void FinishCapture(bool success)
    {
        if (active is { Capture: true }) active.End(success);
    }

    internal async Task BeforeRoomMic(CancellationToken token)
    {
        await Released.WaitAsync(token);
        // Room-array PTT rejects a start during the 400 ms speaker tail.
        long remaining = roomMicAfter - Environment.TickCount64;
        if (remaining > 0) await Task.Delay((int)remaining, token);
    }

    internal void ConfirmRoom()
    {
        roomSeen = true;
        warned = false;
    }

    async Task<bool> Post(string action, string id, CancellationToken token, int timeout)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/voice/audio/" + action)
        {
            Content = JsonContent.Create(new { id })
        };
        var result = await Backend.ReadVoice(client!, shutdown, request, 4096, token,
            (content, ct) => content.ReadFromJsonAsync<Receipt>(ct), timeout);
        if (result is { Ok: true, Coordinated: bool ok }) return ok;
        throw new VoiceUnavailable("房间语音未确认这次请求。");
    }

    internal sealed class Lease(DesktopAudio owner, bool capture, Action interrupted)
    {
        // Stop with spare time before the room's 2.8 s lease expires. Each
        // deadline starts when the *last acknowledged request was sent*.
        const int RenewalMs = 1000, BudgetMs = 2350, RequestMs = 1250;
        readonly string id = Guid.NewGuid().ToString("N");
        readonly CancellationTokenSource watch = new();
        bool sent, coordinated, ended;
        internal bool Capture => capture;

        internal async Task Open(bool unattended, CancellationToken token)
        {
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, watch.Token);
            var ct = pending.Token;
            await owner.Released.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            var health = await owner.Health(ct);
            ct.ThrowIfCancellationRequested();
            long start = Environment.TickCount64;
            if (health.AudioCoordination >= 1)
            {
                sent = true;
                coordinated = await owner.Post(capture ? "capture" : "play", id, ct, RequestMs);
                ct.ThrowIfCancellationRequested();
                if (Environment.TickCount64 - start >= BudgetMs)
                    throw new VoiceUnavailable("语音协调确认超时，请重试。");
            }
            if (coordinated) owner.ConfirmRoom();
            else if (owner.HasClient && !owner.warned)
            {
                owner.warned = true;
                owner.Warning?.Invoke(owner.roomSeen ? "房间语音协调已断开，暂不自动朗读。" :
                    "房间语音协调不可用，桌宠使用本机语音。");
            }
            if (!coordinated && owner.roomSeen && unattended)
                throw new VoiceUnavailable("房间语音协调不可用，已保留文字回复。");
            if (sent) _ = Renew(start, watch.Token);
        }

        async Task Renew(long last, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    long wait = last + RenewalMs - Environment.TickCount64;
                    if (wait > 0) await Task.Delay((int)wait, token);
                    long next = Environment.TickCount64;
                    long budget = last + BudgetMs - next;
                    if (budget <= 0) break;
                    bool ok = await owner.Post("ping", id, token, (int)Math.Min(budget, RequestMs));
                    if (ok != coordinated || Environment.TickCount64 - last >= BudgetMs) break;
                    last = next;
                }
            }
            catch (Exception error) when (Failure(error)) { }
            if (ended) return;
            // Synchronously stop the device and discard queued sound before cancellation.
            interrupted();
            End(false);
            owner.Warning?.Invoke(capture ? "语音协调中断，本次录音已取消。" : "语音协调中断，已停止朗读。");
        }

        internal void End(bool success)
        {
            if (ended) return;
            ended = true;
            watch.Cancel();
            watch.Dispose();
            owner.active = null;
            if (sent) owner.Released = Release(success);
        }

        async Task Release(bool success)
        {
            try { await owner.Post(success ? "stop" : "cancel", id, CancellationToken.None, RequestMs); }
            catch (Exception error) when (Failure(error)) { } // The room also expires abandoned leases.
            if (coordinated && !capture) owner.roomMicAfter = Environment.TickCount64 + 500;
        }
    }

    bool HasClient => client != null;
}
