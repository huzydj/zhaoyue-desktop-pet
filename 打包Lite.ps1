#requires -Version 7
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$ArtifactsRoot=(Join-Path $PSScriptRoot 'Native/obj/lite-publish'),
    [string]$CacheDirectory=(Join-Path $PSScriptRoot 'Native/obj/speech-setup')
)
$ErrorActionPreference='Stop'
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $dest) { throw '请指定不存在的新目录，避免混入旧配置。' }
$work=Join-Path $ArtifactsRoot ([guid]::NewGuid().ToString('N'))
$project=Join-Path $PSScriptRoot 'Native/Zhaoyue.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true --artifacts-path $work -p:DebugType=None -p:DebugSymbols=false -o $dest
if ($LASTEXITCODE) { throw '构建失败' }
& (Join-Path $PSScriptRoot '安装语音.ps1') -PublishDirectory $dest -Bundle -CacheDirectory $CacheDirectory
$assets=Get-Content -Raw -LiteralPath "$work/obj/Zhaoyue/project.assets.json" | ConvertFrom-Json -AsHashtable
$deps=Get-Content -Raw -LiteralPath "$dest/Zhaoyue.deps.json" | ConvertFrom-Json -AsHashtable
foreach ($key in $deps.libraries.Keys) {
    if ($key -notmatch '^(?:runtimepack\.)?(Microsoft\.(?:(?:NETCore|WindowsDesktop|AspNetCore)\.App\.Runtime\.win-x64|Web\.WebView2))/([^/]+)$') { continue }
    $id=$Matches[1].ToLowerInvariant()
    $version=$Matches[2]
    $folder=$assets.packageFolders.Keys | ForEach-Object {Join-Path $_ "$id/$version"} | Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
    if (!$folder) { throw "找不到依赖许可 $key" }
    $target=[IO.Directory]::CreateDirectory("$dest/licenses/$id-$version")
    Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(?:LICENSE|NOTICE|THIRD-PARTY-NOTICES)(\.txt)?$' | Copy-Item -Destination $target.FullName
}
if ((Get-ChildItem "$dest/licenses" -Directory).Count -ne 4) { throw '请检查依赖许可' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination "$dest/LICENSE" -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NOTICE') -Destination $dest
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '陪伴形态.md') -Destination $dest
@"
解压到可写目录，双击 Zhaoyue.exe。首次可直接离线玩月牙猫。
启用对话请在「更多 → 轻量对话设置 (Lite)」填写兼容接口，保存后重启桌宠。
在「语音」页选择电脑麦克风。共享中按住麦克风按钮说话，松开提交，在「更多 → 全局快捷键」可绑定按键和鼠标侧键。
离线识别依赖 Microsoft Visual C++ x64 运行库，如缺少请安装或修复后重启。
内置离线中文识别，默认关闭麦克风预热与接口听写。开启预热后，只在共享有效时采集，保留最近约 320 毫秒声音，按住说话会包含这段声音。
本地识别不会上传录音，识别出的文字会发送给所选聊天服务。截图、接口听写及接口朗读分别授权。接口听写会上传音频。
本地设置和记忆按用户使用情况写入 private，含明文聊天记录，请勿打包转发用过的目录。
原创代码与月牙猫见 LICENSE，其他组件见 licenses 和 voice/VoiceLicenses。详见陪伴形态.md。
"@ | Set-Content -LiteralPath "$dest/使用说明.txt" -Encoding utf8BOM
Write-Output "完成 $dest"
