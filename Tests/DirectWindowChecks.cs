using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

internal static class DirectWindowChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Single-window capture: " + reason);
    }

    internal static async Task Run()
    {
        // Invalid handles short-circuit before any desktop operation.
        var unavailable = new ShareWindow(IntPtr.Zero, 0, "");
        using var capture = new DirectWindowCapture(unavailable);
        int revoked = 0;
        capture.Closed += () => revoked++;
        var cancelled = new CancellationToken(true);
        try { await capture.Next(cancelled); throw new InvalidOperationException("Cancelled read ran"); }
        catch (OperationCanceledException) when (revoked == 0) { }
        await capture.Refresh(default);
        Check(await capture.Next(default) is null && revoked == 1, "unavailable source not revoked");
        Check(await capture.Next(default) is null && revoked == 1, "repeated revocation");
        using var disposed = new DirectWindowCapture(unavailable);
        disposed.Closed += () => revoked++;
        disposed.Dispose();
        Check(await disposed.Next(default) is null && revoked == 1, "disposed capture ran");
    }

    // Only reached by an explicit desktop test. No desktop DC, file output or network.
    sealed class Card : Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
        internal Card()
        {
            ShowInTaskbar = false;
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual;
            Location = new Point(32, 32);
            ClientSize = new Size(160, 80);
            BackColor = Color.Red;
        }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.FillRectangle(Brushes.Blue, ClientSize.Width / 2, 0,
                ClientSize.Width / 2, ClientSize.Height);
        }
    }

    static Color Pixel(BitmapSource frame, int quarter)
    {
        byte[] bytes = new byte[4];
        frame.CopyPixels(new System.Windows.Int32Rect(frame.PixelWidth * quarter / 4, frame.PixelHeight / 2,
            1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[2], bytes[1], bytes[0]);
    }

    internal static async Task RunDesktop()
    {
        using var card = new Card();
        card.Show();
        card.Refresh();
        await Task.Delay(100);
        var target = new ShareWindow(card.Handle, (uint)Environment.ProcessId, "test card");
        Check(target.Available, "test window not visible");
        using var wrongOwner = new DirectWindowCapture(target with { Process = uint.MaxValue });
        Check(await wrongOwner.Next(default) is null, "mismatched window owner");
        using var capture = new DirectWindowCapture(target);
        var first = await capture.Next(default) ?? throw new InvalidOperationException("No test frame");
        Check(first.IsFrozen && Pixel(first, 1) is { R: > 220, B: < 35 } &&
            Pixel(first, 3) is { B: > 220, R: < 35 }, "test pattern");
        card.ClientSize = new Size(192, 80);
        card.BackColor = Color.Lime;
        card.Refresh();
        await Task.Delay(100);
        await capture.Refresh(default);
        var second = await capture.Next(default) ?? throw new InvalidOperationException("No updated frame");
        Check(second.PixelWidth > first.PixelWidth && Pixel(second, 1) is { G: > 220, R: < 35 }
            && Pixel(first, 1).R > 220, "resize, stale or mutated frame");
        card.Hide();
        Check(await capture.Next(default) is null, "hidden window returned pixels");
    }
}
