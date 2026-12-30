using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Zhaoyue;

internal static partial class VisionSettings
{
    internal static bool Configure(string dir, VisionMode mode, Func<bool> sharing, CancellationToken lifetime)
    {
        var current = Read(dir, mode);
        var window = new Window
        {
            Title = $"昭玥 · 本地观察 · {mode}", Width = 486, SizeToContent = SizeToContent.Height,
            MaxHeight = SystemParameters.WorkArea.Height * .93, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 13,
            Background = Brushes.White, Foreground = PetTheme.Ink
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        TextBlock Note(string text)
        {
            var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
            panel.Children.Add(note);
            return note;
        }
        StackPanel Row()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(row);
            return row;
        }
        Button ButtonIn(StackPanel parent, string title)
        {
            var button = new Button { Content = title, Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 5, 8, 5) };
            parent.Children.Add(button);
            return button;
        }
        ComboBox Choice(string title, string[] labels, int[] values, int value)
        {
            var row = Row();
            row.Children.Add(new TextBlock { Text = title, Width = 116, VerticalAlignment = VerticalAlignment.Center });
            var box = new ComboBox { Width = 292, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 4, 0, 4) };
            for (int i = 0; i < values.Length; i++)
                box.Items.Add(new ComboBoxItem { Content = labels[i], Tag = values[i] });
            int index = Array.IndexOf(values, value);
            if (index < 0) index = box.Items.Add(new ComboBoxItem { Content = value.ToString(), Tag = value });
            box.SelectedIndex = index;
            row.Children.Add(box);
            return box;
        }
        static int Value(ComboBox box) => (int)((ComboBoxItem)box.SelectedItem).Tag;

        var enabled = new CheckBox { Content = "共享时启用 MiniCPM-V 4.7 1B", IsChecked = current.Enabled,
            FontSize = 16, FontWeight = FontWeights.SemiBold };
        panel.Children.Add(enabled);
        Note("仅在共享时自动加载，暂停或结束时释放。自动观察先在本机判断隐私，可能漏判。手动提问不走此过滤。");
        Note("两种模式共用组件、运行设备和采样设置。启用开关与隐私策略只对当前模式生效。");
        Note(mode == VisionMode.Lite
            ? "Lite 自动搭话只发文字。是否发送观察文字、手动提问是否附图，在「轻量对话设置 → 看屏与搭话」中分别授权。"
            : "Soul 启用后可把观察文字及主动搭话的相关画面发给网关和共享模型。关闭观察后仍可手动提问发图。");
        if (mode == VisionMode.Soul && !current.Enabled && File.Exists(Path.Combine(dir, "native-local-vision.json")))
            Note("旧版观察开关不再控制此组件。请先确认组件目录，再在这里启用。");
        var layers = Choice("运行设备", ["NVIDIA CUDA · 全部层", "NVIDIA CUDA · 16 层", "NVIDIA CUDA · 8 层", "CPU"],
            [99, 16, 8, 0], current.GpuLayers);
        var interval = Choice("最短采样间隔", ["0.9 秒", "2.5 秒", "5 秒", "10 秒", "30 秒", "60 秒"],
            [900, 2500, 5000, 10000, 30000, 60000], current.IntervalMs);
        var size = Choice("本地识别长边", ["640 px", "960 px", "1280 px", "1600 px", "1920 px"],
            [640, 960, 1280, 1600, 1920], current.LongEdge);
        var privacy = Choice("隐私策略", ["标准 · 跳过私密画面，高风险拦截", "严格 · 仅游戏，私密画面也拦截"],
            [0, 1], current.Strict ? 1 : 0);
        Note("组件目录应包含 runtime 和 models。导入后会运行目录里的 llama-server.exe，请只选择可信的本地组件。");
        var path = new TextBox { Text = current.Root, Padding = new Thickness(6), IsReadOnly = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(path);
        var files = Row();
        var browse = ButtonIn(files, "选择已有目录");
        var install = ButtonIn(files, "下载并安装");
        var test = ButtonIn(files, "测试加载");
        Note("下载来源为 ModelScope 和 GitHub，约 1.8–2.6 GB，校验 SHA-256。测试只加载并释放模型，不读取桌面。");
        bool active = sharing();
        files.IsEnabled = !active;
        var status = Note(active ? "请结束共享后再安装或测试。共享期间修改观察设置会清空当前帧并取消正在进行的带图提问。" : "");
        var actions = Row();
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var cancel = ButtonIn(actions, "取消");
        var save = ButtonIn(actions, "保存");
        save.FontWeight = FontWeights.Bold;
        VisionOptions Result() => new(enabled.IsChecked == true, path.Text, Value(interval), Value(size),
            Value(layers), Value(privacy) == 1);
        CancellationTokenSource? running = null;
        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "选择包含 runtime 和 models 的可信目录" };
            if (picker.ShowDialog(window) != true) return;
            path.Text = picker.FolderName;
            try { Files(Result()); status.Text = "已找到本地组件。"; }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        async Task Work(bool download)
        {
            if (sharing() || lifetime.IsCancellationRequested) return;
            var o = Result();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            running = cts;
            cancel.Content = "停止";
            files.IsEnabled = layers.IsEnabled = save.IsEnabled = false;
            status.Text = download ? "正在准备下载…" : "正在加载模型…";
            try
            {
                if (download)
                {
                    var local = Path.Combine(dir, "lite-components", "minicpm-v-4.7-b13572");
                    var progress = new Progress<string>(s => { if (running == cts) status.Text = s; });
                    await Task.Run(() => Install(local, o.GpuLayers > 0, progress, cts.Token));
                    path.Text = local;
                    status.Text = "组件已安装。勾选启用并保存后，下次共享时生效。";
                }
                else
                {
                    using var worker = new MiniCpmWorker(o);
                    using var stop = cts.Token.Register(worker.Dispose);
                    await Task.Run(worker.Load, cts.Token);
                    status.Text = "本机加载成功，模型已释放。";
                }
            }
            catch (Exception ex) { status.Text = cts.IsCancellationRequested ? "操作已停止。" : ex.Message; }
            finally
            {
                running = null;
                cancel.Content = "取消";
                files.IsEnabled = layers.IsEnabled = save.IsEnabled = true;
                if (lifetime.IsCancellationRequested) window.Close();
            }
        }
        install.Click += async (_, _) => await Work(true);
        test.Click += async (_, _) => await Work(false);
        save.Click += (_, _) =>
        {
            if (lifetime.IsCancellationRequested) return;
            try
            {
                var options = Result();
                Save(dir, mode, options);
                window.DialogResult = current != options;
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        cancel.Click += (_, _) => { if (running != null) running.Cancel(); else window.DialogResult = false; };
        window.Closing += (_, e) => { if (running != null) { running.Cancel(); e.Cancel = true; } };
        using var close = lifetime.Register(() => window.Dispatcher.InvokeAsync(() =>
        {
            if (window.IsVisible && running == null) window.Close();
        }));
        return window.ShowDialog() == true;
    }
}
