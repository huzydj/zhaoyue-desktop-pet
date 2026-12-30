using System;

namespace Zhaoyue;

// Heartbeats carry only changed text. Image uploads have no clock: LocalVision
// must nominate an event (or an occasional new topic) and its approved frame.
internal sealed class ObservationSchedule
{
    const int MaxLength = 2000;
    string? previous;
    string? confirmed;
    internal string? Snapshot { get; private set; }

    internal string? ForStop
    {
        get
        {
            if (previous == null || Snapshot == null) return Snapshot ?? previous;
            var text = previous + "\n" + Snapshot;
            int start = Math.Max(0, text.Length - MaxLength);
            if (start > 0 && char.IsLowSurrogate(text[start])) start++;
            return text[start..];
        }
    }

    internal void Update(string? observations)
    {
        if (string.IsNullOrWhiteSpace(observations)) return;
        Snapshot = observations;
    }

    // A privacy reset discards pixels and inference state. Already approved
    // text stays available for a later summary within this same sharing grant.
    internal void PreserveText()
    {
        previous = ForStop;
        DropSource();
    }
    internal void DropSource() => confirmed = Snapshot = null;
    internal string? ForHeartbeat => Snapshot == confirmed ? null : Snapshot;
    internal void Confirm(string? sent) { if (sent != null) confirmed = sent; }
}
