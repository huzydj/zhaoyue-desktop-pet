using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal interface ITalkMic
{
    bool Holding { get; }
    bool Ready { get; }
    CancellationToken Token { get; }
    Task Start();
    bool PingDue(long elapsedMs);
    Task Ping(long elapsedMs);
    Task<string> Stop();
    Task Cancel();
}

// One physical hold owns one room lease. All state changes run on the WPF dispatcher.
internal sealed class RoomMicrophone(HttpClient client, CancellationToken shutdown = default,
    DesktopAudio? audio = null) : ITalkMic
{
    sealed record Receipt(bool Ok, string? Text);
    readonly string id = Guid.NewGuid().ToString("N");
    readonly CancellationTokenSource lifetime = new();
    Task? starting;
    long nextPing = 800;
    bool pinging, completed, requested;
    public bool Holding { get; private set; } = true;
    public bool Ready => starting?.IsCompletedSuccessfully == true;
    public CancellationToken Token => lifetime.Token;

    async Task<Receipt> Post(string action, int timeoutMs, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/voice/ptt/" + action)
        {
            Content = JsonContent.Create(new { id })
        };
        var receipt = await Backend.ReadVoice(client, shutdown, request, 64 * 1024, token,
            (body, ct) => body.ReadFromJsonAsync<Receipt>(ct), timeoutMs);
        if (receipt is not { Ok: true }) throw new VoiceUnavailable("房间麦没有确认请求，请重试。");
        return receipt;
    }

    public Task Start() => starting ??= Begin(Token);

    async Task Begin(CancellationToken token)
    {
        if (audio != null) await audio.BeforeRoomMic(token);
        token.ThrowIfCancellationRequested();
        if (!Holding) throw new VoiceUnavailable("请等「房间麦录音」出现后再说话。");
        requested = true;
        await Post("start", 2500, token);
        audio?.ConfirmRoom();
    }
    public bool PingDue(long elapsedMs) => Holding && Ready && !pinging && elapsedMs >= nextPing;

    public async Task Ping(long elapsedMs)
    {
        if (!PingDue(elapsedMs)) return;
        nextPing = elapsedMs + 800;
        pinging = true;
        try { await Post("ping", 1900, Token); }
        catch (VoiceUnavailable) when (!Holding) { } // Release overtook the in-flight ping.
        finally { pinging = false; }
    }

    public async Task<string> Stop()
    {
        if (!Holding || starting == null) throw new InvalidOperationException("房间麦未在录音。");
        Holding = false;
        var token = Token;
        // A fast key-up may beat the start acknowledgement. Never wait for a ping.
        await starting.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        var receipt = await Post("stop", 25_000, token);
        token.ThrowIfCancellationRequested();
        completed = true;
        return receipt.Text ?? throw new VoiceUnavailable("房间麦未返回转写结果。");
    }

    public async Task Cancel()
    {
        if (lifetime.IsCancellationRequested) return;
        Holding = false;
        lifetime.Cancel();
        lifetime.Dispose();
        if (completed || !requested) return;
        // Cancel is independent of the cancelled hold. The bridge remembers this
        // id even if cancel arrives before start; the short lease also expires.
        try { await Post("cancel", 2500, CancellationToken.None); }
        catch (Exception error) when (error is VoiceUnavailable or OperationCanceledException or ObjectDisposedException) { }
    }
}
