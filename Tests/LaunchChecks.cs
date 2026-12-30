using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Zhaoyue;

internal static class LaunchChecks
{
    internal static async Task Run()
    {
        if (LaunchSignal.NameFor(false) == LaunchSignal.NameFor(true))
            throw new Exception("Preview must not block release");
        string name = LaunchSignal.NameFor(false) + "." + Guid.NewGuid().ToString("N");
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var owner = new LaunchSignal(name);
        if (!owner.IsFirst) throw new Exception("No owner");
        using (var early = new LaunchSignal(name))
            if (early.IsFirst) throw new Exception("Duplicate during startup");
        var woke = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.Listen(dispatcher, () => woke.TrySetResult(dispatcher.CheckAccess()));
        if (!await woke.Task.WaitAsync(TimeSpan.FromSeconds(3))) throw new Exception("Wrong UI thread");
        woke = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var again = new LaunchSignal(name))
            if (again.IsFirst) throw new Exception("Duplicate after startup");
        if (!await woke.Task.WaitAsync(TimeSpan.FromSeconds(3))) throw new Exception("Second reveal lost");
    }
}
