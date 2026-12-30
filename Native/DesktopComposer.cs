using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Zhaoyue;

sealed partial class Desktop
{
    static TextBlock Symbol(string glyph) => PetTheme.Icon(glyph, 14);

    static void SetButtonLabel(Button button, string glyph, string label, string name)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Symbol(glyph));
        if (label.Length > 0)
            row.Children.Add(new TextBlock
            {
                Text = label, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            });
        button.Content = row;
        AutomationProperties.SetName(button, name);
    }

    internal static Border Composer(TextBox input, Button route, Button mic, Button retry, TextBlock status,
        Action send, Action share, Action close)
    {
        var body = new StackPanel();
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var avatar = PetTheme.Avatar(24);
        avatar.Margin = new Thickness(2, 0, 3, 0);
        DockPanel.SetDock(avatar, Dock.Left);
        bar.Children.Add(avatar);

        var collapse = Action("收起", close);
        SetButtonLabel(collapse, "\uE70D", "", "收起聊天框");
        collapse.ToolTip = "收起  Esc";
        var screen = Action("共享", share);
        SetButtonLabel(screen, "\uE7F4", "共享", "打开屏幕共享面板");
        screen.ToolTip = "共享屏幕、区域或窗口";
        SetButtonLabel(mic, "\uE720", "语音", "语音输入");
        // Keep the mode label separate from opening the share picker. Clicking
        // share must never change where a partially written draft will go.
        foreach (var button in new[] { collapse, mic, screen })
        {
            PetTheme.StyleButton(button, subtle: true);
            button.Width = button == collapse ? 28 : 57;
            button.Height = 29;
            button.Padding = new Thickness(0);
            button.FontSize = 12;
            button.Margin = new Thickness(3, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            bar.Children.Add(button);
        }
        PetTheme.StyleButton(route);
        route.HorizontalAlignment = HorizontalAlignment.Left;
        route.Height = 27;
        route.Padding = new Thickness(6, 0, 6, 0);
        route.FontSize = 11.5;
        bar.Children.Add(route);
        body.Children.Add(bar);

        var composer = new DockPanel();
        var submit = Action("发送", send);
        PetTheme.StyleButton(submit, primary: true);
        SetButtonLabel(submit, "\uE724", "发送", "发送");
        submit.ToolTip = "Enter 发送 · Shift+Enter 换行";
        submit.Margin = new Thickness(7, 0, 0, 0);
        submit.Padding = new Thickness(0);
        submit.Width = 68;
        submit.Height = 36;
        submit.VerticalAlignment = VerticalAlignment.Bottom;
        submit.FontSize = 13;
        DockPanel.SetDock(submit, Dock.Right);
        composer.Children.Add(submit);
        PetTheme.StyleInput(input, "和昭玥聊聊…");
        AutomationProperties.SetName(input, "和昭玥聊聊");
        input.AcceptsReturn = true;
        input.TextWrapping = TextWrapping.Wrap;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.MinHeight = 36;
        input.MaxHeight = 106;
        input.Padding = new Thickness(10, 6, 10, 6);
        input.ToolTip = submit.ToolTip;
        input.FontSize = 14;
        input.VerticalContentAlignment = VerticalAlignment.Center;
        composer.Children.Add(input);
        body.Children.Add(composer);

        var feedback = new DockPanel();
        PetTheme.StyleButton(retry);
        retry.Content = "重试转写";
        retry.FontSize = 12;
        retry.Margin = new Thickness(6, 6, 0, 0);
        retry.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(retry, Dock.Right);
        feedback.Children.Add(retry);
        status.Visibility = Visibility.Collapsed;
        status.Foreground = PetTheme.Muted;
        status.FontSize = 12;
        status.TextWrapping = TextWrapping.Wrap;
        status.VerticalAlignment = VerticalAlignment.Center;
        status.Margin = new Thickness(3, 6, 0, 0);
        feedback.Children.Add(status);
        body.Children.Add(feedback);
        return Card(body, 9);
    }

    internal static Border ReplyCard(TextBlock reply)
    {
        reply.Foreground = PetTheme.Ink;
        reply.TextWrapping = TextWrapping.Wrap;
        reply.FontSize = 14;
        reply.LineHeight = 21;
        reply.VerticalAlignment = VerticalAlignment.Center;
        var body = new DockPanel();
        var avatar = PetTheme.Avatar(24);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        avatar.Margin = new Thickness(0, 0, 9, 0);
        DockPanel.SetDock(avatar, Dock.Left);
        body.Children.Add(avatar);
        body.Children.Add(reply);
        return Card(body, 11);
    }
}
