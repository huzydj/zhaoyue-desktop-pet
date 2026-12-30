using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class PointerChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Pointer " + message);
        }

        var square = new Size(200, 200);
        Check(CompanionPointer.Locate(new(50, 125), square, 1200, 600) == new Point(.25, .75), "landscape");
        Check(CompanionPointer.Locate(new(125, 50), square, 600, 1200) == new Point(.75, .25), "portrait");
        Check(CompanionPointer.Locate(new(0, 50), square, 1200, 600) == new Point(0, 0), "upper left");
        Check(CompanionPointer.Locate(new(150, 200), square, 600, 1200) == new Point(1, 1), "lower right");
        Check(CompanionPointer.Locate(new(50, 49), square, 1200, 600) == null, "top letterbox");
        Check(CompanionPointer.Locate(new(151, 50), square, 600, 1200) == null, "right letterbox");
        Check(CompanionPointer.Locate(new(0, 0), Size.Empty, 640, 480) == null, "empty view");
        Check(CompanionPointer.Locate(new(double.NaN, 0), square, 200, 200) == null, "invalid position");

        var jpeg = CreateImage(640, 400);
        var original = (byte[])jpeg.Clone();
        var marked = Read(CompanionPointer.Mark(jpeg, new Point(.25, .5)), 640, 400);
        Check(jpeg.AsSpan().SequenceEqual(original), "changed original image");
        var rgb = new FormatConvertedBitmap(marked, PixelFormats.Rgb24, null, 0);
        var area = new byte[81 * 81 * 3];
        rgb.CopyPixels(new Int32Rect(120, 160, 81, 81), area, 81 * 3, 0);
        int colored = 0, white = 0;
        for (int i = 0; i < area.Length; i += 3)
        {
            if (area[i] - area[i + 1] > 60) colored++;
            if (area[i] > 190 && area[i + 1] > 190 && area[i + 2] > 190) white++;
        }
        Check(colored > 40 && white > 20, "missing two-tone pointer");
        int center = (40 * 81 + 40) * 3;
        for (int c = 0; c < 3; c++) Check(Math.Abs(area[center + c] - 96) < 20, "obscured center");
        Read(CompanionPointer.Mark(CreateImage(1440, 900, noise: true), new Point(1, 0)), 1440, 900);
        bool rejected = false;
        try { CompanionPointer.Mark([0, 1, 2], new Point(.5, .5)); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "invalid input accepted");
    }

    static byte[] CreateImage(int width, int height, bool noise = false)
    {
        var data = new byte[width * height * 3];
        if (noise) new Random(37).NextBytes(data);
        else Array.Fill(data, (byte)96);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, data, width * 3);
        var encoder = new JpegBitmapEncoder { QualityLevel = 94 };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    static BitmapSource Read(byte[] jpeg, int width, int height)
    {
        if (jpeg.Length > 600_000) throw new InvalidOperationException("Pointer JPEG over limit");
        using var source = new MemoryStream(jpeg);
        var bitmap = new JpegBitmapDecoder(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        if (bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            throw new InvalidOperationException("Pointer JPEG dimensions changed");
        return bitmap;
    }
}
