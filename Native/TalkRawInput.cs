using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Zhaoyue;

// One registration per device class on the pet dispatcher. Only the existing
// push-to-talk path receives a key identity. Animation gets visual slots and relative motion.
internal sealed class TalkRawInput : IDisposable
{
    const ushort DesktopPage = 1, Mouse = 2, Keyboard = 6;
    const uint InputSink = 0x100, Remove = 1, ReadInput = 0x10000003;
    static readonly uint DeviceSize = (uint)Marshal.SizeOf<Device>();
    static readonly int HeaderSize = 8 + 2 * IntPtr.Size;
    internal delegate bool Binding(ushort usage, ref IntPtr owner, IntPtr target);
    readonly Binding bind;
    IntPtr mouseWindow, keyboardWindow, talkWindow, rhythmWindow;
    int mouseVk, keyboardVk;
    long nextClick;
    ulong heldSlots;
    internal bool IsHeld(int slot) => (uint)slot < 64 && (heldSlots & (1UL << slot)) != 0;
    enum Edge { None, Pointer, Click, Press, Release }

    internal TalkRawInput() : this(Bind) { }
    internal TalkRawInput(Binding bind) => this.bind = bind;

    internal bool MouseReady => mouseVk != 0 && mouseWindow == talkWindow;
    internal bool KeyboardReady => keyboardVk != 0 && keyboardWindow == talkWindow;
    internal event Action<bool>? Beat;
    internal event Action<int, int>? Motion;
    internal event Action<int, bool>? KeySlot;
    internal event Action<int, bool>? MouseButton;

    internal void Sync(IntPtr hwnd, int mouseVk, int keyboardVk)
    {
        talkWindow = hwnd;
        this.mouseVk = hwnd != IntPtr.Zero && mouseVk is 5 or 6 ? mouseVk : 0;
        this.keyboardVk = hwnd != IntPtr.Zero && keyboardVk is > 0 and < 255 ? keyboardVk : 0;
        Rebind();
    }

    internal void SetRhythm(IntPtr hwnd, bool enabled, bool reset = false)
    {
        var target = enabled ? hwnd : IntPtr.Zero;
        if (rhythmWindow != target || reset)
        {
            rhythmWindow = target;
            heldSlots = 0;
            nextClick = 0;
        }
        Rebind();
    }

    void Rebind()
    {
        bind(Mouse, ref mouseWindow, mouseVk != 0 ? talkWindow : rhythmWindow);
        bind(Keyboard, ref keyboardWindow, keyboardVk != 0 ? talkWindow : rhythmWindow);
    }

    static bool Bind(ushort usage, ref IntPtr owner, IntPtr target)
    {
        if (owner == target) return true;
        // Windows permits only one registration per class in this process.
        // Never take over another window's registration or remove it on exit.
        Span<Device> entries = stackalloc Device[16];
        uint count = (uint)entries.Length;
        uint found = GetRegisteredRawInputDevices(ref entries[0], ref count, DeviceSize);
        if (found > entries.Length) return false;
        bool ours = false;
        foreach (ref readonly var entry in entries[..(int)found])
        {
            if (entry.Page != DesktopPage || (entry.Usage != usage && entry.Usage != 0)) continue;
            if (owner == IntPtr.Zero || entry.Window != owner || entry.Flags != InputSink || entry.Usage != usage)
            {
                owner = IntPtr.Zero;
                return false;
            }
            ours = true;
        }
        if (!ours) owner = IntPtr.Zero;
        if (owner == target) return true;
        var device = new Device { Page = DesktopPage, Usage = usage,
            Flags = target == IntPtr.Zero ? Remove : InputSink, Window = target };
        if (!RegisterRawInputDevices(ref device, 1, DeviceSize)) return false;
        owner = target;
        return true;
    }

    internal bool TryRead(IntPtr rawHandle, out int vk, out bool down)
    {
        vk = 0;
        down = false;
        if (rawHandle == IntPtr.Zero || (mouseWindow == IntPtr.Zero && keyboardWindow == IntPtr.Zero)) return false;
        // Fixed-size mouse and keyboard packets fit in 48 bytes on Windows x64.
        Span<byte> packet = stackalloc byte[48];
        uint size = (uint)packet.Length;
        uint length = GetRawInputData(rawHandle, ReadInput, ref packet[0], ref size, (uint)HeaderSize);
        return length <= packet.Length && ReadPacket(packet[..(int)length], Environment.TickCount64, out vk, out down);
    }

