# Zhaoyue Desktop Pet

[简体中文](README.md) · **English**

> A little backstory — I cobbled this pet together so the character I dreamed up over in zhaoyue-soul could finally live on my desktop. You can skip Soul if you like. The built-in Lite mode works just fine on its own. Once again, I had AI do all the grunt work, right down to the last line of code. “It runs” was good enough for me, so go easy on me.

Zhaoyue is a desktop pet for Windows 10 and 11 (x64). It comes with three sets of animations for Crescent Cat — everyday activities, keyboard and mouse, and gamepad. You can also import VPet and Bongo Cat skins or make your own with PNGs.

The app runs offline by default. To chat, connect directly to a model API in Lite settings or connect to your own zhaoyue-soul server. Both modes use the same app.

[MiniCPM-V can observe your shared screen locally](#local-screen-observation). In Lite, you can send just the text summaries to the chat model.

![Crescent Cat in everyday, keyboard and mouse, and dual-stick gamepad modes](docs/crescent-cat.png)

## Download and run

Under Releases in this repository, open `v1.0.0-alpha.2` and download **`zhaoyue-desktop-pet-Lite-1.0.0-alpha.2-win-x64.zip`**. The other ZIP and tar.gz files contain source code.

1. The app is unsigned. Download `SHA256SUMS` from the same release. In PowerShell, run `Get-FileHash .\zhaoyue-desktop-pet-Lite-1.0.0-alpha.2-win-x64.zip` and compare the result with the entry for that file.
2. Extract the entire ZIP to a folder you can write to and double-click `Zhaoyue.exe`. The package includes the .NET 10 runtime. You don’t need the SDK or administrator privileges.
3. On first launch, choose **Play offline** (先离线玩) to try the pet without an API key. Right-click the pet or its system tray icon to open the menu. To quit, choose **Exit** (退出) from the tray menu.

## Animations and skins

Right-click the pet and open **Pet modes** (陪伴形态). Choose **Everyday** (日常), **Keyboard and mouse** (趴桌 · 键鼠), or **Dual-stick gamepad** (游戏 · 双摇杆). **The pet’s reactions to keyboard, mouse, and gamepad input are off by default.** To enable them, turn on **Sync animations with input** (键鼠节奏与手柄联动) in the same menu. The animations use input locally and never save or upload keystrokes.

**Auto** (自动) checks the NVIDIA App’s game list to identify the game in the foreground. The pet switches animations to match what you’re using — keyboard and mouse or an XInput gamepad. If you don’t have the NVIDIA App or it doesn’t list your game, choose a mode manually.

Open **More → Preview chat expressions** (更多 → 对话表情预览) to try all nine expressions offline. To import a custom PNG skin, go to **Pet modes → Choose PNG chat avatar…** (陪伴形态 → 选择 PNG 对话形象…) and open its `.sprite.json` file. For details on other supported formats, see [VPet](VPet素材兼容.md) and [Bongo Cat](tools/BongoImport/README.md).

[PNG manifest format](陪伴形态.md#png-对话形象) · [Inputs and animations](陪伴形态.md#动作和视角) · [Crescent Cat assets](Assets/CrescentCat/)

## Chat

### Lite

Open **More → Lite chat settings…** (更多 → 轻量对话设置 (Lite)…). On the **Connection** (连接) tab, turn on Lite (启用 Lite，直接连接下方模型) and enter the API URL, model ID, and any key your provider requires. Lite supports local services and HTTPS endpoints compatible with OpenAI’s streaming Chat Completions API. **Test connection** (测试连接) sends a real request, so a remote provider may charge you. Save your settings (保存 Lite 设置) and restart the desktop pet.

On the **Character** (角色) tab, you can import TXT or JSON character cards. On the **Context** (上下文) tab, choose how many recent turns to include and whether to enable local long-term memory (启用本地长期记忆). The model receives your character card, profile, and recent conversation. With long-term memory on, it also receives the memories retrieved for the current turn.

**Changing the API URL deletes the old key and clears the previous service’s local chat history, long-term memories, and records awaiting confirmation.** To keep a copy, quit the desktop pet and back up the entire `private` folder before switching.

### Connect to zhaoyue-soul

To share one conversation across the desktop pet, the web app, QQ, Bilibili, and room voice, first select **Bind main conversation** (绑定主会话) in Soul’s web app. Then follow the [connection guide](docs/CONNECTION.md) to configure `private/data/connection.json`.

> **There’s an important condition tucked into “it works on my desktop.”**
>
> “Can I chat with my pet and use my subscription?” Yes, if you’ve authorized the integration on the [Soul gateway](https://github.com/huzydj/zhaoyue-soul/blob/main/README.en.md#chatgpt-siwc-and-antigravity-acp) and the request qualifies.
>
> “What if I zip up my configured copy and send it to a friend?”
>
> Hold off on that zip file. You may be sending your gateway token along with it. **The pet can move to a different computer. Your subscription still belongs to you.**

[ChatGPT SIWC](https://openai.com/policies/sign-in-with-chatgpt-terms/) and [Antigravity ACP](https://antigravity.google/terms/) are strictly for the account holder’s own use. Share a clean release so your friend can configure and authorize their own setup. Keep your `private` folder private, and never paste sign-in tokens into Lite’s API key field.

The community maintains Zhaoyue Desktop Pet independently. The availability of integration guides from OpenAI and Google does not imply their endorsement of this project.

Let pending messages finish sending, then quit the app and edit the configuration. The Soul connection file takes precedence at startup. Soul doesn’t currently import Lite chat history or memories automatically.

By default, Soul mode reads event logs from coding tools on your computer to show [task status updates](Agent状态.md). To turn this off, open **More → Agent activity** (更多 → Agent 动态) and uncheck **Monitor local tasks** (感知本机任务状态). This setting is off by default in Lite and in the standalone animation preview.

## Voice and screen sharing

Use the microphone in the chat box to dictate even when you aren’t sharing your screen. The Windows download includes an offline model for Chinese speech recognition. If Windows reports that `VCRUNTIME140` or `MSVCP140` is missing, install or repair the Microsoft Visual C++ x64 Redistributable.

- **Lite** lets you choose a microphone on the **Voice** (语音) tab. While sharing, press and hold the microphone button on the floating toolbar, an assigned keyboard key, or an assigned mouse side button to speak. Releasing it in under 250 milliseconds cancels the recording. Each recording lasts up to 30 seconds.
- **Soul** uses the room microphone configured on the server for push-to-talk during screen sharing. If the connection fails, the app won’t automatically switch to your computer’s microphone.

API-based dictation (接口听写) and text-to-speech (接口朗读) require separate permissions. Dictation sends audio recordings to the service. Text-to-speech sends text.

### Local screen observation

**In the current source**, Lite and Soul share the same MiniCPM-V 4.7 1B component. Local screen observation is off by default and you enable it separately in each mode. **In the portable `v1.0.0-alpha.2` package**, only Lite can use this component. To use it with Soul now, build from source and run `Zhaoyue.exe` directly without any preview flags.

1. Before sharing, open **More → Local screen observation** (更多 → 本地观察 · MiniCPM-V 1B…). Choose CPU or NVIDIA CUDA, then **Download and install** (下载并安装) or **Choose existing folder** (选择已有目录). Only select a folder you trust.
2. Click **Test loading** (测试加载). If it succeeds, check **Enable MiniCPM-V 4.7 1B while sharing** (共享时启用 MiniCPM-V 4.7 1B) and click **Save** (保存). The model and inference runtime require a separate installation. Video memory usage depends on your hardware and settings.
3. While you share, the desktop pet samples the foreground window locally as its contents change. It records notable events, a summary of the last 30 minutes, and details from the last 2 minutes. Pausing or stopping screen sharing unloads the model. The automatic privacy check can miss sensitive content. Screenshots you attach to your own questions bypass this check.

**Lite** has separate permissions for sending text summaries (允许发送本地观察的文字摘要) and including screenshots with your questions (手动提问时允许发送截图给视觉模型). Set them under **Lite chat settings → Screen and conversation starters** (轻量对话设置 → 看屏与搭话). When the pet starts a conversation on its own, it uses only text. Leave screenshots off if you only want a text model to read the summaries.

**Soul** syncs text observations with the gateway when you enable local screen observation. When the pet starts a conversation, it can also send relevant images to the gateway and the model you’ve authorized for screen sharing. You can still attach screenshots to your own questions with observation off. See the [connection guide](docs/CONNECTION.md#本地观察) for upgrades and how to reuse an existing installation.

<details>
<summary>Local data and microphone warm-up</summary>

- Lite uses Windows DPAPI to encrypt API keys under your current Windows account. Local chat history is stored in plain text. Run the app from your own signed-in Windows desktop. If DPAPI denies access when you launch over SSH, try again from the desktop using the same account.
- The Soul connection file may contain a plain-text token. Once you’ve run the app, don’t package the app folder for anyone else. Before upgrading, quit the app and back up `private`. For data locations in earlier versions, see the [connection guide](docs/CONNECTION.md).
- Microphone warm-up (共享期间预热麦克风) is off by default in Lite. If you enable it, the microphone captures audio continuously while you share and keeps about the last 320 milliseconds in memory. When you press the push-to-talk button, the app includes that audio at the start of your recording. API-based dictation uploads that audio too. Capture stops when you pause sharing, lock your screen, or end sharing.

</details>

## Roadmap

Plans include a single place to import, preview, and switch skins, plus a way to move characters and memories between Lite and Soul. See the [changelog](CHANGELOG.md) for what’s available today.

## Build and test

Use Windows 10 or 11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/). Packaging the app and installing the speech components require PowerShell 7. The Bongo import check also requires Node.js. Source archives exclude the runtime and speech models.

<details>
<summary>PowerShell commands for building, packaging, and testing</summary>

```powershell
# Build the app and the test project
dotnet build Native\Zhaoyue.csproj -c Release
dotnet build Tests\Zhaoyue.Checks.csproj -c Release

# In PowerShell 7, publish a Windows x64 build with local streaming Chinese speech recognition to a new folder
.\打包Lite.ps1 -OutputDirectory .\Lite-win-x64

# Or publish a basic build without optional models and run it from a writable folder
dotnet publish Native\Zhaoyue.csproj -c Release -r win-x64 --self-contained -o .\native-dist
.\native-dist\Zhaoyue.exe --lite-preview
# Optionally install offline Chinese dictation
.\安装语音.ps1 -PublishDirectory .\native-dist

# Run the isolated animation preview. It writes to studio-data and leaves your regular settings alone.
.\Native\bin\Release\net10.0-windows10.0.19041.0\Zhaoyue.exe --studio

# Run the automated regression tests
$check = '.\Tests\bin\Release\net10.0-windows10.0.19041.0\Zhaoyue.Checks.exe'
& $check --forms
& $check --sprite
& $check --avatar
# The sleep animation check requires the optional Q01 installation. Otherwise it reports SKIP.
& $check --sleep
& $check --studio-check --studio
& $check --talk-input
& $check --lite-proof
& $check --room-ptt
# For these optional checks, put the voice folder next to the test executable and use test_wavs/0.wav from the model archive downloaded by the installer
# & $check --streaming-asr .\0.wav
# & $check --lite-ptt-replay .\0.wav --studio
node tools\BongoImport\check.cjs
```

</details>

## License

The original code and bundled [Crescent Cat artwork](Assets/CrescentCat/CREDITS_AND_LICENSE.md) are available under the [MIT License](LICENSE). Keep the copyright and license notices when redistributing them. External skins, models, and third-party components retain their own licenses. See [NOTICE](NOTICE) and [speech component sources](tools/VoiceLicenses/SOURCES.md).
