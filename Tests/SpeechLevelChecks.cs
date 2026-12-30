using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Zhaoyue;

internal static class SpeechLevelChecks
{
    static void Check(bool pass, string what)
    {
        if (!pass) throw new InvalidOperationException("PCM mouth: " + what);
    }

    // Synthetic PCM only. No microphone, playback device, network or saved samples.
    internal static void Run()
    {
        static double Tone(int amplitude)
        {
            var samples = new short[960];
            for (int n = 0; n < samples.Length; n++)
                samples[n] = (short)(amplitude * Math.Sin(2 * Math.PI * 250 * n / 24000));
            var bytes = MemoryMarshal.AsBytes(samples.AsSpan());
            byte[] copy = bytes.ToArray();
            double level = SpeechMeter.Measure(bytes);
            Check(bytes.SequenceEqual(copy), "meter changed the original audio");
            return level;
        }

        double quiet = Tone(100), vowel = Tone(1600), loud = Tone(15000);
        Check(quiet == 0 && Tone(0) == 0 && SpeechMeter.Measure([]) == 0, "silence/noise floor");
        Check(vowel is >= .16 and < .64 && loud is >= .64 and <= 1, "mouth thresholds");
        // Negative full scale must not overflow either the RMS accumulator or absolute value.
        short[] full = new short[960];
        Array.Fill(full, short.MinValue);
        Check(SpeechMeter.Measure(MemoryMarshal.AsBytes(full.AsSpan())) == 1, "negative full scale");

        foreach (double speed in new[] { .85, 1.0, 1.18 })
        {
            int size = (int)Math.Round(24000 * speed) / 25;
            var meter = new SpeechMeter();
            var pending = new Queue<SpeechMeter.Block>();
            pending.Enqueue(new(IntPtr.Zero, size, quiet));
            pending.Enqueue(new(IntPtr.Zero, size * 2, vowel));
            pending.Enqueue(new(IntPtr.Zero, size * 2 + 57, loud));
            Check(meter.At(pending, 0) == 0 && meter.At(pending, size - 1) == 0, "queued audio leaked early");
            double first = meter.At(pending, size);
            Check(first is >= .16 and < .64 && first < vowel, "attack did not follow the playing frame");
            pending.Dequeue();
            Check(meter.At(pending, size * 2 - 1) < .64, "next block leaked after release");
            double peak = meter.At(pending, size * 2);
            Check(peak >= .64 && peak <= 1, "short final PCM block");
            long end = size * 2 + 57;
            double release = meter.At(pending, end);
            Check(release > 0 && release < peak, "abrupt release");
            for (int i = 0; i < 6; ++i) meter.At(pending, end);
            Check(meter.At(pending, end) == 0, "mouth left open after stream underflow");
            pending.Enqueue(new(IntPtr.Zero, end + size, loud));
            Check(meter.At(pending, end) >= .64, "speech did not resume");
            Check(new SpeechMeter().At(new(), 0) == 0, "cancelled speech leaked into the next clip");
        }
        Console.WriteLine("PASS PCM mouth levels, playback position, three speeds, silence and release");
    }
}
