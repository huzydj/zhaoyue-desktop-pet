using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Rectangle = System.Drawing.Rectangle;

namespace Zhaoyue;

// The overlay never records a screenshot. Its only result is an explicit physical-pixel rectangle.
sealed class RegionPicker : Window
{
    readonly Rectangle bounds;
    readonly RectangleGeometry outside = new();
    readonly RectangleGeometry hole = new();
    readonly Border outline = new() { BorderBrush = Brushes.White, BorderThickness = new Thickness(2), Visibility = Visibility.Hidden };
    readonly TextBlock hint = new() { Text = "拖选后松开即共享   ·   Esc 或右键取消", Foreground = Brushes.White, FontSize = 15 };
    Point? origin;
    bool closed;
    internal Rectangle? Selection { get; private set; }

    internal RegionPicker(Rectangle display)
    {
        bounds = display;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        var canvas = new Canvas();
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(103, 23, 18, 40)),
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, outside, hole)
        });
        canvas.Children.Add(outline);
        var root = new Grid();
        root.Children.Add(canvas);
        root.Children.Add(new Border { Background = PetTheme.Accent, CornerRadius = new CornerRadius(12),
            Child = hint, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 32, 0, 0), Padding = new Thickness(18, 9, 18, 9), IsHitTestVisible = false });
        Content = root;
        SizeChanged += (_, _) => outside.Rect = new Rect(RenderSize);
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (!SetWindowPos(handle, new IntPtr(-1), bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010))
                Dispatcher.InvokeAsync(Cancel);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Cancel(); };
        MouseRightButtonDown += (_, _) => Cancel();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!CaptureMouse()) { Cancel(); return; }
            origin = PointToScreen(e.GetPosition(this));
        };
        MouseMove += (_, e) =>
        {
            if (origin is not { } start) return;
            var area = Region(bounds, start, PointToScreen(e.GetPosition(this)));
            var view = new Rect(PointFromScreen(new Point(area.Left, area.Top)), PointFromScreen(new Point(area.Right, area.Bottom)));
            hole.Rect = view;
            Canvas.SetLeft(outline, view.Left);
            Canvas.SetTop(outline, view.Top);
            outline.Width = view.Width;
            outline.Height = view.Height;
            outline.Visibility = Visibility.Visible;
            hint.Text = $"{area.Width} × {area.Height}   ·   松开共享   ·   Esc 取消";
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (origin is not { } start) return;
            var area = Region(bounds, start, PointToScreen(e.GetPosition(this)));
            if (area.Width >= 8 && area.Height >= 8) Selection = area;
            Finish();
        };
        LostMouseCapture += (_, _) => { if (origin != null) Cancel(); };
        Deactivated += (_, _) => Cancel();
        Closed += (_, _) => closed = true;
    }

    internal static Rectangle Region(Rectangle display, Point a, Point b)
    {
        int X(double x) => Math.Clamp((int)Math.Round(x), display.Left, display.Right);
        int Y(double y) => Math.Clamp((int)Math.Round(y), display.Top, display.Bottom);
        return Rectangle.FromLTRB(X(Math.Min(a.X, b.X)), Y(Math.Min(a.Y, b.Y)),
            X(Math.Max(a.X, b.X)), Y(Math.Max(a.Y, b.Y)));
    }

    internal void Cancel()
    {
        if (closed) return;
        Selection = null;
        Finish();
    }

    void Finish()
    {
        closed = true;
        origin = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Close();
    }

    [DllImport("user32")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
