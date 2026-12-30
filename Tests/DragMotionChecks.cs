using System;

namespace Zhaoyue;

internal static class DragMotionChecks
{
    static void Check(bool pass, string what)
    {
        if (!pass) throw new InvalidOperationException("Drag motion: " + what);
    }

    // Same physical path sampled at different presentation rates, without a desktop or pointer.
    static DragPose Drive(DragMotion motion, double vx, double vy, int frames, bool held = true, int hz = 60)
    {
        var pose = DragPose.Rest;
        for (int i = 0; i < frames; i++)
            pose = motion.Step(1.0 / hz, vx / hz, vy / hz, held);
        return pose;
    }

    internal static void Run()
    {
        var swing = new DragMotion();
        Check(swing.Settled && Drive(swing, 0, 0, 1) == DragPose.Rest, "rest position");
        var slow = Drive(new(), 150, 0, 12);
        var fast = Drive(swing, 1200, 0, 12);
        var left = Drive(new(), -1200, 0, 12);
        Check(slow.Degrees > 0 && fast.Degrees > slow.Degrees * 2 &&
            Math.Abs(fast.Degrees + left.Degrees) < 1e-6, "direction and speed");
        Check(Drive(swing, -1200, 0, 1).Degrees > 0, "reversal retains momentum");
        Check(Drive(swing, -1200, 0, 11).Degrees < -5, "reversal catches up");
        Check(Drive(swing, 0, 0, 9, false).Degrees > 1, "release rebound");
        Check(Drive(swing, 0, 0, 45, false) == DragPose.Rest && swing.Settled, "landing returns to identity");

        Drive(swing, 1200, 0, 24);
        Check(Drive(swing, 0, 0, 9).Degrees < -1, "hand stops while still holding");
        Check(Drive(swing, 0, 0, 75) == DragPose.Rest && swing.Settled, "hanging stops drawing");
        Check(Drive(swing, 0, 1600, 12).Y < -1 && Drive(swing, 0, 0, 9, false).Y > 0,
            "downward motion trails and rebounds");

        var baseline = Drive(new(), 840, -460, 15);
        foreach (int hz in new[] { 24, 120, 240 })
        {
            var pose = Drive(new(), 840, -460, hz / 4, hz: hz);
            Check(Math.Abs(pose.Degrees - baseline.Degrees) < 1e-6 &&
                Math.Abs(pose.Y - baseline.Y) < 1e-6, $"sample rate {hz}");
        }
        for (int i = 0; i < 240; i++)
        {
            var pose = swing.Step(1.0 / 60, i % 24 < 12 ? 500 : -500, i % 18 < 9 ? 500 : -500, true);
            Check(Math.Abs(pose.Degrees) <= 14 && Math.Abs(pose.Y) <= 2.1 &&
                Math.Abs(pose.X) <= 14 && pose.Scale is >= .91 and <= 1, "bounded on fast flicks");
        }
    }
}
