using System;

namespace Zhaoyue;

internal static class ScheduleChecks
{
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    internal static void Run()
    {
        var snapshots = new ObservationSchedule();
        Check(snapshots.ForHeartbeat == null, "heartbeat contained empty history");
        snapshots.Update("A");
        string? first = snapshots.ForHeartbeat;
        Check(first == "A" && snapshots.ForHeartbeat == first, "failed heartbeat lost unsent snapshot");
        snapshots.Update("A B");
        snapshots.Confirm(first);
        Check(snapshots.ForHeartbeat == "A B", "late receipt acknowledged newer local data");
        snapshots.Confirm(snapshots.ForHeartbeat);
        snapshots.Update("A B");
        Check(snapshots.ForHeartbeat == null, "unchanged snapshot sent twice");
        snapshots.PreserveText();
        Check(snapshots.Snapshot == null && snapshots.ForHeartbeat == null && snapshots.ForStop == "A B",
            "old source remained live after revoke");
        snapshots.Update("C");
        snapshots.Update("C D");
        Check(snapshots.Snapshot == "C D" && snapshots.ForStop == "A B\nC D",
            "privacy reset lost text or duplicated partial snapshots");
        snapshots.Update(new string('x', 2000));
        Check(snapshots.ForStop == new string('x', 2000), "history exceeded budget");
        snapshots.DropSource();
        snapshots.PreserveText();
        Check(snapshots.ForStop == "A B" && snapshots.ForHeartbeat == null, "sensitive source restored on stop");
    }
}
