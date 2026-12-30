using System;
using System.Threading;
using System.Windows.Threading;
using System.Windows;

namespace Zhaoyue;

internal static class RunChecks
{
    [STAThread]
    static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--bridge-pair") >= 0)
            return args.Length == 1 ? BridgePairChecks.Run().GetAwaiter().GetResult() : 1;
        if (args is ["--lite-ptt-replay",var file,"--studio"]) return LiteTalkChecks.DesktopReplay(file);
        if (args is ["--studio-check", "--studio"]) return StudioChecks.Run();
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        int result = 1;
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                if (args is ["--lite-replay", var frames, var root, var report])
                {
                    await LiteReplayChecks.Run(frames, root, report);
                    result = 0;
                    return;
                }
                if (args is ["--desk-quality", var target])
                {
                    await FormChecks.Quality(target);
                    result = 0;
                    return;
                }
                if (args is ["--streaming-asr",var wav])
                {
                    await StreamingChecks.Run(wav);
                    result = 0;
                    return;
                }
                if (args is ["--sprite"] or ["--sprite", _])
                {
                    await SpriteChecks.Run(args.Length == 2 ? args[1] : null);
                    result = 0;
                    return;
                }
                if (args is ["--cat-proof", var output])
                {
                    await CatProof.Run(output);
                    result = 0;
                    return;
                }
                if (args is ["--code-only"])
                {
                    _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    await CodeOnlyChecks.Run();
                    Console.WriteLine("PASS --code-only");
                    result = 0;
                    return;
                }
                if (args is ["--avatar"] or ["--avatar", _] or ["--avatar", _, _])
                {
                    await AvatarChecks.Run(args);
                    Console.WriteLine("PASS --avatar");
                    result = 0;
                    return;
                }
                if (args is ["--lite-proof"])
                {
                    await LiteProof.Run();
                    LiteMemoryChecks.Run();
                    await VisionSettingsChecks.Run();
                    await LiteSetupChecks.Run();
                    await LiteTalkChecks.Run();
                    await LiteCompanionChecks.Run();
                    result = 0;
                    return;
                }
                if (args is ["--sleep"])
                {
                    if (!Q01Sprite.Installed)
                    {
                        Console.WriteLine("SKIP --sleep (optional Q01/actions.json not installed)");
                        result = 0;
                        return;
                    }
                    await SleepChecks.Run();
                    Console.WriteLine("PASS --sleep");
                    result = 0;
                    return;
                }
                if (args is ["--bongo-proof", var packs, var board])
                {
                    BongoSkinChecks.Proof(packs, board);
                    Console.WriteLine("PASS --bongo-proof");
                    result = 0;
                    return;
                }
                if (args is ["--desk-render" or "--desk-stills", var destination])
                {
                    FormChecks.Render(destination, args[0] == "--desk-stills");
                    result = 0;
                    return;
                }
                if (args is ["--vpet"] or ["--bongo"] or ["--desk-input"] or ["--forms"])
                {
                    if (args[0] is "--vpet" or "--forms") VPetChecks.Run();
                    if (args[0] is "--bongo" or "--forms") BongoSkinChecks.Run();
                    if (args[0] is "--desk-input" or "--forms") DeskActivityChecks.Run();
                    if (args[0] == "--forms") await FormChecks.Run();
                    Console.WriteLine("PASS " + args[0]);
                    result = 0;
                    return;
                }
                if (args is ["--mic-check"])
                {
                    // Opt-in, one short capture using the real desktop recorder.
                    // No transcriber, network, audio playback or audio file.
                    byte[] samples;
                    using (var mic = new Microphone())
                    {
                        await System.Threading.Tasks.Task.Delay(2000);
                        samples = mic.Finish();
                    }
                    int peak = 0;
                    long power = 0;
                    for (int i = 0; i + 1 < samples.Length; i += 2)
                    {
                        int n = BitConverter.ToInt16(samples, i);
                        peak = Math.Max(peak, Math.Abs(n));
                        power += n * n;
                    }
                    Array.Clear(samples);
                    Console.WriteLine($"PCM bytes={samples.Length} peak={peak} rms={Math.Sqrt(power / (double)Math.Max(1, samples.Length / 2)):F1}");
                    result = samples.Length >= Microphone.SampleRate && peak > 0 ? 0 : 1;
                    return;
                }
                if (args is ["--game-probe", var processId])
                {
                    await RawPacketChecks.ProbeGame(int.Parse(processId));
                    result = 0;
                    return;
                }
                if (args is ["--side-probe"])
                {
                    await RawPacketChecks.ProbeButtons();
                    result = 0;
                    return;
                }
                if (args is ["--audio-coordination"] || args.Length == 0)
                {
                    await DesktopAudioChecks.Run();
                    Console.WriteLine("PASS desktop capture, playback, room handoff, route and offline compatibility");
                    if (args.Length > 0) { result = 0; return; }
                }
                if (args is ["--room-ptt"])
                {
                    await PushToTalkChecks.Run();
                    Console.WriteLine("PASS room microphone protocol, hold, cancellation and transcription");
                    result = 0;
                    return;
                }
                if (args is ["--talk-input"])
                {
                    HotkeyChecks.Run();
                    RawPacketChecks.Run();
                    RawPacketChecks.Registration();
                    await PushToTalkChecks.Run();
                    Console.WriteLine("PASS talk input, raw packets, Windows registration and teardown");
                    result = 0;
                    return;
                }
                if (args is ["--drag"] || args.Length == 0)
                {
                    DragMotionChecks.Run();
                    Console.WriteLine("PASS drag motion");
                    if (args.Length > 0) { result = 0; return; }
                }
                if (args is ["--presence"])
                {
                    await PresenceChecks.Run();
                    Console.WriteLine("PASS presence");
                    result = 0;
                    return;
                }
                if (args is ["--speech-level"] || args.Length == 0)
                {
                    SpeechLevelChecks.Run();
                    Console.WriteLine("PASS playback envelope");
                    if (args.Length > 0) { result = 0; return; }
                }
                if (args is ["--speech"] || args.Length == 0)
                {
                    await CompanionSpeechChecks.Run();
                    Console.WriteLine("PASS companion speech");
                    if (args.Length > 0) { result = 0; return; }
                }
                if (args is ["--live-event-voice"])
                {
                    await LiveEventChecks.Run(true, voice: true);
                    result = 0;
                    return;
                }
                if (args is ["--live-events"] or ["--live-event-probe"])
                {
                    await LiveEventChecks.Run(args[0] == "--live-event-probe");
                    result = 0;
                    return;
                }
                if (args is ["--session"])
                {
                    ScheduleChecks.Run();
                    await SessionChecks.Run();
                    await EventSessionChecks.Run();
                    Console.WriteLine("PASS local observation protocol, manual questions, privacy and lifecycle");
                    result = 0;
                    return;
                }
                bool eventsOnly = Array.IndexOf(args, "--events") >= 0;
                if (eventsOnly || args.Length == 0)
                {
                    EventFrameChecks.Run();
                    ScheduleChecks.Run();
                    await BattleChecks.Run();
                    await EventSessionChecks.Run();
                    Console.WriteLine("PASS game events, battle cadence and key frames");
                    if (eventsOnly) { result = 0; return; }
                }
                if (args is ["--local-vision-model", var components])
                {
                    await LocalVisionChecks.Live(components);
                    result = 0;
                    return;
                }
                if (args is ["--vision-switch-live", var switchRoot])
                {
                    await VisionSwitchChecks.Run(switchRoot);
                    result = 0;
                    return;
                }
                if (Array.IndexOf(args, "--local-vision") >= 0)
                {
                    await LocalVisionChecks.Run();
                    Console.WriteLine("PASS local vision lifecycle");
                    result = 0;
                    return;
                }
                await LaunchChecks.Run();
                Console.WriteLine("PASS single-instance reveal");
                await AgentChecks.Run();
                Console.WriteLine("PASS local agent activity");
                await LocalVisionChecks.Run();
                Console.WriteLine("PASS local vision lifecycle");
                await LocalScreenChecks.Run();
                await DirectWindowChecks.Run();
                Console.WriteLine("PASS native screen, region and window checks");
                if (Array.IndexOf(args, "--desktop") >= 0)
                {
                    await LocalScreenChecks.RunDesktop();
                    Console.WriteLine("PASS native region color card");
                    await DirectWindowChecks.RunDesktop();
                    Console.WriteLine("PASS direct window color card");
                }
                await InteractionChecks.Run();
                Console.WriteLine("PASS chat interactions");
                BehaviorChecks.Run();
                Console.WriteLine("PASS pet behavior priority, expiry and expressions");
                await PresenceChecks.Run();
                Console.WriteLine("PASS presence");
                DeliveryChecks.Run();
                Console.WriteLine("PASS delivery");
                HotkeyChecks.Run();
                RawPacketChecks.Run();
                Console.WriteLine("PASS opt-in global hotkeys");
                await PushToTalkChecks.Run();
                Console.WriteLine("PASS push to talk");
                PointerChecks.Run();
                Console.WriteLine("PASS preview markers");
                await SessionChecks.Run();
                Console.WriteLine("PASS session and privacy");
                await VisualChecks.Run(args.Length == 2 && args[0] == "--render" ? args[1] : null);
                Console.WriteLine("PASS WPF panel and chat layout");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
        }));
        Dispatcher.Run();
        return result;
    }
}

