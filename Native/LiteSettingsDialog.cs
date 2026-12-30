using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Zhaoyue;

internal sealed class LiteSettingsDialog : Window
{
    internal LiteConfig ResultConfig { get; private set; }
    internal string? NewPlainApiKey { get; private set; }
    internal bool ClearedHistory { get; private set; }

    readonly TabControl steps = new() { BorderBrush = PetTheme.Line };
    readonly CancellationTokenSource closed = new();
    readonly PasswordBox key = new() { Padding = new Thickness(6) };
    readonly ComboBox model = new() { IsEditable = true, Padding = new Thickness(6) };
    readonly TextBlock status = Note("");
    readonly TextBox url, character, prompt, user, profile, turns, budget, recall, cooldown, vision, stt, tts, voice;
    readonly CheckBox preheat, sameStt, sameTts;
    readonly ComboBox devices=new() { Padding=new Thickness(6), DisplayMemberPath="Value", SelectedValuePath="Key" };
    readonly TextBox sttUrl,ttsUrl;
    readonly PasswordBox sttKey=new() { Padding=new Thickness(6) }, ttsKey=new() { Padding=new Thickness(6) };
    readonly CheckBox enabled, memory, proactive, summaries, images, sendAudio, sendText;

    internal LiteSettingsDialog(LiteConfig current, Action? onClearHistory, bool welcome = false)
    {
        ResultConfig = current;
        Title = "昭玥 · 轻量对话设置";
        Width = Math.Min(SystemParameters.WorkArea.Width, 610);
        Height = Math.Min(SystemParameters.WorkArea.Height, 670);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        Background = Brushes.White;
        Foreground = PetTheme.Ink;
        var root = new DockPanel { Margin = new Thickness(20) };
        var head = new TextBlock { Text = current.Enabled ? "轻量对话  /  Lite" : "选择昭玥的陪伴方式",
            FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(steps);
        Content = root;

        var service = Page("连接");
        enabled = Option(service, "启用 Lite，直接连接下方模型", current.Enabled);
        service.Children.Add(Note("保持关闭即可离线玩桌宠。使用完整 Soul 服务请按部署说明配置 connection.json。切换模式需重启。"));
        Label(service, "快速填入地址和模型");
        var presets = new[]
        {
            ("自定义 / 当前配置", current.BaseUrl, current.Model),
            ("本机 · LM Studio", "http://127.0.0.1:1234/v1", ""),
            ("本机 · Ollama", "http://127.0.0.1:11434/v1", ""),
            ("本机 · llama.cpp", "http://127.0.0.1:8080/v1", ""),
            ("云端 · OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
            ("云端 · 通义千问", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
            ("云端 · DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat")
        };
        var preset = new ComboBox { Padding = new Thickness(6) };
        foreach (var item in presets) preset.Items.Add(item.Item1);
        preset.SelectedIndex = 0;
        service.Children.Add(preset);
        url = Field(service, "兼容 OpenAI 的 API 地址 · 请勿在地址中填写密钥", current.BaseUrl);
        Label(service, current.ProtectedApiKey == null ? "API Key · 可选，Windows 当前账户加密保存" : "API Key · 同地址留空保留，填空格清除");
        service.Children.Add(key);
        Label(service, "模型 ID · 可手填，也可从列表选择");
        model.Text = current.Model;
        service.Children.Add(model);
        var probes = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        service.Children.Add(probes);
        Button(probes, "获取模型", async (_, _) => await Probe(true));
        Button(probes, "测试连接", async (_, _) => await Probe(false));
        service.Children.Add(status);
        service.Children.Add(Note("点击才会请求接口。测试会发送一句 Reply OK，可能产生费用。切换服务会清除旧密钥和该服务的全部记忆，请重新授权视觉与语音。"));

        var card = Page("角色");
        character = Field(card, "角色名", current.CharacterName);
        prompt = Field(card, "人设 · 说话风格、关系、爱好", current.SystemPrompt, 138);
        var imports = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        card.Children.Add(imports);
        Button(imports, "导入角色卡…", (_, _) => Import());
        Button(imports, "恢复默认人设", (_, _) => { character.Text = "昭玥"; prompt.Text = LiteChat.DefaultPrompt; });
        card.Children.Add(Note("支持 TXT 和 JSON 角色卡。导入后先检查内容，保存后才生效。"));
        user = Field(card, "怎么称呼你", current.UserName);
        profile = Field(card, "关于你 · 将随人设发送，请勿填写敏感信息", current.UserProfile, 82);

        var context = Page("上下文");
        turns = Field(context, "近期对话轮数 · 0–30", current.MaxHistoryTurns.ToString());
        budget = Field(context, "上下文预算 · 2048–131072 tokens，按模型容量设置", current.ContextTokens.ToString());
        memory = Option(context, "启用本地长期记忆", current.LongTermMemory);
        recall = Field(context, "每次最多带入几条记忆 · 0–20", current.RecallCount.ToString());
        context.Children.Add(Note("开启后会从陈述句提取偏好，并向模型发送召回的记忆。共享小结还需允许发送观察文字。明确说「记住」可本地保存。聊天记录为本地明文，轮数限制上下文，设为 0 会清除聊天记录。"));
        Button(context, "清空全部 Lite 记忆…", (_, _) =>
        {
            if (!Confirm("立即清除当前服务的本地对话、长期记忆、待确认记录和回执正文？只保留防重复编号和状态。此操作无法撤销。")) return;
            try { onClearHistory?.Invoke(); ClearedHistory = true; MessageBox.Show(this, "当前服务的 Lite 记忆已清空。"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            { MessageBox.Show(this, "未能清空，请检查数据目录的写入权限。"); }
        }).HorizontalAlignment = HorizontalAlignment.Left;

        var screen = Page("看屏与搭话");
        screen.Children.Add(Note("需另行开启屏幕共享。MiniCPM 可在本机观察，是否把内容发给所选模型由你决定。"));
        summaries = Option(screen, "允许发送本地观察的文字摘要", current.ShareObservations);
        images = Option(screen, "手动提问时允许发送截图给视觉模型", current.SendImages);
        vision = Field(screen, "同一接口的视觉模型 ID · 留空沿用对话模型", current.VisionModel);
        proactive = Option(screen, "允许主动搭话", current.Proactive);
        cooldown = Field(screen, "主动搭话最短间隔 · 30–86400 秒", current.CooldownSeconds.ToString());
        screen.Children.Add(Note("看屏时主动搭话需同时允许文字摘要。主动搭话会增加模型调用次数。外部服务可能保存请求内容并按用量收费。"));

        var speech = Page("语音");
        speech.Children.Add(Note("默认使用本机离线听写组件和 Windows 朗读。也可在输入框按 Win+H 使用系统听写，其联网和隐私由 Windows 设置决定。"));
        Label(speech,"本机麦克风 · 聊天与共享按住说话");
        var inputs=Microphone.Devices();
        devices.ItemsSource=inputs;
        devices.SelectedValue=current.MicDevice<0 ? -1 :
            inputs.TryGetValue(current.MicDevice,out string? name) && name==current.MicName ? current.MicDevice : null;
        speech.Children.Add(devices);
        preheat=Option(speech,"共享期间预热麦克风（默认关闭）",current.PreheatMic);
        speech.Children.Add(Note("开启后持续采集，仅在内存中保留约 320 毫秒。按住说话会带上这段声音，接口听写也会上传它。暂停、锁屏或结束共享即关闭。按键在「更多 → 全局快捷键」设置。"));
        speech.Children.Add(Note(StreamingAsr.Installed ? "已安装本地中文流式识别 · 松开后发送最终文字" :
            "未检测到本地流式识别，请安装语音组件或启用接口听写。"));
        sendAudio = Option(speech, "接口听写 · 完成录音后发送音频", current.CloudStt);
        (CheckBox,TextBox) Provider(string title, VoiceEndpoint? endpoint, PasswordBox secret, CheckBox permission)
        {
            var same=Option(speech,title+"沿用聊天地址和密钥",endpoint==null);
            var group=new StackPanel();
            speech.Children.Add(group);
            var address=Field(group,title+" API 根地址（含 /v1）",endpoint?.Url ?? "");
            Label(group,title+"密钥 · 同地址留空保留，填空格清除，独立加密");
            group.Children.Add(secret);
            void Refresh()
            {
                group.Visibility=same.IsChecked==true ? Visibility.Collapsed : Visibility.Visible;
                permission.IsChecked=false;
            }
            group.Visibility=endpoint==null ? Visibility.Collapsed : Visibility.Visible;
            address.TextChanged+=(_,_)=>{secret.Clear();permission.IsChecked=false;};
            same.Click+=(_,_)=>Refresh();
            return (same,address);
        }
        (sameStt,sttUrl)=Provider("听写",current.SttEndpoint,sttKey,sendAudio);
        stt = Field(speech, "转写模型", current.SttModel);
        sendText = Option(speech, "接口朗读 · 将朗读文字发给所选服务", current.CloudTts);
        (sameTts,ttsUrl)=Provider("朗读",current.TtsEndpoint,ttsKey,sendText);
        tts = Field(speech, "朗读模型", current.TtsModel);
        voice = Field(speech, "音色 ID", current.TtsVoice);
        speech.Children.Add(Note("兼容 /audio/transcriptions 和 /audio/speech。更换地址后请重新勾选授权。自动朗读与试听由桌宠语音菜单控制。"));

        preset.SelectionChanged += (_, _) =>
        {
            var choice = presets[preset.SelectedIndex];
            url.Text = choice.Item2;
            model.Text = choice.Item3;
            if (preset.SelectedIndex != 0) enabled.IsChecked = true;
        };
        url.TextChanged += (_, _) =>
        {
            key.Clear();
            model.ItemsSource = null;
            status.Text = "";
            if (sameStt.IsChecked==true) sendAudio.IsChecked=false;
            if (sameTts.IsChecked==true) sendText.IsChecked=false;
            images.IsChecked = summaries.IsChecked = proactive.IsChecked = memory.IsChecked = false;
        };
        Button(actions, "取消", (_, _) => Close()).IsCancel = true;
        var previous = Button(actions, "上一步", (_, _) => steps.SelectedIndex--);
        var next = Button(actions, "下一步", (_, _) => steps.SelectedIndex++);
        var save = Button(actions, "保存", (_, _) => Save(), true);
        void Update()
        {
            previous.IsEnabled = steps.SelectedIndex > 0;
            next.IsEnabled = steps.SelectedIndex < steps.Items.Count - 1;
            save.Content = enabled.IsChecked == true ? "保存 Lite 设置" : (current.Enabled ? "保存并关闭 Lite" : "保存并保持离线");
        }
        steps.SelectionChanged += (_, _) => Update();
        enabled.Checked += (_, _) => Update();
        enabled.Unchecked += (_, _) => Update();
        Update();
        Closed += (_, _) => { closed.Cancel(); closed.Dispose(); };
        if (welcome && !current.Enabled) Welcome(root);
    }

    void Welcome(DockPanel settings)
    {
        var choices = new StackPanel { Margin = new Thickness(28, 24, 28, 16) };
        var banner = new StackPanel { Orientation = Orientation.Horizontal };
        banner.Children.Add(PetTheme.Avatar(58));
        var greeting = new StackPanel { Margin = new Thickness(14, 2, 0, 0) };
        greeting.Children.Add(new TextBlock { Text = "你好，我是昭玥", FontSize = 22, FontWeight = FontWeights.SemiBold });
        greeting.Children.Add(Note("先选一种陪伴方式，之后可以在「更多」里调整。"));
        banner.Children.Add(greeting);
        choices.Children.Add(banner);
        StackPanel Choice(string title, string details)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15 });
            content.Children.Add(Note(details));
            choices.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = PetTheme.Line,
                CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 14, 0, 0), Child = content });
            return content;
        }
        var offline = Choice("离线陪伴", "直接体验桌宠动作、形态切换和键鼠互动。无需密钥，不连接模型。");
        Button(offline, "先离线玩", (_, _) => DialogResult = true).HorizontalAlignment = HorizontalAlignment.Left;
        var direct = Choice("Lite 轻量对话", "连接本机模型或云端 API，自定义角色和记忆。看屏与接口语音均可选。");
        Button(direct, "配置 Lite", (_, _) =>
        {
            enabled.IsChecked = true;
            Content = settings;
        }, true).HorizontalAlignment = HorizontalAlignment.Left;
        if (Backend.LitePreview)
        {
            choices.Children.Add(Note("当前为独立 Lite 试用，设置保存在 lite-preview-data。\n不会连接 Soul。保存后请用相同的试用入口重启。"));
            Content = new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            return;
        }
        var soul = Choice("Soul 完整服务", "适合已有自托管后端的用户。按服务端部署说明准备连接文件，放入下方位置后重启。配置为 live 或 loopback 时优先使用 Soul。");
        soul.Children.Add(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            Background = PetTheme.Tint, BorderThickness = new Thickness(0), Padding = new Thickness(8),
            Text = Path.Combine(Backend.DirectoryPath, "connection.json") });
        choices.Children.Add(Note("关闭此窗口也会保持离线。设置完成前不会自动请求任何模型。"));
        Content = new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    StackPanel Page(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(14, 6, 14, 12) };
        steps.Items.Add(new TabItem { Header = title, Padding = new Thickness(10, 7, 10, 7),
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        return panel;
    }

    static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        Foreground = PetTheme.Muted, FontSize = 12, Margin = new Thickness(0, 6, 0, 4) };

    static void Label(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 4) });

    static TextBox Field(Panel panel, string label, string text, int height = 0)
    {
        Label(panel, label);
        var field = new TextBox { Text = text, Padding = new Thickness(6, 5, 6, 5) };
        if (height > 0)
        {
            field.AcceptsReturn = true;
            field.TextWrapping = TextWrapping.Wrap;
            field.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            field.Height = height;
        }
        panel.Children.Add(field);
        return field;
    }

    static CheckBox Option(Panel panel, string label, bool value)
    {
        var option = new CheckBox { Content = label, IsChecked = value, Foreground = PetTheme.Accent,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 3) };
        panel.Children.Add(option);
        return option;
    }

    static Button Button(Panel panel, string text, RoutedEventHandler click, bool primary = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0) };
        PetTheme.StyleButton(button, primary);
        button.Click += click;
        panel.Children.Add(button);
        return button;
    }

    bool Confirm(string message) => MessageBox.Show(this, message, "昭玥", MessageBoxButton.OKCancel,
        MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    string Address => url.Text.Trim().TrimEnd('/');
    string? Key => key.Password.Length == 0 ? null : key.Password.Trim();

    void Import()
    {
        var file = new Microsoft.Win32.OpenFileDialog { Filter = "角色卡|*.json;*.txt" };
        if (file.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(file.FileName).Length > 1024 * 1024) throw new InvalidDataException();
            var card = LiteSetup.ReadCard(File.ReadAllText(file.FileName), file.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            if (card.Name.Length > 0) character.Text = card.Name;
            prompt.Text = card.Prompt;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { MessageBox.Show(this, "无法读取角色卡，请选择 1 MB 以内的 TXT 或含人设的 JSON 文件。"); }
    }

    async System.Threading.Tasks.Task Probe(bool list)
    {
        if (!LiteChat.ValidUrl(Address) || (!list && string.IsNullOrWhiteSpace(model.Text)))
        { status.Text = "请检查接口地址，测试对话时还需填写模型 ID。"; return; }
        var cfg = ResultConfig with { BaseUrl = Address, Model = model.Text.Trim() };
        steps.IsEnabled = false;
        status.Text = "正在连接…";
        try
        {
            var ids = await LiteSetup.Probe(cfg, Key, list, closed.Token);
            if (list)
            {
                model.ItemsSource = ids;
                model.Text = cfg.Model.Length == 0 && ids.Length > 0 ? ids[0] : cfg.Model;
            }
            status.Text = list ? $"获取到 {ids.Length} 个模型，可在下拉框选择。" : "接口已响应对话请求。";
        }
        catch (HttpRequestException e)
        { status.Text = e.StatusCode.HasValue ? $"接口返回 {(int)e.StatusCode}，请检查权限、地址和模型。" : "无法连接，请检查地址和服务状态。"; }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or OperationCanceledException or FormatException)
        { status.Text = "请求超时或返回格式不兼容，可手填模型 ID。"; }
        finally { steps.IsEnabled = true; }
    }

    void Save()
    {
        if (!steps.IsEnabled) return;
        if (!LiteChat.ValidUrl(Address) || string.IsNullOrWhiteSpace(model.Text))
        { steps.SelectedIndex = 0; MessageBox.Show(this, "请输入 HTTP(S) 地址和模型 ID，地址中不能包含账号、查询参数或片段。"); return; }
        static bool Number(TextBox box, int min, int max, out int n) => int.TryParse(box.Text, out n) && n >= min && n <= max;
        if (!Number(turns, 0, 30, out int history) || !Number(budget, 2048, 131072, out int tokens) || !Number(recall, 0, 20, out int count))
        { steps.SelectedIndex = 2; MessageBox.Show(this, "请按标注范围填写上下文参数。"); return; }
        if (!Number(cooldown, 30, 86400, out int seconds))
        { steps.SelectedIndex = 3; MessageBox.Show(this, "请填写 30–86400 秒之间的间隔。"); return; }
        if ((sendAudio.IsChecked == true && string.IsNullOrWhiteSpace(stt.Text)) ||
            (sendText.IsChecked == true && (string.IsNullOrWhiteSpace(tts.Text) || string.IsNullOrWhiteSpace(voice.Text))))
        { steps.SelectedIndex = 4; MessageBox.Show(this, "请填写已启用的语音模型和音色。"); return; }
        if (devices.SelectedValue is not int selected)
        { steps.SelectedIndex=4; MessageBox.Show(this,"之前选用的麦克风不可用，请重新选择。"); return; }
        VoiceEndpoint? sttProvider,ttsProvider;
        try
        {
            sttProvider=sameStt.IsChecked==true ? null : VoiceEndpoint.Save(sttUrl.Text,sttKey.Password,ResultConfig.SttEndpoint);
            ttsProvider=sameTts.IsChecked==true ? null : VoiceEndpoint.Save(ttsUrl.Text,ttsKey.Password,ResultConfig.TtsEndpoint);
        }
        catch (InvalidOperationException e) { steps.SelectedIndex=4; MessageBox.Show(this,e.Message); return; }
        if (history == 0 && ResultConfig.MaxHistoryTurns > 0 && !Confirm("设为 0 会删除已有聊天记录和回执正文，保留长期记忆与共享小结。继续吗？")) return;
        if (Address != ResultConfig.BaseUrl && !Confirm("更换地址将清除旧密钥、原服务的所有本地对话、长期记忆和待确认记录。请确认密钥框内填写的是新服务的密钥，留空则不发送密钥。")) return;
        ResultConfig = LiteChat.Normalize(ResultConfig with
        {
            Enabled = enabled.IsChecked == true, BaseUrl = Address, Model = model.Text.Trim(), SystemPrompt = prompt.Text.Trim(),
            CharacterName = character.Text.Trim(), UserName = user.Text.Trim(), UserProfile = profile.Text.Trim(),
            MaxHistoryTurns = history, ContextTokens = tokens, LongTermMemory = memory.IsChecked == true, RecallCount = count,
            Proactive = proactive.IsChecked == true, CooldownSeconds = seconds, ShareObservations = summaries.IsChecked == true,
            SendImages = images.IsChecked == true, VisionModel = vision.Text.Trim(), CloudStt = sendAudio.IsChecked == true,
            PreheatMic=preheat.IsChecked==true, MicDevice=selected, MicName=selected<0 ? null : ((System.Collections.Generic.KeyValuePair<int,string>)devices.SelectedItem).Value,
            SttEndpoint=sttProvider, TtsEndpoint=ttsProvider,
            CloudTts = sendText.IsChecked == true, SttModel = stt.Text.Trim(), TtsModel = tts.Text.Trim(), TtsVoice = voice.Text.Trim()
        });
        NewPlainApiKey = Key;
        DialogResult = true;
    }
}
