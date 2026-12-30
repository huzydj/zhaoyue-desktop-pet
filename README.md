# Zhaoyue Desktop Pet (昭玥桌宠)

**一只会坐在桌边、跟着键鼠和手柄做动作的月牙猫。** 解压后就能离线陪你工作。想聊天时，可以自己选模型，也可以把它接到 zhaoyue-soul 的主会话。

![月牙猫在深浅背景下的日常、键鼠和双摇杆形态](docs/crescent-cat.png)

## 在 Windows 试用

1. 打开 Releases 的 **v1.0.0-alpha.2**。下载 `zhaoyue-desktop-pet-Lite-1.0.0-alpha.2-win-x64.zip` 和 `SHA256SUMS`。在 PowerShell 里用 `Get-FileHash .\zhaoyue-desktop-pet-Lite-1.0.0-alpha.2-win-x64.zip` 核对同名文件的摘要。程序未签名，请核实下载来源。
2. 将整个压缩包解到本人独享、可写的新目录，双击 `Zhaoyue.exe`。包内含 .NET 10 运行时，无需 SDK、账号、模型或管理员权限。右键打开「更多 → 对话表情预览」看离线效果。程序会留在托盘，退出请用菜单。
3. 请在自己的 Windows 桌面登录后运行。SSH 非交互登录时，系统可能拒绝 DPAPI 密钥操作。遇到访问被拒绝时，请回到桌面使用同一账户重试。
4. 需要聊天时选择下方一种模式。Lite 可填本机兼容服务或可信的 HTTPS 服务，保存后退出再启动。远程推理可能收费。只试桌宠可以一直离线。

源码另有 `zhaoyue-desktop-pet-1.0.0-alpha.2.zip` 和同名 tar.gz。源码不含运行库和语音模型，构建时按需下载。版本和限制见[版本记录](CHANGELOG.md)。

## 三种运行方式

| 模式 | 需要准备什么 | 支持能力 |
| --- | --- | --- |
| **离线桌宠（默认）** | 解压即用 | 月牙猫日常、趴桌键鼠、游戏双摇杆、自动三向切换、VPet / Bongo Cat 换皮 |
| **Lite 独立陪伴** | 右键 → `更多` → `轻量对话设置 (Lite)…` 填入支持流式 Chat Completions 的兼容 API 地址、模型与 Key | 进程内直连云端/本地兼容端点、流式回复、Windows DPAPI 加密存 Key、本地回执、SQLite 记忆、可选看屏与语音 |
| **完整版 (`zhaoyue-soul`)** | 先在 Web 绑定主会话，再按[连接指南](docs/CONNECTION.md)配置 | 完整私聊、跨端记忆、实时语音与屏幕共享 |

### 本地数据与授权

- Lite 与完整版各自保存历史和记忆。切换前先等待发队列清空。完整版连接文件优先，配置文件可能含明文令牌。Lite 的服务密钥由当前 Windows 用户的 DPAPI 保护，聊天记录仍可在本机读取。升级时先退出并备份整个 private 目录，不要转发使用过的安装目录。
- 查看窗口、上传截图、使用接口听写和朗读分别受设置控制。启用本机视觉推理需要另备模型，下载包不含 MiniCPM。使用文字观察或截图前请核对目标服务和共享范围。
- 完整版默认启用[本机编程任务提示](Agent状态.md)，会读本机工具的事件日志。不需要时在「更多 → Agent 动态」中关闭「感知本机任务状态」。Lite 和形态试用版默认关闭。

## 麦克风与语音识别

- 套件自带 .NET 10 和离线中文模型。识别库需要 Microsoft Visual C++ x64 运行库，若报缺少 VCRUNTIME140 或 MSVCP140，请安装或修复后重启桌宠。
- Windows x64 Lite 包解压后运行 `Zhaoyue.exe`。配置聊天服务并按提示重启。可在 Lite 设置的「语音」页选择本机输入设备，默认跟随 Windows。聊天框可点麦克风听写，或用 Win+H。
- 共享时可按住浮条麦克风、已绑定的键盘键或鼠标侧键说话。短于 250 毫秒取消，最长 30 秒。离线中文识别会实时显示草稿，松开后将最终文字交给聊天服务。截图需另行授权。完整版共享仍使用自己服务器的房间麦，失败不会自动改用本机麦。
- 麦克风预热默认关闭。开启后仅在有效共享期间持续采集，内存保留约 320 毫秒，按下时补入本句。暂停、锁屏或结束共享会关闭采集。离线引擎在共享期间复用，每句话单独解码。
- 可独立启用接口听写和接口朗读，分别填写兼容 API 根地址、模型和密钥，或沿用聊天连接。接口听写会上传整句音频（含已开启的预热片段），接口朗读会发送朗读文本。密钥用 Windows DPAPI 保护。离线语音组件来源及许可见 [VoiceLicenses](tools/VoiceLicenses/SOURCES.md)。

## 自动形态切换（键鼠 / 手柄 / 日常）

在「陪伴形态」里选择自动模式并启用联动。日常使用月牙猫，进入 NVIDIA 游戏库识别的游戏后由当前输入设备决定键鼠或手柄形态。

> 所有键鼠与手柄输入仅在内存中驱动动画，不保存、不上传键值或文本。Lite 默认仅发文字、档案与近期上下文。长期召回、自动搭话、观察文字、手动截图、接口转写和朗读均需自行开启。详见[隐私与配置](陪伴形态.md#lite-轻量对话)。更换服务地址时，旧服务的密钥与历史对话不会自动带入新服务。请为新地址单独配置授权。

## PNG 对话形象

日常月牙猫对话时自动使用九种表情。右键「更多 → 对话表情预览」可离线试用，「陪伴形态」可导入本地 `.sprite.json` 或开启近景。详见 [PNG 对话形象](陪伴形态.md#png-对话形象)。

## 构建与测试

请使用 Windows 10/11 x64 和 [.NET 10 SDK (Windows Desktop)](https://dotnet.microsoft.com/)。打包和安装语音需要 PowerShell 7，运行 Bongo 导入检查还需 Node.js。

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

## 文档与授权说明

- 完整版[连接与排错](docs/CONNECTION.md)，以及[分发组件说明](NOTICE)

- 形态、视角与快捷键说明：[陪伴形态.md](陪伴形态.md)
- 本机编程 Agent 动态感知：[Agent状态.md](Agent状态.md)
- 外部皮肤兼容范围：[VPet素材兼容.md](VPet素材兼容.md) / [tools/BongoImport/README.md](tools/BongoImport/README.md)
- 本项目原创代码和内置[月牙猫美术](Assets/CrescentCat/CREDITS_AND_LICENSE.md)采用 [MIT 许可证](LICENSE)。分发时请保留版权声明和许可文本。外部皮肤、模型、语音组件及其他第三方依赖各自遵循原许可。
