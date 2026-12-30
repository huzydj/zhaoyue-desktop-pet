# 昭玥桌宠

An offline-first Windows desktop pet that reacts to your keyboard, mouse, and controller. Supports VPet and Bongo Cat skins, with optional AI chat.

**简体中文** · [English](README.en.md)

> 一点前情提要：为了把隔壁 zhaoyue-soul 里的私设彻底请到桌面上，顺手搓了这个桌宠。当然不接 Soul 也行，自带的轻量 Lite 模式足够了。同样全是 AI 在当牛马写代码，能跑就行，大伙请见谅。

Windows 10 / 11 x64 桌宠，内置月牙猫的日常、键鼠和手柄三套动作。支持导入 VPet、Bongo Cat 和自制 PNG 皮肤。

默认离线运行。需要聊天时，可以在 Lite 设置里直接连接模型接口，也可以接入自建的 zhaoyue-soul。两种模式使用同一个客户端。

[MiniCPM-V 可以在本机观察共享画面](#本地观察)。Lite 可以只把文字摘要发给聊天模型。

![月牙猫的日常、键鼠和双摇杆形态](docs/crescent-cat.png)

## 下载和运行

在本仓库 Releases 的 `v1.0.0-alpha.2` 页面下载 **`zhaoyue-desktop-pet-Lite-1.0.0-alpha.2-win-x64.zip`**。其他 ZIP 和 tar.gz 文件是源码包。

1. 程序暂未签名。下载同一版本的 `SHA256SUMS`，在 PowerShell 里用 `Get-FileHash .\zhaoyue-desktop-pet-Lite-1.0.0-alpha.2-win-x64.zip` 核对校验值。
2. 完整解压到自己的可写目录，双击 `Zhaoyue.exe`。包里自带 .NET 10 运行时，无需安装 SDK，也不用管理员权限。
3. 首次运行可以选离线，无需 API Key。右键桌宠或托盘图标打开菜单，退出程序用托盘菜单里的「退出」。

## 动作和皮肤

右键打开「陪伴形态」，选择日常、键鼠或双摇杆。**键鼠和手柄联动默认关闭**，需要时在同一个菜单里打开「键鼠节奏与手柄联动」。动画只在本机使用输入信号，不保存或上传键值。

自动模式根据 NVIDIA App 的游戏列表识别前台游戏，按当前输入切换键鼠和 XInput 手柄。没有安装 NVIDIA App，或者游戏没被收录，手动选形态即可。

「更多 → 对话表情预览」可以离线查看九种表情。自制 PNG 形象从「陪伴形态」导入 `.sprite.json`。其他格式的兼容范围见 [VPet](VPet素材兼容.md) 和 [Bongo Cat](tools/BongoImport/README.md)。

[PNG 清单格式](陪伴形态.md#png-对话形象) · [输入和动作说明](陪伴形态.md#动作和视角) · [月牙猫素材](Assets/CrescentCat/)

## 聊天

### Lite

打开「更多 → 轻量对话设置 (Lite)…」，在「连接」页启用 Lite，填入 API 地址、模型 ID 和服务所需的密钥。支持本机服务和兼容 OpenAI 流式 Chat Completions 的 HTTPS 接口。测试连接也会发一次请求，远程服务可能收费。保存后重启桌宠。

「角色」页支持导入 TXT 和 JSON 角色卡。「上下文」页可以设置历史轮数、开启本地长期记忆。模型会收到角色卡、个人资料和近期对话。启用长期记忆后，还会收到本次检索到的记录。

**更换 API 地址会清除旧密钥、原服务的本地聊天记录、长期记忆和待确认记录。** 需要保留数据时，先退出桌宠，备份整个 `private` 目录。

### 连接 zhaoyue-soul

要和 Web、QQ、B 站及房间语音共用对话，先在 Soul 的 Web 界面绑定主会话，再按[连接指南](docs/CONNECTION.md)配置 `private/data/connection.json`。

> **有一个很容易被省略的前提。**
>
> “我在自己的电脑上，跟自己的桌宠聊了两句，它就能用我的订阅。”可以，前提是你已在 [Soul 网关](https://github.com/huzydj/zhaoyue-soul#chatgpt-siwc-与-antigravity-acp)完成相应授权，且这次请求符合使用条件。
>
> “那我把配置好的桌宠打包发给朋友，他也聊两句呢？”
>
> 先别打包。你可能连同自己的网关令牌一起发过去了。**桌宠换了一台电脑，订阅可没换一个主人。**

[ChatGPT SIWC](https://openai.com/policies/sign-in-with-chatgpt-terms/) 和 [Antigravity ACP](https://antigravity.google/terms/) 均严格限账号本人自用。请分享干净的发布包，让对方自行配置和授权。不要分享 `private` 目录，也不要把登录令牌填进 Lite 的 API 密钥栏。

昭玥桌宠由社区独立维护。OpenAI 和 Google 提供接入文档，不代表它们为本项目背书。

切换前等消息发完，退出后再修改配置。启动时优先使用 Soul 连接文件。Lite 的聊天记录和记忆目前不会自动导入 Soul。

Soul 模式默认读取本机编程工具的事件日志，用于[任务状态提示](Agent状态.md)。可以在「更多 → Agent 动态」中关闭「感知本机任务状态」。Lite 和形态试用版默认关闭。

## 语音和屏幕共享

聊天框的麦克风可以直接听写，不需要开启屏幕共享。Windows 成品包自带离线中文识别模型。若提示缺少 `VCRUNTIME140` 或 `MSVCP140`，请安装或修复 Microsoft Visual C++ x64 运行库。

- **Lite** 在「语音」页选麦克风。共享期间可以按住浮条麦克风、已绑定的键盘键或鼠标侧键说话。按住不足 250 毫秒会取消，单次最长 30 秒。
- **Soul** 模式下，共享时按住说话用的是服务端配置的房间麦克风。连接失败时不会自动切换到本机麦克风。

接口听写和接口朗读分别授权。前者会发送录音，后者会发送文本。

### 本地观察

**当前源码**的 Lite 和 Soul 共用 MiniCPM-V 4.7 1B 组件，两边分别启用，默认关闭。**`v1.0.0-alpha.2` 免安装包**只有 Lite 能用这个组件。现在要在 Soul 模式下使用，请从源码构建后正常启动，直接运行 `Zhaoyue.exe`。

1. 开始共享前，打开「更多 → 本地观察」，选择 CPU 或 NVIDIA CUDA，下载组件或选择已有的可信目录。
2. 点「测试加载」。成功后勾选「共享时启用 MiniCPM-V 4.7 1B」并保存。模型和推理组件需另装，显存占用取决于设备和参数。
3. 共享期间，桌宠在本机采样变化的前台画面，记录重点事件、近 30 分钟的摘要和最近 2 分钟的细节。暂停或结束共享会释放模型。自动隐私判断可能漏判，手动提问附图会跳过这项检查。

**Lite** 在「轻量对话设置 → 看屏与搭话」里分别授权发送观察文字和手动提问截图。自动搭话只用文字。只想让文字模型读摘要时，保持手动截图关闭。

**Soul** 启用观察后会同步文字线索，主动搭话时可以把相关画面发给网关和获授权的共享模型。关闭观察后仍能手动带图提问。升级和组件复用见[连接指南](docs/CONNECTION.md#本地观察)。

<details>
<summary>本地数据和麦克风预热</summary>

- Lite 用当前 Windows 账户的 DPAPI 加密密钥，本地聊天记录是明文。请在本人登录的 Windows 桌面使用。通过 SSH 启动遇到 DPAPI 拒绝访问时，回到桌面用同一账户重试。
- Soul 的连接文件可能含明文令牌。不要把用过的程序目录打包发给别人。升级前先退出并备份 `private`，旧版目录见[连接指南](docs/CONNECTION.md)。
- Lite 的麦克风预热默认关闭。启用后，麦克风在共享期间持续采集，在内存中保留最近约 320 毫秒的声音。按下说话键时，这段音频会并入本句，接口听写也会上传这段录音。暂停、锁屏或结束共享时停止采集。

</details>

## 后续计划

计划把皮肤的导入、预览和切换放到同一个界面，并支持在 Lite 和 Soul 之间迁移角色和记忆。当前支持范围见[版本记录](CHANGELOG.md)。

## 构建与测试

使用 Windows 10/11 x64 和 [.NET 10 SDK](https://dotnet.microsoft.com/)。打包和安装语音组件需要 PowerShell 7，运行 Bongo 导入检查还要安装 Node.js。源码包不含运行时和语音模型。

<details>
<summary>PowerShell 构建、打包和测试命令</summary>

```powershell
# 编译主程序与测试工程
dotnet build Native\Zhaoyue.csproj -c Release
dotnet build Tests\Zhaoyue.Checks.csproj -c Release

# PowerShell 7，一次发布含本机中文流式识别的 Windows x64 目录（使用新路径）
.\打包Lite.ps1 -OutputDirectory .\Lite-win-x64

# 或者自行发布基础版（不含可选模型），从可写目录运行
dotnet publish Native\Zhaoyue.csproj -c Release -r win-x64 --self-contained -o .\native-dist
.\native-dist\Zhaoyue.exe --lite-preview
# 可选安装离线中文听写
.\安装语音.ps1 -PublishDirectory .\native-dist

# 运行隔离形态试用版（数据写入 studio-data，不污染正式配置）
.\Native\bin\Release\net10.0-windows10.0.19041.0\Zhaoyue.exe --studio

# 运行自动化回归测试
$check = '.\Tests\bin\Release\net10.0-windows10.0.19041.0\Zhaoyue.Checks.exe'
& $check --forms
& $check --sprite
& $check --avatar
# 仅安装可选 Q01 后能验证睡眠动作，缺少时显示 SKIP
& $check --sleep
& $check --studio-check --studio
& $check --talk-input
& $check --lite-proof
& $check --room-ptt
# 另可把 voice 文件夹放到测试程序旁，使用安装脚本所下载模型压缩包中的 test_wavs/0.wav
# & $check --streaming-asr .\0.wav
# & $check --lite-ptt-replay .\0.wav --studio
node tools\BongoImport\check.cjs
```

</details>

## 许可

原创代码和内置[月牙猫美术](Assets/CrescentCat/CREDITS_AND_LICENSE.md)采用 [MIT 许可证](LICENSE)，分发时请保留版权和许可声明。外部皮肤、模型和第三方组件各自遵循原许可。详见 [NOTICE](NOTICE) 和[语音组件来源](tools/VoiceLicenses/SOURCES.md)。
