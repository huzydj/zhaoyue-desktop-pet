using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Rect = System.Drawing.Rectangle;

namespace Zhaoyue;

sealed partial class Desktop
{
    static readonly (string Title, string Id)[] FormNames =
    [
        (Q01Sprite.Installed ? "日常 · 昭玥 Q01" : PetPaths.CatInstalled ? "日常 · 月牙猫" : AnimatedPet.HasLayers ? "日常 · 经典七层" : "日常 · 星球", "normal"), ("趴桌 · 键鼠", "desk"), ("游戏 · 双摇杆", "game"),
        ("自动 · 日常 Q 版 / 游戏随输入", "auto"), (AnimatedPet.HasLayers ? "经典七层" : "经典 · 星球", "classic")
    ];
    static readonly (string Title, string Clip)[] StageActions =
    [
        ("待机", "idle"), ("思考", "thinking"), ("说话", "talk"), ("庆祝", "happy"),
        ("提醒", "ears"), ("好奇", "curious"), ("害羞", "shy"), ("打盹", "sleep"),
        ("挥手", "bye"), ("伸懒腰", "stretch"), ("鼓脸", "grumpy")
    ];
    readonly DispatcherTimer formTimer = new(DispatcherPriority.Background);
    readonly DispatcherTimer padTimer = new(DispatcherPriority.Background);
    PadPose latestPad;
    int switchingSlot = -1;
    Point grip;
    bool selectingSkin, transparent;
    bool inGame;
    long checkAt, lastKeyAt, lastPadAt;
    string Selection => preferences.Classic ? "classic" : preferences.Form;
    const string BeatTitle = "键鼠节奏与手柄联动";
    const string PassTitle = "整只穿透（托盘可解除）";

    internal static Point RelativeGrip(Point mouse, Rect bounds) =>
        new((mouse.X - bounds.Left) / Math.Max(1, bounds.Width), (mouse.Y - bounds.Top) / Math.Max(1, bounds.Height));

    internal static Point DragOrigin(Point mouse, Point fraction, int width, int height) =>
        new(Math.Round(mouse.X - fraction.X * width), Math.Round(mouse.Y - fraction.Y * height));

    void MoveDrag(Point point)
    {
        var r = Bounds(pet);
        Point target = DragOrigin(point, grip, r.Width, r.Height);
        Move(pet, (int)target.X, (int)target.Y);
    }

    string? LoadInitialForm(bool studio)
    {
        var desired = studio && !File.Exists(Path.Combine(Backend.DirectoryPath, PreferencesFile)) ? "desk" : Selection;
        if (desired is ("cat-sprite" or "cat-daily" or "cat-desk" or "cat-game") && !PetPaths.CatInstalled)
        {
            desired = "normal";
            preferences = preferences with { Form = desired };
        }
        if (desired is "cat-sprite" or "sprite" or "cat-daily" or "cat-desk" or "cat-game" or "vpet" or "bongo" or "desk" or "game" or "live2d")
        {
            try
            {
                LoadForm(desired, null);
                if (desired != Selection) preferences = preferences with { Form = desired, Classic = false };
                return null;
            }
            catch (Exception error) when (FormError(error))
            {
                sprite.UseModel(true);
                preferences = preferences with { Form = sprite.Form, PassThrough = false };
                return "上次选择的外观不可用，已恢复内置外观。 " + error.Message;
            }
        }
        sprite.UseModel(!preferences.Classic);
        sprite.Png?.SetCloseUp(preferences.SpriteCloseUp);
        return !preferences.Classic && Q01Sprite.Installed && sprite.Model == null ? "未找到可用的 Q01 动作图集，已使用经典外观。" : null;
    }

    void UseKeyboardMouse()
    {
        if (!inGame || Selection != "auto") return;
        lastKeyAt = Environment.TickCount64;
        if (sprite.Form != "desk" && checkAt != 0)
        {
            checkAt = 0;
            formTimer.Interval = TimeSpan.FromMilliseconds(1);
        }
    }

    void DesktopBeat(bool mouse)
    {
        if (!mouse) UseKeyboardMouse();
        if (sprite.Desk is { UsesGamepad: false } d) d.Beat(mouse);
    }

    void DesktopMove(int dx, int dy)
    {
        if (inGame && sprite.Form == "game" && DeskActivity.MouseIntent(Environment.TickCount64, lastPadAt, dx, dy))
            UseKeyboardMouse();
        if (sprite.Desk is { UsesGamepad: false } d) d.MoveMouse(dx, dy);
    }

    void DesktopKey(int slot, bool down)
    {
        if (sprite.Desk is { UsesGamepad: false } d) d.PressKeySlot(slot, down);
        else if (down && Selection == "auto") switchingSlot = slot;
    }

