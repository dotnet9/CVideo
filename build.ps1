# 包场(CVideo)打包:发布单目录应用 + 随包 ffmpeg → 一个 zip。
# 用法:pwsh build.ps1                # 打包
#       pwsh build.ps1 -FetchFfmpeg   # 先自动补 ffmpeg 再打包
param(
    [switch]$FetchFfmpeg,
    [string]$Products = "CVideo"
)

$ErrorActionPreference = "Stop"
$version = "0.0.1"

if ($FetchFfmpeg -and -not (Test-Path "Vendor/ffmpeg/ffmpeg.exe")) {
    pwsh tools/fetch-ffmpeg.ps1
}

$productList = $Products.Split(",") | ForEach-Object { $_.Trim() } | Where-Object { $_ }

foreach ($product in $productList) {
    Write-Host ""
    Write-Host "===== 打包 $product ====="

    dotnet publish "src/$product.App" -c Release -r win-x64 --self-contained false `
        -o "build/publish-$product" -p:PublishSingleFile=false
    if ($LASTEXITCODE -ne 0) { throw "$product 发布失败" }

    $stage = "build/$product-$version-win64"
    Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    # 应用本体(排除不再需要的 pdb)
    Copy-Item "build/publish-$product/*" $stage -Exclude "*.pdb" -Recurse

    # 随包 ffmpeg(播放与转封装)
    if (Test-Path "Vendor/ffmpeg/ffmpeg.exe") {
        New-Item -ItemType Directory -Force -Path "$stage/Vendor/ffmpeg" | Out-Null
        Copy-Item "Vendor/ffmpeg/*.exe" "$stage/Vendor/ffmpeg/"
    }

    Compress-Archive -Path $stage -DestinationPath "$stage.zip" -Force
    Remove-Item -Recurse -Force "build/publish-$product" -ErrorAction SilentlyContinue
    Write-Host "打包完成:$stage.zip"
}
