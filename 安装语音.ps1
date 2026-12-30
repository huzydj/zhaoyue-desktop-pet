param(
    [string]$PublishDirectory = (Join-Path $PSScriptRoot 'native-dist'),
    [string]$CacheDirectory = (Join-Path $PSScriptRoot 'Native/obj/speech-setup'),
    [switch]$Bundle
)

$ErrorActionPreference = 'Stop'
$cache = New-Item -ItemType Directory -Path $CacheDirectory -Force
$source = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'
$runtime = 'sherpa-onnx-v2.0.3-win-x64-shared-MD-Release-no-tts'
$model = 'sherpa-onnx-streaming-zipformer-small-ctc-zh-int8-2025-04-01'

function Get-Archive([string]$tag, [string]$name, [string]$sha256) {
    $archive = Join-Path $cache.FullName "$name.tar.bz2"
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $sha256) {
        $download = "$archive.download"
        curl.exe --fail --location --silent --show-error --retry 2 --max-time 120 -o $download "$source/$tag/$name.tar.bz2"
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $download).Hash -ne $sha256) {
            throw "语音组件下载失败或校验未通过：$name"
        }
        Move-Item -LiteralPath $download -Destination $archive -Force
    }
    return $archive
}

$runtimeArchive = Get-Archive 'v2.0.3' $runtime '88ADAAC47D3B3FE5B341634FD17F8287340D1B99E23BA1B5A57FFC0A2A38D0BC'
$modelArchive = Get-Archive 'asr-models' $model 'B3B309F7CE4A737195FCC6963EA19B0653A7D3401580AF5AE0D3E284CBB71F0B'
$runtimeEntries = @('sherpa-onnx.exe', 'onnxruntime.dll', 'onnxruntime_providers_shared.dll') |
    ForEach-Object { "$runtime/bin/$_" }
$runtimeEntries += "$runtime/lib/sherpa-onnx-c-api.dll"
$modelEntries = @('model.int8.onnx', 'tokens.txt') | ForEach-Object { "./$model/$_" }
tar.exe -xf $runtimeArchive -C $cache.FullName @runtimeEntries
if ($LASTEXITCODE -ne 0) { throw '无法解包语音识别运行库。' }
tar.exe -xf $modelArchive -C $cache.FullName @modelEntries
if ($LASTEXITCODE -ne 0) { throw '无法解包语音识别模型。' }

$profileRoot = Join-Path $PublishDirectory 'private'
if ((Split-Path $PublishDirectory -Leaf) -eq 'native-dist' -and (Test-Path (Join-Path $PublishDirectory '../private/zhaoyue.profile'))) {
    $profileRoot = Join-Path $PublishDirectory '../private'
}
if ($Bundle) { $profileRoot = $PublishDirectory }
$voice = New-Item -ItemType Directory -Path (Join-Path $profileRoot 'voice') -Force
foreach ($entry in @($runtimeEntries) + @($modelEntries)) {
    Copy-Item -LiteralPath (Join-Path $cache.FullName $entry) -Destination $voice.FullName -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'tools/VoiceLicenses') -Destination $voice.FullName -Recurse -Force
Write-Output "已安装离线中文语音识别：$($voice.FullName)"
