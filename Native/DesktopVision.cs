using System;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

sealed partial class Desktop
{
    const string VisionFile = "native-local-vision.json";
    const string VisionHint = "共享时自动加载 MiniCPM-V 1B，结束后卸载。\n本机先判断隐私，再记录和同步观察，搭话可发图给共享模型。\n手动提问直接发图给共享模型，跳过本地 AI 检查。\n关闭辅助后只在手动提问时发图。";
    bool visionEnabled;

    string VisionLabel => "本地视觉辅助 · 共享时自动加载 1B" +
        (companionPanel?.Session is { Active: true } session ? $"（{session.LocalVisionStatus}）" : "");

    void InstallLocalVision(Forms.ContextMenuStrip menu)
    {
        try { visionEnabled = Backend.Read<bool?>(VisionFile) ?? true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            visionEnabled = false;
        }
        var item = new Forms.ToolStripMenuItem(VisionLabel) { ToolTipText = VisionHint };
        item.Click += (_, _) => ToggleLocalVision();
        menu.Opening += (_, _) =>
        {
            item.Text = VisionLabel;
            item.Checked = visionEnabled;
        };
        menu.Items.Add(item);
    }

    MenuItem LocalVisionMenu()
    {
        var item = MenuAction(VisionLabel, ToggleLocalVision, visionEnabled);
        item.ToolTip = VisionHint;
        return item;
    }

    void ToggleLocalVision()
    {
        visionEnabled = !visionEnabled;
        if (companionPanel is { } panel) WireLocalVision(panel.Session);
        string state = visionEnabled ? "已开启共享时自动加载 1B。搭话和提问可将相关画面发给共享模型。"
            : "已关闭本地观察和主动看屏搭话，手动提问仍可带画面。";
        try { Backend.Save(VisionFile, visionEnabled); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            state += "这次设置只在本次运行中生效。";
        }
        ShowNotice(state);
    }

    void WireLocalVision(CompanionSession session) =>
        session.SetLocalVision(backend.IsLite ? LiteVision.Factory(LiteVision.Read(Backend.DirectoryPath)) :
            visionEnabled ? () => new LocalVisionWorker() : null);

    void StopLocalVision() => companionPanel?.Session.SetLocalVision(null);
}
