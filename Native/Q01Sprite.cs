using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Zhaoyue;

// Q01 trial's atlas format. Decode on demand off the dispatcher so a cold
// switch never stalls pointer movement or the next block of streaming audio.
sealed partial class Q01Sprite : Image
{
    internal static bool Installed => File.Exists(Path.Combine(PetPaths.Q01, "actions.json"));
    internal static string DailyForm => Installed || PetPaths.CatInstalled ? "normal" : "classic";

    internal record ActionClip(string Id, string Name, int Frames, bool Loop, string File);
    record Book(int Fps, int Width, int Height, int Columns, ActionClip[] Actions);
    static readonly string[] Required = ["idle", "curious", "ears", "happy", "thinking", "talk",
        "shy", "grumpy", "sleep", "lift", "land", "bye"];
    static string? Fallback(string id) => id switch
    {
        "peek" => "curious",
        "stretch" => "ears",
        "nuzzle" => "shy",
        _ => null
    };

    sealed record Sheet(BitmapSource Body, BitmapSource? Mouths = null, BitmapSource? Doze = null);
    readonly string directory;
    readonly Book book;
    readonly Sheet idle;
    readonly WriteableBitmap surface;
    readonly byte[] pixels;
    readonly int stride;
    readonly Stopwatch clock = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    Sheet atlas;
    Sheet? talk, land;
    ActionClip requested;
    bool loading, once, playingOnce, active;
    int mouth = -1;
    internal event Action? Finished;
    internal event Action? Failed;
    internal IReadOnlyList<ActionClip> Actions => book.Actions;
    internal ActionClip Current { get; private set; }
    internal int FrameIndex { get; private set; } = -1;
    internal long FrameCount { get; private set; }
    internal bool IsAnimating => timer.IsEnabled;
    internal bool Opaque(double x, double y) => x >= 0 && y >= 0 && x < 1 && y < 1 &&
        pixels[(int)(y * book.Height) * stride + (int)(x * book.Width) * 4 + 3] >= 16;

