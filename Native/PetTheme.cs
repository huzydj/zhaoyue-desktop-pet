using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal static class PetTheme
{
    static readonly ResourceDictionary Styles = new()
    {
        Source = new Uri("/Zhaoyue;component/PetTheme.xaml", UriKind.Relative)
    };
    internal static readonly Brush Ink = ColorOf("#352C49");
    internal static readonly Brush Accent = ColorOf("#7453B5");
    internal static readonly Brush Muted = ColorOf("#736985");
    internal static readonly Brush Line = ColorOf("#E5DFEE");
    internal static readonly Brush Tint = ColorOf("#F3EFFB");
    static Brush ColorOf(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    internal static void StyleButton(Button button, bool primary = false, bool subtle = false)
    {
        button.Style = (Style)Styles["Button"];
        button.Background = primary ? Accent : subtle ? Brushes.Transparent : Tint;
        button.Foreground = primary ? Brushes.White : subtle ? Muted : Accent;
        button.BorderThickness = new Thickness(0);
    }

    internal static void StyleInput(TextBox box, string hint)
    {
        box.Style = (Style)Styles["Input"];
        box.Foreground = Ink;
        box.Tag = hint;
    }

    // Keep the resource assembly explicit when running in the checks project.
    internal static Stream? OpenPicture(string name)
    {
        try
        {
            string file = name == "portrait" ? Path.Combine(PetPaths.Private,"avatar.png")
                : Path.Combine(PetPaths.Private,"PetArt",name+".png");
            if (name == "portrait" && !File.Exists(file) && PetPaths.CatInstalled)
                file = Path.Combine(PetPaths.Cat,"sprite","idle.png");
            return File.Exists(file) ? File.OpenRead(file) : null;
        }
        catch (Exception e) when (Q01Sprite.AssetError(e) || e is System.Resources.MissingManifestResourceException)
        {
            return null;
        }
    }

    internal static BitmapSource? Picture(string name)
    {
        using var stream = OpenPicture(name);
        if (stream == null) return null;
        try
        {
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            image.Freeze();
            return image;
        }
        catch (Exception e) when (Q01Sprite.AssetError(e)) { return null; }
    }

    static readonly Lazy<ImageSource> Portrait = new(() => (ImageSource?)Picture("portrait") ?? OrbitPet.Portrait());
    internal static ImageSource AvatarImage => Portrait.Value;

    internal static FrameworkElement Avatar(double size)
    {
        var brush = new ImageBrush(AvatarImage) { Stretch = Stretch.UniformToFill };
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = Tint, Child = new Border { CornerRadius = new CornerRadius(size / 2), Background = brush } };
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    // NotifyIcon holds on to its Icon for the lifetime of the tray. Return an
    // owned copy and release both the stream and any temporary Win32 handle.
    internal static System.Drawing.Icon TrayIcon()
    {
        var path = Path.Combine(PetPaths.Private,"avatar.ico");
        if (File.Exists(path))
        {
            using var supplied = new System.Drawing.Icon(path);
            return (System.Drawing.Icon)supplied.Clone();
        }
        const int size = 32;
        var picture = new DrawingVisual();
        using (var d = picture.RenderOpen()) d.DrawImage(AvatarImage, new Rect(0, 0, size, size));
        var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        target.Render(picture);
        const System.Drawing.Imaging.PixelFormat format = System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
        using var bitmap = new System.Drawing.Bitmap(size, size, format);
        var pixels = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, size, size),
            System.Drawing.Imaging.ImageLockMode.WriteOnly, format);
        try { target.CopyPixels(Int32Rect.Empty, pixels.Scan0, pixels.Stride * size, pixels.Stride); }
        finally { bitmap.UnlockBits(pixels); }
        var handle = bitmap.GetHicon();
        try
        {
            using var icon = System.Drawing.Icon.FromHandle(handle);
            return (System.Drawing.Icon)icon.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    internal static TextBlock Icon(string glyph, double size = 16) => new()
    {
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Text = glyph,
        FontSize = size, VerticalAlignment = VerticalAlignment.Center
    };
}