    void DesktopButton(int btn, bool down)
    {
        if (down && !(btn is 4 or 5 && talkInput.Side == btn + 1)) UseKeyboardMouse();
        if (sprite.Desk is { UsesGamepad: false } d) d.PressMouseButton(btn, down);
    }

    void InitForms()
    {
        talkRaw.Beat += DesktopBeat;
        talkRaw.Motion += DesktopMove;
        talkRaw.KeySlot += DesktopKey;
        talkRaw.MouseButton += DesktopButton;
        padTimer.Interval = TimeSpan.FromMilliseconds(16);
        padTimer.Tick += (_, _) => SampleAutoPad();
        formTimer.Tick += (_, _) => FormTick();
        SyncRhythm();
        FormTick();
        formTimer.Start();
    }

    MenuItem FormMenu()
    {
        var root = new MenuItem { Header = "陪伴形态", Icon = Symbol("\uE771") };
        foreach (var (title, mode) in FormNames)
            root.Items.Add(MenuAction(title, () => ChooseForm(mode), Selection == mode));
        root.Items.Add(new Separator());
        var beat = MenuAction(BeatTitle, ToggleRhythm, preferences.Rhythm);
        beat.ToolTip = "自动模式仅在 NVIDIA App 识别的游戏前台联动。键鼠与 XInput 手柄随操作切换，输入仅在本机驱动动画。";
        root.Items.Add(beat);
        root.Items.Add(MenuAction("透明处穿透", TogglePixels, preferences.PixelHit));
        root.Items.Add(MenuAction(PassTitle, TogglePass, preferences.PassThrough));
        root.Items.Add(new Separator());
        AddSkins((label, action, selected) => root.Items.Add(MenuAction(label, action, selected)));
        return root;
    }

    internal sealed record SkinEntry(string Name, string Kind, string Path);