    internal Q01Sprite(string directory)
    {
        this.directory = directory;
        var json = File.ReadAllText(Path.Combine(directory, "actions.json"));
        book = JsonSerializer.Deserialize<Book>(json, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Q01 动作目录为空");
        if (book is not { Fps: 24, Width: 240, Height: 320, Columns: 12, Actions.Length: >= 12 and <= 15 }
            || book.Actions.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name)
                || !Required.Contains(c.Id) && Fallback(c.Id) == null
                || c.Frames is < 1 or > 144 || c.File != c.Id + ".png"
                || c.Loop != (c.Id is "idle" or "thinking" or "talk" or "sleep" or "lift"))
            || book.Actions.DistinctBy(c => c.Id).Count() != book.Actions.Length)
            throw new InvalidDataException("Q01 图集缺失或规格不符");
        book = book with { Actions = book.Actions.Where(c => File.Exists(Path.Combine(directory, c.File))).ToArray() };
        if (Required.Any(id => !book.Actions.Any(c => c.Id == id)))
            throw new InvalidDataException("Q01 缺少基本动作");

        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        stride = book.Width * 4;
        pixels = new byte[book.Height * stride];
        surface = new WriteableBitmap(book.Width, book.Height, 96, 96, PixelFormats.Pbgra32, null);
        Source = surface;
        Current = requested = book.Actions.First(c => c.Id == "idle");
        atlas = idle = Decode(Current);
        Draw(0);
        timer.Tick += (_, _) => Advance((long)(clock.Elapsed.TotalSeconds * book.Fps));
    }

    internal static bool AssetError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or FormatException or NotSupportedException
        or ArgumentException or InvalidOperationException or COMException;

    Sheet Decode(ActionClip clip)
    {
        int rows = (clip.Frames + book.Columns - 1) / book.Columns;
        var body = DecodeImage(clip.File, book.Columns * book.Width, rows * book.Height);
        if (clip.Id == "sleep" && clip.Frames == 120) return WithSleepTransition(body);
        if (clip is { Id: "talk", Frames: 48 } && File.Exists(Path.Combine(directory, "talk-mouths.png")))
        {
            try { return new(body, DecodeImage("talk-mouths.png", 1152, 1152)); }
            catch (Exception error) when (AssetError(error)) { /* Use the original talk animation. */ }
        }
        return new(body);
    }

    BitmapSource DecodeImage(string file, int width, int height)
    {
        using var stream = File.OpenRead(Path.Combine(directory, file));
        BitmapSource image = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad).Frames[0];
        if (image.PixelWidth != width || image.PixelHeight != height)
            throw new InvalidDataException($"{file} 图集尺寸不符");
        if (image.Format != PixelFormats.Pbgra32)
            image = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        image.Freeze();
        return image;
    }

    internal static int MouthFor(double level) => level switch
    {
        < 0 or double.NaN => -1,
        < .16 => 0,
        < .64 => 1,
        _ => 2
    };

    // Sample the latest PCM level at the next animation frame. Audio callbacks
    // don't restart the talk cycle or request extra dispatcher renders.
    internal void SetSpeechLevel(double level) => mouth = MouthFor(level);

    internal void Play(string id, bool singleCycle, bool enabled)
    {
        var next = book.Actions.FirstOrDefault(c => c.Id == id)
            ?? book.Actions.First(c => c.Id == Fallback(id));
        if (requested == next && once == singleCycle && active == enabled) return;
        active = enabled;
        once = singleCycle;
        requested = next;
        if (!enabled) talk = land = null;
        if (!DeferForWake()) ApplyRequest();
    }

    void ApplyRequest()
    {
        var next = requested;
        if (Cached(next) is { } sheet) Start(next, sheet);
        if (!loading && (next != Current || Preload() != null)) LoadLatest();
    }

    // Retain only the two short, latency-sensitive follow-ups in addition
    // to idle and the active sheet. Never accumulate entire preview sequences.
    Sheet? Cached(ActionClip clip) => clip == Current ? atlas : clip.Id switch
    {
        "idle" => idle,
        "talk" => talk,
        "land" => land,
        _ => null
    };

    ActionClip? Preload() => !active || once ? null : Current.Id switch
    {
        "thinking" when talk == null => book.Actions.FirstOrDefault(c => c.Id == "talk" && c.Frames == 48),
        "lift" when land == null => book.Actions.FirstOrDefault(c => c.Id == "land" && c.Frames == 24),
        _ => null
    };

    // At most one decode in flight. An old lift/talk must never replace a
    // newer land/idle after release, cancellation, hiding or a model switch.
    async void LoadLatest()
    {
        loading = true;
        try
        {
            while (true)
            {
                var next = requested != Current ? requested : Preload();
                if (next == null) break;
                try
                {
                    var image = Cached(next) ?? await Task.Run(() => Decode(next));
                    if (active && next is { Id: "talk", Frames: 48 }) talk = image;
                    if (active && next is { Id: "land", Frames: 24 }) land = image;
                    if (requested == next) Start(next, image);
                }
                catch (Exception error) when (AssetError(error))
                {
                    if (requested == Current) break; // Failed speculative decode.
                    if (requested != next) continue;
                    if (Fallback(next.Id) is { } fallback)
                    {
                        requested = book.Actions.First(c => c.Id == fallback);
                        if (requested == Current) Start(Current, atlas);
                        continue;
                    }
                    Failed?.Invoke();
                    return;
                }
            }
        }
        finally { loading = false; }
    }

    void Start(ActionClip clip, Sheet image)
    {
        playingOnce = once || !clip.Loop;
        Current = clip;
        atlas = image;
        SleepPhase = active && image.Doze != null ? SleepStage.Falling : SleepStage.None;
        StartSegment();
    }

    void StartSegment()
    {
        timer.Stop();
        clock.Reset();
        FrameIndex = -1;
        Draw(0);
        if (!active) return;
        clock.Restart();
        Schedule();
        timer.Start();
    }

    internal void Advance(long frame)
    {
        if (!active) return;
        if (SleepPhase != SleepStage.None && AdvanceSleep(frame)) return;
        if (playingOnce && frame >= Current.Frames)
        {
            Complete();
            return;
        }
        Draw((int)(frame % Current.Frames));
        Schedule();
    }

    void Complete()
    {
        timer.Stop();
        clock.Reset();
        // Only the latest requested action may signal completion to the view.
        if (requested != Current) return;
        active = false;
        Finished?.Invoke();
    }

    void Schedule()
    {
        double now = clock.Elapsed.TotalSeconds * book.Fps;
        timer.Interval = TimeSpan.FromMilliseconds(Math.Ceiling((Math.Floor(now) + 1 - now) * 1000 / book.Fps));
    }

    void Draw(int index)
    {
        if (FrameIndex == index) return;
        int cellIndex = TransitionCell(index);
        var cell = new Int32Rect(cellIndex % book.Columns * book.Width, cellIndex / book.Columns * book.Height,
            book.Width, book.Height);
        var source = SleepPhase is SleepStage.Falling or SleepStage.Waking or SleepStage.Returning ? atlas.Doze! : atlas.Body;
        source.CopyPixels(cell, pixels, stride, 0);
        if (mouth >= 0 && atlas.Mouths is { } mouths)
        {
            var patch = new Int32Rect(index % 12 * 96, (mouth * 4 + index / 12) * 96, 96, 96);
            mouths.CopyPixels(patch, pixels, stride, 64 * stride + 72 * 4);
        }
        surface.WritePixels(new Int32Rect(0, 0, book.Width, book.Height), pixels, stride, 0);
        FrameIndex = index;
        FrameCount++;
        OnPoseChanged();
    }
}
