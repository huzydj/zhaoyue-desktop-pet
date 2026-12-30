using System;
using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// A textured ribbon. Each edge spans the width of the source and is shared by
// both neighbouring quads. The shoulder and the grip can move independently.
internal sealed class DeskArmMesh
{
    const int ShoulderY = 518, HandY = 760, Segments = 32;
    readonly record struct Edge(double Y, double HandWeight);
    readonly Edge[] edges;
    readonly int left, top, width, height;
    readonly uint[] texels;

    internal DeskArmMesh(BitmapSource arm)
    {
        // Keep only the visible texture plus a transparent texel on each side.
        int w = arm.PixelWidth, h = arm.PixelHeight;
        var buffer = ArrayPool<uint>.Shared.Rent(w * h);
        try
        {
            var image = arm.Format == PixelFormats.Pbgra32 ? arm :
                new FormatConvertedBitmap(arm, PixelFormats.Pbgra32, null, 0);
            image.CopyPixels(buffer, w * 4, 0);
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if ((buffer[y * w + x] >> 24) == 0) continue;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
            }
            if (x1 < x0) throw new ArgumentException("Empty arm texture", nameof(arm));
            left = x0 - 1; top = y0 - 1;
            width = x1 - x0 + 3; height = y1 - y0 + 3;
            texels = new uint[width * height];
            for (int y = 1; y < height - 1; y++)
                Array.Copy(buffer, (top + y) * w + x0, texels, y * width + 1, width - 2);
        }
        finally { ArrayPool<uint>.Shared.Return(buffer); }

        // Keep the two pins exactly on mesh edges, including when the PNG has
        // transparent space above the shoulder or extends below the hand.
        var mesh = new System.Collections.Generic.List<Edge>(Segments + 3);
        void Add(double y) => mesh.Add(new(y - top, DeskSprite.Ease((y - ShoulderY) / (HandY - ShoulderY))));
        Add(top);
        for (int i = 0; i <= Segments; i++)
        {
            double y = ShoulderY + (HandY - ShoulderY) * i / (double)Segments;
            if (y > top && y < top + height - 1) Add(y);
        }
        Add(top + height - 1);
        edges = mesh.ToArray();
    }

    internal void Draw(DrawingContext dc, Vector shoulder, Vector hand)
    {
        var delta = hand - shoulder;
        int x0 = left + (int)Math.Floor(Math.Min(shoulder.X, hand.X));
        int y0 = top + (int)Math.Floor(Math.Min(shoulder.Y, hand.Y));
        int stride = left + width + (int)Math.Ceiling(Math.Max(shoulder.X, hand.X)) - x0;
        int rows = top + height + (int)Math.Ceiling(Math.Max(shoulder.Y, hand.Y)) - y0;
        var pixels = ArrayPool<uint>.Shared.Rent(stride * rows);
        try
        {
            Array.Clear(pixels, 0, stride * rows);
            double originX = left - x0 + shoulder.X, originY = top - y0 + shoulder.Y;
            double ProjectY(Edge edge) => originY + edge.Y + delta.Y * edge.HandWeight;

            // Invert each deformed quad at destination pixel centres. Half-open
            // intervals cover every row once, with no WPF clip/antialias seams.
            for (int i = 1; i < edges.Length; i++)
            {
                var a = edges[i - 1]; var b = edges[i];
                double start = ProjectY(a), end = ProjectY(b);
                for (int y = (int)Math.Ceiling(start); y < end; y++)
                {
                    double t = (y - start) / (end - start);
                    double sy = a.Y + t * (b.Y - a.Y);
                    double x = originX + delta.X * (a.HandWeight + t * (b.HandWeight - a.HandWeight));
                    SampleRow(pixels, y * stride, x, sy);
                }
            }

            // WPF retains the drawing. Give each pose its own snapshot even if
            // the keyboard and gamepad share the same inward-facing artwork.
            var frame = BitmapSource.Create(stride, rows, 96, 96, PixelFormats.Pbgra32, null, pixels, stride * 4);
            frame.Freeze();
            dc.DrawImage(frame, new Rect(x0, y0, stride, rows));
        }
        finally { ArrayPool<uint>.Shared.Return(pixels); }
    }

    void SampleRow(uint[] pixels, int offset, double x, double sy)
    {
        int ix = (int)Math.Floor(x), iy = Math.Min((int)sy, height - 2);
        uint wx = (uint)Math.Round((ix + 1 - x) * 256), wy = (uint)Math.Round((sy - iy) * 256);
        int src = iy * width, dst = offset + ix;
        uint previous = 0; // left border
        for (int i = 1; i < width; i++)
        {
            uint next = Blend(texels[src + i], texels[src + i + width], wy);
            pixels[dst + i] = Blend(previous, next, wx);
            previous = next;
        }
    }

    // Bilinear sampling in premultiplied BGRA, two channels per multiply.
    static uint Blend(uint a, uint b, uint weight)
    {
        const uint mask = 0x00ff00ff, half = 0x00800080;
        uint inv = 256 - weight;
        uint rb = (a & mask) * inv + (b & mask) * weight + half;
        uint ag = ((a >> 8) & mask) * inv + ((b >> 8) & mask) * weight + half;
        return ((rb >> 8) & mask) | (ag & ~mask);
    }
}
