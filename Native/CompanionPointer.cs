using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class CompanionPointer
{
    // The preview is centered with Stretch.Uniform. Coordinates are relative to its image,
    // not the surrounding letterbox or the monitor on which the panel happens to sit.
    internal static Point? Locate(Point position, Size view, int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || view.Width <= 0 || view.Height <= 0 ||
            !double.IsFinite(view.Width) || !double.IsFinite(view.Height)) return null;
        double scale = Math.Min(view.Width / pixelWidth, view.Height / pixelHeight);
        double width = pixelWidth * scale, height = pixelHeight * scale;
        double x = (position.X - (view.Width - width) / 2) / width;
        double y = (position.Y - (view.Height - height) / 2) / height;
        const double epsilon = 1e-12;
        return x is >= -epsilon and <= 1 + epsilon && y is >= -epsilon and <= 1 + epsilon
            ? new Point(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)) : null;
    }

    internal static byte[] Mark(byte[] jpeg, Point normalized)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        if (normalized.X is not (>= 0 and <= 1) || normalized.Y is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(normalized));
        try
        {
            using var source = new MemoryStream(jpeg, writable: false);
            var frame = new JpegBitmapDecoder(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawImage(frame, new Rect(0, 0, width, height));
                var center = new Point(.5 + normalized.X * (width - 1), .5 + normalized.Y * (height - 1));
                DrawPointer(draw, center, width, height);
            }

            var marked = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            marked.Render(visual);
            var bitmap = BitmapFrame.Create(marked);
            foreach (int quality in new[] { 90, 80, 68, 54, 40, 26, 12, 4 })
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(bitmap);
                using var buffer = new MemoryStream();
                encoder.Save(buffer);
                if (buffer.Length is > 0 and <= CompanionFrames.MaxBytes) return buffer.ToArray();
            }
        }
        catch (Exception error) when (error is IOException or FormatException or COMException or
            ArgumentException or NotSupportedException or InvalidOperationException)
        {
            throw new InvalidOperationException("无法标记这张画面，请重新点选预览。", error);
        }
        throw new InvalidOperationException("标记后的画面超出 600000 字节，请重新点选预览。");
    }

    static void DrawPointer(DrawingContext draw, Point center, int width, int height)
    {
        int shorter = Math.Min(width, height);
        double radius = Math.Min(shorter * .2, Math.Clamp(shorter * .025, 10, 26));
        // Keep the arrow on the side with more room, including when the target is near a corner.
        var inward = new Vector(center.X < width / 2.0 ? 1 : -1, center.Y < height / 2.0 ? 1 : -1);
        inward.Normalize();
        var side = new Vector(-inward.Y, inward.X);
        var tip = center + inward * (radius * 1.2);
        var shoulder = center + inward * (radius * 1.8);
        var tail = center + inward * (radius * 2.65);
        var wing = side * (radius * .56);
        void Layer(Brush color, double thickness)
        {
            var pen = new Pen(color, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            draw.DrawEllipse(null, pen, center, radius, radius);
            draw.DrawLine(pen, tip, tail);
            draw.DrawLine(pen, tip, shoulder + wing);
            draw.DrawLine(pen, tip, shoulder - wing);
        }
        Layer(Brushes.White, radius * .4);
        Layer(new SolidColorBrush(Color.FromRgb(244, 12, 92)), radius * .22);
    }
}
