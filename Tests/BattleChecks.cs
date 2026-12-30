using System;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class BattleChecks
{
    sealed class Worker : ILocalVisionWorker
    {
        internal string Label = "quiet";
        internal int Calls;
        internal bool Disposed;
        internal TaskCompletionSource<string>? Hold;
        internal readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Classify(byte[] jpeg)
        {
            Calls++;
            if (Hold is not { } hold) return Label;
            Waiting.TrySetResult();
            return hold.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }

        public void Dispose() => Disposed = true;
    }

    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException("Battle sampling: " + reason);
    }

    static TimeSpan At(int ms) => TimeSpan.FromMilliseconds(ms);

    internal static async Task Run()
    {
        var frame = BitmapSource.Create(48, 24, 96, 96, PixelFormats.Bgr24, null, new byte[48 * 24 * 3], 48 * 3);
        frame.Freeze();

        // Replay the same 30 changed versions with a fast classifier at a fixed capture cadence.
        async Task<int> Count(string label)
        {
            var source = new Worker { Label = label };
            var model = new LocalVision(() => source);
            for (int i = 0; i < 30; i++)
                await model.SampleWithEvent(At(900 * i), i + 1, frame);
            model.Reset();
            return source.Calls;
        }
        int normal = await Count("quiet"), battle = await Count("battle");
        Check(normal == 10 && battle == 30, "unexpected sampling count");
        Console.WriteLine($"Replay of 30 changes at 900ms: quiet {normal}, battle {battle} local calls");

        var worker = new Worker();
        var vision = new LocalVision(() => worker);
        int version = 0;
        Task<(string? Emote, string? EventKind)> See(int ms, string label)
        {
            worker.Label = label;
            return vision.SampleWithEvent(At(ms), ++version, frame);
        }

        Check(await See(0, "battle") == ("focused", null), "battle missed");
        Check(!vision.CanSample(At(899), 2) && vision.CanSample(At(900), 2)
            && !vision.CanSample(At(900), 1), "battle sampling gate or static frame");
        await See(900, "other");
        await See(1800, "quiet");
        Check(await See(2700, "loss") == ("worried", "loss"), "transient fade lost settlement");
        Check(!vision.CanSample(At(5199), 5) && vision.CanSample(At(5200), 5), "normal interval not restored");
        await See(5400, "other");
        Check(await See(8100, "loss") == default, "same loss counted twice");
        await See(10800, "battle");
        Check(await See(11700, "loss") == ("worried", "loss"), "second battle lost");
        await See(14400, "battle");
        Check(await See(15300, "win") == ("cheer", "win"), "comeback missed");
        vision.AstraSent();
        Check(await See(18000, "reward") == default && !vision.NewScene, "victory loot celebrated twice");
        await See(20700, "menu");
        Check(await See(31500, "reward") == default, "reward burst did not slide");
        await See(34200, "quiet");
        Check(await See(47700, "reward") == ("cheer", "reward"), "new reward suppressed");
        await See(50400, "other");
        Check(await See(53100, "reward") == default, "reward noise created another event");
        vision.Reset();
        worker = new Worker();
        Check(await See(54000, "reward") == ("cheer", "reward"), "reward carried over after reset");
        await See(56700, "battle");
        Check((await See(61200, "loss")).EventKind == null, "stale battle nominated a frame");
        await See(63900, "battle");
        await See(64800, "menu");
        Check((await See(67500, "win")).EventKind == null, "menu did not end the battle");

        await See(70200, "battle");
        Check(await See(71100, "reward") == (null, "reward"), "premature cheer for in-battle loot");
        Check(await See(72000, "reward") == default, "in-battle loot repeated");
        Check(await See(72900, "win") == ("cheer", "win"), "loot displaced the settlement");

        await See(75600, "battle");
        var old = worker;
        old.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = See(76500, "loss");
        await old.Waiting.Task.WaitAsync(At(3000));
        Check(!vision.CanSample(At(80000), version + 1), "overlapping inference");
        vision.Reset();
        worker = new Worker();
        Check((await See(77400, "win")).EventKind == null, "battle survived reset");
        old.Hold.SetResult("loss");
        Check(await late == default && old.Disposed && vision.Status == "胜利", "late event leaked into new grant");
        await See(80100, "battle");
        worker.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var interrupted = See(81000, "loss");
        await worker.Waiting.Task.WaitAsync(At(3000));
        vision.Interrupt();
        worker.Hold.SetResult("loss");
        Check(await interrupted == default && vision.Status == "战斗" && !worker.Disposed,
            "interrupted frame changed the scene or unloaded the model");
        vision.Reset();

        var stuck = new Worker { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var fallback = new LocalVision(() => stuck, At(150));
        var timedOut = await fallback.SampleWithEvent(TimeSpan.Zero, 1, frame);
        stuck.Hold.SetResult("reward");
        Check(timedOut == default && fallback.Failed && !fallback.NewScene && stuck.Disposed,
            "timeout retained a local event");
    }
}
