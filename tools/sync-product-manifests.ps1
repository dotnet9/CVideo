# 产品清单名盖章:从 brand/{id}/product.json 的 chineseName 同步到三处构建期平台名——
#   1) Android MainActivity.cs 的 [Activity(Label=...)]
#   2) Android AndroidManifest.xml 的 android:label
#   3) iOS Info.plist 的 CFBundleDisplayName
# 改名只动 product.json(运行时窗口/欢迎页/配色/模块/端口本就由它驱动,ShellProductFileLoader
# 加载、用户目录可覆盖),再跑一遍本脚本,平台清单零手改。
# 用法:pwsh tools/sync-product-manifests.ps1                # 全盖(本仓仅 cvideo)
#       pwsh tools/sync-product-manifests.ps1 -Products cvideo
param(
    [string]$Products = "cvideo"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

foreach ($id in ($Products.Split(",") | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
    $jsonPath = Join-Path $root "brand/$id/product.json"
    if (-not (Test-Path $jsonPath)) { throw "产品配置缺失:$jsonPath" }
    $name = (Get-Content $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json).chineseName
    if (-not $name) { throw "$jsonPath 缺 chineseName。" }

    $app = Get-ChildItem (Join-Path $root "src") -Directory |
        Where-Object Name -ieq "$id.App" |
        Select-Object -First 1 -ExpandProperty Name
    if (-not $app) { throw "找不到产品宿主目录:src/*/$id.App" }

    # 1) Android Activity 特性
    $p1 = Join-Path $root "src/$app/Platforms/Android/MainActivity.cs"
    (Get-Content $p1 -Raw -Encoding UTF8) -replace 'Label = "[^"]*"', "Label = `"$name`"" |
        Set-Content $p1 -NoNewline -Encoding UTF8

    # 2) Android 清单
    $p2 = Join-Path $root "src/$app/Platforms/Android/AndroidManifest.xml"
    (Get-Content $p2 -Raw -Encoding UTF8) -replace 'android:label="[^"]*"', "android:label=`"$name`"" |
        Set-Content $p2 -NoNewline -Encoding UTF8

    # 3) iOS 显示名(CFBundleDisplayName 的下一行 <string>)
    $p3 = Join-Path $root "src/$app/Platforms/iOS/Info.plist"
    $plist = Get-Content $p3 -Raw -Encoding UTF8
    $plist = $plist -replace '(<key>CFBundleDisplayName</key>\s*<string>)[^<]*(</string>)', "`$1$name`$2"
    Set-Content $p3 -Value $plist -NoNewline -Encoding UTF8

    Write-Host "盖章完成:$app → $name"
}
