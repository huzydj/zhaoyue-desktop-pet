using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class DeskArmMeshChecks
{
    internal static void Run()
    {
        const int size = 1024, stride = size * 4, x0 = 392, width = 60, top = 510, bottom = 790;
        var pixels = new byte[size * stride];
        for (int y = top; y < bottom; y++)
            Array.Fill<byte>(pixels, 255, y * stride + 4 * x0, 4 * width);
        var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        var mesh = new DeskArmMesh(source);

        // Record all poses before rasterizing. Shared artwork must not alias the last drawing.
        (string Name, Vector Shoulder, Vector Hand)[] poses =
        [
            ("celebrate", new(0, -23), new(0, 0)),
            ("fractional", new(-7.25, -19.2), new(21.25, 11.25)),
            ("reach", new(12, -4), new(-52, 31)),
            ("compress", new(-12, 24), new(58, -18))
        ];
        var visuals = Array.ConvertAll(poses, pose =>
        {
            var visual = new DrawingVisual();
            using var dc = visual.RenderOpen();
            mesh.Draw(dc, pose.Shoulder, pose.Hand);
            return visual;
        });
        for (int i = 0; i < poses.Length; i++)
        {
            var (name, shoulder, hand) = poses[i];
            var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            target.Render(visuals[i]);
            target.CopyPixels(pixels, stride, 0);
            int first = top + (int)shoulder.Y, end = bottom + (int)hand.Y;
            int previous = x0 + (int)shoulder.X;
            for (int y = 0; y < size; y++)
            {
                int row = y * stride + 3, left = 0, right = size;
                while (left < size && pixels[row + 4 * left] < 128) left++;
                if (y < first || y >= end)
                {
                    if (left != size) throw new InvalidOperationException($"Arm {name} ghost at y={y}");
                    continue;
                }
                while (right > left && pixels[row + 4 * (right - 1)] < 128) right--;
                if (Math.Abs(right - left - width) > 1 || Math.Abs(left - previous) > 1)
                    throw new InvalidOperationException($"Arm {name} discontinuity at y={y}, x={left}..{right}");
                for (int x = left + 2; x < right - 2; x++)
                    if (pixels[row + 4 * x] < 253)
                        throw new InvalidOperationException($"Arm {name} seam at ({x},{y})");
                previous = left;
            }
            if (Math.Abs(previous - x0 - hand.X) > 1)
                throw new InvalidOperationException($"Arm {name} missed hand anchor");
        }
    }
}
