# 连接 zhaoyue-soul

已有个人网关时使用本页。先按网关文档初始化实例、启用桌宠桥接并确认服务已启动。**在 Web 发出第一条消息，等回复结束后点击「绑定主会话」并确认。看到「已绑定主会话」再从桌宠发言。** 尚未绑定时，网关会返回 503，桌宠会保留待发消息并重试。本文示例使用桥接端口 `17743`，请按实例设置修改。桌宠令牌与网页登录口令、房间语音令牌、模型 API 密钥各自独立。

## 配置文件放在哪里

请用独立、可写、未经使用的解压目录。下文以源码构建出的 native-dist 为例，使用成品时把 $pet 改为实际包含 Zhaoyue.exe 的目录。正常启动时读取连接文件，--studio 和 --lite-preview 只供隔离试用。配置了完整版连接后优先连接网关，Lite 的记忆不会自动导入。

旧安装若仍有 data 目录且缺少 private/data，会继续使用旧目录。开发布局中若 native-dist 的同级 private 下存在 zhaoyue.profile，普通版会使用该同级目录。不要把令牌、私人目录或用过的客户端发给别人。

如果正在按网关的 Windows 验收指南测试 WSL2，请跳过下方的新建文件命令。仅在本轮测试客户端目录（包含 `Zhaoyue.exe`）中建好空的 `private/data` 目录，由那份指南的脚本首次写入连接文件。

常规配置时，从托盘退出普通版桌宠。在 `Zhaoyue.exe` 旁的 `private/data` 目录创建 `connection.json`，保存为 UTF-8。按 [README](../README.md) 发布后，可从仓库根目录执行以下命令打开文件。

```powershell
$pet = (Resolve-Path -LiteralPath '.\native-dist').Path
$data = Join-Path $pet 'private\data'
New-Item -ItemType Directory -Force -Path $data | Out-Null
$file = Join-Path $data 'connection.json'
if (-not (Test-Path -LiteralPath $file)) {
    New-Item -ItemType File -Path $file | Out-Null
}
notepad.exe $file
```

下列三份示例只选一份。替换示例路径、端口和占位符。JSON 的 Windows 路径中用 `\\` 表示一个反斜杠。请把程序和数据放在当前用户专用的本机目录，避免进入公共目录、同步盘或代码提交。

### Windows 同机

适用于网关与桌宠都运行在 Windows，同一台电脑、同一个 Windows 用户。优先填写网关生成的令牌文件的本机绝对路径。

```json
{
  "mode": "loopback",
  "port": 17743,
  "tokenFile": "C:\\LocalApps\\soul\\state\\desktop-pet.token"
}
```

桌宠只读取该文件，使用当前 Windows 用户的 DPAPI 解密。文件名必须为 `desktop-pet.token`，内容须为网关生成的 `dpapi:v1:` 格式。网络共享、文件链接和明文令牌文件都不适用。不要在同一份配置里同时填写 `tokenFile` 和 `token`。

### Windows 桌宠连接 WSL2 网关

网关在 WSL2 内运行。先从 Windows PowerShell 检查 Windows 能否通过本机回环地址访问桥接端口。

```powershell
Test-NetConnection -ComputerName 127.0.0.1 -Port 17743 -InformationLevel Quiet
```

返回 `True` 只说明该端口有服务监听。核对确实是目标实例后，在本机将 `token` 的占位符替换为该实例 `desktop-pet.token` 中的 **64 个小写十六进制字符**，不含空白或换行。

```json
{
  "mode": "loopback",
  "port": 17743,
  "token": "替换为网关生成的桌宠令牌"
}
```

`token` 会以明文保存在本机。不要把 WSL 里的路径写进 `tokenFile`，也不要把令牌放在命令行、截图或反馈中。如果端口不可达，检查 WSL2 实例是否运行、本机端口冲突和 localhost 转发。避免把桌宠桥接端口开放到局域网或公网。

### 远程网关经 SSH

使用 Windows 的 OpenSSH 客户端。先按自己的 SSH 管理方式核对服务端主机密钥，准备可非交互登录且允许端口转发的 SSH 身份。`sshHost` 填 `用户@主机`，`sshIdentity` 填本机私钥的绝对路径。

