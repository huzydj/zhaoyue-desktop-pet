using System.Threading;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

sealed partial class Desktop
{
    const string VisionTitle = "本地观察 · MiniCPM-V 1B…";
    VisionMode ObservationMode => backend.IsLite ? VisionMode.Lite : VisionMode.Soul;
    CancellationTokenSource? visionDialog;

    void InstallLocalVision(Forms.ContextMenuStrip menu) =>
        menu.Items.Add(VisionTitle, null, (_, _) => ConfigureLocalVision());

    void ConfigureLocalVision()
    {
        if (visionDialog != null || quitting || locked || backend.Mock) return;
        using var lifetime = new CancellationTokenSource();
        visionDialog = lifetime;
        try
        {
            if (VisionSettings.Configure(Backend.DirectoryPath, ObservationMode,
                    () => companionPanel?.Session.Active == true, lifetime.Token) &&
                companionPanel is { } panel)
            {
                // Do not attach a new frame to audio recorded before the reset.
                CancelTalk();
                ApplyLocalVision(panel.Session);
            }
        }
        finally { visionDialog = null; }
    }

    void ApplyLocalVision(CompanionSession session) =>
        session.SetLocalVision(VisionSettings.Factory(VisionSettings.Read(Backend.DirectoryPath, ObservationMode)));

    void WireLocalVision(CompanionSession session)
    {
        if (backend.Mock) return;
        // A hotkey or another window can start a share while the load test is open.
        session.StateChanged += (state, _) => { if (state == "starting") visionDialog?.Cancel(); };
        ApplyLocalVision(session);
    }

    void StopLocalVision()
    {
        visionDialog?.Cancel();
        companionPanel?.Session.SetLocalVision(null);
    }
}
