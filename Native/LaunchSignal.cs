using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Zhaoyue;

// Creating the event also elects the first process. An early second launch stays
// signalled until WPF has finished constructing the desktop and starts listening.
internal sealed class LaunchSignal : IDisposable
{
    internal static string NameFor(bool companionDev) => companionDev
        ? "ZhaoyueDesktopPet.Preview.Reveal" : "ZhaoyueDesktopPet.Native.Reveal";

    readonly EventWaitHandle signal;
    RegisteredWaitHandle? wait;
    internal bool IsFirst { get; }

    internal LaunchSignal(string name)
    {
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, name,
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out bool first);
        IsFirst = first;
        if (!first) signal.Set();
    }

    internal void Listen(Dispatcher dispatcher, Action reveal)
    {
        wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            if (!dispatcher.HasShutdownStarted) dispatcher.InvokeAsync(reveal);
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        wait?.Unregister(null);
        signal.Dispose();
    }
}

sealed partial class Desktop
{
    ToolTip? locator;
    DispatcherTimer? locatorTimer;

    void Reveal()
    {
        if (quitting || dragging || pressed) return;
        hidden = false;
        SyncRhythm();
        if (pet.WindowState == WindowState.Minimized) pet.WindowState = WindowState.Normal;
        if (!pet.IsVisible) pet.Show();
        KeepVisible();
        Layout();
        // HWND_TOPMOST, NOSIZE | NOMOVE | NOACTIVATE. Do not change typing focus.
        SetWindowPos(petHandle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
        if (inputWindow.IsVisible || hasReply || companionBubble?.IsVisible == true || TalkBusy) return;
        DismissLocator();
        if (sprite.CanPreview) sprite.Preview("ears");
        locator ??= new ToolTip
        {
            PlacementTarget = pet, Placement = PlacementMode.Top,
            Content = "我在这里，点我聊天", FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = PetTheme.Ink, Background = Brushes.White, BorderBrush = PetTheme.Line,
            Padding = new Thickness(12, 7, 12, 7), IsHitTestVisible = false, StaysOpen = true
        };
        if (locatorTimer == null)
        {
            locatorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            locatorTimer.Tick += (_, _) => DismissLocator();
        }
        locator.IsOpen = true;
        locatorTimer.Start();
    }

    void DismissLocator()
    {
        locatorTimer?.Stop();
        if (locator != null) locator.IsOpen = false;
    }
}