    internal bool ReadPacket(ReadOnlySpan<byte> packet, long now, out int vk, out bool down)
    {
        bool talk = Decode(packet, MouseReady ? mouseVk : 0, KeyboardReady ? keyboardVk : 0,
            out vk, out down, out var edge);
        if (rhythmWindow == IntPtr.Zero) return talk;

        if (edge is Edge.Pointer or Edge.Click && mouseWindow != IntPtr.Zero)
        {
            // Forward relative motion synchronously, without storing any pointer position.
            // MOUSE_MOVE_ABSOLUTE identifies tablet / remote absolute coordinates.
            var mouse = packet[HeaderSize..];
            if (Motion is { } move && (mouse[0] & 1) == 0)
            {
                int dx = BinaryPrimitives.ReadInt32LittleEndian(mouse[12..]);
                int dy = BinaryPrimitives.ReadInt32LittleEndian(mouse[16..]);
                if (dx != 0 || dy != 0) move(dx, dy);
            }
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(mouse[4..]);
            // Five independent pairs of down/up flags may share one packet.
            for (int button = 1, bit = 1; button <= 5 && flags != 0; button++, bit <<= 2)
            {
                if ((flags & bit) != 0) MouseButton?.Invoke(button, true);
                if ((flags & (bit << 1)) != 0) MouseButton?.Invoke(button, false);
            }
            if ((flags & 0xc00) != 0) MouseButton?.Invoke(0, true); // wheel pulse, independent of middle hold
            if (edge == Edge.Click && now >= nextClick)
            {
                nextClick = now + 50; // only the generic alternating-paw beat is throttled
                Beat?.Invoke(true);
            }
        }
        else if (edge is Edge.Press or Edge.Release && keyboardWindow != IntPtr.Zero)
        {
            int slot = DeskKeyMap.SlotOf(BinaryPrimitives.ReadUInt16LittleEndian(packet[(HeaderSize + 6)..]));
            // Unmapped keys share one anonymous beat. Repeats never mask a different slot.
            ulong bit = 1UL << (slot < 0 ? 63 : slot);
            bool pressed = edge == Edge.Press;
            if (((heldSlots & bit) != 0) == pressed) return talk;
            heldSlots ^= bit;
            if (slot >= 0) KeySlot?.Invoke(slot, pressed);
            if (pressed) Beat?.Invoke(false);
        }
        return talk;
    }

    internal static bool Decode(ReadOnlySpan<byte> packet, int mouseVk, int keyboardVk, out int vk, out bool down) =>
        Decode(packet, mouseVk, keyboardVk, out vk, out down, out _);

    static bool Decode(ReadOnlySpan<byte> packet, int mouseVk, int keyboardVk, out int vk, out bool down, out Edge edge)
    {
        vk = 0;
        down = false;
        edge = Edge.None;
        if (packet.Length < HeaderSize) return false;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]);
        if (size < HeaderSize || size > packet.Length) return false;
        var data = packet[HeaderSize..(int)size];
        if (type == 0 && data.Length >= 24)
        {
            // RAWMOUSE.usButtonFlags is aligned to the ulButtons union at +4.
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
            edge = (flags & 0x155) != 0 ? Edge.Click : Edge.Pointer;
            if (mouseVk is not (5 or 6)) return false;
            int press = mouseVk == 5 ? 0x40 : 0x100;
            int release = press << 1;
            if ((flags & (press | release)) == 0) return false;
            vk = mouseVk;
            down = (flags & release) == 0;
            return true;
        }
        if (type != 1 || data.Length < 16 || BinaryPrimitives.ReadUInt16LittleEndian(data) == 0xff ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) == 0xff) return false;
        edge = (BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) & 1) == 0 ? Edge.Press : Edge.Release;
        if (keyboardVk is <= 0 or >= 255 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) != keyboardVk) return false;
        vk = keyboardVk;
        down = edge == Edge.Press;
        return true;
    }

    public void Dispose()
    {
        rhythmWindow = IntPtr.Zero;
        heldSlots = 0;
        Beat = null;
        Motion = null;
        KeySlot = MouseButton = null;
        Sync(IntPtr.Zero, 0, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Device
    {
        internal ushort Page, Usage;
        internal uint Flags;
        internal IntPtr Window;
    }

    [DllImport("user32")] static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32")] static extern uint GetRegisteredRawInputDevices(ref Device first, ref uint count, uint size);
    [DllImport("user32")] static extern uint GetRawInputData(IntPtr handle, uint command, ref byte data, ref uint size, uint headerSize);
}
