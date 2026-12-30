using System.IO;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

sealed partial class Q01Sprite
{
    internal enum SleepStage { None, Falling, Resting, Waking, Returning }
    internal SleepStage SleepPhase { get; private set; }
    const int FallFrames = 36, WakeFrames = 24;
    int turnFrame;

    // Loaded on the sleep decode task; neither resting sheet is cached after
    // the next clip has taken over. Old or damaged optional files are harmless.
    Sheet WithSleepTransition(BitmapSource body)
    {
        if (File.Exists(Path.Combine(directory, "doze.png")))
        {
            try
            {
                return new(body, Doze: DecodeImage("doze.png", book.Columns * book.Width,
                    (FallFrames + WakeFrames) / book.Columns * book.Height));
            }
            catch (System.Exception e) when (AssetError(e)) { }
        }
        return new(body);
    }

    int TransitionCell(int frame) => SleepPhase switch
    {
        SleepStage.Waking => FallFrames + frame,
        SleepStage.Returning => turnFrame - frame,
        _ => frame
    };

    // The requested target remains authoritative during a wake. An incoming
    // high priority clip (speech, lift, thinking...) skips the transition.
    bool DeferForWake()
    {
        if (SleepPhase == SleepStage.None) return false;
        if (!active || requested.Id is not ("idle" or "ears"))
        {
            timer.Stop();
            SleepPhase = SleepStage.None;
            return false;
        }
        if (SleepPhase is SleepStage.Waking or SleepStage.Returning) return true;
        turnFrame = FrameIndex;
        // Woken before fully asleep: return from exactly the displayed pose.
        SleepPhase = SleepPhase == SleepStage.Falling ? SleepStage.Returning : SleepStage.Waking;
        StartSegment();
        return true;
    }

    bool AdvanceSleep(long frame)
    {
        if (SleepPhase == SleepStage.Resting)
        {
            if (!playingOnce || frame < Current.Frames) return false;
            SleepPhase = SleepStage.Waking;
            StartSegment();
            return true;
        }
        int count = SleepPhase switch
        {
            SleepStage.Falling => FallFrames,
            SleepStage.Returning => turnFrame + 1,
            _ => WakeFrames
        };
        if (frame < count)
        {
            Draw((int)frame);
            Schedule();
        }
        else if (SleepPhase == SleepStage.Falling)
        {
            SleepPhase = SleepStage.Resting;
            StartSegment();
        }
        else
        {
            timer.Stop();
            SleepPhase = SleepStage.None;
            if (requested == Current) Complete();
            else ApplyRequest();
        }
        return true;
    }
}