    internal static SkinEntry[] ReadSkinMenu()
    {
        try
        {
            var items = Backend.Read<SkinEntry[]>("native-skins.json") ?? [];
            return Array.FindAll(items, entry => entry is { Kind: "vpet" or "bongo" }
                && !string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(entry.Path)
                && Path.IsPathFullyQualified(entry.Path) && Uri.TryCreate(entry.Path, UriKind.Absolute, out var uri)
                && uri.IsFile && !uri.IsUnc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    void AddSkins(Action<string, Action, bool?> add)
    {
        if (PetPaths.CatInstalled && Q01Sprite.Installed)
        {
            add("月牙猫 · 日常", () => ChooseForm("cat-daily"), Selection == "cat-daily");
            add("月牙猫 · 键鼠", () => ChooseForm("cat-desk"), Selection == "cat-desk");
            add("月牙猫 · 双摇杆", () => ChooseForm("cat-game"), Selection == "cat-game");
        }
        if (File.Exists(PetPaths.CatSprite))
            add("月牙猫 · PNG 对话", () => ChooseForm("cat-sprite"), Selection == "cat-sprite");
        if (preferences.SpritePath != null)
            add("上次的 PNG 对话形象", () => ChooseForm("sprite"), Selection == "sprite");
        if (sprite.Png?.HasViewport == true)
            add("PNG 对话近景", () =>
            {
                if (SavePreferences(preferences with { SpriteCloseUp = !preferences.SpriteCloseUp }))
                    sprite.Png?.SetCloseUp(preferences.SpriteCloseUp);
            }, preferences.SpriteCloseUp);
        add("选择 PNG 对话形象…", () => PickSkin("sprite"), null);
        bool hasVPet = false, hasBongo = false;
        foreach (var skin in ReadSkinMenu())
        {
            bool last = string.Equals(skin.Path, skin.Kind == "vpet" ? preferences.VPetPath : preferences.BongoPath,
                StringComparison.OrdinalIgnoreCase);
            if (last && skin.Kind == "vpet") hasVPet = true;
            if (last && skin.Kind == "bongo") hasBongo = true;
            add(skin.Name, () => ChooseForm(skin.Kind, skin.Path), last && Selection == skin.Kind);
        }
        if (!hasVPet && preferences.VPetPath != null) add("上次的 VPet 皮肤", () => ChooseForm("vpet"), Selection == "vpet");
        if (!hasBongo && preferences.BongoPath != null) add("上次的节奏皮肤", () => ChooseForm("bongo"), Selection == "bongo");
        if (preferences.Live2DPath != null) add("上次的 Live2D 模型", () => ChooseForm("live2d"), Selection == "live2d");
        if (sprite.Avatar != null)
        {
            add("Live2D 近景", () =>
            {
                if (SavePreferences(preferences with { Live2DCloseUp = !preferences.Live2DCloseUp }))
                    sprite.Avatar?.SetCloseUp(preferences.Live2DCloseUp);
            }, preferences.Live2DCloseUp);
        }
        add("选择 Live2D 模型文件夹…", () => PickSkin("live2d"), null);
        add("选择 VPet 动作文件夹…", () => PickSkin("vpet"), null);
        add("选择 Bongo Cat 皮肤文件夹…", () => PickSkin("bongo"), null);
    }

    void InstallFormMenu()
    {
        var root = new Forms.ToolStripMenuItem("陪伴形态");
        menu.Items.Add(root);
        menu.Opening += (_, _) =>
        {
            while (root.DropDownItems.Count > 0)
            {
                var old = root.DropDownItems[0];
                root.DropDownItems.RemoveAt(0);
                old.Dispose();
            }
            void Add(string title, Action invoke, bool? selected)
            {
                var item = new Forms.ToolStripMenuItem(title) { Checked = selected == true };
                item.Click += (_, _) => invoke();
                root.DropDownItems.Add(item);
            }
            foreach (var (title, mode) in FormNames) Add(title, () => ChooseForm(mode), Selection == mode);
            root.DropDownItems.Add(new Forms.ToolStripSeparator());
            Add(BeatTitle, ToggleRhythm, preferences.Rhythm);
            Add("透明处穿透", TogglePixels, preferences.PixelHit);
            Add(PassTitle, TogglePass, preferences.PassThrough);
            root.DropDownItems.Add(new Forms.ToolStripSeparator());
            AddSkins(Add);
        };
    }

    void ToggleRhythm()
    {
        var target = preferences with { Rhythm = !preferences.Rhythm };
        if (!SavePreferences(target) && !target.Rhythm) preferences = target;
        SyncRhythm();
    }

    void TogglePixels()
    {
        if (SavePreferences(preferences with { PixelHit = !preferences.PixelHit })) FormTick();
    }

    void TogglePass()
    {
        var target = preferences with { PassThrough = !preferences.PassThrough };
        if (!SavePreferences(target) && !target.PassThrough) preferences = target;
        FormTick();
        if (preferences.PassThrough) ShowNotice("已穿透。右键托盘图标 → 陪伴形态可解除。");
    }

    void PickSkin(string kind)
    {
        selectingSkin = true;
        try
        {
            if (kind == "sprite")
            {
                var file = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "选择本机 PNG 对话清单", Filter = "PNG 对话清单|*.sprite.json"
                };
                if (file.ShowDialog() == true) ChooseForm(kind, file.FileName);
                return;
            }
            var picker = new Microsoft.Win32.OpenFolderDialog
            {
                Title = kind == "live2d" ? "选择含一个 .model3.json 的本地文件夹" : kind == "vpet" ? "选择解压后的 VPet 角色或模组目录（仅图片）" :
                    "选择含 skin.json 的皮肤、mania、4K、7K 或离线转换目录"
            };
            if (picker.ShowDialog() == true) ChooseForm(kind, picker.FolderName);
        }
        finally { selectingSkin = false; }
    }

    void ChooseForm(string mode, string? path = null)
    {
        if (pressed || dragging || quitting) return;
        string target = mode == "auto" ? "normal" : mode;
        if (!ApplyForm(target, path)) return;
        inGame = false;
        checkAt = 0;
        lastKeyAt = lastPadAt = 0;
        SavePreferences(preferences with
        {
            Form = mode is "auto" or "normal" ? mode : sprite.Form, Classic = mode == "classic",
            SpritePath = mode == "sprite" ? path ?? preferences.SpritePath : preferences.SpritePath,
            Live2DPath = mode == "live2d" ? path ?? preferences.Live2DPath : preferences.Live2DPath,
            VPetPath = mode == "vpet" ? path ?? preferences.VPetPath : preferences.VPetPath,
            BongoPath = mode == "bongo" ? path ?? preferences.BongoPath : preferences.BongoPath
        });
        SyncRhythm();
    }

    static bool FormError(Exception error) => Q01Sprite.AssetError(error) ||
        error is OverflowException or System.ComponentModel.Win32Exception;

    void LoadForm(string mode, string? path)
    {
        if (mode is "vpet" or "bongo" or "live2d" or "sprite")
        {
            path ??= mode == "sprite" ? preferences.SpritePath : mode == "live2d" ? preferences.Live2DPath : mode == "vpet" ? preferences.VPetPath : preferences.BongoPath;
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || new Uri(path).IsUnc)
                throw new InvalidDataException("请选择本地皮肤目录。");
        }
        sprite.UseForm(mode, path);
        sprite.Png?.SetCloseUp(preferences.SpriteCloseUp);
        sprite.Avatar?.SetCloseUp(preferences.Live2DCloseUp);
    }

    bool ApplyForm(string mode, string? path = null, bool automatic = false)
    {
        try
        {
            StopDragMotion();
            var previousDesk = sprite.Desk;
            LoadForm(mode, path);
            ResizeForm();
            SyncRhythm(reset: !automatic && previousDesk != sprite.Desk);
            return true;
        }
        catch (Exception error) when (FormError(error))
        {
            ShowNotice("无法使用这个外观。 " + error.Message);
            return false;
        }
    }

    void SyncRhythm(bool reset = false)
    {
        bool active = preferences.Animate && preferences.Rhythm && !hidden && !quitting && !locked;
        bool automatic = Selection == "auto" && inGame && active;
        padTimer.IsEnabled = automatic;
        if (!automatic)
        {
            lastKeyAt = lastPadAt = 0;
            latestPad = default;
            switchingSlot = -1;
        }
        bool on = sprite.Compact && active;
        bool keys = Selection == "auto" ? automatic : on && sprite.Desk is { UsesGamepad: false };
        if (keys) EnsureTalkWindow();
        talkRaw.SetRhythm(keys ? talkWindow!.Handle : IntPtr.Zero, keys, reset);
        sprite.Desk?.EnableInput(on);
    }

    // Independent of foreground classification and the comparatively slow hit-test timer.
    void SampleAutoPad()
    {
        var pad = DeskActivity.Gamepad();
        padTimer.Interval = TimeSpan.FromMilliseconds(DeskActivity.WaitingForPad ? 125 : 16);
        if (!DeskActivity.HasGamepadActivity(pad)) return;
        long now = Environment.TickCount64;
        bool fresh = lastPadAt == 0 || now - lastPadAt > 160;
        lastPadAt = now;
        latestPad = pad;
        if (sprite.Desk is { UsesGamepad: true } desk) desk.LatchPad(pad);
        else if (fresh)
        {
            checkAt = 0;
            FormTick();
        }
    }

    void FormTick()
    {
        if (hidden || locked || quitting) { formTimer.Interval = TimeSpan.FromMilliseconds(350); return; }
        long now = Environment.TickCount64;
        if (Selection == "auto" && now >= checkAt && !pressed && !selectingSkin && !menu.Visible &&
            sprite.ContextMenu?.IsOpen != true && !BehaviorState().Busy)
        {
            checkAt = now + 250;
            string foreground = DeskActivity.Foreground();
            if (foreground != "hold" && inGame != (foreground == "game"))
            {
                inGame = foreground == "game";
                SyncRhythm(reset: true);
            }
            string target = DeskActivity.AutoForm(foreground, lastKeyAt, lastPadAt);
            if (target == "normal") target = Q01Sprite.DailyForm;
            if (target != "hold" && target != sprite.Form)
            {
                if (!ApplyForm(target, automatic: true) || sprite.Form != target)
                {
                    preferences = preferences with { Form = sprite.Form, Classic = sprite.Form == "classic" };
                    SavePreferences(preferences);
                    SyncRhythm();
                }
                else if (target == "game" && now - lastPadAt <= 160)
                    sprite.Desk?.LatchPad(latestPad);
                else if (target == "desk" && switchingSlot >= 0 && now - lastKeyAt <= 160 && sprite.Desk is { } desk)
                {
                    // The key that caused the switch arrived before the new sprite existed.
                    desk.LatchKey(switchingSlot, talkRaw.IsHeld(switchingSlot) || gameInputs.IsHeld(switchingSlot));
                }
                switchingSlot = -1;
            }
        }
        if (now - lastKeyAt > 160) switchingSlot = -1;
        bool pass = preferences.PassThrough;
        bool near = false;
        if (!pass && preferences.PixelHit && !pressed && !sprite.IsMouseCaptured)
        {
            Point cursor = Pointer();
            var box = Bounds(pet);
            near = box.Contains((int)cursor.X, (int)cursor.Y);
            if (near) pass = !sprite.Opaque((cursor.X - box.Left) / box.Width, (cursor.Y - box.Top) / box.Height);
        }
        if (pressed || sprite.IsMouseCaptured || sprite.ContextMenu?.IsOpen == true) pass = false;
        if (pass != transparent)
        {
            int flags = GetWindowLong(petHandle, -20);
            SetWindowLong(petHandle, -20, pass ? flags | 0x20 : flags & ~0x20);
            transparent = pass;
        }
        formTimer.Interval = TimeSpan.FromMilliseconds(near ? 32 : 160);
    }
}
