# 下载 Windows 静态 ffmpeg/ffprobe 到 Vendor/ffmpeg,随应用打包。
# 用法:pwsh tools/fetch-ffmpeg.ps1 [-Destination Vendor/ffmpeg]
param(
    [string]$Destination = "Vendor/ffmpeg"
)

$ErrorActionPreference = "Stop"

$exe = Join-Path $Destination "ffmpeg.exe"
$probe = Join-Path $Destination "ffprobe.exe"
if ((Test-Path $exe) -and (Test-Path $probe)) {
    Write-Host "ffmpeg 已就绪:$Destination"
    exit 0
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null

$zip = Join-Path $env:TEMP "ffmpeg-static.zip"
$tempExtract = Join-Path $env:TEMP ("ffmpeg-extract-" + [guid]::NewGuid().ToString("N"))

# 首选 gyan.dev essentials,失败退 BtbN(GitHub 发布,更稳)
try {
    Invoke-WebRequest -Uri "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip" -OutFile $zip
    Expand-Archive -Path $zip -DestinationPath $tempExtract -Force
    $binDir = (Get-ChildItem $tempExtract -Recurse -Directory -Filter "bin" | Select-Object -First 1).FullName
} catch {
    Write-Host "gyan.dev 失败($_),改用 BtbN 构建"
    Invoke-WebRequest -Uri "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip" -OutFile $zip
    Expand-Archive -Path $zip -DestinationPath $tempExtract -Force
    $binDir = (Get-ChildItem $tempExtract -Recurse -Filter "ffprobe.exe" | Select-Object -First 1).DirectoryName
}

if (-not $binDir) { throw "下载包结构异常:未找到可执行文件" }

Copy-Item (Join-Path $binDir.FullName "ffmpeg.exe") $exe -Force
Copy-Item (Join-Path $binDir.FullName "ffprobe.exe") $probe -Force
Remove-Item $tempExtract -Recurse -Force
Remove-Item $zip -Force

Write-Host "ffmpeg 已就绪:$Destination"