```json
{
  "mode": "live",
  "sshHost": "user@server.example",
  "sshIdentity": "C:\\Users\\YourName\\.ssh\\id_ed25519",
  "port": 27743,
  "remotePort": 17743,
  "token": "替换为远程实例的桌宠令牌"
}
```

`port` 是 Windows 上未占用的本地端口，`remotePort` 是远端回环地址上的桌宠桥接端口。端口范围为 1024 到 65535。桌宠用 Windows 系统目录下的 `OpenSSH\ssh.exe` 建立转发，启用严格主机密钥校验和批处理登录，断开后尝试重连。`token` 仍为明文，SSH 私钥内容不要写进 JSON。

## 确认连接和切换模式

1. 保存并关闭文件。在同一个 PowerShell 窗口检查 JSON 语法和模式，再启动普通版。试用入口会忽略这份配置。

   ```powershell
   & {
       try {
           $settings = Get-Content -LiteralPath $file -Raw -Encoding UTF8 -ErrorAction Stop |
               ConvertFrom-Json -ErrorAction Stop
           if ($settings.mode -cnotin 'live', 'loopback') { throw 'mode' }
       } catch {
           throw '请检查 connection.json 的文件位置、JSON 格式和 mode 字段'
       }
       Start-Process -FilePath (Join-Path $pet 'Zhaoyue.exe')
   }
   ```

2. 右键桌宠选择「聊天」，发一条不含隐私的短句。确认收到真实回复。再回到已绑定的 Web 会话，核对同一话题的上下文。模型调用可能产生费用。
3. 仍是模拟回复时，核对运行的是哪份可执行文件、是否带试用参数、文件名是否多了 `.txt`、`mode` 是否全小写。提示令牌错误时，复核实例、Windows 用户和令牌轮换情况。连不上时先查网关和本机端口，远程模式另查 SSH 主机密钥、身份和转发权限。

更换实例或账号前先处理完待发消息。两种完整版连接共用 `private/data/native-outbox.json`，重新启动会继续处理队列。需要暂时退回 Lite 或离线时，退出桌宠，将 `connection.json` 移至当前用户的安全目录后重新启动。如果此前启用了 Lite，客户端会恢复使用它。要完全离线，请在 Lite 设置中关闭并重启。

## 本地观察

本节适用于从当前源码构建的 Windows 客户端。网关使用原有共享协议。先在 Soul 中设置共享模型和截图授权，客户端无需安装 Python。

- 在同一普通版数据目录切换模式时，组件目录、运行设备、最短采样间隔和本地识别长边共用。启用开关、隐私策略和发图权限按模式区分。识别长边只控制本地推理分辨率。
- 首次使用时读取旧 Lite 设置，保存到数据目录下的 `local-vision.json`，保留旧文件。旧版 Soul 的观察开关不会自动启用新引擎。请在 Soul 模式打开「更多 → 本地观察」，确认目录并启用。隔离试用版有自己的数据目录。
- 搬家后如原路径失效，可重新选择含 `runtime/cpu` 或 `runtime/cuda` 及 `models/MiniCPM-V` 的组件根目录。桌宠会运行其中的 `llama-server.exe`。请只选可信来源，缺少组件时可在设置中下载。
- 「测试加载」不读取屏幕。结束共享后再测试。共享中修改设置会释放旧模型、清空当前画面和实时线索，并中断带图提问。之前的文字仍可用于本次共享的可选小结。若观察加载失败，可继续手动提问。
- 本地识别耗时达到 8 秒时，只把通过检查的描述按采样时间记入文字记录，不用这次结果触发表情或自动发图。可尝试降低识别长边。

运行 README 中的构建命令后，可用下列命令检查。最后两项需另备已安装的 CPU 组件，只看合成画面。

```powershell
$check = '.\Tests\bin\Release\net10.0-windows10.0.19041.0\Zhaoyue.Checks.exe'
& $check --local-vision
& $check --session
$components = Read-Host '输入可信组件根目录的完整路径'
& $check --local-vision-model $components
& $check --vision-switch-live $components
```
