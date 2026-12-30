using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal readonly record struct LocalObservation(string Event, string Fact = "", bool Sensitive = false,
    string Privacy = "safe")
{
    internal bool Restricted => Sensitive || Privacy != "safe";
}

internal interface ILocalVisionWorker : IDisposable
{
    void Load() { }
    bool IsAlive => true;
    int LongEdge => 960;
    int IntervalMs => 0;
    string Classify(byte[] jpeg);
    LocalObservation Observe(byte[] jpeg) => new(Classify(jpeg));
}

// Owned by a single screen-sharing grant. All scheduling decisions stay on its dispatcher.
internal sealed class LocalVision(Func<ILocalVisionWorker> create, TimeSpan? timeout = null,
    TimeSpan? reactionWindow = null)
{
    static readonly TimeSpan NormalInterval = TimeSpan.FromSeconds(2.5);
    static readonly TimeSpan BattleInterval = TimeSpan.FromMilliseconds(900);
    static readonly TimeSpan BattleTail = TimeSpan.FromSeconds(4);
    static readonly TimeSpan RewardBurst = TimeSpan.FromSeconds(15);

    ILocalVisionWorker? worker;
    CancellationTokenSource? pending;
    int failures;
    TimeSpan retryAt;
    internal bool Loading { get; private set; }
    internal bool Loaded => worker != null && !Loading;
    internal bool Observing => Loaded && (pending != null || scene != null);
    internal bool Retrying => Failed && retryAt != TimeSpan.MaxValue;
    bool ignorePending;
    internal bool TextOnly { get; private set; }
    int sentVersion;
    TimeSpan nextSample;
    TimeSpan lastSample;
    TimeSpan battleUntil;
    TimeSpan rewardUntil;
    bool settled;
    bool changed;
    string? scene;
    readonly ObservationJournal journal = new();

    internal bool Failed { get; private set; }
    internal string? PrivacyStatus { get; private set; }
    internal bool Sensitive => PrivacyStatus != null;
    internal string Context(TimeSpan now) => journal.Context(now);
    internal byte[]? HistoryJpeg(string question, TimeSpan now) => journal.HistoryJpeg(question, now);
    internal bool TakeTrigger(TimeSpan now, string chattiness, int version = 0) =>
        !Failed && !Sensitive && journal.TakeTrigger(now, chattiness, version);
    internal string? TriggerKind => journal.TriggerKind;
    internal byte[]? TriggerJpeg => journal.TriggerJpeg;
    internal bool NewScene => changed && scene is not (null or "other");
    internal string Status => Retrying ? "重试中" : Failed ? "本地观察不可用" :
        Loading ? "加载中" : PrivacyStatus ?? (scene switch
    {
        "battle" => "战斗", "win" => "胜利", "loss" => "落败", "reward" => "奖励",
        "menu" => "菜单", "quiet" => "平静", "other" => "观察中",
        _ => pending != null ? "观察中" : Loaded ? "已加载" : "待观察"
    });

    internal void Reset()
    {
        Suspend();
        failures = 0;
        Failed = false;
        retryAt = TimeSpan.Zero;
        journal.Clear();
        PrivacyStatus = null;
    }

    internal void Suspend()
    {
        journal.CancelTrigger();
        var request = pending;
        pending = null;
        request?.Cancel();
        worker?.Dispose();
        worker = null;
        Loading = TextOnly = false;
        sentVersion = 0;
        nextSample = lastSample = TimeSpan.Zero;
        battleUntil = rewardUntil = TimeSpan.Zero;
        settled = false;
        scene = null;
        changed = false;
    }

    // Starting a grant loads weights only. No pixels are sent for inference until
    // the normal foreground, privacy and input checks allow a fresh sample.
    internal async Task EnsureLoaded(TimeSpan now)
    {
        if (pending != null || (Failed && now < retryAt)) return;
        if (worker != null)
        {
            if (!worker.IsAlive) Failure(now, new EndOfStreamException());
            return;
        }
        using var request = new CancellationTokenSource();
        pending = request;
        Failed = false;
        Loading = true;
        long started = Stopwatch.GetTimestamp();
        try
        {
            var active = worker = create();
            await Task.Run(active.Load, request.Token)
                .WaitAsync(timeout ?? TimeSpan.FromSeconds(45), request.Token);
            if (request == pending && !active.IsAlive) throw new EndOfStreamException();
        }
        catch (Exception error)
        {
            if (request == pending) Failure(now + Stopwatch.GetElapsedTime(started), error);
        }
        finally
        {
            if (request == pending)
            {
                Loading = false;
                pending = null;
            }
        }
    }

    internal Exception? LastFailure { get; private set; }
    void Failure(TimeSpan now, Exception error)
    {
        LastFailure = error;
        Suspend();
        Failed = true;
        // Missing installations need a user fix. Transient failures can recover
        // within the grant, even if the next frame is unchanged.
        retryAt = error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException
            ? TimeSpan.MaxValue
            : now + TimeSpan.FromSeconds(++failures switch { 1 => 10, 2 => 30, _ => 120 });
    }

    // A burst of frames cannot create a backlog. Stale and unknown labels never delay Astra.
    internal bool CanSample(TimeSpan now, int version) =>
        !Failed && pending == null && (version != sentVersion || Sensitive) && now >= nextSample;

    internal bool DeferAstra(TimeSpan now, TimeSpan due, TimeSpan interval) =>
        scene is not (null or "other") && !changed && now - lastSample < TimeSpan.FromSeconds(8)
        && now - due < TimeSpan.FromSeconds(Math.Min(20, 2 * interval.TotalSeconds));

    internal void AstraSent() => changed = false;

    // Let inference finish without a model reload. A late result cannot change
    // the current scene or nominate a frame after a manual interruption.
    internal void Interrupt()
    {
        ignorePending = true;
        journal.CancelTrigger();
    }

    internal void FrameLost()
    {
        Interrupt();
        // CompanionFrames.Clear() restarts the version counter. The first
        // static frame after signal loss can reuse the previous version.
        sentVersion = 0;
        scene = null;
        battleUntil = rewardUntil = TimeSpan.Zero;
        changed = settled = TextOnly = false;
    }

    internal async Task<string?> Sample(TimeSpan now, int version, BitmapSource frame) =>
        (await SampleWithEvent(now, version, frame)).Emote;

    // Keep the optional key-frame hint paired with the caller's image, even across a reset.
    internal async Task<(string? Emote, string? EventKind)> SampleWithEvent(
        TimeSpan now, int version, BitmapSource frame)
    {
        if (!CanSample(now, version)) return default;
        using var request = new CancellationTokenSource();
        pending = request;
        ignorePending = false;
        sentVersion = version;
        long started = Stopwatch.GetTimestamp();
        try
        {
            var limit = timeout ?? TimeSpan.FromSeconds(worker == null ? 45 : 30);
            var active = worker ??= create();
            nextSample = now + (active.IntervalMs > 0 ? TimeSpan.FromMilliseconds(active.IntervalMs) : NormalInterval);
            // Every capture implementation freezes its bitmap. Keep JPEG encoding and
            // inference off the UI thread.
            var token = request.Token;
            var (result, jpeg) = await Task.Run(() =>
            {
                var bytes = CompanionFrames.EncodeLocal(frame, active.LongEdge);
                token.ThrowIfCancellationRequested();
                return (active.Observe(bytes), bytes);
            }, token).WaitAsync(limit, token);
            if (request != pending) return default;
            failures = 0;
            if (result.Restricted)
            {
                journal.ClearImages();
                PrivacyStatus = result.Privacy == "skip" ? "跳过私密画面" : "隐私保护中";
                scene = null;
                changed = settled = false;
                battleUntil = rewardUntil = TimeSpan.Zero;
                return default;
            }
            if (ignorePending)
            {
                sentVersion = 0;
                return default;
            }
            PrivacyStatus = null;
            TextOnly = Stopwatch.GetElapsedTime(started) >= (reactionWindow ?? TimeSpan.FromSeconds(8));
            if (TextOnly)
            {
                // A slow CPU can still produce useful history. Keep the capture
                // timestamp, never a stale reaction, automatic upload or photo.
                scene = null;
                changed = settled = false;
                battleUntil = rewardUntil = TimeSpan.Zero;
                journal.CancelTrigger();
                journal.Record(now, result, jpeg, frame, null, version, textOnly: true);
                return default;
            }
            lastSample = now;
            var reaction = React(now, result.Event);
            journal.Record(now, result, jpeg, frame, reaction.EventKind, version);
            return reaction;
        }
        catch (Exception error)
        {
            if (pending == request) Failure(now + Stopwatch.GetElapsedTime(started), error);
            return default;
        }
        finally
        {
            if (pending == request) pending = null;
        }
    }

    (string? Emote, string? EventKind) React(TimeSpan now, string result)
    {
        bool repeated = scene == result;
        scene = result;
        string? kind = null;
        switch (result)
        {
            case "battle":
                // Stay fast through short fades or a quiet victory animation.
                if (now >= battleUntil) rewardUntil = TimeSpan.Zero;
                battleUntil = now + BattleTail;
                settled = false;
                break;
            case "win" or "loss":
                // A standalone result can have an expression, but only a recent battle
                // can nominate a result frame. One settlement consumes that battle.
                if (now < battleUntil) kind = result;
                battleUntil = TimeSpan.Zero;
                rewardUntil = now + RewardBurst;
                repeated |= settled;
                settled = true;
                break;
            case "reward":
                // Loot can flash before the actual result. Don't consume the battle
                // or slow down sampling until the settlement has had a chance to appear.
                repeated |= now < rewardUntil;
                rewardUntil = now + RewardBurst;
                kind = result;
                break;
            case "menu":
                battleUntil = TimeSpan.Zero;
                break;
        }
        if (now < battleUntil && worker?.IntervalMs == 0) nextSample = now + BattleInterval;
        if (repeated) return default;
        changed = true;
        string? emote = result switch
        {
            "reward" when now < battleUntil => null,
            "win" or "reward" => "cheer",
            "loss" => "worried",
            "battle" => "focused",
            "menu" => "curious",
            _ => null
        };
        return (emote, kind);
    }
}
