using System;

namespace Zhaoyue;

internal readonly record struct DragPose(double Degrees, double X, double Y, double Scale)
{
    internal const double PivotX = 60, PivotY = 38;
    internal static readonly DragPose Rest = new(0, 0, 0, 1);
}

// Positions are relative to the 120 x 160 artwork, independent of monitor DPI and pet zoom.
// The window itself always stays at the pointer's actual drop position.
internal sealed class DragMotion
{
    double angle, spin, height, rise, lastX, lastY;
    internal bool Settled { get; private set; } = true;

    internal DragPose Step(double dt, double dx, double dy, bool held)
    {
        dt = Math.Clamp(dt, .001, .25);
        double vx = held ? Math.Tanh(dx / dt / 800) : 0;
        double vy = held ? Math.Tanh(dy / dt / 750) : 0;

        // A moving grip pulls the head ahead of the feet. A change of velocity
        // gives the hanging body an impulse, even when the hand stops abruptly.
        spin += 145 * (vx - lastX);
        rise -= 32 * (vy - lastY);
        lastX = vx;
        lastY = vy;
        Spring(ref angle, ref spin, 11 * vx, held ? 12 : 16, held ? 5.5 : 9, dt);
        Spring(ref height, ref rise, -1.9 * vy, 17, held ? 7 : 10, dt);

        Settled = vx == 0 && vy == 0 && Math.Abs(angle) < .035 && Math.Abs(spin) < .6 &&
            Math.Abs(height) < .025 && Math.Abs(rise) < .4;
        if (Settled)
        {
            angle = spin = height = rise = 0;
            return DragPose.Rest;
        }

        // Rotate about the grip, then compensate for the unequal clearance of
        // the hair and tail. Use a uniform scale so the artwork stays rigid.
        double degrees = 14 * Math.Tanh(angle / 14);
        double x = degrees > 0 ? degrees : .8 * degrees;
        double scale = 1 - .09 * (degrees / 14) * (degrees / 14);
        return new DragPose(degrees, x, 2.1 * Math.Tanh(height / 2.1), scale);
    }

    // Exact underdamped response for a constant target over this sample.
    static void Spring(ref double position, ref double velocity, double target, double frequency, double decay, double dt)
    {
        double offset = position - target;
        var (sin, cos) = Math.SinCos(frequency * dt);
        double s = sin / frequency, fade = Math.Exp(-decay * dt);
        position = target + fade * (offset * cos + (velocity + decay * offset) * s);
        velocity = fade * (velocity * cos - (decay * velocity + (frequency * frequency + decay * decay) * offset) * s);
    }
}
