using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

internal sealed partial class BongoSkin
{
    // L/R always mean the character's own hands. Mver removes the original
    // hand on a down pose, then supplies its replacement as a separate PNG.
    sealed record Binding(ulong Mask, Layer Hand);
    sealed record Mver(string Mode, Binding[] Left, Binding[] Right, Layer[] Mouse, Layer[] LX, Layer[] RX);
    readonly Mver? motion;
    const int Grid = 5;

    Mver ReadMver(string folder, JsonElement profile)
    {
        string? mode = profile.TryGetProperty("mode", out var value) ? value.GetString() : null;
        if (mode is not ("standard" or "keyboard" or "gamepad") || width != 480 || height != 480)
            throw new InvalidDataException("不支持的 Mver 布局或画布尺寸。");
        // Mver button indices: A B X Y LB RB LT RT L3 R3 left right up down.
        int[] padButtons = [0x1000, 0x2000, 0x4000, 0x8000, 0x100, 0x200, 1 << 16, 1 << 17,
            0x40, 0x80, 4, 8, 1, 2];
        int budget = 0;
        Layer Part(string name)
        {
            var image = Read(folder, name, trim: true);
            budget += image.Alpha.Length;
            if (budget > 12 * 1024 * 1024) throw new InvalidDataException("Mver 活动图层过大。");
            return image;
        }
        Binding[] Bindings(string side)
        {
            if (!profile.TryGetProperty(side, out var list) || list.ValueKind != JsonValueKind.Array ||
                list.GetArrayLength() > 64) throw new InvalidDataException("Mver 手部图层列表无效。");
            var hands = new Binding[list.GetArrayLength()];
            int index = 0;
            foreach (var item in list.EnumerateArray())
            {
                int code = item.GetInt32();
                int slot = DeskKeyMap.SlotOf(code);
                ulong mask = mode == "gamepad" ? (uint)code < padButtons.Length ? (ulong)padButtons[code] : 0
                    : (uint)slot < 64 ? 1UL << slot : 0;
                hands[index] = new(mask, Part($"{side}-{index}.png"));
                index++;
            }
            return hands;
        }
        Layer[] Axis(string name, int states)
        {
            var layers = new Layer[Grid * Grid * states];
            for (int i = 0; i < layers.Length; i++) layers[i] = Part($"{name}-{i}.png");
            return layers;
        }
        return new(mode, Bindings("left"), Bindings("right"),
            mode == "standard" ? Axis("mouse", 3) : [],
            mode == "gamepad" ? Axis("stickL", 2) : [],
            mode == "gamepad" ? Axis("stickR", 2) : []);
    }

    void DrawMver(DrawingContext dc, DeskPose p, bool blink)
    {
        visible.Clear();
        var m = motion!;
        ulong active = UsesGamepad ? (ulong)p.Pad.Buttons | (p.Pad.LT > 0 ? 1UL << 16 : 0)
            | (p.Pad.RT > 0 ? 1UL << 17 : 0) : p.HeldSlots;
        ulong primary = !UsesGamepad && (uint)p.KeySlot < 64 ? (1UL << p.KeySlot) & active : 0;
        Layer? Held(Binding[] hands)
        {
            Layer? held = null;
            foreach (var b in hands)
            {
                if ((b.Mask & primary) != 0) return b.Hand;
                if ((b.Mask & active) != 0) held ??= b.Hand;
            }
            return held;
        }
        var l = Held(m.Left);
        var r = Held(m.Right);
        int bits = (l == null ? 0 : 1) | (r == null ? 0 : 2) | (blink && poses!.Length == 8 ? 4 : 0);
        Paint(dc, poses![bits], canvas);
        static int Cell(double v) => (int)Math.Round((Math.Clamp(v, -1, 1) + 1) * ((Grid - 1) / 2));
        void Axis(Layer[] layers, double x, double y, int state)
        {
            int index = (state * Grid + Cell(y)) * Grid + Cell(x);
            if (index != Grid * Grid / 2) Paint(dc, layers[index], canvas);
        }
        if (UsesGamepad)
        {
            if (l == null) Axis(m.LX, p.Pad.LX, p.Pad.LY, (p.Pad.Buttons & 0x40) != 0 ? 1 : 0);
            if (r == null) Axis(m.RX, p.Pad.RX, p.Pad.RY, (p.Pad.Buttons & 0x80) != 0 ? 1 : 0);
        }
        else if (m.Mode == "standard")
            Axis(m.Mouse, p.MouseX, -p.MouseY, (p.MouseButtons & 1) != 0 ? 1 : (p.MouseButtons & 2) != 0 ? 2 : 0);
        Paint(dc, l, canvas);
        Paint(dc, r, canvas);
    }

    // Keep only the occupied area of a hand or analog delta in the cache.
    static Layer TrimLayer(byte[] pixels, byte[] alpha, int w, int h)
    {
        int left = w, top = h, right = -1, bottom = -1;
        for (int i = 0; i < alpha.Length; i++)
        {
            if (alpha[i] == 0) continue;
            int x = i % w, y = i / w;
            left = Math.Min(x, left); top = Math.Min(y, top);
            right = Math.Max(right, x); bottom = Math.Max(bottom, y);
        }
        if (right < left) left = top = right = bottom = 0;
        int cols = right - left + 1, rows = bottom - top + 1;
        var cropped = new byte[cols * rows * 4];
        var opacity = new byte[cols * rows];
        for (int y = 0; y < rows; y++)
        {
            int offset = (y + top) * w + left;
            Array.Copy(pixels, offset * 4, cropped, y * cols * 4, cols * 4);
            Array.Copy(alpha, offset, opacity, y * cols, cols);
        }
        var image = BitmapSource.Create(cols, rows, 96, 96, PixelFormats.Pbgra32, null, cropped, cols * 4);
        image.Freeze();
        return new(image, opacity, new Rect((double)left / w, (double)top / h, (double)cols / w, (double)rows / h));
    }
}
