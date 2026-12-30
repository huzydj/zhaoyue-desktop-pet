using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

// Fixed game actions only. No general keyboard interface or text stream.
internal sealed class GameInputs
{
    static readonly int[] Slots = Array.ConvertAll(
        new int[] { 'W','A','S','D',32,16,17,'E' }, DeskKeyMap.SlotOf);
    int mask;
    internal bool IsHeld(int slot)
    {
        int i = Array.IndexOf(Slots,slot);
        return i >= 0 && (mask & (1 << i)) != 0;
    }
    internal void Update(int next, Action<int,bool> key, Action<int,bool> button, Action<bool> beat)
    {
        next &= 0x7ff;
        int changed = mask ^ next;
        mask = next;
        for (int i = 0; i < 11; i++)
        {
            int bit = 1 << i;
            if ((changed & bit) == 0) continue;
            bool down = (next & bit) != 0;
            if (i < Slots.Length) key(Slots[i], down);
            else button(i - 7, down);
            if (down) beat(i >= Slots.Length);
        }
    }
}

sealed partial class Desktop
{
    const string GameHelper = "Zhaoyue.GameAssist.exe";
    CancellationTokenSource? gameAssist;
    readonly GameInputs gameInputs = new();
    int gameSide;
    bool gameSideArmed;
    bool gameMotionSeen, gameActionSeen, gameSideSeen, gameConnected, gameFocused;

    void ReportGame(bool connected, bool focused, int mask = 0, bool moved = false)
    {
        if (!talkDiagnostics) return;
        bool changed = gameConnected != connected || gameFocused != focused ||
            (!gameActionSeen && (mask & 255) != 0) || (!gameMotionSeen && moved) || (!gameSideSeen && (mask & 6144) != 0);
        gameActionSeen |= (mask & 255) != 0;
        gameMotionSeen |= moved;
        gameSideSeen |= (mask & 6144) != 0;
        gameConnected = connected;
        gameFocused = focused;
        if (changed) TalkStatus(talkStage);
    }

    void InstallGameAssistMenu(Forms.ContextMenuStrip menu)
    {
        var item = new Forms.ToolStripMenuItem();
        item.Click += (_,_) => ToggleGameAssist();
        item.ToolTipText = "仅在识别的高权限游戏前台使用。通过 Windows 确认后只提升独立助手，退出桌宠后失效。";
        menu.Opening += (_,_) => item.Text = gameAssist == null
            ? "启用高权限游戏助手…" : "关闭高权限游戏助手";
        menu.Items.Add(item);
    }

    (uint pid, byte flags, int version) GameRequest()
    {
        if (hidden || locked || quitting) return default;
        bool rhythm = preferences.Animate && preferences.Rhythm &&
            (Selection == "auto" && inGame || sprite.Desk is { UsesGamepad: false });
        int side = TalkSession == null ? 0 : talkInput.Side;
        byte flags = (byte)((rhythm ? 1 : 0) | (side == 5 ? 2 : side == 6 ? 4 : 0));
        uint pid = flags == 0 ? 0 : DeskActivity.GamePid;
        return pid == 0 ? default : (pid, flags, talkVersion);
    }

    void ResetGameInput()
    {
        gameInputs.Update(0, DesktopKey, DesktopButton, DesktopBeat);
        gameSideArmed = false;
        if (gameSide == 0) return;
        if (talk is { Holding: true } turn && turn.Trigger == gameSide) CancelTalk();
        talkInput.Physical(gameSide, false);
        gameSide = 0;
        PollTalk();
    }

    void ApplyGameInput(byte flags, byte[] reply)
    {
        int mask = BinaryPrimitives.ReadUInt16LittleEndian(reply);
        ReportGame(true,true,mask,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(2)) != 0);
        if ((flags & 1) != 0)
        {
            int dx = BinaryPrimitives.ReadInt16LittleEndian(reply.AsSpan(2));
            int dy = BinaryPrimitives.ReadInt16LittleEndian(reply.AsSpan(4));
            if (dx != 0 || dy != 0) DesktopMove(dx,dy);
            gameInputs.Update(mask, DesktopKey, DesktopButton, DesktopBeat);
        }
        int side = (flags & 2) != 0 ? 5 : (flags & 4) != 0 ? 6 : 0;
        if (side == 0 || side != talkInput.Side) return;
        bool down = (mask & (side == 5 ? 2048 : 4096)) != 0;
        if (!down) gameSideArmed = true;
        if (!gameSideArmed || down == (gameSide != 0)) return;
        gameSide = down ? side : 0;
        talkInput.Physical(side,down);
        PollTalk();
    }

    async void ToggleGameAssist()
    {
        if (gameAssist != null) { gameAssist.Cancel(); return; }
        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","game-dist",GameHelper));
        if (!File.Exists(path)) { ShowNotice("没有找到独立游戏助手，请检查 game-dist。"); return; }
        using var lifetime = new CancellationTokenSource();
        gameAssist = lifetime;
        var ct = lifetime.Token;
        try
        {
            string nonce = Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream($"Zhaoyue.Game.{Environment.ProcessId}.{nonce}",
                PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var helper = await Task.Run(() => Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(path)!,
                WindowStyle = ProcessWindowStyle.Hidden, Arguments = $"{Environment.ProcessId} {nonce}"
            }), ct);
            await pipe.WaitForConnectionAsync(ct).WaitAsync(TimeSpan.FromSeconds(10),ct);
            if (helper == null || !TalkAssistPeer.Matches(pipe,GameHelper,helper.Id,"game-dist")) throw new IOException();
            ShowNotice("游戏助手已连接，仅在高权限游戏前台同步动作。可从托盘关闭。");
            byte[] request = new byte[5], reply = new byte[8];
            (uint pid,byte flags,int version) last = default;
            bool active = false;
            while (!ct.IsCancellationRequested)
            {
                var state = GameRequest();
                if (last != state) { ResetGameInput(); last = state; }
                BinaryPrimitives.WriteUInt32LittleEndian(request,state.pid);
                request[4] = state.flags;
                await pipe.WriteAsync(request,ct);
                await pipe.ReadExactlyAsync(reply,ct).AsTask().WaitAsync(TimeSpan.FromSeconds(2),ct);
                if (ct.IsCancellationRequested) break;
                active = state.pid != 0 && reply[6] == 1 && GameRequest() == state;
                if (active) ApplyGameInput(state.flags,reply);
                else { ResetGameInput(); ReportGame(true,false); }
                await Task.Delay(active ? 16 : 250,ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!quitting) ShowNotice("游戏助手未连接或已断开，已恢复普通输入。");
        }
        finally
        {
            ResetGameInput();
            gameAssist = null;
            ReportGame(false,false);
        }
    }
}
